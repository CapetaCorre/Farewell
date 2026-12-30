using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpGLTF.Schema2;

namespace FarewellImporter
{
    /// .glb, .gltf e .vrm (que e um .glb com o mapa de ossos dentro), pela SharpGLTF.
    internal sealed class GltfReader
    {
        static readonly Dictionary<string, string> VrmSlots = new Dictionary<string, string>
        {
            {"hips","pelvis"},{"spine","spine"},{"chest","spine1"},{"neck","neck"},{"head","head"},
            {"leftShoulder","l clavicle"},{"leftUpperArm","l upperarm"},{"leftLowerArm","l forearm"},{"leftHand","l hand"},
            {"rightShoulder","r clavicle"},{"rightUpperArm","r upperarm"},{"rightLowerArm","r forearm"},{"rightHand","r hand"},
            {"leftUpperLeg","l thigh"},{"leftLowerLeg","l calf"},{"leftFoot","l foot"},
            {"rightUpperLeg","r thigh"},{"rightLowerLeg","r calf"},{"rightFoot","r foot"}
        };
        // Imagem de 1 ponto no lugar de um arquivo que falta, para o resto do modelo ainda abrir
        static readonly byte[] Blank = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4////fwAJ+wP9KobjigAAAABJRU5ErkJggg==");

        readonly string path;
        readonly Model model = new Model();
        readonly List<string> missing = new List<string>();
        ModelRoot root;
        int[] boneOfNode;
        Matrix4x4[] globals;

        GltfReader(string path) { this.path = path; }
        public static Model Load(string path) { return new GltfReader(path).Run(); }

        Model Run()
        {
            byte[] data = Files.Read(path);
            using (JsonDocument json = JsonDocument.Parse(Json(data), new JsonDocumentOptions { MaxDepth = 200 }))
            {
                CheckExtensions(json.RootElement);
                var ctx = ReadContext.Create(Resource);
                ctx.Validation = SharpGLTF.Validation.ValidationMode.Skip;
                try { using (var ms = new MemoryStream(WithoutVrm(data, json.RootElement))) root = ctx.ReadSchema2(ms); }
                catch (SharpGLTF.Validation.ModelException) { throw new InvalidDataException(); }
                catch (JsonException) { throw new InvalidDataException(); }

                int n = root.LogicalNodes.Count;
                globals = new Matrix4x4[n]; boneOfNode = new int[n];
                var joint = new bool[n];
                for (int i = 0; i < n; i++) { boneOfNode[i] = -1; globals[i] = root.LogicalNodes[i].WorldMatrix; }
                foreach (Skin s in root.LogicalSkins)
                    for (int j = 0; j < s.JointsCount; j++)
                        for (Node k = s.GetJoint(j).Joint; k != null && !joint[k.LogicalIndex]; k = k.VisualParent) joint[k.LogicalIndex] = true;
                foreach (Node node in root.LogicalNodes) if (joint[node.LogicalIndex]) AddBone(node);

                foreach (Material m in root.LogicalMaterials) AddMaterial(m);
                model.Materials.Add(new ModelMaterial { Name = "Padrao" });
                LoadVrm(json.RootElement);
            }
            Scene scene = root.DefaultScene ?? (root.LogicalScenes.Count > 0 ? root.LogicalScenes[0] : null);
            var visible = new HashSet<int>();
            if (scene != null) foreach (Node c in scene.VisualChildren) See(c, visible);
            foreach (Node node in root.LogicalNodes)
                if (node.Mesh != null && (scene == null || visible.Contains(node.LogicalIndex))) LoadMesh(node);
            return model;
        }

        static void See(Node n, HashSet<int> seen)
        {
            if (!seen.Add(n.LogicalIndex)) return;
            foreach (Node c in n.VisualChildren) See(c, seen);
        }

        ArraySegment<byte> Resource(string name)
        {
            // O nome chega ainda como esta no arquivo; FindTexture nunca sai da pasta do modelo
            string file = Files.FindTexture(path, Uri.UnescapeDataString(name)) ?? Files.FindTexture(path, name);
            if (file != null) return new ArraySegment<byte>(Files.Read(file));
            if (name.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
                throw new ImportException("Falta o arquivo '" + name + "', que faz parte deste .gltf. Deixe os dois na mesma pasta.");
            missing.Add(name);
            return new ArraySegment<byte>(Blank);
        }

        static ReadOnlyMemory<byte> Json(byte[] d)
        {
            if (d.Length < 12 || d[0] != 'g' || d[1] != 'l' || d[2] != 'T' || d[3] != 'F')
                return d.Length > 3 && d[0] == 0xEF && d[1] == 0xBB ? new ReadOnlyMemory<byte>(d, 3, d.Length - 3) : d;
            if (BitConverter.ToUInt32(d, 4) != 2) throw new ImportException("Este .glb usa a versão 1 do glTF. Exporte de novo em glTF 2.0.");
            if (d.Length < 20) throw new InvalidDataException();
            int len = BitConverter.ToInt32(d, 12);
            if (len < 0 || len > d.Length - 20) throw new InvalidDataException();
            return new ReadOnlyMemory<byte>(d, 20, len);
        }

        /// O mapa do VRM e lido a parte. Sai da copia que vai para a SharpGLTF, que recusa extensao nao declarada.
        static byte[] WithoutVrm(byte[] d, JsonElement json)
        {
            if (!Get(json, "extensions", out JsonElement ext) || ext.ValueKind != JsonValueKind.Object) return d;
            JsonObject o = JsonNode.Parse(Json(d).Span, null, new JsonDocumentOptions { MaxDepth = 200 }).AsObject();
            o.Remove("extensions");
            byte[] text = JsonSerializer.SerializeToUtf8Bytes(o, new JsonSerializerOptions { MaxDepth = 200 });
            if (d[0] != 'g') return text;
            int old = 20 + BitConverter.ToInt32(d, 12), pad = (4 - text.Length % 4) % 4;
            using (var ms = new MemoryStream())
            {
                var w = new BinaryWriter(ms);
                w.Write(d, 0, 8); w.Write(20 + text.Length + pad + d.Length - old); w.Write(text.Length + pad); w.Write(d, 16, 4);
                w.Write(text);
                for (int i = 0; i < pad; i++) w.Write((byte)' ');
                w.Write(d, old, d.Length - old);
                return ms.ToArray();
            }
        }

        static bool Get(JsonElement e, string key, out JsonElement v)
        {
            v = default;
            return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out v);
        }
        static string Str(JsonElement e, string key) { return Get(e, key, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null; }
        static int Int(JsonElement e, string key) { return Get(e, key, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : -1; }

        void CheckExtensions(JsonElement json)
        {
            if (!Get(json, "extensionsRequired", out JsonElement req) || req.ValueKind != JsonValueKind.Array) return;
            foreach (JsonElement e in req.EnumerateArray())
            {
                string name = e.ValueKind == JsonValueKind.String ? e.GetString() : "";
                if (name == "KHR_draco_mesh_compression" || name == "EXT_meshopt_compression" || name == "KHR_meshopt_compression")
                    throw new ImportException("O modelo usa malha comprimida (" + name + "). Exporte de novo sem compressão.");
                if (name == "KHR_texture_basisu" || name == "EXT_texture_webp" || name == "EXT_texture_avif")
                    model.Warn("As texturas usam um formato que o importador não lê (" + name + "). Exporte com PNG ou JPEG.");
            }
        }

        int AddBone(Node n)
        {
            int i = n.LogicalIndex;
            if (boneOfNode[i] >= 0) return boneOfNode[i];
            int p = n.VisualParent != null ? AddBone(n.VisualParent) : -1;
            boneOfNode[i] = model.Bones.Count;
            Vector3 t = globals[i].Translation;
            model.Bones.Add(new Bone { Name = n.Name ?? "node" + i, Parent = p, Head = new V3(t.X, t.Y, t.Z) });
            return boneOfNode[i];
        }

        static double ToSrgb(double c)
        {
            c = Math.Max(0, Math.Min(1, c));
            return c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
        }

        void AddMaterial(Material m)
        {
            var r = new ModelMaterial { Name = m.Name ?? "Material" + model.Materials.Count, DoubleSided = m.DoubleSided, Cutoff = m.AlphaCutoff };
            r.Alpha = m.Alpha == AlphaMode.MASK ? AlphaKind.Cutout : m.Alpha == AlphaMode.BLEND ? AlphaKind.Blend : AlphaKind.Opaque;
            MaterialChannel? color = m.FindChannel("BaseColor") ?? m.FindChannel("Diffuse");
            if (color != null)
            {
                Vector4 f = color.Value.Color;
                r.R = ToSrgb(f.X); r.G = ToSrgb(f.Y); r.B = ToSrgb(f.Z);
                r.Color = Texture(color.Value, r);
            }
            MaterialChannel? normal = m.FindChannel("Normal"), emit = m.FindChannel("Emissive");
            if (normal != null) r.Normal = Texture(normal.Value, null);
            if (emit != null)
            {
                Vector4 f = emit.Value.Color;
                r.Emission = Texture(emit.Value, null);
                r.EmR = ToSrgb(f.X); r.EmG = ToSrgb(f.Y); r.EmB = ToSrgb(f.Z);
            }
            model.Materials.Add(r);
        }

        TextureRef Texture(MaterialChannel c, ModelMaterial owner)
        {
            Image img = c.Texture != null ? c.Texture.PrimaryImage : null;
            if (img == null) { if (c.Texture != null && owner != null) owner.MissingTexture = "formato não suportado"; return null; }
            ReadOnlyMemory<byte> data = img.Content.Content;
            if (data.Span.SequenceEqual(Blank)) { if (owner != null) owner.MissingTexture = missing.Count > 0 ? missing[0] : img.Name; return null; }
            return data.Length == 0 ? null : new TextureRef { Bytes = data.ToArray() };
        }

        void LoadVrm(JsonElement json)
        {
            if (!Get(json, "extensions", out JsonElement ext)) return;
            JsonElement v, h, bones, meta;
            if (Get(ext, "VRMC_vrm", out v))
            {
                if (Get(v, "humanoid", out h) && Get(h, "humanBones", out bones) && bones.ValueKind == JsonValueKind.Object)
                    foreach (JsonProperty b in bones.EnumerateObject()) SetSlot(b.Name, Int(b.Value, "node"));
                if (Get(v, "meta", out meta)) model.License = Str(meta, "licenseUrl");
            }
            else if (Get(ext, "VRM", out v))
            {
                if (Get(v, "humanoid", out h) && Get(h, "humanBones", out bones) && bones.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement b in bones.EnumerateArray()) SetSlot(Str(b, "bone") ?? "", Int(b, "node"));
                if (Get(v, "meta", out meta)) model.License = Str(meta, "licenseName");
            }
        }

        void SetSlot(string vrm, int node)
        {
            if (!VrmSlots.TryGetValue(vrm, out string slot) || node < 0 || node >= boneOfNode.Length || boneOfNode[node] < 0) return;
            model.Bones[boneOfNode[node]].Slot = slot;
        }

        void LoadMesh(Node node)
        {
            Matrix4x4 world = globals[node.LogicalIndex];
            Matrix4x4[] palette = null;
            int[] joints = null;
            if (node.Skin != null)
            {
                int n = node.Skin.JointsCount;
                palette = new Matrix4x4[n]; joints = new int[n];
                for (int j = 0; j < n; j++)
                {
                    var (jn, inv) = node.Skin.GetJoint(j);
                    joints[j] = boneOfNode[jn.LogicalIndex];
                    palette[j] = inv * globals[jn.LogicalIndex];   // System.Numerics usa vetor linha
                }
            }
            foreach (MeshPrimitive prim in node.Mesh.Primitives)
            {
                if (prim.DrawPrimitiveType != PrimitiveType.TRIANGLES && prim.DrawPrimitiveType != PrimitiveType.TRIANGLE_STRIP && prim.DrawPrimitiveType != PrimitiveType.TRIANGLE_FAN) continue;
                Accessor pa = prim.GetVertexAccessor("POSITION");
                if (pa == null) throw new ImportException("O modelo usa malha comprimida. Exporte de novo sem compressão.");
                IList<Vector3> pos = pa.AsVector3Array(), nor = prim.GetVertexAccessor("NORMAL")?.AsVector3Array();
                int mat = prim.Material != null ? prim.Material.LogicalIndex : model.Materials.Count - 1;
                MaterialChannel? color = prim.Material?.FindChannel("BaseColor");
                IList<Vector2> uv = prim.GetVertexAccessor("TEXCOORD_" + (color != null ? color.Value.TextureCoordinate : 0))?.AsVector2Array();
                var sets = new List<(IList<Vector4>, IList<Vector4>)>();
                for (int k = 0; palette != null && k < 4; k++)
                {
                    Accessor a = prim.GetVertexAccessor("JOINTS_" + k), b = prim.GetVertexAccessor("WEIGHTS_" + k);
                    if (a != null && b != null) sets.Add((a.AsVector4Array(), b.AsVector4Array()));
                }

                int first = model.Positions.Count;
                var normals = new V3[pos.Count];
                for (int i = 0; i < pos.Count; i++)
                {
                    Vector3 p = pos[i], q = nor != null ? nor[i] : Vector3.Zero, sp = Vector3.Zero, sn = Vector3.Zero;
                    var inf = new List<Influence>();
                    double sum = 0;
                    foreach (var (ja, wa) in sets)
                    {
                        Vector4 jv = ja[i], wv = wa[i];
                        for (int k = 0; k < 4; k++)
                        {
                            float w = wv[k];
                            if (!(w > 1e-6f)) continue;
                            int j = (int)jv[k];
                            sp += Vector3.Transform(p, palette[j]) * w; sn += Turn(q, palette[j]) * w; sum += w;
                            inf.Add(new Influence(joints[j], w));
                            model.Bones[joints[j]].Used = true;
                        }
                    }
                    if (sum > 1e-6) { p = sp / (float)sum; q = sn; }
                    else { p = Vector3.Transform(p, world); q = Turn(q, world); }
                    if (inf.Count == 0) RigidToParent(node, inf);
                    model.Positions.Add(new V3(p.X, p.Y, p.Z));
                    model.Weights.Add(inf.ToArray());
                    normals[i] = nor != null ? new V3(q.X, q.Y, q.Z).Normalized : new V3();
                }
                bool flip = palette == null && world.GetDeterminant() < 0;
                foreach (var (a, b, c) in prim.GetTriangleIndices())
                    model.AddTriangle(mat, Make(first, a, uv, normals), Make(first, flip ? c : b, uv, normals), Make(first, flip ? b : c, uv, normals));
            }
        }

        /// Normal pela matriz de cofatores: vale tambem com escala diferente por eixo.
        static Vector3 Turn(Vector3 n, Matrix4x4 m)
        {
            var x = new Vector3(m.M11, m.M12, m.M13); var y = new Vector3(m.M21, m.M22, m.M23); var z = new Vector3(m.M31, m.M32, m.M33);
            Vector3 r = Vector3.Cross(y, z) * n.X + Vector3.Cross(z, x) * n.Y + Vector3.Cross(x, y) * n.Z;
            if (Vector3.Dot(Vector3.Cross(x, y), z) < 0) r = -r;
            float l = r.Length();
            return l > 1e-20f ? r / l : Vector3.Zero;
        }

        /// Malha solta presa a um osso (chapeu, espada): acompanha o osso pai.
        void RigidToParent(Node node, List<Influence> inf)
        {
            for (Node p = node; p != null; p = p.VisualParent)
            {
                int b = boneOfNode[p.LogicalIndex];
                if (b >= 0) { inf.Add(new Influence(b, 1)); model.Bones[b].Used = true; return; }
            }
        }

        static Corner Make(int first, int i, IList<Vector2> uv, V3[] normals)
        {
            return new Corner { V = first + i, N = normals[i], U = uv != null ? uv[i].X : 0, T = uv != null ? 1 - uv[i].Y : 0 };
        }
    }
}
