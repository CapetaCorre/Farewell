#!/usr/bin/env python3
"""
Complete GLB / FBX / OBJ / BLEND -> LuzDaDupla Skin Pipeline for RWBY: Grimm Eclipse.

Supports 4 modes (--mode):
  - auto (default): detects rigged humanoid GLB vs unrigged mesh
  - rigged:         maps existing armature + vertex weights to RWBY 19-bone humanoid skeleton
                    (supports editable JSON bone map via --bone-map / --dump-bone-map)
  - unrigged:       aligns orientation/height/feet pivot to target RWBY character skeleton
                    and generates clean humanoid weights (Automatic Weights or surface transfer)
  - rigid:          mascots/props/objects! Exports either static (`mode=static` in skin.ini)
                    or single/multi-bone attachment (`--attach-bone "Head"` / `"Pelvis"` / `"R Hand"`)
                    with valid 2-bone minimum rig if articulated/attached.

Always exports to a SEPARATE preview directory by default (`blender/_preview/<SkinName>`)
so source files and installed game skins are never overwritten accidentally.
Pass `--publish-dir` only when ready to copy the validated package to `LuzDaDupla/Skins/<SkinName>`.

Outputs generated in `<out_dir>`:
  - model.obj      (deduped UVs & normals, Unity coordinate system, exact winding)
  - weights.txt    (up to 4 normalized bone influences per vertex, omitted in pure static mode)
  - bones.txt      (19-bone humanoid or custom articulated hierarchy in rest pose)
  - skin.png       (extracted/baked main albedo texture from material/GLB)
  - preview.png    (96x96 thumbnail for the in-game LuzDaDupla Skins menu)
  - skin.ini       (manifest with name, character, mode, hideWeapon, scale, notes)
  - report.json    (diagnostic report: vertex counts, bone mapping, bounds, missing bones)
"""

import argparse
import json
import math
import os
import re
import shutil
import sys

import bpy
import bmesh
from mathutils import Euler, Matrix, Quaternion, Vector


# 19 Canonical RWBY Humanoid Slots: (slot_id, parent_slot_id, default_weiss_name)
HUMANOID_19 = [
    ("pelvis",     None,         "Pelvis"),
    ("spine",      "pelvis",     "Spine"),
    ("spine1",     "spine",      "Spine1"),
    ("neck",       "spine1",     "Neck"),
    ("head",       "neck",       "Head"),
    ("l clavicle", "spine1",     "L Clavicle"),
    ("l upperarm", "l clavicle", "L UpperArm"),
    ("l forearm",  "l upperarm", "L Forearm"),
    ("l hand",     "l forearm",  "L Hand"),
    ("r clavicle", "spine1",     "R Clavicle"),
    ("r upperarm", "r clavicle", "R UpperArm"),
    ("r forearm",  "r upperarm", "R Forearm"),
    ("r hand",     "r forearm",  "R Hand"),
    ("l thigh",    "pelvis",     "L Thigh"),
    ("l calf",     "l thigh",    "L Calf"),
    ("l foot",     "l calf",     "L Foot"),
    ("r thigh",    "pelvis",     "R Thigh"),
    ("r calf",     "r thigh",    "R Calf"),
    ("r foot",     "r calf",     "R Foot"),
]

# Built-in fallback 19-bone humanoid reference (Weiss 1.60m proportions, grounded at Z=0 in Blender space)
# Used automatically if exported Unity prefabs are not present on the modder's machine!
FALLBACK_WEISS_BONES_BLENDER = {
    "pelvis":     ((0.00,  0.00, 0.54), (0.00,  0.00, 0.72)),
    "spine":      ((0.00,  0.00, 0.72), (0.00,  0.00, 1.00)),
    "spine1":     ((0.00,  0.00, 1.00), (0.00,  0.00, 1.24)),
    "neck":       ((0.00,  0.00, 1.24), (0.00,  0.00, 1.34)),
    "head":       ((0.00,  0.00, 1.34), (0.00,  0.00, 1.60)),
    "l clavicle": ((0.04,  0.02, 1.04), (0.19,  0.02, 1.00)),
    "l upperarm": ((0.19,  0.02, 1.00), (0.25,  0.02, 0.80)),
    "l forearm":  ((0.25,  0.02, 0.80), (0.26, -0.01, 0.62)),
    "l hand":     ((0.26, -0.01, 0.62), (0.25, -0.03, 0.50)),
    "r clavicle": ((-0.04, 0.02, 1.04), (-0.19, 0.02, 1.00)),
    "r upperarm": ((-0.19, 0.02, 1.00), (-0.25, 0.02, 0.80)),
    "r forearm":  ((-0.25, 0.02, 0.80), (-0.25, -0.01, 0.62)),
    "r hand":     ((-0.25, -0.01, 0.62), (-0.34, -0.16, 0.36)),
    "l thigh":    ((0.09,  0.00, 0.54), (0.09,  0.00, 0.28)),
    "l calf":     ((0.09,  0.00, 0.28), (0.09,  0.00, 0.06)),
    "l foot":     ((0.09,  0.00, 0.06), (0.09, -0.12, 0.02)),
    "r thigh":    ((-0.09, 0.00, 0.54), (-0.09, 0.00, 0.28)),
    "r calf":     ((-0.09, 0.00, 0.28), (-0.09, 0.00, 0.06)),
    "r foot":     ((-0.09, 0.00, 0.06), (-0.09, -0.12, 0.02)),
}

CHARACTER_HEIGHTS = {
    "Ruby": 1.54,
    "Weiss": 1.60,
    "Blake": 1.66,
    "Yang": 1.72,
    "Jaune": 1.82,
    "Nora": 1.56,
    "Pyrrha": 1.75,
    "Ren": 1.74,
    "Any": 1.60,
}

# Common naming conventions across Mixamo, VRM, VRoid, MMD (Japanese), League of Legends, UE4/UE5, Unity Humanoid, Rigify
SLOT_ALIASES = {
    "pelvis": ["pelvis", "hips", "hip", "cog", "root_hips", "c_hips", "j_bip_c_hips", "下半身"],
    "spine": ["spine", "spine_01", "spine01", "abdomen", "waist", "j_bip_c_spine", "上半身"],
    "spine1": ["spine1", "spine2", "spine3", "spine_02", "spine_03", "chest", "upperchest", "upper_chest", "thorax", "j_bip_c_chest", "j_bip_c_upperchest", "上半身2"],
    "neck": ["neck", "neck_01", "neck01", "j_bip_c_neck", "首"],
    "head": ["head", "j_bip_c_head", "頭"],
    "l clavicle": ["l clavicle", "shoulder l", "l shoulder", "leftshoulder", "clavicle l", "l_clavicle", "clavicle_l", "j_bip_l_shoulder", "左肩"],
    "l upperarm": ["l upperarm", "upperarm l", "upper_arm l", "l_upperarm", "upperarm_l", "leftarm", "leftupperarm", "arm l", "l arm", "j_bip_l_upperarm", "左腕"],
    "l forearm": ["l forearm", "forearm l", "lowerarm l", "lower_arm l", "l_forearm", "forearm_l", "lowerarm_l", "leftforearm", "leftlowerarm", "l elbow", "elbow l", "leftelbow", "j_bip_l_lowerarm", "左ひじ"],
    "l hand": ["l hand", "hand l", "l_hand", "hand_l", "lefthand", "wrist l", "l wrist", "j_bip_l_hand", "左手首"],
    "r clavicle": ["r clavicle", "shoulder r", "r shoulder", "rightshoulder", "clavicle r", "r_clavicle", "clavicle_r", "j_bip_r_shoulder", "右肩"],
    "r upperarm": ["r upperarm", "upperarm r", "upper_arm r", "r_upperarm", "upperarm_r", "rightarm", "rightupperarm", "arm r", "r arm", "j_bip_r_upperarm", "右腕"],
    "r forearm": ["r forearm", "forearm r", "lowerarm r", "lower_arm r", "r_forearm", "forearm_r", "lowerarm_r", "rightforearm", "rightlowerarm", "r elbow", "elbow r", "rightelbow", "j_bip_r_lowerarm", "右ひじ"],
    "r hand": ["r hand", "hand r", "r_hand", "hand_r", "righthand", "wrist r", "r wrist", "j_bip_r_hand", "右手首"],
    "l thigh": ["l thigh", "thigh l", "upleg l", "upperleg l", "upper_leg l", "thigh_l", "l_thigh", "leftupleg", "leftupperleg", "leftthigh", "leg l", "l hip", "hip l", "lefthip", "j_bip_l_upperleg", "左足"],
    "l calf": ["l calf", "calf l", "shin l", "lowerleg l", "lower_leg l", "calf_l", "shin_l", "leftleg", "leftlowerleg", "leftcalf", "knee l", "l knee", "l kneeupper", "kneeupper l", "j_bip_l_lowerleg", "左ひざ"],
    "l foot": ["l foot", "foot l", "foot_l", "l_foot", "leftfoot", "ankle l", "j_bip_l_foot", "左足首"],
    "r thigh": ["r thigh", "thigh r", "upleg r", "upperleg r", "upper_leg r", "thigh_r", "r_thigh", "rightupleg", "rightupperleg", "rightthigh", "leg r", "r hip", "hip r", "righthip", "j_bip_r_upperleg", "右足"],
    "r calf": ["r calf", "calf r", "shin r", "lowerleg r", "lower_leg r", "calf_r", "shin_r", "rightleg", "rightlowerleg", "rightcalf", "knee r", "r knee", "r kneeupper", "kneeupper r", "j_bip_r_lowerleg", "右ひざ"],
    "r foot": ["r foot", "foot r", "foot_r", "r_foot", "rightfoot", "ankle r", "j_bip_r_foot", "右足首"],
}


def blender_to_unity_pos(v):
    """Blender (-X right, -Y forward, +Z up) -> Unity (+X right, +Y up, +Z forward)."""
    return (-v.x, v.z, -v.y)


def blender_to_unity_normal(n):
    v = Vector((-n.x, n.z, -n.y))
    return v.normalized() if v.length > 1e-8 else Vector((0.0, 1.0, 0.0))


def normalize_token(raw):
    s = raw.strip()
    if ":" in s:
        s = s.split(":")[-1]  # strip mixamorig: prefix
    # Strip Sketchfab numeric bone suffixes like Hips_01, LeftShoulder_015 (while keeping Spine1/Spine2)
    s = re.sub(r"_0\d+$", "", s)
    s = re.sub(r"_(\d{2,})$", "", s)
    s = re.sub(r"[\s_.\-]+", " ", s).strip().lower()
    return s


def detect_bone_slot(bone_name):
    """Detects which of the 19 canonical humanoid slots a bone name belongs to (or None)."""
    raw_low = bone_name.lower()
    if any(skip in raw_low for skip in ("twist", "nub", "roll", "ik", "ｉｋ", "pole", "target", "skirt", "hair", "ribbon", "sash", "cape", "weapon", "buffbone", "pad", "捩")):
        return None
    stripped = re.sub(r"_0\d+$", "", bone_name.strip())
    stripped = re.sub(r"_(\d{2,})$", "", stripped)
    norm = normalize_token(stripped)
    norm_camel = normalize_token(re.sub(r"([a-z])([A-Z])", r"\1 \2", stripped))
    raw_compact = re.sub(r"[\s_.\-:]+", "", stripped.lower())
    if raw_compact.startswith("mixamorig"):
        raw_compact = raw_compact[len("mixamorig"):]

    # Prevent 'l hip' / 'r hip' from matching 'pelvis' via endswith(' hip')
    if norm in ("l hip", "hip l", "left hip", "lefthip"):
        return "l thigh"
    if norm in ("r hip", "hip r", "right hip", "righthip"):
        return "r thigh"

    # Exact / suffix match on RWBY & standard aliases
    for slot, aliases in SLOT_ALIASES.items():
        for al in aliases:
            al_compact = re.sub(r"[\s_.\-]+", "", al)
            if (
                raw_compact == al_compact
                or norm == al
                or norm.endswith(" " + al)
                or norm_camel == al
                or norm_camel.endswith(" " + al)
            ):
                return slot
    return None


def clear_scene():
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete(use_global=False)
    for col in (bpy.data.meshes, bpy.data.armatures, bpy.data.images, bpy.data.materials):
        for block in list(col):
            if block.users == 0:
                col.remove(block)


def load_input_model(input_path):
    ext = os.path.splitext(input_path)[1].lower()
    if ext == ".blend":
        bpy.ops.wm.open_mainfile(filepath=input_path)
    elif ext in (".glb", ".gltf"):
        clear_scene()
        bpy.ops.import_scene.gltf(filepath=input_path)
    elif ext == ".fbx":
        clear_scene()
        bpy.ops.import_scene.fbx(filepath=input_path)
    elif ext == ".obj":
        clear_scene()
        if hasattr(bpy.ops.wm, "obj_import"):
            bpy.ops.wm.obj_import(filepath=input_path)
        else:
            bpy.ops.import_scene.obj(filepath=input_path)
    else:
        raise ValueError(f"Unsupported input format '{ext}'. Expected .glb, .gltf, .fbx, .obj, or .blend.")


def collect_target_meshes_and_armature(mesh_filter="", armature_filter="", is_blend=False):
    armatures = [o for o in bpy.data.objects if o.type == "ARMATURE"]
    meshes = []
    for o in bpy.data.objects:
        if o.type != "MESH" or len(o.data.vertices) == 0:
            continue
        # Ignore Blender glTF bone-custom-shape helper meshes (e.g. 'Icosphere' inside 'glTF_not_exported')
        col_names = [c.name.lower() for c in getattr(o, "users_collection", ())]
        if any("gltf_not_exported" in cn for cn in col_names):
            continue
        if o.name.startswith("Icosphere") and len(o.material_slots) == 0 and len(o.vertex_groups) == 0:
            continue
        meshes.append(o)

    if armature_filter:
        armatures = [a for a in armatures if a.name == armature_filter or armature_filter.lower() in a.name.lower()]
    if mesh_filter:
        meshes = [m for m in meshes if m.name == mesh_filter or mesh_filter.lower() in m.name.lower()]
    elif is_blend and len(meshes) > 1:
        # In .blend workspaces (like tung_tung_tung_sahur.blend), ignore reference dummy meshes like Weiss_GLB / SubMesh_*
        rigged_meshes = [m for m in meshes if len(m.vertex_groups) > 0 or any(mod.type == "ARMATURE" for mod in m.modifiers)]
        if rigged_meshes:
            meshes = rigged_meshes
        else:
            non_ref = [m for m in meshes if not m.name.lower().startswith(("weiss_", "ruby_", "submesh_"))]
            if non_ref:
                meshes = non_ref

    primary_arm = armatures[0] if armatures else None
    if not armature_filter and meshes:
        for m in meshes:
            if m.parent and m.parent.type == "ARMATURE":
                primary_arm = m.parent
                break
            for mod in m.modifiers:
                if mod.type == "ARMATURE" and mod.object:
                    primary_arm = mod.object
                    break
    return meshes, primary_arm


def compute_world_bounds(meshes):
    min_v = Vector((1e9, 1e9, 1e9))
    max_v = Vector((-1e9, -1e9, -1e9))
    for m in meshes:
        mw = m.matrix_world
        for v in m.data.vertices:
            p = mw @ v.co
            min_v.x = min(min_v.x, p.x)
            min_v.y = min(min_v.y, p.y)
            min_v.z = min(min_v.z, p.z)
            max_v.x = max(max_v.x, p.x)
            max_v.y = max(max_v.y, p.y)
            max_v.z = max(max_v.z, p.z)
    return min_v, max_v


def clean_mat_filename(name):
    raw = (name or "Mat").strip()
    ascii_part = re.sub(r"[^A-Za-z0-9_]+", "_", raw).strip("_")
    # If the name contains non-ASCII characters (e.g. Japanese MMD material names), append deterministic short hex hash so they never collide on 'Mat'!
    if any(ord(ch) > 127 for ch in raw) or not ascii_part:
        h = 2166136261
        for b in raw.encode("utf-8"):
            h = ((h ^ b) * 16777619) & 0xFFFFFFFF
        prefix = ascii_part if ascii_part else "Mat"
        return f"{prefix}_{h:06x}"
    return ascii_part


def save_image_capped(img, out_path, max_dim=2048):
    img_copy = img.copy()
    try:
        w, h = img_copy.size[0], img_copy.size[1]
        if w > max_dim or h > max_dim:
            scale = max_dim / float(max(w, h))
            img_copy.scale(max(1, int(round(w * scale))), max(1, int(round(h * scale))))
        img_copy.filepath_raw = out_path
        img_copy.file_format = "PNG"
        img_copy.save()
    finally:
        bpy.data.images.remove(img_copy)


def save_solid_color_png(rgba, out_path):
    img_tmp = bpy.data.images.new("_SolidTmp", width=16, height=16, alpha=True)
    try:
        r, g, b, a = float(rgba[0]), float(rgba[1]), float(rgba[2]), float(rgba[3]) if len(rgba) > 3 else 1.0
        # Convert linear Principled BSDF Base Color to sRGB so PNG matches glTF appearance!
        def lin_to_srgb(c):
            c = max(0.0, min(1.0, c))
            return 12.92 * c if c <= 0.0031308 else 1.055 * (c ** (1.0 / 2.4)) - 0.055
        sr, sg, sb = lin_to_srgb(r), lin_to_srgb(g), lin_to_srgb(b)
        img_tmp.pixels[:] = [sr, sg, sb, a] * (16 * 16)
        img_tmp.filepath_raw = out_path
        img_tmp.file_format = "PNG"
        img_tmp.save()
    finally:
        bpy.data.images.remove(img_tmp)


def extract_or_bake_main_texture(meshes, out_dir, max_tex_dim=2048):
    """Extracts all per-material albedo PNG textures (including solid-color swatches for untextured materials) plus skin.png fallback."""
    best_img = None
    exported_mats = []
    seen_names = set()

    for m in meshes:
        for slot in m.material_slots:
            mat = slot.material
            if not mat or not getattr(mat, "node_tree", None):
                continue
            mat_img = None
            solid_rgba = None
            for node in mat.node_tree.nodes:
                if node.type in ("BSDF_PRINCIPLED", "EMISSION"):
                    bc = node.inputs.get("Base Color") or node.inputs.get("Color")
                    if bc:
                        if bc.is_linked:
                            from_node = bc.links[0].from_node
                            if from_node.type == "TEX_IMAGE" and from_node.image:
                                mat_img = from_node.image
                                break
                        elif solid_rgba is None:
                            solid_rgba = tuple(bc.default_value)
            if not mat_img:
                for node in mat.node_tree.nodes:
                    if node.type == "TEX_IMAGE" and node.image:
                        mat_img = node.image
                        break
            cname = clean_mat_filename(mat.name)
            if mat_img and mat_img.size[0] > 0:
                if best_img is None:
                    best_img = mat_img
                if cname not in seen_names:
                    seen_names.add(cname)
                    mat_png = os.path.join(out_dir, cname + ".png")
                    save_image_capped(mat_img, mat_png, max_tex_dim)
                    exported_mats.append(cname + ".png")
            elif solid_rgba is not None and cname not in seen_names:
                seen_names.add(cname)
                mat_png = os.path.join(out_dir, cname + ".png")
                save_solid_color_png(solid_rgba, mat_png)
                exported_mats.append(cname + ".png")

    if not best_img:
        for img in bpy.data.images:
            if img.name not in ("Render Result", "Viewer Node") and img.size[0] > 0:
                best_img = img
                break

    if not best_img:
        return None, None

    skin_png = os.path.join(out_dir, "skin.png")
    save_image_capped(best_img, skin_png, max_tex_dim)
    print(f"[RWBY/Skin] Exported {len(exported_mats)} material texture(s) + skin.png (cap={max_tex_dim}px)")
    return skin_png, None


def strip_excluded_materials(mesh_obj, exclude_csv):
    if not exclude_csv:
        return
    excl = {t.strip().lower() for t in exclude_csv.split(",") if t.strip()}
    if not excl:
        return
    bad_slots = set()
    for si, slot in enumerate(mesh_obj.material_slots):
        mname = (slot.material.name if slot and slot.material else "").strip().lower()
        if mname in excl or any(e in mname for e in excl):
            bad_slots.add(si)
    if not bad_slots:
        return
    bm = bmesh.new()
    bm.from_mesh(mesh_obj.data)
    del_faces = [f for f in bm.faces if f.material_index in bad_slots]
    if del_faces:
        bmesh.ops.delete(bm, geom=del_faces, context="FACES")
        loose_verts = [v for v in bm.verts if not v.link_faces]
        if loose_verts:
            bmesh.ops.delete(bm, geom=loose_verts, context="VERTS")
        bm.to_mesh(mesh_obj.data)
        mesh_obj.data.update()
        print(f"[RWBY/Skin] Stripped {len(del_faces)} faces from excluded materials: {sorted(excl)}")
    bm.free()


def _dist_point_segment(p, a, b):
    ab = b - a
    l2 = ab.length_squared
    if l2 < 1e-10:
        return (p - a).length, 0.0
    t = max(0.0, min(1.0, (p - a).dot(ab) / l2))
    return (p - (a + ab * t)).length, t


def sanitize_arm_weights_for_preview(mesh_obj, export_bones, weight_rows):
    """Move arm-chain weight of vertices far from the arm capsule to the torso (spine1/clavicle parent)."""
    slot_to_idx = {b["slot"]: i for i, b in enumerate(export_bones) if b.get("slot")}
    torso_idx = slot_to_idx.get("spine1", slot_to_idx.get("spine", 0))
    chains = []
    for side in ("l", "r"):
        ids = [slot_to_idx.get(side + " " + s) for s in ("upperarm", "forearm", "hand")]
        if any(i is None for i in ids):
            continue
        pts = [Vector(export_bones[i]["head"]) for i in ids]
        hand_t = Vector(export_bones[ids[2]]["tail"])
        hand_dir = (pts[2] - pts[1])
        if hand_dir.length > 1e-4:
            hand_t = pts[2] + hand_dir.normalized() * max(0.08, (hand_t - pts[2]).length)
        pts.append(hand_t)
        upper_len = max(0.05, (pts[1] - pts[0]).length)
        chains.append((set(ids), pts, upper_len))
    if not chains:
        return weight_rows

    mw = mesh_obj.matrix_world
    verts = mesh_obj.data.vertices

    def chain_dist(p, pts):
        best, best_seg, best_t = 1e9, 0, 0.0
        for s in range(3):
            d, t = _dist_point_segment(p, pts[s], pts[s + 1])
            if d < best:
                best, best_seg, best_t = d, s, t
        return best, (best_seg + best_t) / 3.0

    # Espessura real do braco (mascotes fofinhos tipo Labubu tem braco grosso): p80 da distancia
    # dos vertices quase 100% presos ao braco
    thickness = []
    for ids, pts, ul in chains:
        ds = []
        for vi, row in enumerate(weight_rows):
            if sum(w for bi, w in row if bi in ids) >= 0.9:
                ds.append(chain_dist(mw @ verts[vi].co, pts)[0])
        ds.sort()
        thickness.append(ds[int(len(ds) * 0.8)] if ds else 0.0)

    out = []
    moved = 0
    for vi, row in enumerate(weight_rows):
        arm_w = 0.0
        chain = None
        ci = -1
        for bi, w in row:
            for k, c in enumerate(chains):
                if bi in c[0]:
                    arm_w += w
                    chain = c
                    ci = k
        if arm_w <= 1e-4 or chain is None:
            out.append(row)
            continue
        ids, pts, ul = chain
        p = mw @ verts[vi].co
        best, prog = chain_dist(p, pts)
        # Raio da capsula cresce do ombro (0.42*braco) ate o punho/manga larga (0.80*braco),
        # nunca menor que 1.6x a espessura medida do proprio braco
        radius = max(ul * (0.42 + 0.38 * min(1.0, prog * 1.6)), thickness[ci] * 1.6)
        if best <= radius:
            out.append(row)
            continue
        moved += 1
        new_row = []
        torso_acc = 0.0
        for bi, w in row:
            if bi in ids:
                torso_acc += w
            else:
                new_row.append((bi, w))
        merged = False
        for k, (bi, w) in enumerate(new_row):
            if bi == torso_idx:
                new_row[k] = (bi, w + torso_acc)
                merged = True
        if not merged:
            new_row.append((torso_idx, torso_acc))
        out.append(new_row)
    print(f"[RWBY/Skin] preview weight sanitize: {moved} vertices detached from arm chain")
    return out


def build_posed_preview_copy(mesh_obj, export_bones, weight_rows, skin_id=""):
    """
    Creates a temporary posed duplicate of mesh_obj ONLY for rendering preview.png (never modifies exported model.obj!).
    Brings arms down naturally from T-pose/A-pose and applies a clean, anatomical hero portrait pose per character.
    """
    if not export_bones or not weight_rows or len(weight_rows) != len(mesh_obj.data.vertices):
        return None, None

    arm_data = bpy.data.armatures.new("_PrevPoseArmData")
    arm_obj = bpy.data.objects.new("_PrevPoseArm", arm_data)
    bpy.context.collection.objects.link(arm_obj)
    bpy.context.view_layer.objects.active = arm_obj
    bpy.ops.object.mode_set(mode="EDIT")
    ebs = []
    for b in export_bones:
        eb = arm_data.edit_bones.new(b["name"])
        eb.head = Vector(b["head"])
        t = Vector(b["tail"])
        eb.tail = t if (t - eb.head).length > 0.005 else eb.head + Vector((0, 0, 0.05))
        ebs.append(eb)
    for i, b in enumerate(export_bones):
        p = b["parent_idx"]
        if 0 <= p < len(ebs):
            ebs[i].parent = ebs[p]
    bpy.ops.object.mode_set(mode="OBJECT")
    bpy.context.view_layer.update()

    dup_mesh = mesh_obj.data.copy()
    dup_obj = bpy.data.objects.new("_PrevPoseMesh", dup_mesh)
    dup_obj.matrix_world = mesh_obj.matrix_world.copy()
    bpy.context.collection.objects.link(dup_obj)
    dup_obj.vertex_groups.clear()
    vgs = [dup_obj.vertex_groups.new(name=b["name"]) for b in export_bones]
    # Preview-only: weights auto-gerados por proximidade costumam prender cabelo (twin tails), golas e saia
    # nos ossos do braco. Ao abaixar o braco da T/A-pose isso arremessa o cabelo pra cima e afunda o ombro
    # no tronco. Aqui so o duplicado do preview e sanitizado (model.obj/weights.txt exportados nao mudam).
    weight_rows = sanitize_arm_weights_for_preview(mesh_obj, export_bones, weight_rows)
    for vi, row in enumerate(weight_rows):
        for bi, w in row:
            if w > 1e-4 and 0 <= bi < len(vgs):
                vgs[bi].add([vi], w, "REPLACE")
    mod = dup_obj.modifiers.new("_PrevArmMod", "ARMATURE")
    mod.object = arm_obj

    sid = (skin_id or "").lower()
    slot_to_idx = {b["slot"]: i for i, b in enumerate(export_bones)}

    def arm_vec(slot_name):
        idx = slot_to_idx.get(slot_name)
        if idx is None:
            return Vector((1, 0, 0)), 1.0
        b = export_bones[idx]
        # Prefer vector to child bone head if available
        child_idx = next((ci for ci, cb in enumerate(export_bones) if cb["parent_idx"] == idx), None)
        t = Vector(export_bones[child_idx]["head"]) if child_idx is not None else Vector(b["tail"])
        h = Vector(b["head"])
        d = t - h
        sx = 1.0 if (h.x + t.x) >= 0.0 else -1.0
        return (d.normalized() if d.length > 1e-4 else Vector((sx, 0, 0))), sx

    def dir_tgt(sx, out_x, fwd_y, up_z):
        # Note: -Y is character front in Blender glTF space, +Z is UP, sx is outward side (+1 or -1)
        return Vector((sx * out_x, -fwd_y, up_z)).normalized()

    # Exact target limb directions in world space: (slot -> target_direction_vector) + torso/head subtle Euler
    limb_targets = {}
    euler_deltas = {}

    _, l_sx = arm_vec("l upperarm")
    _, r_sx = arm_vec("r upperarm")

    if "miku" in sid:
        # Idol stage pose: one arm relaxed down by skirt, other arm bent up in cute stage wave, gentle head tilt!
        euler_deltas = {
            "spine1": (-2.0, -2.0, 6.0),
            "head":   (3.0, 5.5, -7.0),
            "l thigh": (-4.0, 0.0, 3.0),
            "l calf":  (9.0, 0.0, 0.0),
        }
        limb_targets = {
            "r upperarm": dir_tgt(r_sx, 0.34, 0.05, -0.94),
            "r forearm":  dir_tgt(r_sx, 0.22, 0.22, -0.95),
            "l upperarm": dir_tgt(l_sx, 0.55, 0.22, -0.80),
            "l forearm":  dir_tgt(l_sx, 0.25, 0.58,  0.77),  # cute raised idol wave!
        }
    elif "teto" in sid:
        # Synth idol pose: right hand on hip, left arm relaxed playful gesture, lively twin-drill head tilt!
        euler_deltas = {
            "pelvis": (0.0, 3.0, -5.0),
            "spine1": (-2.5, -3.0, 7.0),
            "head":   (2.0, -6.5, -8.0),
            "r thigh": (-5.0, 0.0, -3.0),
            "r calf":  (10.0, 0.0, 0.0),
        }
        limb_targets = {
            "r upperarm": dir_tgt(r_sx, 0.56, 0.12, -0.82),
            "r forearm":  dir_tgt(r_sx, 0.44, 0.28, -0.85),
            "l upperarm": dir_tgt(l_sx, 0.52, 0.16, -0.84),
            "l forearm":  dir_tgt(l_sx, 0.38, 0.38, -0.84),
        }
    elif "riven" in sid:
        # Dawnbringer warrior guard: confident angled torso, right weapon arm poised, left off-hand in guard
        euler_deltas = {
            "spine":  (4.0, 0.0, -10.0),
            "spine1": (3.5, 0.0, -10.0),
            "head":   (-2.5, 0.0, 13.0),
            "l thigh": (-8.0, 0.0, 6.0),
            "l calf":  (12.0, 0.0, 0.0),
        }
        limb_targets = {
            "r upperarm": dir_tgt(r_sx, 0.45, 0.15, -0.88),
            "r forearm":  dir_tgt(r_sx, 0.32, 0.52, -0.79),
            "l upperarm": dir_tgt(l_sx, 0.48, 0.28, -0.83),
            "l forearm":  dir_tgt(l_sx, 0.10, 0.78, -0.61),
        }
    elif "labubu" in sid:
        # Front-facing playful mascot: arms relaxed down/forward from T-pose, curious head tilt!
        euler_deltas = {
            "spine1": (-2.0, 2.0, 5.0),
            "head":   (-2.0, 9.0, -5.0),
        }
        limb_targets = {
            "r upperarm": dir_tgt(r_sx, 0.58, 0.18, -0.79),
            "r forearm":  dir_tgt(r_sx, 0.42, 0.45, -0.79),
            "l upperarm": dir_tgt(l_sx, 0.65, 0.25, -0.72),
            "l forearm":  dir_tgt(l_sx, 0.45, 0.58,  0.68),  # friendly mascot wave!
        }
    else:
        euler_deltas = {
            "spine1": (-2.0, 0.0, 5.0),
            "head":   (1.5, 3.0, -5.0),
        }
        limb_targets = {
            "r upperarm": dir_tgt(r_sx, 0.36, 0.10, -0.93),
            "r forearm":  dir_tgt(r_sx, 0.25, 0.35, -0.90),
            "l upperarm": dir_tgt(l_sx, 0.38, 0.14, -0.91),
            "l forearm":  dir_tgt(l_sx, 0.22, 0.42, -0.88),
        }

    bpy.context.view_layer.objects.active = arm_obj
    bpy.ops.object.mode_set(mode="POSE")
    world_cur_rots = {}
    rest_dirs = {b["slot"]: arm_vec(b["slot"])[0] for b in export_bones}

    for i, b in enumerate(export_bones):
        pb = arm_obj.pose.bones.get(b["name"])
        if not pb:
            continue
        b_rest_w = pb.bone.matrix_local.to_quaternion()
        p_idx = b["parent_idx"]
        if 0 <= p_idx < len(export_bones) and p_idx in world_cur_rots:
            p_pb = arm_obj.pose.bones.get(export_bones[p_idx]["name"])
            p_rest_w = p_pb.bone.matrix_local.to_quaternion()
            inherited_delta = world_cur_rots[p_idx] @ p_rest_w.inverted()
        else:
            inherited_delta = Quaternion((1.0, 0.0, 0.0, 0.0))

        unposed_w = (inherited_delta @ b_rest_w).normalized()
        slot = b["slot"]
        if slot in limb_targets:
            cur_dir = (inherited_delta @ rest_dirs[slot]).normalized()
            q_aim = cur_dir.rotation_difference(limb_targets[slot])
            desired_w = (q_aim @ unposed_w).normalized()
        elif slot in euler_deltas:
            rx, ry, rz = euler_deltas[slot]
            local_q_world = Euler((math.radians(rx), math.radians(ry), math.radians(rz)), "XYZ").to_quaternion()
            desired_w = (local_q_world @ unposed_w).normalized()
        else:
            desired_w = unposed_w

        world_cur_rots[i] = desired_w
        pb.rotation_mode = "QUATERNION"
        pb.rotation_quaternion = (unposed_w.inverted() @ desired_w).normalized()

    bpy.ops.object.mode_set(mode="OBJECT")
    arm_obj.hide_render = True
    bpy.context.view_layer.update()
    return dup_obj, arm_obj


def render_three_quarter_preview(mesh_obj, out_dir, export_bones=None, weight_rows=None, skin_id=""):
    """Renders a clean 512x512 full-body posed 3/4 portrait for preview.png directly in Blender."""
    thumb_png = os.path.join(out_dir, "preview.png")
    scene = bpy.context.scene
    for eng in ("BLENDER_EEVEE_NEXT", "BLENDER_EEVEE", "BLENDER_WORKBENCH"):
        try:
            scene.render.engine = eng
            break
        except Exception:
            pass
    scene.render.resolution_x = 512
    scene.render.resolution_y = 512
    scene.render.resolution_percentage = 100
    scene.render.image_settings.file_format = "PNG"

    world = bpy.data.worlds.new("_PreviewWorld")
    scene.world = world
    bg = world.node_tree.nodes.get("Background")
    if bg:
        bg.inputs[0].default_value = (0.045, 0.058, 0.095, 1.0)
        bg.inputs[1].default_value = 0.85

    posed_obj, posed_arm = build_posed_preview_copy(mesh_obj, export_bones, weight_rows, skin_id=skin_id)
    render_target = posed_obj if posed_obj is not None else mesh_obj

    deps = bpy.context.evaluated_depsgraph_get()
    eval_obj = render_target.evaluated_get(deps)
    eval_mesh = eval_obj.to_mesh()
    xs = [(eval_obj.matrix_world @ v.co).x for v in eval_mesh.vertices]
    ys = [(eval_obj.matrix_world @ v.co).y for v in eval_mesh.vertices]
    zs = [(eval_obj.matrix_world @ v.co).z for v in eval_mesh.vertices]
    eval_obj.to_mesh_clear()
    min_b = Vector((min(xs), min(ys), min(zs)))
    max_b = Vector((max(xs), max(ys), max(zs)))
    center = (min_b + max_b) * 0.5
    span = max(0.8, max(max_b.x - min_b.x, max_b.y - min_b.y, max_b.z - min_b.z))

    cam_data = bpy.data.cameras.new("_PreviewCam")
    cam_data.lens = 54
    cam_obj = bpy.data.objects.new("_PreviewCam", cam_data)
    bpy.context.collection.objects.link(cam_obj)
    cam_pos = center + Vector((span * 0.24, -span * 1.98, span * 0.08))
    cam_obj.location = cam_pos
    cam_obj.rotation_euler = (center - cam_pos).normalized().to_track_quat("-Z", "Y").to_euler()
    scene.camera = cam_obj

    created_lights = []
    for lname, loc, energy, col in (
        ("_Key", center + Vector((1.8, -2.6, 2.2)), 270, (1.0, 0.98, 0.95)),
        ("_Fill", center + Vector((-2.2, -1.9, 1.2)), 145, (0.80, 0.88, 1.0)),
        ("_Rim", center + Vector((-0.6, 2.2, 2.0)), 240, (0.90, 0.95, 1.0)),
    ):
        ld = bpy.data.lights.new(lname, type="AREA")
        ld.energy = energy; ld.color = col; ld.size = 2.0
        lo = bpy.data.objects.new(lname, ld)
        bpy.context.collection.objects.link(lo)
        lo.location = loc
        lo.rotation_euler = (center - loc).normalized().to_track_quat("-Z", "Y").to_euler()
        created_lights.append(lo)

    allowed_objs = {render_target, cam_obj} | set(created_lights)
    prev_hide_render = []
    for o in bpy.data.objects:
        if o not in allowed_objs:
            prev_hide_render.append((o, o.hide_render))
            o.hide_render = True

    try:
        scene.render.filepath = thumb_png
        bpy.ops.render.render(write_still=True)
    finally:
        for o, was_hidden in prev_hide_render:
            try:
                o.hide_render = was_hidden
            except Exception:
                pass
        if posed_obj is not None:
            m_tmp = posed_obj.data
            bpy.data.objects.remove(posed_obj, do_unlink=True)
            bpy.data.meshes.remove(m_tmp)
        if posed_arm is not None:
            a_tmp = posed_arm.data
            bpy.data.objects.remove(posed_arm, do_unlink=True)
            bpy.data.armatures.remove(a_tmp)
        bpy.data.objects.remove(cam_obj, do_unlink=True)
        for lo in created_lights:
            bpy.data.objects.remove(lo, do_unlink=True)
    return thumb_png if os.path.isfile(thumb_png) else None


def join_and_bake_transforms(meshes, yaw_deg=0.0, target_height=0.0, scale_mult=1.0, normalize_pivot=True):
    """Duplicates target meshes into a clean working mesh so original scene objects are untouched."""
    bpy.ops.object.select_all(action="DESELECT")
    dups = []
    for src in meshes:
        dup = src.copy()
        dup.data = src.data.copy()
        bpy.context.collection.objects.link(dup)
        # Clear parent keeping world transform
        mw = src.matrix_world.copy()
        dup.parent = None
        dup.matrix_world = mw
        # Remove armature modifiers on duplicate (we export rest pose + vertex groups cleanly)
        for mod in list(dup.modifiers):
            if mod.type == "ARMATURE":
                dup.modifiers.remove(mod)
        dups.append(dup)

    bpy.ops.object.select_all(action="DESELECT")
    for d in dups:
        d.select_set(True)
    bpy.context.view_layer.objects.active = dups[0]
    if len(dups) > 1:
        bpy.ops.object.join()
    work = bpy.context.view_layer.objects.active
    work.name = "LuzExportWorkMesh"

    # Apply world transform into vertices
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)

    # Optional yaw rotation around Z (e.g., 180 deg if GLB faces +Y instead of -Y)
    if abs(yaw_deg) > 1e-4:
        rot_m = Euler((0.0, 0.0, math.radians(yaw_deg)), "XYZ").to_matrix().to_4x4()
        work.data.transform(rot_m)

    min_v, max_v = compute_world_bounds([work])
    cur_h = max(1e-5, max_v.z - min_v.z)

    # Compute uniform scale factor
    s = scale_mult
    if target_height > 0.0:
        s = (target_height / cur_h) * scale_mult

    if normalize_pivot:
        # Center X/Y and ground feet at Z=0, then scale around origin (0,0,0)
        cx = (min_v.x + max_v.x) * 0.5
        cy = (min_v.y + max_v.y) * 0.5
        shift = Matrix.Translation(Vector((-cx, -cy, -min_v.z)))
        work.data.transform(shift)
        if abs(s - 1.0) > 1e-5:
            work.data.transform(Matrix.Scale(s, 4))
        transform_info = {"shift": (-cx, -cy, -min_v.z), "scale": s, "yaw_deg": yaw_deg}
    else:
        if abs(s - 1.0) > 1e-5:
            work.data.transform(Matrix.Scale(s, 4))
        transform_info = {"shift": (0.0, 0.0, 0.0), "scale": s, "yaw_deg": yaw_deg}

    work.data.update()
    return work, transform_info


def transform_point_like_mesh(pt, transform_info):
    v = pt.copy()
    yaw = transform_info.get("yaw_deg", 0.0)
    if abs(yaw) > 1e-4:
        v = Euler((0.0, 0.0, math.radians(yaw)), "XYZ").to_matrix() @ v
    sx, sy, sz = transform_info.get("shift", (0.0, 0.0, 0.0))
    v += Vector((sx, sy, sz))
    v *= transform_info.get("scale", 1.0)
    return v


def dist_point_to_segment(p, a, b):
    ab = b - a
    len_sq = ab.length_squared
    if len_sq < 1e-8:
        return (p - a).length
    t = max(0.0, min(1.0, (p - a).dot(ab) / len_sq))
    return (p - (a + ab * t)).length


def build_reference_19_armature(character, prefab_path=None, fit_mesh=None):
    """Builds a guaranteed-upright 19-bone reference armature in Blender space (+Z up), fitted to fit_mesh silhouette when provided."""
    prefix = "Bip001" if character == "Ruby" else character
    slot_heads_tails = dict(FALLBACK_WEISS_BONES_BLENDER)

    target_h = CHARACTER_HEIGHTS.get(character, 1.60)
    if fit_mesh is not None and len(fit_mesh.data.vertices) > 20:
        zs_all = [v.co.z for v in fit_mesh.data.vertices]
        mesh_h = max(0.4, max(zs_all) - min(zs_all))
        target_h = mesh_h

    ratio = target_h / 1.60
    if abs(ratio - 1.0) > 1e-4:
        for k, (h, t) in list(slot_heads_tails.items()):
            slot_heads_tails[k] = (
                (h[0] * ratio, h[1] * ratio, h[2] * ratio),
                (t[0] * ratio, t[1] * ratio, t[2] * ratio),
            )

    # Auto-fit arm & leg bones to actual unrigged mesh silhouette (supports T-pose, A-pose, and chibi proportions!)
    if fit_mesh is not None and len(fit_mesh.data.vertices) > 50:
        verts = [v.co for v in fit_mesh.data.vertices]
        H = target_h
        # Detect arm outreach in upper body band (0.48*H .. 0.86*H)
        left_arm_vs = [v for v in verts if 0.48 * H <= v.z <= 0.86 * H and v.x > 0.14 * H]
        right_arm_vs = [v for v in verts if 0.48 * H <= v.z <= 0.86 * H and v.x < -0.14 * H]
        if len(left_arm_vs) >= 8 and len(right_arm_vs) >= 8:
            max_lx = max(v.x for v in left_arm_vs)
            if max_lx > 0.24 * H:  # Mesh is in A-pose or T-pose!
                tip_l = [v for v in left_arm_vs if v.x >= max_lx * 0.86]
                sh_l  = [v for v in left_arm_vs if 0.14 * H <= v.x <= 0.22 * H]
                wrist_z = sum(v.z for v in tip_l) / len(tip_l)
                wrist_y = sum(v.y for v in tip_l) / len(tip_l)
                wrist_x = max_lx * 0.88
                sh_z = (sum(v.z for v in sh_l) / len(sh_l)) if sh_l else (0.76 * H)
                sh_y = (sum(v.y for v in sh_l) / len(sh_l)) if sh_l else 0.0
                sh_x = 0.11 * H
                clav_x = 0.035 * H

                p_clav = Vector((clav_x, sh_y, sh_z + 0.01 * H))
                p_sh   = Vector((sh_x, sh_y, sh_z))
                p_wri  = Vector((wrist_x, wrist_y, wrist_z))
                p_elb  = p_sh.lerp(p_wri, 0.50)
                p_tip  = p_sh.lerp(p_wri, 1.14)

                slot_heads_tails["l clavicle"] = (tuple(p_clav), tuple(p_sh))
                slot_heads_tails["l upperarm"] = (tuple(p_sh), tuple(p_elb))
                slot_heads_tails["l forearm"]  = (tuple(p_elb), tuple(p_wri))
                slot_heads_tails["l hand"]     = (tuple(p_wri), tuple(p_tip))

                slot_heads_tails["r clavicle"] = ((-p_clav.x, p_clav.y, p_clav.z), (-p_sh.x, p_sh.y, p_sh.z))
                slot_heads_tails["r upperarm"] = ((-p_sh.x, p_sh.y, p_sh.z), (-p_elb.x, p_elb.y, p_elb.z))
                slot_heads_tails["r forearm"]  = ((-p_elb.x, p_elb.y, p_elb.z), (-p_wri.x, p_wri.y, p_wri.z))
                slot_heads_tails["r hand"]     = ((-p_wri.x, p_wri.y, p_wri.z), (-p_tip.x, p_tip.y, p_tip.z))
                # Align spine1/neck top to shoulder height
                slot_heads_tails["spine1"] = ((0.0, sh_y, 0.60 * H), (0.0, sh_y, sh_z + 0.02 * H))
                slot_heads_tails["neck"]   = ((0.0, sh_y, sh_z + 0.02 * H), (0.0, sh_y, sh_z + 0.08 * H))
                slot_heads_tails["head"]   = ((0.0, sh_y, sh_z + 0.08 * H), (0.0, sh_y, H * 0.96))

        # Fit leg X separation from lower-calf/ankle band (0.08*H .. 0.35*H)
        left_leg_vs = [v for v in verts if 0.08 * H <= v.z <= 0.35 * H and v.x > 0.015 * H]
        if len(left_leg_vs) >= 8:
            leg_x = sum(v.x for v in left_leg_vs) / len(left_leg_vs)
            leg_y = sum(v.y for v in left_leg_vs) / len(left_leg_vs)
            leg_x = max(0.045 * H, min(0.18 * H, leg_x))
            hip_z = 0.48 * H
            knee_z = 0.26 * H
            ank_z = 0.055 * H
            slot_heads_tails["pelvis"]  = ((0.0, leg_y, hip_z), (0.0, leg_y, 0.54 * H))
            slot_heads_tails["spine"]   = ((0.0, leg_y, 0.54 * H), (0.0, leg_y, 0.60 * H))
            slot_heads_tails["l thigh"] = ((leg_x, leg_y, hip_z), (leg_x, leg_y, knee_z))
            slot_heads_tails["l calf"]  = ((leg_x, leg_y, knee_z), (leg_x, leg_y, ank_z))
            slot_heads_tails["l foot"]  = ((leg_x, leg_y, ank_z), (leg_x, leg_y - 0.07 * H, 0.015 * H))
            slot_heads_tails["r thigh"] = ((-leg_x, leg_y, hip_z), (-leg_x, leg_y, knee_z))
            slot_heads_tails["r calf"]  = ((-leg_x, leg_y, knee_z), (-leg_x, leg_y, ank_z))
            slot_heads_tails["r foot"]  = ((-leg_x, leg_y, ank_z), (-leg_x, leg_y - 0.07 * H, 0.015 * H))

    arm_data = bpy.data.armatures.new("LuzRef19_Armature")
    arm_obj = bpy.data.objects.new("LuzRef19_Armature", arm_data)
    bpy.context.collection.objects.link(arm_obj)

    bpy.context.view_layer.objects.active = arm_obj
    bpy.ops.object.mode_set(mode="EDIT")

    eb_by_slot = {}
    export_bones = []
    for idx, (slot, parent_slot, suffix) in enumerate(HUMANOID_19):
        bname = f"{prefix} {suffix}"
        eb = arm_data.edit_bones.new(bname)
        h, t = slot_heads_tails[slot]
        eb.head = Vector(h)
        eb.tail = Vector(t)
        if (eb.tail - eb.head).length < 1e-4:
            eb.tail = eb.head + Vector((0.0, 0.0, 0.05))
        eb_by_slot[slot] = eb
        parent_idx = next((i for i, s in enumerate(HUMANOID_19) if s[0] == parent_slot), -1)
        export_bones.append({
            "slot": slot,
            "name": bname,
            "parent_idx": parent_idx,
            "head": Vector(h),
            "tail": Vector(t),
        })

    for slot, parent_slot, _ in HUMANOID_19:
        if parent_slot and parent_slot in eb_by_slot:
            eb_by_slot[slot].parent = eb_by_slot[parent_slot]

    bpy.ops.object.mode_set(mode="OBJECT")
    bpy.context.view_layer.update()
    return arm_obj, export_bones


def map_rigged_armature_to_19(src_arm, transform_info, character, custom_bone_map=None):
    """
    Maps a rigged humanoid armature (Mixamo/VRM/Unity/Blender/RWBY) onto the 19 canonical RWBY bones,
    accumulating child bone weights (fingers -> hand, toes -> foot, extra spine/breast/hair -> parent Mapped bone).
    """
    prefix = "Bip001" if character == "Ruby" else character
    custom_bone_map = custom_bone_map or {}  # {slot_or_rwby_name: source_bone_name} or {source_bone_name: slot}

    # Invert custom map if given as {slot: src_bone}
    slot_to_src = {}
    for k, v in custom_bone_map.items():
        k_low = k.strip().lower()
        v_low = v.strip().lower()
        slot_k = detect_bone_slot(k) or (k_low if any(s[0] == k_low for s in HUMANOID_19) else None)
        slot_v = detect_bone_slot(v) or (v_low if any(s[0] == v_low for s in HUMANOID_19) else None)
        if slot_k and src_arm.data.bones.get(v):
            slot_to_src[slot_k] = src_arm.data.bones.get(v)
        elif slot_v and src_arm.data.bones.get(k):
            slot_to_src[slot_v] = src_arm.data.bones.get(k)

    # Auto-detect remaining slots from source armature bones
    # Special League of Legends / Riot rig rule: if rig has BOTH Clavicle and Shoulder (e.g. L_Clavicle + L_Shoulder + L_Elbow),
    # Clavicle is 'l clavicle' and Shoulder is 'l upperarm'!
    bone_names_norm = {b.name: normalize_token(b.name) for b in src_arm.data.bones}
    has_explicit_clavicle = any("clavicle" in n for n in bone_names_norm.values())
    for b in src_arm.data.bones:
        n = bone_names_norm[b.name]
        if has_explicit_clavicle and n in ("l shoulder", "shoulder l", "leftshoulder"):
            if "l upperarm" not in slot_to_src:
                slot_to_src["l upperarm"] = b
            continue
        if has_explicit_clavicle and n in ("r shoulder", "shoulder r", "rightshoulder"):
            if "r upperarm" not in slot_to_src:
                slot_to_src["r upperarm"] = b
            continue
        # If rig has Spine1 + Spine2 + Spine3 (like LoL Riven), Spine1 -> spine, Spine3 -> spine1
        if n == "spine1" and any(v in ("spine2", "spine3") for v in bone_names_norm.values()):
            if "spine" not in slot_to_src:
                slot_to_src["spine"] = b
            continue
        slot = detect_bone_slot(b.name)
        if slot and slot not in slot_to_src:
            slot_to_src[slot] = b

    # Heuristic hierarchy fallback: if spine1 missing but multiple spine/chest bones exist between spine and neck
    if "spine1" not in slot_to_src and "neck" in slot_to_src:
        p = slot_to_src["neck"].parent
        if p and p != slot_to_src.get("spine") and p != slot_to_src.get("pelvis"):
            slot_to_src["spine1"] = p

    missing_slots = [slot for slot, _, _ in HUMANOID_19 if slot not in slot_to_src]

    # Build the 19 export bone definitions using the source armature's actual joint positions!
    mw = src_arm.matrix_world
    export_bones = []
    src_bone_to_slot_idx = {}

    for idx, (slot, parent_slot, suffix) in enumerate(HUMANOID_19):
        bname = f"{prefix} {suffix}"
        parent_idx = next((i for i, s in enumerate(HUMANOID_19) if s[0] == parent_slot), -1)
        sb = slot_to_src.get(slot)
        if sb:
            h_world = transform_point_like_mesh(mw @ sb.head_local, transform_info)
            t_world = transform_point_like_mesh(mw @ sb.tail_local, transform_info)
            src_bone_to_slot_idx[sb.name] = idx
        else:
            fh, ft = FALLBACK_WEISS_BONES_BLENDER[slot]
            h_world = Vector(fh)
            t_world = Vector(ft)
        export_bones.append({
            "slot": slot,
            "name": bname,
            "source_bone": sb.name if sb else None,
            "parent_idx": parent_idx,
            "head": h_world,
            "tail": t_world,
        })

    # Roll up any unmapped child bones (e.g., fingers -> hand, hair/jaw -> head, skirt -> pelvis, twist -> upperarm/forearm)
    full_vg_to_idx = {}
    for b in src_arm.data.bones:
        cur = b
        mapped_idx = None
        while cur is not None:
            if cur.name in src_bone_to_slot_idx:
                mapped_idx = src_bone_to_slot_idx[cur.name]
                break
            cur = cur.parent
        if mapped_idx is not None:
            full_vg_to_idx[b.name] = mapped_idx

    return export_bones, full_vg_to_idx, missing_slots


def extract_normalized_weights(work_mesh, vg_name_to_bone_idx, bone_count, default_bone_idx=0):
    """Extracts up to 4 normalized bone weights per vertex (sorted descending by weight)."""
    vg_idx_to_bone = {}
    for vg in work_mesh.vertex_groups:
        if vg.name in vg_name_to_bone_idx:
            vg_idx_to_bone[vg.index] = vg_name_to_bone_idx[vg.name]

    rows = []
    unweighted_count = 0
    for v in work_mesh.data.vertices:
        acc = {}
        for g in v.groups:
            if g.weight <= 1e-6:
                continue
            b_idx = vg_idx_to_bone.get(g.group)
            if b_idx is not None and 0 <= b_idx < bone_count:
                acc[b_idx] = acc.get(b_idx, 0.0) + float(g.weight)

        if not acc:
            unweighted_count += 1
            rows.append([(default_bone_idx, 1.0), (0, 0.0), (0, 0.0), (0, 0.0)])
            continue

        top = sorted(acc.items(), key=lambda kv: kv[1], reverse=True)[:4]
        total = sum(w for _, w in top)
        if total <= 1e-6:
            unweighted_count += 1
            rows.append([(default_bone_idx, 1.0), (0, 0.0), (0, 0.0), (0, 0.0)])
            continue

        norm_top = [(b, w / total) for b, w in top]
        while len(norm_top) < 4:
            norm_top.append((0, 0.0))
        rows.append(norm_top)

    return rows, unweighted_count


def export_triangulated_obj_and_weights(work_mesh, out_dir, export_bones=None, weight_rows=None):
    """
    Triangulates a temporary BMesh copy (preserving vertex indices 0..N-1 for base vertices
    and interpolating weights only if n-gons existed, though triangulation only adds edges!),
    deduplicates vt and vn tables cleanly, and writes model.obj + weights.txt + bones.txt.
    """
    bm = bmesh.new()
    bm.from_mesh(work_mesh.data)
    bmesh.ops.triangulate(bm, faces=bm.faces[:], quad_method="BEAUTY", ngon_method="BEAUTY")

    temp_mesh = bpy.data.meshes.new("_LuzTriExportMesh")
    bm.to_mesh(temp_mesh)
    bm.free()

    # Calculate corner normals (Blender 4.1+/5.x computes loop.normal automatically or via corner_normals)
    uv_layer = temp_mesh.uv_layers.active

    v_count = len(temp_mesh.vertices)
    if weight_rows is not None and len(weight_rows) != v_count:
        raise RuntimeError(f"Vertex count mismatch after triangulation: mesh={v_count}, weights={len(weight_rows)}")

    obj_path = os.path.join(out_dir, "model.obj")
    vt_map = {}
    vt_list = []
    vn_map = {}
    vn_list = []
    faces_out = []

    corner_normals = temp_mesh.corner_normals if hasattr(temp_mesh, "corner_normals") else None

    for poly in temp_mesh.polygons:
        if len(poly.loop_indices) != 3:
            continue
        mat_name = "default"
        if poly.material_index is not None and 0 <= poly.material_index < len(work_mesh.material_slots):
            mslot = work_mesh.material_slots[poly.material_index]
            if mslot and mslot.material and mslot.material.name:
                mat_name = clean_mat_filename(mslot.material.name)
        tri_tokens = []
        for li in poly.loop_indices:
            loop = temp_mesh.loops[li]
            vi = loop.vertex_index  # 0-based

            if uv_layer:
                uv = uv_layer.data[li].uv
                uv_key = (round(float(uv.x), 6), round(float(uv.y), 6))
            else:
                uv_key = (0.0, 0.0)
            ti = vt_map.get(uv_key)
            if ti is None:
                ti = len(vt_list) + 1
                vt_map[uv_key] = ti
                vt_list.append(uv_key)

            if corner_normals is not None:
                bn = corner_normals[li].vector
            else:
                bn = temp_mesh.vertices[vi].normal
            un = blender_to_unity_normal(bn)
            n_key = (round(float(un.x), 5), round(float(un.y), 5), round(float(un.z), 5))
            ni = vn_map.get(n_key)
            if ni is None:
                ni = len(vn_list) + 1
                vn_map[n_key] = ni
                vn_list.append(n_key)

            tri_tokens.append(f"{vi + 1}/{ti}/{ni}")
        faces_out.append((mat_name, tri_tokens))

    with open(obj_path, "w", encoding="utf-8", newline="\n") as f:
        f.write("# Exported by LuzDaDupla import_glb_skin.py\n")
        for v in temp_mesh.vertices:
            ux, uy, uz = blender_to_unity_pos(v.co)
            f.write(f"v {ux:.6f} {uy:.6f} {uz:.6f}\n")
        for u, v in vt_list:
            f.write(f"vt {u:.6f} {v:.6f}\n")
        for nx, ny, nz in vn_list:
            f.write(f"vn {nx:.5f} {ny:.5f} {nz:.5f}\n")
        cur_mat = None
        for mat_name, (t0, t1, t2) in faces_out:
            if mat_name != cur_mat:
                cur_mat = mat_name
                f.write(f"usemtl {cur_mat}\n")
            f.write(f"f {t0} {t1} {t2}\n")

    bpy.data.meshes.remove(temp_mesh)

    if export_bones is not None and weight_rows is not None:
        bones_path = os.path.join(out_dir, "bones.txt")
        with open(bones_path, "w", encoding="utf-8", newline="\n") as fb:
            for b in export_bones:
                hx, hy, hz = blender_to_unity_pos(b["head"])
                tx, ty, tz = blender_to_unity_pos(b["tail"])
                fb.write(f"{b['name']}|{b['parent_idx']}|{hx:.5f}|{hy:.5f}|{hz:.5f}|{tx:.5f}|{ty:.5f}|{tz:.5f}\n")

        weights_path = os.path.join(out_dir, "weights.txt")
        header = "BONES:" + "|".join(b["name"] for b in export_bones)
        with open(weights_path, "w", encoding="utf-8", newline="\n") as fw:
            fw.write(header + "\n")
            for row in weight_rows:
                (i0, w0), (i1, w1), (i2, w2), (i3, w3) = row
                fw.write(f"{i0} {w0:.4f} {i1} {w1:.4f} {i2} {w2:.4f} {i3} {w3:.4f}\n")

    return {
        "vertices": v_count,
        "uvs": len(vt_list),
        "normals": len(vn_list),
        "triangles": len(faces_out),
    }


def write_skin_manifest(out_dir, display_name, character, skin_mode, hide_weapon, scale_mult, author="", notes=""):
    ini_path = os.path.join(out_dir, "skin.ini")
    with open(ini_path, "w", encoding="utf-8", newline="\n") as f:
        f.write(f"name={display_name}\n")
        f.write(f"character={character}\n")
        f.write(f"mode={skin_mode}\n")
        f.write(f"hideWeapon={'true' if hide_weapon else 'false'}\n")
        f.write(f"scale={scale_mult:.4f}\n")
        if author:
            f.write(f"author={author}\n")
        if notes:
            f.write(f"notes={notes}\n")
    return ini_path


def detect_facing_yaw(meshes, src_arm=None):
    """
    Detects if an imported GLB/FBX faces +Y instead of Blender's standard -Y forward.
    glTF 2.0 specification defines +Z as front, which Blender's glTF importer maps to -Y!
    So standard glTF/VRM/Mixamo models already face -Y (yaw = 0.0).
    If an armature has foot toes pointing +Y, returns 180.0.
    """
    if src_arm:
        for b in src_arm.data.bones:
            slot = detect_bone_slot(b.name)
            if slot in ("l foot", "r foot"):
                h = src_arm.matrix_world @ b.head_local
                t = src_arm.matrix_world @ b.tail_local
                dy = t.y - h.y
                if abs(dy) > 0.03:
                    return 180.0 if dy > 0 else 0.0
    return 0.0


def parse_args():
    argv = sys.argv
    argv = argv[argv.index("--") + 1 :] if "--" in argv else []
    script_dir = os.path.dirname(os.path.abspath(__file__))
    default_res = os.path.join(script_dir, "export", "anim", "ExportedProject", "Assets", "Resources")

    p = argparse.ArgumentParser(description="Import GLB/FBX/OBJ/BLEND and export a validated LuzDaDupla skin package.")
    p.add_argument("--input", required=True, help="Path to source .glb, .gltf, .fbx, .obj, or .blend")
    p.add_argument("--name", default="", help="Skin folder/ID name (defaults to input filename)")
    p.add_argument("--character", default="Weiss", help="Target RWBY character (Ruby, Weiss, Blake, Yang, Jaune, Nora, Pyrrha, Ren, Any)")
    p.add_argument("--mode", choices=["auto", "rigged", "unrigged", "rigid"], default="auto",
                   help="Pipeline mode: auto, rigged (use existing rig), unrigged (auto-rig to 19 bones), rigid (static or single-bone attachment)")
    p.add_argument("--attach-bone", default="",
                   help="For --mode rigid: optional bone slot to attach rigid mascot/prop to (e.g. 'Head', 'Pelvis', 'R Hand'). Empty = pure static mode.")
    p.add_argument("--bone-map", default="", help="Optional JSON file mapping canonical slots to source bone names")
    p.add_argument("--dump-bone-map", default="", help="Optional path to save the detected bone mapping JSON for manual editing")
    p.add_argument("--mesh-name", default="", help="Optional mesh name substring filter")
    p.add_argument("--exclude-mat", default="", help="Comma-separated material names to exclude from export (e.g. 'wings,Nor_Sword')")
    p.add_argument("--armature-name", default="", help="Optional armature name substring filter")
    p.add_argument("--height", type=float, default=0.0,
                   help="Target height in meters (0 = use target character's canonical height; pass -1 to keep raw model size)")
    p.add_argument("--scale", type=float, default=1.0, help="Additional uniform scale multiplier (default 1.0)")
    p.add_argument("--yaw", default="auto", help="Yaw rotation in degrees around vertical axis ('auto', '0', '180', '-90', etc.)")
    p.add_argument("--keep-pivot", action="store_true", help="Do not recenter X/Y or ground Z=0 (useful for pre-positioned hand/head props)")
    p.add_argument("--hide-weapon", action="store_true", help="Set hideWeapon=true in skin.ini")
    p.add_argument("--resources-dir", default=default_res, help="Optional directory with exported RWBY .prefab files")
    p.add_argument("--preview-dir", default="", help="Output preview folder (defaults to blender/_preview/<SkinName>)")
    p.add_argument("--publish-dir", default="", help="Optional game Skins/<SkinName> folder to copy package ONLY if validation passes")
    p.add_argument("--save-preview-blend", default="", help="Optional path to save the resulting rigged preview .blend")
    return p.parse_args(argv)


def main():
    args = parse_args()
    input_path = os.path.abspath(args.input)
    if not os.path.isfile(input_path):
        raise FileNotFoundError(f"Input file not found: {input_path}")

    script_dir = os.path.dirname(os.path.abspath(__file__))
    raw_name = args.name or os.path.splitext(os.path.basename(input_path))[0]
    skin_id = re.sub(r"[^\w\-]+", "_", raw_name).strip("_") or "Custom_Skin"
    out_dir = os.path.abspath(args.preview_dir) if args.preview_dir else os.path.join(script_dir, "_preview", skin_id)

    # Guardrail: never overwrite the input file's directory if input is inside out_dir
    if os.path.abspath(os.path.dirname(input_path)) == out_dir:
        out_dir = os.path.join(out_dir, "_preview_out")
    os.makedirs(out_dir, exist_ok=True)

    is_blend = input_path.lower().endswith(".blend")
    load_input_model(input_path)
    meshes, src_arm = collect_target_meshes_and_armature(args.mesh_name, args.armature_name, is_blend=is_blend)
    if not meshes:
        raise RuntimeError(f"No valid mesh objects found in '{input_path}'.")

    # Extract texture & thumbnail before modifying meshes
    skin_png, thumb_png = extract_or_bake_main_texture(meshes, out_dir)

    # Determine effective pipeline mode
    has_vgroups = any(len(m.vertex_groups) > 0 for m in meshes)
    mode = args.mode
    if mode == "auto":
        if src_arm is not None and has_vgroups:
            # Check if it looks humanoid (>= 10 detected slots)
            detected_count = sum(1 for b in src_arm.data.bones if detect_bone_slot(b.name) is not None)
            mode = "rigged" if detected_count >= 10 else "rigid"
            if detected_count < 10 and src_arm and len(src_arm.data.bones) >= 2:
                # Non-humanoid articulated rig: check if user gave a bone map, otherwise unrigged humanoid fallback
                if args.bone_map:
                    mode = "rigged"
                else:
                    mode = "unrigged"
        else:
            mode = "unrigged"

    yaw_deg = detect_facing_yaw(meshes, src_arm) if args.yaw.strip().lower() == "auto" else float(args.yaw)
    if args.height < 0:
        target_h = 0.0
    elif args.height > 0:
        target_h = args.height
    else:
        # In .blend files that are already rigged to a RWBY armature, keep exact height unless overridden
        if is_blend and mode == "rigged":
            target_h = 0.0
        else:
            target_h = CHARACTER_HEIGHTS.get(args.character, 1.60) if mode in ("rigged", "unrigged") else 0.0

    normalize_pivot = not args.keep_pivot and not (is_blend and mode == "rigged")
    work_mesh, tf_info = join_and_bake_transforms(
        meshes,
        yaw_deg=yaw_deg,
        target_height=target_h,
        scale_mult=args.scale,
        normalize_pivot=normalize_pivot,
    )
    if args.exclude_mat:
        strip_excluded_materials(work_mesh, args.exclude_mat)

    prefab_char = "Weiss" if args.character == "Any" else args.character
    prefab_path = os.path.join(args.resources_dir, f"{prefab_char}.prefab")

    export_bones = None
    weight_rows = None
    unweighted_verts = 0
    missing_slots = []
    skin_ini_mode = "skinned"

    if mode == "rigged":
        if src_arm is None:
            raise RuntimeError("Mode 'rigged' requested, but no Armature was found in the input file.")
        custom_map = {}
        if args.bone_map and os.path.isfile(args.bone_map):
            with open(args.bone_map, "r", encoding="utf-8") as fm:
                custom_map = json.load(fm)

        export_bones, vg_to_idx, missing_slots = map_rigged_armature_to_19(
            src_arm, tf_info, prefab_char, custom_bone_map=custom_map
        )
        if args.dump_bone_map:
            dump_data = {b["slot"]: b["source_bone"] for b in export_bones}
            os.makedirs(os.path.dirname(os.path.abspath(args.dump_bone_map)), exist_ok=True)
            with open(args.dump_bone_map, "w", encoding="utf-8") as fd:
                json.dump(dump_data, fd, indent=2)

        if len(missing_slots) > 4:
            raise RuntimeError(
                f"Rigged armature is missing too many essential humanoid bones ({len(missing_slots)}/19: {missing_slots}). "
                f"Use --dump-bone-map / --bone-map to map custom bone names, or use --mode unrigged / --mode rigid."
            )
        weight_rows, unweighted_verts = extract_normalized_weights(work_mesh, vg_to_idx, len(export_bones), default_bone_idx=0)
        if unweighted_verts > 0:
            for vi, v in enumerate(work_mesh.data.vertices):
                if weight_rows[vi][0][1] == 1.0 and weight_rows[vi][0][0] == 0:
                    has_mapped = any(
                        g.weight > 1e-5 and g.group < len(work_mesh.vertex_groups) and work_mesh.vertex_groups[g.group].name in vg_to_idx
                        for g in v.groups
                    )
                    if not has_mapped:
                        p = v.co
                        dists = []
                        for bi, b in enumerate(export_bones):
                            d = max(1e-3, dist_point_to_segment(p, b["head"], b["tail"]))
                            dists.append((bi, 1.0 / (d * d * d * d)))
                        dists.sort(key=lambda x: x[1], reverse=True)
                        top2 = dists[:2]
                        s = top2[0][1] + top2[1][1]
                        weight_rows[vi] = [(top2[0][0], top2[0][1] / s), (top2[1][0], top2[1][1] / s), (0, 0.0), (0, 0.0)]
            unweighted_verts = 0

    elif mode == "unrigged":
        # Clear any leftover vertex groups and bind automatically to the 19-bone RWBY reference skeleton fitted to work_mesh
        work_mesh.vertex_groups.clear()
        ref_arm, export_bones = build_reference_19_armature(prefab_char, prefab_path=prefab_path, fit_mesh=work_mesh)

        # Weld duplicate seam vertices temporarily on a helper mesh if needed so Bone Heat Weighting solves cleanly on GLBs
        work_Copy = work_mesh.copy()
        work_Copy.data = work_mesh.data.copy()
        bpy.context.collection.objects.link(work_Copy)
        bm_weld = bmesh.new()
        bm_weld.from_mesh(work_Copy.data)
        bmesh.ops.remove_doubles(bm_weld, verts=bm_weld.verts[:], dist=0.0002)
        bm_weld.to_mesh(work_Copy.data)
        bm_weld.free()

        bpy.ops.object.select_all(action="DESELECT")
        work_Copy.select_set(True)
        ref_arm.select_set(True)
        bpy.context.view_layer.objects.active = ref_arm
        bpy.ops.object.parent_set(type="ARMATURE_AUTO")

        # Transfer clean welded weights back to the exact UV-seam mesh via DataTransfer (NEAREST_VERTEX)
        bpy.ops.object.select_all(action="DESELECT")
        work_mesh.select_set(True)
        bpy.context.view_layer.objects.active = work_mesh
        dt_mod = work_mesh.modifiers.new(name="_LuzWeightTransfer", type="DATA_TRANSFER")
        dt_mod.object = work_Copy
        dt_mod.use_vert_data = True
        dt_mod.data_types_verts = {"VGROUP_WEIGHTS"}
        dt_mod.vert_mapping = "NEAREST"
        for b in export_bones:
            if b["name"] not in work_mesh.vertex_groups:
                work_mesh.vertex_groups.new(name=b["name"])
        bpy.ops.object.modifier_apply(modifier=dt_mod.name)
        bpy.data.objects.remove(work_Copy, do_unlink=True)

        vg_to_idx = {b["name"]: i for i, b in enumerate(export_bones)}
        weight_rows, unweighted_verts = extract_normalized_weights(work_mesh, vg_to_idx, len(export_bones), default_bone_idx=0)

        # Fallback nearest-segment envelope whenever ARMATURE_AUTO heat solver leaves ANY unweighted verts
        unweighted_fixed = 0
        if unweighted_verts > 0:
            print(f"[RWBY/Skin] Heat weights left {unweighted_verts} unweighted verts; applying smooth distance fallback...")
            for vi, v in enumerate(work_mesh.data.vertices):
                if weight_rows[vi][0][1] == 1.0 and weight_rows[vi][0][0] == 0 and not any(g.weight > 1e-5 for g in v.groups):
                    p = v.co
                    dists = []
                    for bi, b in enumerate(export_bones):
                        d = max(1e-3, dist_point_to_segment(p, b["head"], b["tail"]))
                        dists.append((bi, 1.0 / (d * d * d * d)))
                    dists.sort(key=lambda x: x[1], reverse=True)
                    top2 = dists[:2]
                    s = top2[0][1] + top2[1][1]
                    weight_rows[vi] = [(top2[0][0], top2[0][1] / s), (top2[1][0], top2[1][1] / s), (0, 0.0), (0, 0.0)]
                    unweighted_fixed += 1
            unweighted_verts = 0
            print(f"[RWBY/Skin] Fixed {unweighted_fixed} unweighted vertices via smooth distance fallback.")

    elif mode == "rigid":
        if not args.attach_bone:
            # Pure static mode (`mode=static` in skin.ini, no weights.txt or bones.txt)
            skin_ini_mode = "static"
            export_bones = None
            weight_rows = None
        else:
            # Attached rigid mascot/prop! SkinManager requires >= 2 essential bones to run proxy retargeting safely,
            # so we export the 19-bone skeleton (zero distortion) and weight 100% of vertices to the chosen attachment bone!
            _, export_bones = build_reference_19_armature(prefab_char, prefab_path=prefab_path)
            target_slot = detect_bone_slot(args.attach_bone) or args.attach_bone.strip().lower()
            attach_idx = next((i for i, b in enumerate(export_bones) if b["slot"] == target_slot or b["name"].lower().endswith(target_slot)), -1)
            if attach_idx < 0:
                raise ValueError(f"Unknown --attach-bone '{args.attach_bone}'. Valid examples: Head, Pelvis, Spine1, L Hand, R Hand.")
            v_len = len(work_mesh.data.vertices)
            weight_rows = [[(attach_idx, 1.0), (0, 0.0), (0, 0.0), (0, 0.0)] for _ in range(v_len)]

    mesh_stats = export_triangulated_obj_and_weights(work_mesh, out_dir, export_bones=export_bones, weight_rows=weight_rows)
    thumb_png = render_three_quarter_preview(work_mesh, out_dir, export_bones=export_bones, weight_rows=weight_rows, skin_id=skin_id)

    display_name = skin_id.replace("_", " ")
    notes = f"Generated via import_glb_skin.py (mode={mode})"
    write_skin_manifest(
        out_dir,
        display_name=display_name,
        character=args.character,
        skin_mode=skin_ini_mode,
        hide_weapon=args.hide_weapon,
        scale_mult=args.scale,
        notes=notes,
    )

    min_b, max_b = compute_world_bounds([work_mesh])
    report = {
        "skin_id": skin_id,
        "input": input_path,
        "preview_dir": out_dir,
        "pipeline_mode": mode,
        "manifest_mode": skin_ini_mode,
        "target_character": args.character,
        "hide_weapon": args.hide_weapon,
        "mesh_stats": mesh_stats,
        "bones_exported": len(export_bones) if export_bones else 0,
        "missing_humanoid_slots": missing_slots,
        "unweighted_vertices_fallback": unweighted_verts,
        "has_skin_png": bool(skin_png and os.path.isfile(skin_png)),
        "has_preview_png": bool(thumb_png and os.path.isfile(thumb_png)),
        "bounds_meters": {
            "width_x": round(max_b.x - min_b.x, 4),
            "depth_y": round(max_b.y - min_b.y, 4),
            "height_z": round(max_b.z - min_b.z, 4),
        },
    }
    report_path = os.path.join(out_dir, "report.json")
    with open(report_path, "w", encoding="utf-8") as fr:
        json.dump(report, fr, indent=2)

    if args.save_preview_blend:
        os.makedirs(os.path.dirname(os.path.abspath(args.save_preview_blend)), exist_ok=True)
        bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(args.save_preview_blend))

    if args.publish_dir:
        pub_root = os.path.abspath(args.publish_dir)
        # Never dump files into the Skins root! Always publish into <pub_root>/<skin_id>
        target_dir = pub_root if os.path.basename(pub_root).lower() == skin_id.lower() else os.path.join(pub_root, skin_id)
        parent_dir = os.path.dirname(target_dir)
        os.makedirs(parent_dir, exist_ok=True)
        staging_dir = os.path.join(parent_dir, "_staging_" + skin_id)
        backup_dir = os.path.join(parent_dir, "_backup_" + skin_id)

        if os.path.isdir(staging_dir):
            shutil.rmtree(staging_dir)
        os.makedirs(staging_dir, exist_ok=True)

        # Copy all exported files (including multi-material PNGs and report.json)
        for fname in os.listdir(out_dir):
            if fname.endswith((".obj", ".txt", ".png", ".ini", ".json")):
                src_f = os.path.join(out_dir, fname)
                if os.path.isfile(src_f):
                    shutil.copy2(src_f, os.path.join(staging_dir, fname))

        # Validate staged package before touching live folder
        required = ["model.obj", "skin.ini"]
        if skin_ini_mode == "skinned":
            required.extend(["weights.txt", "bones.txt"])
        missing_req = [r for r in required if not os.path.isfile(os.path.join(staging_dir, r))]
        if missing_req:
            shutil.rmtree(staging_dir, ignore_errors=True)
            raise RuntimeError(f"Staging validation failed for {skin_id}; missing: {missing_req}")

        # Atomic swap with rollback
        if os.path.isdir(backup_dir):
            shutil.rmtree(backup_dir, ignore_errors=True)
        try:
            if os.path.isdir(target_dir):
                os.rename(target_dir, backup_dir)
            os.rename(staging_dir, target_dir)
            if os.path.isdir(backup_dir):
                shutil.rmtree(backup_dir, ignore_errors=True)
            print(f"[RWBY/Skin] Atomically published validated skin to: {target_dir}")
        except Exception as pub_ex:
            if os.path.isdir(backup_dir) and not os.path.isdir(target_dir):
                os.rename(backup_dir, target_dir)
            shutil.rmtree(staging_dir, ignore_errors=True)
            raise RuntimeError(f"Atomic publish failed (rolled back): {pub_ex}")

    print("[RWBY/Skin] SUCCESS:", json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
