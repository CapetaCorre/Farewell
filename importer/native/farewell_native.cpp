// Ponte entre o importador (C#) e as bibliotecas ufbx, MikkTSpace e meshoptimizer.
// Entrega o .fbx como listas simples, ja em metros, com Y para cima e a pele na pose da cena.
#include <cstdint>
#include <cstring>
#include <cmath>
#include <string>
#include <vector>
#include <map>
#include <new>
#include "third_party/ufbx/ufbx.h"
#include "third_party/meshoptimizer/meshoptimizer.h"
extern "C" {
#include "third_party/mikktspace/mikktspace.h"
}

#ifdef _WIN32
#define API extern "C" __declspec(dllexport)
#else
#define API extern "C" __attribute__((visibility("default")))
#endif

namespace {

struct Blob { const void* data; int64_t size; };

struct Fbx {
    ufbx_scene* scene = nullptr;
    std::string strings;                      // UTF-8, separadas por zero
    std::vector<int32_t> boneName, boneParent, boneUsed;
    std::vector<double> boneHead;             // 3 por osso
    std::vector<int32_t> matName, matTexture; // matTexture: 3 por material (cor, normal, emissao), -1 se nao ha
    std::vector<double> matColor, matEmission;
    std::vector<int32_t> texName;             // 2 por textura: caminho relativo e absoluto
    std::vector<Blob> texData;
    std::vector<double> position;             // 3 por vertice
    std::vector<int32_t> weightStart, weightBone;
    std::vector<double> weightValue;
    std::vector<int32_t> cornerVertex, triMaterial;
    std::vector<double> cornerNormal, cornerUv;
    ~Fbx() { ufbx_free_scene(scene); }
};

int32_t addString(Fbx& f, ufbx_string s) {
    int32_t at = (int32_t)f.strings.size();
    for (size_t i = 0; i < s.length; i++) if (s.data[i]) f.strings.push_back(s.data[i]);
    f.strings.push_back('\0');
    return at;
}

int32_t addTexture(Fbx& f, std::map<const ufbx_texture*, int32_t>& seen, const ufbx_material_map& map) {
    const ufbx_texture* t = map.texture;
    if (!t || !map.texture_enabled) return -1;
    if (t->type != UFBX_TEXTURE_FILE) {
        if (t->file_textures.count == 0) return -1;
        t = t->file_textures.data[0];
    }
    auto it = seen.find(t);
    if (it != seen.end()) return it->second;
    int32_t id = (int32_t)f.texData.size();
    seen[t] = id;
    f.texName.push_back(addString(f, t->relative_filename));
    f.texName.push_back(addString(f, t->absolute_filename.length ? t->absolute_filename : t->filename));
    f.texData.push_back({ t->content.data, (int64_t)t->content.size });
    return id;
}

void build(Fbx& f) {
    const ufbx_scene* s = f.scene;
    // Entram como osso os nos de osso, os usados por algum skin e todos os pais deles (sem a raiz da cena)
    std::vector<char> want(s->nodes.count, 0);
    auto mark = [&](const ufbx_node* n) { for (; n && !n->is_root && !want[n->typed_id]; n = n->parent) want[n->typed_id] = 1; };
    for (const ufbx_node* n : s->nodes) if (n->bone) mark(n);
    for (const ufbx_skin_cluster* c : s->skin_clusters) if (c->bone_node) mark(c->bone_node);
    std::vector<int32_t> bone(s->nodes.count, -1);
    // nodes vem ordenado por profundidade: o pai sempre aparece antes
    for (const ufbx_node* n : s->nodes) {
        if (!want[n->typed_id]) continue;
        bone[n->typed_id] = (int32_t)f.boneName.size();
        f.boneName.push_back(addString(f, n->name));
        f.boneParent.push_back(n->parent ? bone[n->parent->typed_id] : -1);
        f.boneUsed.push_back(0);
        ufbx_vec3 p = n->node_to_world.cols[3];
        f.boneHead.insert(f.boneHead.end(), { p.x, p.y, p.z });
    }

    std::map<const ufbx_texture*, int32_t> seen;
    for (const ufbx_material* m : s->materials) {
        f.matName.push_back(addString(f, m->name));
        const ufbx_material_map* color = m->pbr.base_color.texture ? &m->pbr.base_color : &m->fbx.diffuse_color;
        const ufbx_material_map* normal = m->pbr.normal_map.texture ? &m->pbr.normal_map : &m->fbx.normal_map;
        const ufbx_material_map* emit = m->pbr.emission_color.texture ? &m->pbr.emission_color : &m->fbx.emission_color;
        int32_t tc = addTexture(f, seen, *color), tn = addTexture(f, seen, *normal), te = addTexture(f, seen, *emit);
        f.matTexture.insert(f.matTexture.end(), { tc, tn, te });
        ufbx_vec3 c = color->has_value ? color->value_vec3 : ufbx_vec3{ 1, 1, 1 };
        f.matColor.insert(f.matColor.end(), { c.x, c.y, c.z });
        ufbx_vec3 e = emit->has_value ? emit->value_vec3 : ufbx_vec3{ 0, 0, 0 };
        double k = m->fbx.emission_factor.has_value ? m->fbx.emission_factor.value_real : 1;
        f.matEmission.insert(f.matEmission.end(), { e.x * k, e.y * k, e.z * k });
    }

    std::vector<uint32_t> tri;
    for (const ufbx_node* n : s->nodes) {
        const ufbx_mesh* m = n->mesh;
        if (!m || m->num_faces == 0) continue;
        int32_t first = (int32_t)(f.position.size() / 3);
        const ufbx_skin_deformer* skin = m->skin_deformers.count ? m->skin_deformers.data[0] : nullptr;
        ufbx_matrix rigidNormal = ufbx_matrix_for_normals(&n->geometry_to_world);
        std::vector<ufbx_matrix> clusterNormal;
        if (skin) for (const ufbx_skin_cluster* c : skin->clusters) clusterNormal.push_back(ufbx_matrix_for_normals(&c->geometry_to_world));
        int32_t rigidBone = -1;
        for (const ufbx_node* p = n; p && rigidBone < 0; p = p->parent) rigidBone = bone[p->typed_id];

        for (size_t v = 0; v < m->num_vertices; v++) {
            ufbx_vec3 p = m->vertices.data[v], q = { 0, 0, 0 };
            double sum = 0;
            f.weightStart.push_back((int32_t)f.weightBone.size());
            if (skin && v < skin->vertices.count) {
                ufbx_skin_vertex sv = skin->vertices.data[v];
                for (uint32_t k = 0; k < sv.num_weights; k++) {
                    ufbx_skin_weight w = skin->weights.data[sv.weight_begin + k];
                    const ufbx_skin_cluster* c = skin->clusters.data[w.cluster_index];
                    if (!(w.weight > 1e-6) || !c->bone_node) continue;
                    ufbx_vec3 t = ufbx_transform_position(&c->geometry_to_world, p);
                    q.x += t.x * w.weight; q.y += t.y * w.weight; q.z += t.z * w.weight; sum += w.weight;
                    int32_t b = bone[c->bone_node->typed_id];
                    f.weightBone.push_back(b); f.weightValue.push_back(w.weight); f.boneUsed[b] = 1;
                }
            }
            if (sum > 1e-6) { q.x /= sum; q.y /= sum; q.z /= sum; }
            else {
                q = ufbx_transform_position(&n->geometry_to_world, p);
                if (rigidBone >= 0) { f.weightBone.push_back(rigidBone); f.weightValue.push_back(1); f.boneUsed[rigidBone] = 1; }
            }
            f.position.insert(f.position.end(), { q.x, q.y, q.z });
        }

        tri.resize(m->max_face_triangles * 3);
        const ufbx_material_list& mats = n->materials.count ? n->materials : m->materials;
        bool flip = ufbx_matrix_determinant(&n->geometry_to_world) < 0;
        for (size_t fi = 0; fi < m->num_faces; fi++) {
            ufbx_face face = m->faces.data[fi];
            if (face.num_indices < 3) continue;
            uint32_t slot = fi < m->face_material.count ? m->face_material.data[fi] : 0;
            int32_t mat = slot < mats.count && mats.data[slot] ? (int32_t)mats.data[slot]->typed_id : -1;
            uint32_t count = ufbx_triangulate_face(tri.data(), tri.size(), m, face);
            for (uint32_t t = 0; t < count; t++) {
                for (int k = 0; k < 3; k++) {
                    uint32_t ix = tri[t * 3 + (flip ? 2 - k : k)], v = m->vertex_indices.data[ix];
                    ufbx_vec3 nn = { 0, 0, 0 }, r = { 0, 0, 0 };
                    if (m->vertex_normal.exists) nn = ufbx_get_vertex_vec3(&m->vertex_normal, ix);
                    double sum = 0;
                    if (skin && v < skin->vertices.count) {
                        ufbx_skin_vertex sv = skin->vertices.data[v];
                        for (uint32_t j = 0; j < sv.num_weights; j++) {
                            ufbx_skin_weight w = skin->weights.data[sv.weight_begin + j];
                            if (!(w.weight > 1e-6)) continue;
                            ufbx_vec3 d = ufbx_transform_direction(&clusterNormal[w.cluster_index], nn);
                            r.x += d.x * w.weight; r.y += d.y * w.weight; r.z += d.z * w.weight; sum += w.weight;
                        }
                    }
                    if (sum <= 1e-6) r = ufbx_transform_direction(&rigidNormal, nn);
                    f.cornerVertex.push_back(first + (int32_t)v);
                    f.cornerNormal.insert(f.cornerNormal.end(), { r.x, r.y, r.z });
                    ufbx_vec2 uv = { 0, 0 };
                    if (m->vertex_uv.exists) uv = ufbx_get_vertex_vec2(&m->vertex_uv, ix);
                    f.cornerUv.insert(f.cornerUv.end(), { uv.x, uv.y });
                }
                f.triMaterial.push_back(mat);
            }
        }
    }
    f.weightStart.push_back((int32_t)f.weightBone.size());
}

} // namespace

struct FwFbxView {
    int32_t bones, materials, textures, vertices, influences, triangles;
    const char* strings;
    const int32_t *boneName, *boneParent, *boneUsed;
    const double* boneHead;
    const int32_t *matName, *matTexture;
    const double *matColor, *matEmission;
    const int32_t* texName;
    const Blob* texData;
    const double* position;
    const int32_t *weightStart, *weightBone;
    const double* weightValue;
    const int32_t *cornerVertex, *triMaterial;
    const double *cornerNormal, *cornerUv;
};

API void* fw_fbx_open(const void* data, int64_t size, FwFbxView* v, char* error, int32_t errorSize) {
    Fbx* f = nullptr;
    try {
        f = new Fbx();
        ufbx_load_opts o = {};
        o.target_axes = ufbx_axes_right_handed_y_up;
        o.target_unit_meters = 1;
        // Sem normais no arquivo, o importador calcula normais suaves por posicao
        o.generate_missing_normals = false;
        o.clean_skin_weights = true;
        o.normalize_normals = true;
        o.file_format = UFBX_FILE_FORMAT_FBX;
        o.node_depth_limit = 2000;
        o.temp_allocator.memory_limit = (size_t)1536 << 20;
        o.result_allocator.memory_limit = (size_t)1536 << 20;
        ufbx_error e;
        f->scene = ufbx_load_memory(data, (size_t)size, &o, &e);
        if (!f->scene) {
            if (error && errorSize > 0) { strncpy(error, e.description.data ? e.description.data : "", errorSize - 1); error[errorSize - 1] = 0; }
            delete f;
            return nullptr;
        }
        build(*f);
    } catch (const std::bad_alloc&) {
        if (error && errorSize > 0) { strncpy(error, "memory", errorSize - 1); error[errorSize - 1] = 0; }
        delete f;
        return nullptr;
    }
    *v = { (int32_t)f->boneName.size(), (int32_t)f->matName.size(), (int32_t)f->texData.size(), (int32_t)(f->position.size() / 3),
           (int32_t)f->weightBone.size(), (int32_t)f->triMaterial.size(), f->strings.c_str(),
           f->boneName.data(), f->boneParent.data(), f->boneUsed.data(), f->boneHead.data(), f->matName.data(), f->matTexture.data(),
           f->matColor.data(), f->matEmission.data(), f->texName.data(), f->texData.data(), f->position.data(), f->weightStart.data(),
           f->weightBone.data(), f->weightValue.data(), f->cornerVertex.data(), f->triMaterial.data(), f->cornerNormal.data(), f->cornerUv.data() };
    return f;
}

API void fw_fbx_close(void* f) { delete (Fbx*)f; }

// ---- MikkTSpace: 4 floats por canto (xyz e sinal), triangulos ja separados por canto ----
namespace {
struct Tan { const float *p, *n, *uv; float* out; int count; };
Tan* T(const SMikkTSpaceContext* c) { return (Tan*)c->m_pUserData; }
int faces(const SMikkTSpaceContext* c) { return T(c)->count; }
int three(const SMikkTSpaceContext*, const int) { return 3; }
void pos(const SMikkTSpaceContext* c, float o[], const int f, const int v) { memcpy(o, T(c)->p + (f * 3 + v) * 3, 12); }
void nor(const SMikkTSpaceContext* c, float o[], const int f, const int v) { memcpy(o, T(c)->n + (f * 3 + v) * 3, 12); }
void tex(const SMikkTSpaceContext* c, float o[], const int f, const int v) { memcpy(o, T(c)->uv + (f * 3 + v) * 2, 8); }
void set(const SMikkTSpaceContext* c, const float t[], const float s, const int f, const int v) {
    float* o = T(c)->out + (f * 3 + v) * 4;
    o[0] = t[0]; o[1] = t[1]; o[2] = t[2]; o[3] = s;
}
}

API int32_t fw_tangents(const float* p, const float* n, const float* uv, int32_t triangles, float* out) {
    Tan t = { p, n, uv, out, triangles };
    SMikkTSpaceInterface i = {};
    i.m_getNumFaces = faces; i.m_getNumVerticesOfFace = three; i.m_getPosition = pos; i.m_getNormal = nor; i.m_getTexCoord = tex; i.m_setTSpaceBasic = set;
    SMikkTSpaceContext c = { &i, &t };
    return genTangSpaceDefault(&c);
}

// ---- meshoptimizer ----
/// Reduz a malha mantendo a silhueta, as costuras de textura (attr) e as bordas entre materiais.
API int64_t fw_simplify(uint32_t* out, const uint32_t* index, int64_t indexCount, const float* position, int64_t vertexCount,
                        const float* attr, const float* attrWeight, int32_t attrCount, int64_t target, float error) {
    try {
        return (int64_t)meshopt_simplifyWithAttributes(out, index, (size_t)indexCount, position, (size_t)vertexCount, 12, attr, attrCount * sizeof(float),
                                                       attrWeight, (size_t)attrCount, nullptr, (size_t)target, error, meshopt_SimplifyLockBorder, nullptr);
    } catch (const std::bad_alloc&) { return -1; }
}

API int32_t fw_optimize(uint32_t* index, int64_t indexCount, uint32_t* remap, int64_t vertexCount) {
    try {
        std::vector<uint32_t> tmp((size_t)indexCount);
        meshopt_optimizeVertexCache(tmp.data(), index, (size_t)indexCount, (size_t)vertexCount);
        memcpy(index, tmp.data(), (size_t)indexCount * 4);
        return (int32_t)meshopt_optimizeVertexFetchRemap(remap, index, (size_t)indexCount, (size_t)vertexCount);
    } catch (const std::bad_alloc&) { return -1; }
}
