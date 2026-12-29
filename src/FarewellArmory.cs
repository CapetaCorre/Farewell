using System;
using System.IO;
using System.Collections.Generic;
using UnityEngine;

internal sealed partial class SkinManager
{
    GameObject weaponPivot;
    Material weaponMaterial;
    Texture2D weaponTexture;
    readonly List<Mesh> weaponMeshes = new List<Mesh>();
    string weaponId, weaponBone;
    public string MotionStatus
    {
        get
        {
            FarewellMotion m = activeRig!=null ? activeRig.Motion : null;
            if (m==null) return "Sem perfil ativo";
            return CurrentCharacterKey+" / "+m.State+" / "+m.Binding.AttachBone+" / "+
                SkinThemesManager.ActiveInstance.GetPreset(appliedSkin).ThemeName+
                (m.Loaded ? "" : " (sem curvas)")+
                (!string.IsNullOrEmpty(weaponId) && !weaponPivot ? " / falha na arma" : "");
        }
    }

    bool HasArmoryReplacement(string id,string character)
    {
        SkinThemesManager tm=SkinThemesManager.ActiveInstance;
        if (tm==null || string.IsNullOrEmpty(character)) return false;
        ArmoryWeaponBinding binding=activeRig!=null && activeRig.Motion!=null && appliedSkin==id &&
            trackedActor && DetectActorKey(trackedActor)==character ? activeRig.Motion.Binding : tm.GetArmoryBinding(id,character);
        return !string.IsNullOrEmpty(binding.WeaponId) && tm.AvailableWeapons.Contains(binding.WeaponId);
    }

    void ClearArmory()
    {
        if (weaponPivot) { weaponPivot.SetActive(false); UnityEngine.Object.Destroy(weaponPivot); }
        foreach (Mesh mesh in weaponMeshes) UnityEngine.Object.Destroy(mesh);
        weaponMeshes.Clear();
        if (weaponMaterial) UnityEngine.Object.Destroy(weaponMaterial);
        if (weaponTexture) UnityEngine.Object.Destroy(weaponTexture);
        weaponPivot=null;
        weaponId=weaponBone=null;
    }

    void UpdateArmory(ArmoryWeaponBinding b)
    {
        if (weaponId!=b.WeaponId || weaponBone!=b.AttachBone)
        {
            bool previous = weaponPivot!=null;
            ClearArmory();
            if (!string.IsNullOrEmpty(b.WeaponId))
            {
                try { MountWeapon(b); }
                catch (Exception ex)
                {
                    ClearArmory();
                    Debug.LogWarning("Farewell: "+ex.Message);
                }
            }
            weaponId=b.WeaponId;
            weaponBone=b.AttachBone;
            if (previous || weaponPivot)
            {
                UpdateWeaponVisibilityLive(trackedActor.transform,weaponPivot || HideOriginalWeapon);
                AppliedVersion++;
            }
        }
        if (!weaponPivot) return;
        Transform t=weaponPivot.transform;
        t.localPosition=b.LocalPos;
        t.localRotation=Quaternion.Euler(b.LocalEuler);
        t.localScale=Vector3.one*Mathf.Clamp(b.Scale,.3f,2.5f);
    }

    void MountWeapon(ArmoryWeaponBinding b)
    {
        SkinThemesManager tm=SkinThemesManager.ActiveInstance;
        if (!tm.AvailableWeapons.Contains(b.WeaponId)) throw new IOException("Arma ausente");
        Transform hand=null;
        string slot=CanonicalHumanoidSlot(b.AttachBone);
        for (int i=0;i<activeRig.BoneNames.Length;i++)
            if (slot!=null && CanonicalHumanoidSlot(activeRig.BoneNames[i])==slot)
                hand=activeRig.ProxyBones[i];
        if (!hand) throw new IOException("Osso ausente: "+b.AttachBone);
        string dir=Path.Combine(tm.WeaponsDirectory,b.WeaponId);
        string stats,error;
        List<ObjSubmeshData> pieces=LoadAndDeduplicateObj(Path.Combine(dir,"model.obj"),null,0,out stats,out error);
        if (pieces==null || pieces.Count==0) throw new IOException(error);
        Shader shader=PhotoReplayManager.FindSupportedShader("Standard","Diffuse","Legacy Shaders/Diffuse","Unlit/Texture");
        if (!shader) shader=FindActorTexturedShader();
        if (!shader || !shader.isSupported) throw new IOException("Shader indisponível");
        weaponMaterial=new Material(shader);
        string path=Path.Combine(dir,"skin.png");
        if (File.Exists(path)) weaponTexture=LoadPng(path);
        if (weaponTexture && weaponMaterial.HasProperty("_MainTex")) weaponMaterial.mainTexture=weaponTexture;
        weaponPivot=new GameObject("FarewellGrip");
        weaponPivot.transform.SetParent(hand,false);
        foreach (ObjSubmeshData piece in pieces)
        {
            Mesh mesh=new Mesh();
            weaponMeshes.Add(mesh);
            mesh.vertices=piece.Vertices;
            mesh.normals=piece.Normals;
            mesh.uv=piece.UVs;
            mesh.triangles=piece.Triangles;
            mesh.RecalculateBounds();
            GameObject part=new GameObject("FarewellBlade");
            part.transform.SetParent(weaponPivot.transform,false);
            if (b.WeaponId=="Riven_Dawnbringer_Sword")
                part.transform.localPosition=Vector3.down*1.02f;
            part.AddComponent<MeshFilter>().sharedMesh=mesh;
            part.AddComponent<MeshRenderer>().sharedMaterial=weaponMaterial;
        }
    }
}
