using System;
using System.IO;
using System.Collections.Generic;
using UnityEngine;

/// <summary>Leva o pacote .fwm (SkinPackageFile) para malhas, texturas DXT e materiais do jogo.</summary>
internal sealed partial class SkinManager
{
    static string FwmPath(string folder, bool noWeapon) { return Path.Combine(folder, noWeapon ? "model_no_weapon.fwm" : "model.fwm"); }

    /// <summary>Nomes de ossos do model.fwm, ou null se a pasta usa o formato antigo.</summary>
    static SkinPackageFile TryReadFwmHeader(string folder)
    {
        string path = FwmPath(folder, false);
        if (!File.Exists(path)) return null;
        try { return SkinPackageFile.ReadHeader(path); }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell] " + path + ": " + ex.Message);
            return null;
        }
    }

    static bool LoadFwmInto(PrewarmedSkinPackage pkg, string path, bool forceStatic, PrewarmedSkinPackage sibling)
    {
        SkinPackageFile f;
        System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
        try { f = SkinPackageFile.Read(path); }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell] " + path + ": " + ex.Message);
            return false;
        }
        bool asStatic = forceStatic || !f.Skinned;
        pkg.Kind = asStatic ? SkinKind.StaticModel : SkinKind.SkinnedModel;
        pkg.FwmMaterials = f.Materials;
        if (!asStatic)
        {
            pkg.BoneNames = f.BoneNames;
            pkg.ParentIdx = f.BoneParents;
            pkg.HeadPos = f.BoneHeads;
        }
        pkg.Parts = new List<ObjSubmeshData>(f.Parts.Length);
        int verts = 0, tris = 0;
        for (int i = 0; i < f.Parts.Length; i++)
        {
            SkinPackageFile.Part p = f.Parts[i];
            verts += p.Vertices.Length; tris += p.Triangles.Length / 3;
            pkg.Parts.Add(new ObjSubmeshData
            {
                MaterialName = f.Materials[p.Material].Name,
                FwmMaterial = p.Material,
                Vertices = p.Vertices,
                Normals = p.Normals,
                Tangents = p.Tangents,
                UVs = p.UVs,
                BoneWeights = asStatic ? null : p.Weights,
                Triangles = p.Triangles
            });
        }

        // As duas variantes (com e sem arma) usam a mesma lista de texturas
        if (sibling != null && sibling.FwmTextures != null && sibling.FwmTextures.Length == f.Textures.Length)
        {
            pkg.FwmTextures = sibling.FwmTextures;
            pkg.TexByName = sibling.TexByName;
        }
        else
        {
            pkg.FwmTextures = new Texture2D[f.Textures.Length];
            pkg.TexByName = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
            bool[] linear = new bool[f.Textures.Length];
            for (int i = 0; i < f.Materials.Length; i++) if (f.Materials[i].Normal >= 0) linear[f.Materials[i].Normal] = true;
            for (int i = 0; i < f.Textures.Length; i++)
            {
                Texture2D t = LoadFwmTexture(pkg.FolderPath, f.Textures[i], linear[i]);
                pkg.FwmTextures[i] = t;
                if (t == null) continue;
                t.hideFlags = HideFlags.HideAndDontSave;
                pkg.OwnedTextures.Add(t);
                pkg.TexByName[Path.GetFileNameWithoutExtension(f.Textures[i])] = t;
            }
        }
        sw.Stop();
        pkg.MeshStats = string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "FWM: {0} verts/{1} tris/{2} parte(s)/{3} textura(s) | carga={4:F1} ms", verts, tris, f.Parts.Length, f.Textures.Length, sw.Elapsed.TotalMilliseconds);
        return true;
    }

    static Texture2D LoadFwmTexture(string folder, string name, bool linear)
    {
        string path = Path.Combine(folder, name);
        Texture2D t = null;
        try
        {
            if (!File.Exists(path))
            {
                // Quem edita a skin pode deixar um .png no lugar do .dds; normal map precisa ser .dds
                string png = Path.ChangeExtension(path, ".png");
                return !linear && File.Exists(png) ? LoadPng(png) : null;
            }
            TexturePolicy.DDS d;
            using (FileStream s = File.OpenRead(path)) d = TexturePolicy.DDS.Read(s, 32L * 1048576L);
            if (d.dxgiFormat != 71 && d.dxgiFormat != 77) throw new InvalidDataException("use DXT1 ou DXT5");
            t = new Texture2D(d.width, d.height, d.block == 8 ? TextureFormat.DXT1 : TextureFormat.DXT5, d.mips > 1, linear);
            t.LoadRawTextureData(d.data);
            t.Apply(false, true);
            t.name = "fw_skin_" + Path.GetFileNameWithoutExtension(name);
            t.wrapMode = TextureWrapMode.Repeat;
            t.filterMode = FilterMode.Trilinear;
            t.anisoLevel = 8;
            return t;
        }
        catch (Exception ex)
        {
            if (t != null) UnityEngine.Object.Destroy(t);
            Debug.LogWarning("[Farewell] " + path + ": " + ex.Message);
            return null;
        }
    }

    static Shader FirstShader(params string[] names)
    {
        for (int i = 0; i < names.Length; i++)
        {
            Shader s = Shader.Find(names[i]);
            if (s && s.isSupported) return s;
        }
        return null;
    }

    Material BuildFwmMaterial(SkinPackageFile.MaterialDef def, Texture2D[] tex, Color? tint)
    {
        Texture2D albedo = def.Albedo >= 0 && def.Albedo < tex.Length ? tex[def.Albedo] : null;
        Texture2D normal = def.Normal >= 0 && def.Normal < tex.Length ? tex[def.Normal] : null;
        Texture2D glow = def.Emission >= 0 && def.Emission < tex.Length ? tex[def.Emission] : null;
        Shader sh = null;
        // O build do jogo pode ter removido as variantes de recorte do Standard, e isso nao da para descobrir em
        // execucao. Por isso os shaders proprios para recorte e transparencia vem primeiro.
        if (def.Mode == 1)
            sh = FirstShader("Legacy Shaders/Transparent/Cutout/Diffuse", "Toony Colors Pro 2/User/toonalphacutout");
        else if (def.Mode == 2)
            sh = FirstShader("Legacy Shaders/Transparent/Diffuse", "Shader Forge/Character (Alpha)");
        bool own = sh != null;
        if (!own) sh = FirstShader("Standard", "Diffuse", "Legacy Shaders/Diffuse");
        if (!sh) sh = FindActorTexturedShader();
        if (!sh) sh = Shader.Find("Unlit/Texture");

        var mat = new Material(sh);
        mat.name = "fw_" + def.Name;
        if (albedo != null && mat.HasProperty("_MainTex")) mat.mainTexture = albedo;
        Color c = tint.HasValue ? def.Tint * tint.Value : def.Tint;
        if (mat.HasProperty("_Color")) mat.color = c;
        if (mat.HasProperty("_Cutoff")) mat.SetFloat("_Cutoff", Mathf.Clamp(def.Cutoff, 0.02f, 0.98f));
        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.25f);
        if (!own && def.Mode == 1 && mat.HasProperty("_Mode"))
        {
            mat.SetFloat("_Mode", 1f);
            mat.SetOverrideTag("RenderType", "TransparentCutout");
            mat.EnableKeyword("_ALPHATEST_ON");
            mat.renderQueue = 2450;
        }
        if (normal != null && mat.HasProperty("_BumpMap"))
        {
            mat.SetTexture("_BumpMap", normal);
            mat.EnableKeyword("_NORMALMAP");
        }
        bool glows = glow != null || (def.Emission < 0 && def.Glow.r + def.Glow.g + def.Glow.b > 0.01f);
        if (glows && mat.HasProperty("_EmissionColor"))
        {
            if (glow != null && mat.HasProperty("_EmissionMap")) mat.SetTexture("_EmissionMap", glow);
            mat.SetColor("_EmissionColor", def.Glow);
            mat.EnableKeyword("_EMISSION");
        }
        spawnedMaterials.Add(mat);
        // Depois do brilho: a reacao a Aura guarda a cor atual como base
        RegisterAuraReactiveMaterial(mat);
        return mat;
    }
}
