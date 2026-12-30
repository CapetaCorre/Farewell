using System;
using System.Collections.Generic;
using UnityEngine;

/// Armas originais em skins de outra proporcao: a arma acompanha a mao da skin, e as manoplas da Yang
/// (que somem junto com o corpo dela) voltam ajustadas ao braco da skin.
internal sealed partial class SkinManager
{
    sealed class WeaponFollow
    {
        public Transform Weapon, Hand, Proxy;
        public float Reach;          // tamanho do braco da skin em relacao ao da personagem
        public Vector3 Saved, Set;   // posicao local do jogo e a que nos gravamos
        public bool Moved;
    }

    const string GauntletName = "Yang_Gauntlet_Mesh";
    const float GauntletRadius = .036f;   // raio interno da manopla no antebraco, em metros
    readonly List<WeaponFollow> weaponFollows = new List<WeaponFollow>();
    SkinnedMeshRenderer gauntlets, gauntletsOriginal;

    void BindWeapons(ProxyBoneRig rig, ValidatedObjPlan plan)
    {
        ReleaseWeapons();
        foreach (Renderer r in plan.WeaponRenderers)
        {
            if (!r) continue;
            Transform t = r.transform;
            int bone = -1;
            while (t.parent && t.parent != rig.PlayerTf && (bone = Array.IndexOf(rig.SourceBones, t.parent)) < 0) t = t.parent;
            if (bone < 0 || !rig.ProxyBones[bone] || weaponFollows.Exists(f => f.Weapon == t)) continue;
            string slot = CanonicalHumanoidSlot(rig.BoneNames[bone]) ?? "";
            if (!slot.EndsWith("hand", StringComparison.Ordinal) && !slot.EndsWith("forearm", StringComparison.Ordinal)) continue;
            int arm = slot.EndsWith("hand", StringComparison.Ordinal) ? rig.ParentIdx[bone] : bone;
            int hand = arm == bone ? ChildOf(rig, bone) : bone;
            float reach = arm >= 0 && hand >= 0 ? Length(rig.HeadPos, arm, hand) / Mathf.Max(Length(rig.CharRestPos, arm, hand), .01f) : 1f;
            weaponFollows.Add(new WeaponFollow { Weapon = t, Hand = rig.SourceBones[bone], Proxy = rig.ProxyBones[bone], Reach = Mathf.Clamp(reach, .4f, 1.3f) });
        }
    }

    static float Length(Vector3[] p, int a, int b) { return (p[b] - p[a]).magnitude; }

    static int ChildOf(ProxyBoneRig rig, int bone)
    {
        for (int i = 0; i < rig.ParentIdx.Length; i++)
            if (rig.ParentIdx[i] == bone && (CanonicalHumanoidSlot(rig.BoneNames[i]) ?? "").EndsWith("hand", StringComparison.Ordinal)) return i;
        return -1;
    }

    /// Roda depois dos ossos da skin. Se a animacao nao reescreveu a posicao, parte da original para nao acumular.
    void FollowWeapons()
    {
        for (int i = 0; i < weaponFollows.Count; i++)
        {
            WeaponFollow f = weaponFollows[i];
            if (!f.Weapon || !f.Hand || !f.Proxy) continue;
            PutBack(f);
            f.Saved = f.Weapon.localPosition;
            f.Weapon.position = f.Proxy.position + (f.Weapon.position - f.Hand.position) * f.Reach;
            f.Set = f.Weapon.localPosition;
            f.Moved = true;
        }
    }

    static void PutBack(WeaponFollow f)
    {
        if (f.Moved && f.Weapon && f.Weapon.localPosition == f.Set) f.Weapon.localPosition = f.Saved;
        f.Moved = false;
    }

    void ReleaseWeapons()
    {
        for (int i = 0; i < weaponFollows.Count; i++) PutBack(weaponFollows[i]);
        weaponFollows.Clear();
        gauntlets = gauntletsOriginal = null;   // o objeto sai junto com a raiz da skin
    }

    void ShowGauntlets(bool show)
    {
        if (!gauntlets) return;
        gauntlets.enabled = show;
        if (gauntletsOriginal) HideAndBackupRenderer(gauntletsOriginal);
    }

    void AddGauntlets(ProxyBoneRig rig, ValidatedObjPlan plan, Transform root, bool hideWeapon)
    {
        if (plan.PlayableTpl != null && plan.PlayableTpl.CharKey == "Yang") return;   // o corpo dela ja tem as manoplas
        if (!Array.Exists(rig.SourceBones, b => b && b.name.StartsWith("Yang ", StringComparison.Ordinal))) return;

        SkinnedMeshRenderer source = null;
        foreach (Renderer r in plan.WeaponRenderers)
            if (r is SkinnedMeshRenderer && r.name == GauntletName) source = gauntletsOriginal = (SkinnedMeshRenderer)r;
        if (!source)
        {
            GameObject prefab = Resources.Load<GameObject>("Yang_PJs");
            if (prefab)
                foreach (SkinnedMeshRenderer s in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    if (s.name == GauntletName) source = s;
        }
        if (!source || !source.sharedMesh) { Debug.LogWarning("[Farewell/Skins] Manoplas da Yang nao encontradas."); return; }

        Transform[] from = source.bones;
        Matrix4x4[] bind = source.sharedMesh.bindposes;
        var bones = new Transform[from.Length];
        var poses = new Matrix4x4[from.Length];
        for (int side = 0; side < 2; side++)
        {
            string s = side == 0 ? "l " : "r ", mark = side == 0 ? " L " : " R ";
            int arm = Array.FindIndex(rig.BoneNames, n => CanonicalHumanoidSlot(n) == s + "forearm");
            int hand = Array.FindIndex(rig.BoneNames, n => CanonicalHumanoidSlot(n) == s + "hand");
            int armFrom = Array.FindIndex(from, b => b && CanonicalHumanoidSlot(b.name) == s + "forearm");
            int handFrom = Array.FindIndex(from, b => b && CanonicalHumanoidSlot(b.name) == s + "hand");
            if (arm < 0 || hand < 0 || armFrom < 0 || handFrom < 0) return;

            Vector3 axis = (rig.CharRestPos[hand] - rig.CharRestPos[arm]).normalized;
            float along = Length(rig.HeadPos, arm, hand) / Mathf.Max(Length(rig.CharRestPos, arm, hand), .01f);
            float around = Mathf.Clamp(ForearmRadius(plan, rig, arm, hand) / GauntletRadius, .6f, 2.2f);
            Matrix4x4 armPose = FitPose(rig, arm, bind[armFrom], axis, along, around);
            Matrix4x4 handPose = FitPose(rig, hand, bind[handFrom], axis, around, around);
            for (int i = 0; i < from.Length; i++)
            {
                if (!from[i] || from[i].name.IndexOf(mark, StringComparison.Ordinal) < 0) continue;
                bool onArm = from[i].name.EndsWith("arm", StringComparison.OrdinalIgnoreCase);   // braco e antebraco
                bones[i] = rig.ProxyBones[onArm ? arm : hand];
                poses[i] = onArm ? armPose : handPose;
            }
        }
        if (Array.IndexOf(bones, null) >= 0) return;

        Mesh mesh = UnityEngine.Object.Instantiate(source.sharedMesh);
        mesh.name = "FarewellGauntlets";
        mesh.bindposes = poses;
        loadedMeshes.Add(mesh);
        var part = new GameObject("FarewellGauntlets");
        part.transform.SetParent(root, false);
        gauntlets = part.AddComponent<SkinnedMeshRenderer>();
        gauntlets.sharedMesh = mesh;
        gauntlets.bones = bones;
        gauntlets.rootBone = bones[0];
        gauntlets.sharedMaterials = source.sharedMaterials;
        gauntlets.updateWhenOffscreen = true;
        ShowGauntlets(!hideWeapon);
    }

    /// Leva a peca da pose de descanso da personagem para o osso da skin, esticando ao longo e em volta do braco.
    static Matrix4x4 FitPose(ProxyBoneRig rig, int bone, Matrix4x4 bind, Vector3 axis, float along, float around)
    {
        Matrix4x4 s = Matrix4x4.identity;
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++) s[r, c] = (r == c ? around : 0f) + (along - around) * axis[r] * axis[c];
        return Matrix4x4.TRS(Vector3.zero, Quaternion.Inverse(rig.QPoseFix[bone]), Vector3.one) * s
            * Matrix4x4.TRS(Vector3.zero, rig.CharRestRot[bone], Vector3.one) * bind;
    }

    /// Grossura do antebraco da skin, medida nos vertices presos a ele.
    static float ForearmRadius(ValidatedObjPlan plan, ProxyBoneRig rig, int arm, int hand)
    {
        var found = new List<float>();
        Vector3 a = rig.HeadPos[arm], d = rig.HeadPos[hand] - a;
        float len = Mathf.Max(d.magnitude, .001f);
        d /= len;
        if (plan.Parts != null)
            foreach (ObjSubmeshData part in plan.Parts)
            {
                if (part.BoneWeights == null) continue;
                for (int i = 0; i < part.Vertices.Length; i++)
                {
                    BoneWeight w = part.BoneWeights[i];
                    if (w.boneIndex0 != arm || w.weight0 < .5f) continue;
                    Vector3 p = part.Vertices[i] - a;
                    float t = Vector3.Dot(p, d);
                    if (t > len * .3f && t < len) found.Add((p - d * t).magnitude);
                }
            }
        if (found.Count < 8) return GauntletRadius;
        found.Sort();
        return found[(int)(found.Count * .85f)];
    }
}
