#!/usr/bin/env python3
"""
Parametrized RWBY: Grimm Eclipse character armature & animation importer for Blender.
Preserves source files by default (only writes --out-blend when explicitly requested).

Usage (Blender CLI):
  blender -b --python "D:/RWBY mods/blender/import_weiss_anim.py" -- \
      --character Weiss \
      --resources-dir "D:/RWBY mods/blender/export/anim/ExportedProject/Assets/Resources" \
      --anim "D:/RWBY mods/blender/export/anim/ExportedProject/Assets/AnimationClip/Idle_10.anim" \
      --out-blend "D:/RWBY mods/blender/_preview/weiss_anim_preview.blend"
"""

import argparse
import os
import re
import sys

import bpy
from mathutils import Quaternion, Vector


KNOWN_CHARACTERS = ("Ruby", "Weiss", "Blake", "Yang", "Jaune", "Nora", "Pyrrha", "Ren")


def unity_to_blender_pos(x, y, z):
    # Unity (X right, Y up, Z forward) -> RWBY Blender setup (-X, -Z_back / +Z, +Y_up)
    # Note: matches Unity<->Blender convention used by LuzDaDupla OBJ exporter:
    # Blender (-X, -Z, +Y) <-> Unity (-bx, bz, -by)
    return Vector((-x, -z, y))


def unity_to_blender_quat(x, y, z, w):
    return Quaternion((w, x, z, -y)).normalized()


def parse_prefab_transforms(path):
    with open(path, "r", encoding="utf-8", errors="ignore") as f:
        txt = f.read()

    blocks = txt.split("--- !u!")
    go_names = {}
    transforms = {}

    for b in blocks[1:]:
        m_hdr = re.match(r"(\d+)\s+&(-?\d+)", b)
        if not m_hdr:
            continue
        cls_id, file_id = int(m_hdr.group(1)), m_hdr.group(2)
        if cls_id == 1:  # GameObject
            m_n = re.search(r"m_Name:\s*(.*)", b)
            if m_n:
                val = m_n.group(1).rstrip("\r\n").strip()
                if len(val) >= 2 and val[0] in ("'", '"') and val[-1] == val[0]:
                    val = val[1:-1]
                go_names[file_id] = val
        elif cls_id == 4:  # Transform
            m_go = re.search(r"m_GameObject:\s*\{fileID:\s*(-?\d+)\}", b)
            m_fa = re.search(r"m_Father:\s*\{fileID:\s*(-?\d+)\}", b)
            m_pos = re.search(
                r"m_LocalPosition:\s*\{x:\s*([-\deE.]+),\s*y:\s*([-\deE.]+),\s*z:\s*([-\deE.]+)\}",
                b,
            )
            m_rot = re.search(
                r"m_LocalRotation:\s*\{x:\s*([-\deE.]+),\s*y:\s*([-\deE.]+),\s*z:\s*([-\deE.]+),\s*w:\s*([-\deE.]+)\}",
                b,
            )
            if not (m_go and m_pos and m_rot):
                continue
            transforms[file_id] = {
                "go_id": m_go.group(1),
                "parent": m_fa.group(1) if m_fa and m_fa.group(1) != "0" else None,
                "pos": (float(m_pos.group(1)), float(m_pos.group(2)), float(m_pos.group(3))),
                "rot": (
                    float(m_rot.group(1)),
                    float(m_rot.group(2)),
                    float(m_rot.group(3)),
                    float(m_rot.group(4)),
                ),
                "children": [],
            }

    for tid, td in transforms.items():
        td["name"] = go_names.get(td["go_id"], "Node_" + tid)
        p = td["parent"]
        if p and p in transforms:
            transforms[p]["children"].append(tid)
    return transforms


def find_skeleton_root_id(transforms):
    """Finds the skeleton root transform across all 8 characters (handles Bip001, Jaune double spaces, Blake 1)."""
    pelvis_id = None
    for tid, td in transforms.items():
        norm = re.sub(r"[\s_]+", " ", td["name"].strip()).lower()
        if norm == "pelvis" or norm.endswith(" pelvis"):
            pelvis_id = tid
            break
    if pelvis_id:
        parent_id = transforms[pelvis_id]["parent"]
        return parent_id if parent_id in transforms else pelvis_id

    for tid, td in transforms.items():
        norm = td["name"].strip().lower()
        if norm.endswith(" root") or norm == "bip001":
            return tid
    return None


def parse_anim_curves(path):
    if not path or not os.path.isfile(path):
        return {}, {}
    with open(path, "r", encoding="utf-8", errors="ignore") as f:
        txt = f.read()

    rot_curves = {}
    pos_curves = {}

    def extract_section(section_name, target_dict, is_quat):
        idx = txt.find(section_name)
        if idx < 0:
            return
        next_sec = len(txt)
        for s in (
            "m_RotationCurves:",
            "m_CompressedRotationCurves:",
            "m_EulerCurves:",
            "m_PositionCurves:",
            "m_ScaleCurves:",
            "m_FloatCurves:",
            "m_PPtrCurves:",
            "m_SampleRate:",
        ):
            if s == section_name:
                continue
            p = txt.find(s, idx + len(section_name))
            if 0 < p < next_sec:
                next_sec = p
        sec = txt[idx:next_sec]
        for chunk in sec.split("- curve:")[1:]:
            m_path = re.search(r"path:\s*(.*)", chunk)
            if not m_path:
                continue
            bone_path = m_path.group(1).strip().strip("'\"")
            bone_name = bone_path.split("/")[-1]
            if is_quat:
                keys = re.findall(
                    r"- time:\s*([-\deE.]+)\s+value:\s*\{x:\s*([-\deE.]+),\s*y:\s*([-\deE.]+),\s*z:\s*([-\deE.]+),\s*w:\s*([-\deE.]+)\}",
                    chunk,
                )
                target_dict[bone_name] = [
                    (float(t), float(x), float(y), float(z), float(w))
                    for t, x, y, z, w in keys
                ]
            else:
                keys = re.findall(
                    r"- time:\s*([-\deE.]+)\s+value:\s*\{x:\s*([-\deE.]+),\s*y:\s*([-\deE.]+),\s*z:\s*([-\deE.]+)\}",
                    chunk,
                )
                target_dict[bone_name] = [
                    (float(t), float(x), float(y), float(z)) for t, x, y, z in keys
                ]

    extract_section("m_RotationCurves:", rot_curves, True)
    extract_section("m_PositionCurves:", pos_curves, False)
    return rot_curves, pos_curves


def build_character_armature(prefab_path, armature_name=None, anim_path=None, keyframe_step=3):
    transforms = parse_prefab_transforms(prefab_path)
    root_id = find_skeleton_root_id(transforms)
    if not root_id:
        raise RuntimeError(f"Skeleton root not found in prefab: {prefab_path}")

    char_base = os.path.splitext(os.path.basename(prefab_path))[0]
    arm_name = armature_name or f"{char_base}_Armature"

    old = bpy.data.objects.get(arm_name)
    if old:
        bpy.data.objects.remove(old, do_unlink=True)

    world_pos = {}
    world_rot = {}
    order = []

    def walk(tid, p_pos, p_rot):
        td = transforms[tid]
        lpos = unity_to_blender_pos(*td["pos"])
        lrot = unity_to_blender_quat(*td["rot"])
        wpos = p_pos + (p_rot @ lpos)
        wrot = (p_rot @ lrot).normalized()
        world_pos[tid] = wpos
        world_rot[tid] = wrot
        order.append(tid)
        for cid in td["children"]:
            walk(cid, wpos, wrot)

    walk(root_id, Vector((0.0, 0.0, 0.0)), Quaternion((1.0, 0.0, 0.0, 0.0)))

    # Ground skeleton feet at Z=0 directly in edit bone coordinates
    min_z = min(world_pos[tid].z for tid in order)
    z_shift = Vector((0.0, 0.0, -min_z))

    arm_data = bpy.data.armatures.new(arm_name)
    arm_obj = bpy.data.objects.new(arm_name, arm_data)
    bpy.context.collection.objects.link(arm_obj)
    arm_obj.show_in_front = True

    bpy.context.view_layer.objects.active = arm_obj
    bpy.ops.object.mode_set(mode="EDIT")

    edit_bones = {}
    for tid in order:
        td = transforms[tid]
        eb = arm_data.edit_bones.new(td["name"])
        head = world_pos[tid] + z_shift
        eb.head = head
        if td["children"]:
            avg = Vector((0.0, 0.0, 0.0))
            for cid in td["children"]:
                avg += world_pos[cid] + z_shift
            avg /= len(td["children"])
            eb.tail = avg if (avg - head).length > 0.005 else head + Vector((0.0, 0.0, 0.05))
        else:
            eb.tail = head + Vector((0.0, 0.0, 0.05))
        edit_bones[tid] = eb

    for tid in order:
        p = transforms[tid]["parent"]
        if p in edit_bones:
            edit_bones[tid].parent = edit_bones[p]

    bpy.ops.object.mode_set(mode="OBJECT")
    bpy.context.view_layer.update()

    rot_curves, _ = parse_anim_curves(anim_path)
    max_frame = 1
    if rot_curves:
        name_to_tid = {}
        for tid in order:
            name_to_tid[transforms[tid]["name"]] = tid

        fps = 60
        bpy.context.scene.render.fps = fps
        bpy.context.view_layer.objects.active = arm_obj
        bpy.ops.object.mode_set(mode="POSE")
        for bname, keys in rot_curves.items():
            pb = arm_obj.pose.bones.get(bname)
            tid = name_to_tid.get(bname)
            if not pb or tid is None:
                continue
            td = transforms[tid]
            q_rest_local = unity_to_blender_quat(*td["rot"])
            q_rest_local_inv = q_rest_local.inverted()
            parent_tid = td["parent"]
            parent_wrot = world_rot.get(parent_tid, Quaternion((1.0, 0.0, 0.0, 0.0)))
            parent_wrot_inv = parent_wrot.inverted()
            b_rest_world = pb.bone.matrix_local.to_quaternion()
            b_rest_world_inv = b_rest_world.inverted()

            pb.rotation_mode = "QUATERNION"
            for i in range(0, len(keys), max(1, keyframe_step)):
                t, x, y, z, w = keys[i]
                frame = int(round(t * fps)) + 1
                if frame > max_frame:
                    max_frame = frame
                q_anim = unity_to_blender_quat(x, y, z, w)
                q_delta_parent = q_anim @ q_rest_local_inv
                q_delta_world = parent_wrot @ q_delta_parent @ parent_wrot_inv
                pb.rotation_quaternion = (b_rest_world_inv @ q_delta_world @ b_rest_world).normalized()
                pb.keyframe_insert(data_path="rotation_quaternion", frame=frame)
        bpy.ops.object.mode_set(mode="OBJECT")
        bpy.context.scene.frame_start = 1
        bpy.context.scene.frame_end = max(max_frame, 60)

    print(
        f"[RWBY/Anim] Built '{arm_name}' from '{os.path.basename(prefab_path)}': "
        f"bones={len(order)}, anim_curves={len(rot_curves)}, frames=1..{max_frame}"
    )
    return arm_obj


def parse_cli_args():
    argv = sys.argv
    argv = argv[argv.index("--") + 1 :] if "--" in argv else []
    script_dir = os.path.dirname(os.path.abspath(__file__))
    default_res = os.path.join(script_dir, "export", "anim", "ExportedProject", "Assets", "Resources")
    default_anim = os.path.join(script_dir, "export", "anim", "ExportedProject", "Assets", "AnimationClip", "Idle_10.anim")

    p = argparse.ArgumentParser(description="Import RWBY:GE character armature and optional animation clip into Blender.")
    p.add_argument("--character", default="Weiss", help=f"Character name ({', '.join(KNOWN_CHARACTERS)})")
    p.add_argument("--prefab", default="", help="Explicit path to a .prefab file (overrides --character + --resources-dir)")
    p.add_argument("--resources-dir", default=default_res, help="Directory containing exported RWBY .prefab files")
    p.add_argument("--anim", default=default_anim, help="Optional .anim clip path (pass 'none' to skip)")
    p.add_argument("--bind-mesh", default="", help="Optional existing mesh object name in scene to auto-align and bind")
    p.add_argument("--out-blend", default="", help="Optional output .blend file path (never overwrites source files unless explicitly set)")
    return p.parse_args(argv)


def main():
    args = parse_cli_args()
    prefab_path = args.prefab
    if not prefab_path:
        prefab_path = os.path.join(args.resources_dir, f"{args.character}.prefab")
    if not os.path.isfile(prefab_path):
        raise FileNotFoundError(f"Prefab not found: {prefab_path}")

    anim_path = None if args.anim.lower() in ("", "none", "false") else args.anim
    arm_obj = build_character_armature(prefab_path, anim_path=anim_path)

    if args.bind_mesh:
        mesh_obj = bpy.data.objects.get(args.bind_mesh)
        if mesh_obj and mesh_obj.type == "MESH":
            if mesh_obj.parent:
                mw = mesh_obj.matrix_world.copy()
                mesh_obj.parent = None
                mesh_obj.matrix_world = mw
            pts = [mesh_obj.matrix_world @ Vector(c) for c in mesh_obj.bound_box]
            mn = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
            mx = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
            mesh_obj.location.x -= (mn.x + mx.x) * 0.5
            mesh_obj.location.y -= (mn.y + mx.y) * 0.5
            mesh_obj.location.z -= mn.z
            bpy.context.view_layer.update()

            bpy.ops.object.select_all(action="DESELECT")
            mesh_obj.select_set(True)
            arm_obj.select_set(True)
            bpy.context.view_layer.objects.active = arm_obj
            bpy.ops.object.parent_set(type="ARMATURE_AUTO")

    if args.out_blend:
        out_dir = os.path.dirname(os.path.abspath(args.out_blend))
        if out_dir:
            os.makedirs(out_dir, exist_ok=True)
        bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(args.out_blend))
        print(f"[RWBY/Anim] Saved preview blend to: {args.out_blend}")


if __name__ == "__main__":
    main()
