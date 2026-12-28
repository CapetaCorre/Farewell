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

# Common naming conventions across Mixamo, VRM, VRoid, UE4/UE5, Unity Humanoid, Rigify, Auto-Rig Pro, Biped
SLOT_ALIASES = {
    "pelvis": ["pelvis", "hips", "hip", "cog", "root_hips", "c_hips", "j_bip_c_hips"],
    "spine": ["spine", "spine_01", "spine01", "abdomen", "waist", "j_bip_c_spine"],
    "spine1": ["spine1", "spine2", "spine_02", "spine_03", "chest", "upperchest", "upper_chest", "thorax", "j_bip_c_chest", "j_bip_c_upperchest"],
    "neck": ["neck", "neck_01", "neck01", "j_bip_c_neck"],
    "head": ["head", "j_bip_c_head"],
    "l clavicle": ["l clavicle", "shoulder l", "l shoulder", "leftshoulder", "clavicle l", "l_clavicle", "clavicle_l", "j_bip_l_shoulder"],
    "l upperarm": ["l upperarm", "upperarm l", "upper_arm l", "l_upperarm", "upperarm_l", "leftarm", "leftupperarm", "arm l", "l arm", "j_bip_l_upperarm"],
    "l forearm": ["l forearm", "forearm l", "lowerarm l", "lower_arm l", "l_forearm", "forearm_l", "lowerarm_l", "leftforearm", "leftlowerarm", "j_bip_l_lowerarm"],
    "l hand": ["l hand", "hand l", "l_hand", "hand_l", "lefthand", "wrist l", "l wrist", "j_bip_l_hand"],
    "r clavicle": ["r clavicle", "shoulder r", "r shoulder", "rightshoulder", "clavicle r", "r_clavicle", "clavicle_r", "j_bip_r_shoulder"],
    "r upperarm": ["r upperarm", "upperarm r", "upper_arm r", "r_upperarm", "upperarm_r", "rightarm", "rightupperarm", "arm r", "r arm", "j_bip_r_upperarm"],
    "r forearm": ["r forearm", "forearm r", "lowerarm r", "lower_arm r", "r_forearm", "forearm_r", "lowerarm_r", "rightforearm", "rightlowerarm", "j_bip_r_lowerarm"],
    "r hand": ["r hand", "hand r", "r_hand", "hand_r", "righthand", "wrist r", "r wrist", "j_bip_r_hand"],
    "l thigh": ["l thigh", "thigh l", "upleg l", "upperleg l", "upper_leg l", "thigh_l", "l_thigh", "leftupleg", "leftupperleg", "leftthigh", "leg l", "j_bip_l_upperleg"],
    "l calf": ["l calf", "calf l", "shin l", "lowerleg l", "lower_leg l", "calf_l", "shin_l", "leftleg", "leftlowerleg", "leftcalf", "knee l", "j_bip_l_lowerleg"],
    "l foot": ["l foot", "foot l", "foot_l", "l_foot", "leftfoot", "ankle l", "j_bip_l_foot"],
    "r thigh": ["r thigh", "thigh r", "upleg r", "upperleg r", "upper_leg r", "thigh_r", "r_thigh", "rightupleg", "rightupperleg", "rightthigh", "leg r", "j_bip_r_upperleg"],
    "r calf": ["r calf", "calf r", "shin r", "lowerleg r", "lower_leg r", "calf_r", "shin_r", "rightleg", "rightlowerleg", "rightcalf", "knee r", "j_bip_r_lowerleg"],
    "r foot": ["r foot", "foot r", "foot_r", "r_foot", "rightfoot", "ankle r", "j_bip_r_foot"],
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
    s = re.sub(r"[\s_.\-]+", " ", s).strip().lower()
    return s


def detect_bone_slot(bone_name):
    """Detects which of the 19 canonical humanoid slots a bone name belongs to (or None)."""
    raw_low = bone_name.lower()
    if any(skip in raw_low for skip in ("twist", "nub", "roll", "ik", "pole", "target", "skirt", "hair", "ribbon", "sash", "cape", "weapon")):
        return None
    norm = normalize_token(bone_name)
    norm_camel = normalize_token(re.sub(r"([a-z])([A-Z])", r"\1 \2", bone_name))
    raw_compact = re.sub(r"[\s_.\-:]+", "", raw_low)
    if raw_compact.startswith("mixamorig"):
        raw_compact = raw_compact[len("mixamorig"):]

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
    meshes = [o for o in bpy.data.objects if o.type == "MESH" and len(o.data.vertices) > 0]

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
    s = re.sub(r"[^A-Za-z0-9_]+", "_", (name or "Mat").strip()).strip("_")
    return s or "Mat"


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


def extract_or_bake_main_texture(meshes, out_dir, max_tex_dim=2048):
    """Extracts all per-material albedo PNG textures (capped at max_tex_dim) plus skin.png fallback."""
    best_img = None
    exported_mats = []
    seen_names = set()

    for m in meshes:
        for slot in m.material_slots:
            mat = slot.material
            if not mat or not getattr(mat, "node_tree", None):
                continue
            mat_img = None
            for node in mat.node_tree.nodes:
                if node.type == "BSDF_PRINCIPLED":
                    bc = node.inputs.get("Base Color")
                    if bc and bc.is_linked:
                        from_node = bc.links[0].from_node
                        if from_node.type == "TEX_IMAGE" and from_node.image:
                            mat_img = from_node.image
                            break
            if not mat_img:
                for node in mat.node_tree.nodes:
                    if node.type == "TEX_IMAGE" and node.image:
                        mat_img = node.image
                        break
            if mat_img and mat_img.size[0] > 0:
                if best_img is None:
                    best_img = mat_img
                cname = clean_mat_filename(mat.name)
                if cname not in seen_names:
                    seen_names.add(cname)
                    mat_png = os.path.join(out_dir, cname + ".png")
                    save_image_capped(mat_img, mat_png, max_tex_dim)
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


def render_three_quarter_preview(mesh_obj, out_dir):
    """Renders a clean 256x256 full-body 3/4 portrait for preview.png directly in Blender."""
    thumb_png = os.path.join(out_dir, "preview.png")
    scene = bpy.context.scene
    for eng in ("BLENDER_EEVEE_NEXT", "BLENDER_EEVEE", "BLENDER_WORKBENCH"):
        try:
            scene.render.engine = eng
            break
        except Exception:
            pass
    scene.render.resolution_x = 256
    scene.render.resolution_y = 256
    scene.render.resolution_percentage = 100
    scene.render.image_settings.file_format = "PNG"

    world = bpy.data.worlds.new("_PreviewWorld")
    scene.world = world
    bg = world.node_tree.nodes.get("Background")
    if bg:
        bg.inputs[0].default_value = (0.05, 0.065, 0.11, 1.0)
        bg.inputs[1].default_value = 0.85

    min_b, max_b = compute_world_bounds([mesh_obj])
    center = (min_b + max_b) * 0.5
    span = max(0.8, max(max_b.x - min_b.x, max_b.y - min_b.y, max_b.z - min_b.z))

    cam_data = bpy.data.cameras.new("_PreviewCam")
    cam_data.lens = 48
    cam_obj = bpy.data.objects.new("_PreviewCam", cam_data)
    bpy.context.collection.objects.link(cam_obj)
    cam_pos = center + Vector((span * 0.42, -span * 1.85, span * 0.12))
    cam_obj.location = cam_pos
    cam_obj.rotation_euler = (center - cam_pos).normalized().to_track_quat("-Z", "Y").to_euler()
    scene.camera = cam_obj

    created_lights = []
    for lname, loc, energy, col in (
        ("_Key", center + Vector((2.0, -2.5, 2.2)), 260, (1.0, 0.98, 0.95)),
        ("_Fill", center + Vector((-2.2, -1.8, 1.2)), 130, (0.80, 0.88, 1.0)),
        ("_Rim", center + Vector((0.0, 2.2, 2.0)), 220, (0.90, 0.95, 1.0)),
    ):
        ld = bpy.data.lights.new(lname, type="AREA")
        ld.energy = energy; ld.color = col; ld.size = 2.0
        lo = bpy.data.objects.new(lname, ld)
        bpy.context.collection.objects.link(lo)
        lo.location = loc
        lo.rotation_euler = (center - loc).normalized().to_track_quat("-Z", "Y").to_euler()
        created_lights.append(lo)

    # Hide any armature so only the character mesh renders
    hidden_arms = []
    for o in bpy.context.scene.objects:
        if o.type == "ARMATURE" and not o.hide_render:
            o.hide_render = True
            hidden_arms.append(o)

    try:
        scene.render.filepath = thumb_png
        bpy.ops.render.render(write_still=True)
    finally:
        for o in hidden_arms:
            o.hide_render = False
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


def build_reference_19_armature(character, prefab_path=None):
    """Builds a clean 19-bone reference armature in Blender space (from prefab if available, else fallback table)."""
    prefix = "Bip001" if character == "Ruby" else character
    slot_heads_tails = dict(FALLBACK_WEISS_BONES_BLENDER)

    if prefab_path and os.path.isfile(prefab_path):
        try:
            script_dir = os.path.dirname(os.path.abspath(__file__))
            if script_dir not in sys.path:
                sys.path.insert(0, script_dir)
            import import_weiss_anim as anim_mod
            tmp_arm = anim_mod.build_character_armature(prefab_path, armature_name="_TmpPrefabArm", anim_path=None)
            for b in tmp_arm.data.bones:
                slot = detect_bone_slot(b.name)
                if slot:
                    hw = tmp_arm.matrix_world @ b.head_local
                    tw = tmp_arm.matrix_world @ b.tail_local
                    slot_heads_tails[slot] = ((hw.x, hw.y, hw.z), (tw.x, tw.y, tw.z))
            bpy.data.objects.remove(tmp_arm, do_unlink=True)
        except Exception as ex:
            print(f"[RWBY/Skin] Prefab parse warning ({ex}); using built-in reference skeleton.")
    else:
        # Scale fallback Weiss 1.60m proportions to target character height
        target_h = CHARACTER_HEIGHTS.get(character, 1.60)
        ratio = target_h / 1.60
        if abs(ratio - 1.0) > 1e-4:
            for k, (h, t) in list(slot_heads_tails.items()):
                slot_heads_tails[k] = (
                    (h[0] * ratio, h[1] * ratio, h[2] * ratio),
                    (t[0] * ratio, t[1] * ratio, t[2] * ratio),
                )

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
    for b in src_arm.data.bones:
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
        faces_out.append(tri_tokens)

    with open(obj_path, "w", encoding="utf-8", newline="\n") as f:
        f.write("# Exported by LuzDaDupla import_glb_skin.py\n")
        for v in temp_mesh.vertices:
            ux, uy, uz = blender_to_unity_pos(v.co)
            f.write(f"v {ux:.6f} {uy:.6f} {uz:.6f}\n")
        for u, v in vt_list:
            f.write(f"vt {u:.6f} {v:.6f}\n")
        for nx, ny, nz in vn_list:
            f.write(f"vn {nx:.5f} {ny:.5f} {nz:.5f}\n")
        for t0, t1, t2 in faces_out:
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

    elif mode == "unrigged":
        # Clear any leftover vertex groups and bind automatically to the 19-bone RWBY reference skeleton
        work_mesh.vertex_groups.clear()
        ref_arm, export_bones = build_reference_19_armature(prefab_char, prefab_path=prefab_path)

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
                        mid = (b["head"] + b["tail"]) * 0.5
                        d = max(1e-4, (p - mid).length)
                        dists.append((bi, 1.0 / (d * d * d)))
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
    thumb_png = render_three_quarter_preview(work_mesh, out_dir)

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
