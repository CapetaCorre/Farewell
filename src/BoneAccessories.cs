using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

// Recurso #5: Acessorios por Osso (Farewell/Accessories/*.ini ou *.json).
// Permite anexar modelos .obj, prefabs de AssetBundle ou formas procedurais em qualquer osso
// (Head, Spine, Hand_L, Hand_R, Pelvis, Weapon, etc.) com offset de posicao, rotacao e escala,
// compativel com os 8 personagens e com cleanup total de memoria 32-bit.
internal sealed class BoneAccessoriesManager : IDisposable
{
    internal sealed class AccessorySpec
    {
        public string Id;
        public string DisplayName;
        public string TargetCharacter = "Any";
        public string BoneName = "Head";
        public string SourceType = "obj"; // "obj", "bundle", "halo", "wings", "crystal"
        public string ModelFile = "";
        public string TextureFile = "";
        public string BundleAssetName = "";
        public string BaseDir = "";
        public Vector3 LocalPos = new Vector3(0f, 0.22f, 0f);
        public Vector3 LocalEuler = Vector3.zero;
        public Vector3 LocalScale = Vector3.one;
        public Color Tint = Color.white;
        public bool Enabled;
    }

    sealed class SpawnedAccessory
    {
        public string Id;
        public GameObject Root;
        public readonly List<Mesh> OwnedMeshes = new List<Mesh>(2);
        public readonly List<Material> OwnedMaterials = new List<Material>(2);
        public Texture2D OwnedTexture;
    }

    public readonly List<AccessorySpec> Catalog = new List<AccessorySpec>(16);
    public string AccessoriesDir { get; private set; }

    readonly List<SpawnedAccessory> m_spawned = new List<SpawnedAccessory>(8);
    PlayerCharacter m_boundPlayer;
    int m_boundSkinRev = -1;
    bool m_dirty = true;

    public void Initialize(string farewellDir, string activeCsv)
    {
        AccessoriesDir = Path.Combine(farewellDir, "Accessories");
        try
        {
            if (!Directory.Exists(AccessoriesDir))
                Directory.CreateDirectory(AccessoriesDir);
            EnsureBuiltInPresetsExist();
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/Accessories] Erro ao preparar pasta: " + ex.Message);
        }

        RefreshCatalog(activeCsv);
    }

    void EnsureBuiltInPresetsExist()
    {
        string sampleHalo = Path.Combine(AccessoriesDir, "Halo_Cristal.ini");
        string sampleCrown = Path.Combine(AccessoriesDir, "Cristal_Ombro.ini");
        if (!File.Exists(sampleHalo) && Directory.GetFiles(AccessoriesDir, "*.ini").Length == 0 &&
            Directory.GetFiles(AccessoriesDir, "*.json").Length == 0)
        {
            File.WriteAllText(sampleHalo,
                "name=Auréola de Aura\r\n" +
                "character=Any\r\n" +
                "bone=Head\r\n" +
                "type=halo\r\n" +
                "pos=0.0,0.28,0.0\r\n" +
                "rot=0.0,0.0,0.0\r\n" +
                "scale=0.28,0.025,0.28\r\n" +
                "color=#7DD3FC\r\n",
                Encoding.UTF8);

            File.WriteAllText(sampleCrown,
                "name=Cristal Flutuante (Ombro)\r\n" +
                "character=Any\r\n" +
                "bone=R Clavicle\r\n" +
                "type=crystal\r\n" +
                "pos=0.18,0.22,-0.06\r\n" +
                "rot=15.0,25.0,10.0\r\n" +
                "scale=0.08,0.16,0.08\r\n" +
                "color=#FB7185\r\n",
                Encoding.UTF8);
        }
    }

    public void RefreshCatalog(string activeCsv)
    {
        HashSet<string> activeSet = ParseCsvSet(activeCsv);
        for (int i = 0; i < Catalog.Count; i++)
            if (Catalog[i].Enabled) activeSet.Add(Catalog[i].Id);

        Catalog.Clear();
        if (string.IsNullOrEmpty(AccessoriesDir) || !Directory.Exists(AccessoriesDir))
            return;

        try
        {
            string[] iniFiles = Directory.GetFiles(AccessoriesDir, "*.ini");
            Array.Sort(iniFiles, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < iniFiles.Length; i++)
            {
                AccessorySpec spec = ParseIniAccessory(iniFiles[i]);
                if (spec != null)
                {
                    spec.Enabled = activeSet.Contains(spec.Id);
                    Catalog.Add(spec);
                }
            }

            string[] jsonFiles = Directory.GetFiles(AccessoriesDir, "*.json");
            Array.Sort(jsonFiles, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < jsonFiles.Length; i++)
            {
                AccessorySpec spec = ParseSimpleJsonAccessory(jsonFiles[i]);
                if (spec != null)
                {
                    spec.Enabled = activeSet.Contains(spec.Id);
                    Catalog.Add(spec);
                }
            }

            // Subpastas contendo accessory.ini ou model.obj
            string[] subDirs = Directory.GetDirectories(AccessoriesDir);
            Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < subDirs.Length; i++)
            {
                string subIni = Path.Combine(subDirs[i], "accessory.ini");
                string subJson = Path.Combine(subDirs[i], "accessory.json");
                AccessorySpec spec = null;
                if (File.Exists(subIni)) spec = ParseIniAccessory(subIni, Path.GetFileName(subDirs[i]));
                else if (File.Exists(subJson)) spec = ParseSimpleJsonAccessory(subJson, Path.GetFileName(subDirs[i]));
                else if (File.Exists(Path.Combine(subDirs[i], "model.obj")))
                {
                    string folderId = Path.GetFileName(subDirs[i]);
                    spec = new AccessorySpec
                    {
                        Id = folderId,
                        DisplayName = folderId.Replace('_', ' '),
                        BaseDir = subDirs[i],
                        SourceType = "obj",
                        ModelFile = "model.obj",
                        TextureFile = "skin.png",
                        BoneName = "Head"
                    };
                }
                if (spec != null)
                {
                    spec.Enabled = activeSet.Contains(spec.Id);
                    Catalog.Add(spec);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/Accessories] Erro ao listar catalogo: " + ex.Message);
        }
        m_dirty = true;
    }

    public string ExportActiveCsv()
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < Catalog.Count; i++)
        {
            if (!Catalog[i].Enabled) continue;
            if (sb.Length > 0) sb.Append(',');
            sb.Append(Catalog[i].Id);
        }
        return sb.ToString();
    }

    public void SetAccessoryEnabled(string id, bool enabled)
    {
        for (int i = 0; i < Catalog.Count; i++)
        {
            if (string.Equals(Catalog[i].Id, id, StringComparison.OrdinalIgnoreCase))
            {
                if (Catalog[i].Enabled != enabled)
                {
                    Catalog[i].Enabled = enabled;
                    m_dirty = true;
                }
                break;
            }
        }
    }

    public void ClearAllActive()
    {
        for (int i = 0; i < Catalog.Count; i++)
            Catalog[i].Enabled = false;
        m_dirty = true;
        ClearSpawned();
    }

    public void Tick(PlayerCharacter localPlayer, SkinManager skins)
    {
        if (!localPlayer || localPlayer.IsDead)
        {
            if (m_spawned.Count > 0) ClearSpawned();
            m_boundPlayer = null;
            return;
        }

        int skinRev = skins != null ? skins.AppliedRevision : 0;
        bool anyEnabled = false;
        for (int i = 0; i < Catalog.Count; i++)
            if (Catalog[i].Enabled) { anyEnabled = true; break; }

        if (!anyEnabled)
        {
            if (m_spawned.Count > 0) ClearSpawned();
            m_boundPlayer = localPlayer;
            m_boundSkinRev = skinRev;
            m_dirty = false;
            return;
        }

        if (m_boundPlayer != localPlayer || m_boundSkinRev != skinRev || m_dirty || AnySpawnedMissingParent())
        {
            RebuildAttachments(localPlayer, skinRev);
        }
    }

    bool AnySpawnedMissingParent()
    {
        for (int i = 0; i < m_spawned.Count; i++)
            if (m_spawned[i].Root == null || m_spawned[i].Root.transform.parent == null)
                return true;
        return false;
    }

    void RebuildAttachments(PlayerCharacter player, int skinRev)
    {
        ClearSpawned();
        m_boundPlayer = player;
        m_boundSkinRev = skinRev;
        m_dirty = false;

        string charKey = SkinManager.DetectCharacterKey(player);
        Transform searchRoot = player.transform.Find("LuzCustomSkinModel");
        if (searchRoot == null || !searchRoot.gameObject.activeInHierarchy)
            searchRoot = player.transform;

        Transform[] allTfs = searchRoot.GetComponentsInChildren<Transform>(true);
        Transform[] fallbackTfs = searchRoot != player.transform ? player.GetComponentsInChildren<Transform>(true) : null;

        for (int i = 0; i < Catalog.Count; i++)
        {
            AccessorySpec spec = Catalog[i];
            if (!spec.Enabled) continue;
            if (!string.Equals(spec.TargetCharacter, "Any", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(spec.TargetCharacter, charKey, StringComparison.OrdinalIgnoreCase))
                continue;

            Transform targetBone = ResolveBone(spec.BoneName, allTfs);
            if (targetBone == null && fallbackTfs != null)
                targetBone = ResolveBone(spec.BoneName, fallbackTfs);
            if (targetBone == null)
                targetBone = player.transform;

            SpawnSingleAccessory(spec, targetBone);
        }
    }

    static Transform ResolveBone(string requestedBone, Transform[] bones)
    {
        if (bones == null || bones.Length == 0) return null;
        string req = (requestedBone ?? "Head").Trim();
        string normReq = NormalizeBoneAlias(req);

        // 1) Match exato
        for (int i = 0; i < bones.Length; i++)
        {
            Transform b = bones[i];
            if (b != null && string.Equals(b.name, req, StringComparison.OrdinalIgnoreCase))
                return b;
        }
        // 2) Match por slot humanoide canonico
        for (int i = 0; i < bones.Length; i++)
        {
            Transform b = bones[i];
            if (b == null) continue;
            if (NormalizeBoneAlias(b.name) == normReq)
                return b;
        }
        // 3) Substring parcial
        string lower = req.ToLowerInvariant();
        for (int i = 0; i < bones.Length; i++)
        {
            Transform b = bones[i];
            if (b != null && b.name.ToLowerInvariant().Contains(lower))
                return b;
        }
        return null;
    }

    static string NormalizeBoneAlias(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "head";
        string s = raw.Trim().ToLowerInvariant().Replace('_', ' ').Replace('-', ' ');
        if (s.Contains("head") || s.Contains("cabeca") || s == "hat") return "head";
        if (s.Contains("neck")) return "neck";
        if (s.Contains("spine1") || s.Contains("chest") || s.Contains("back") || s.Contains("wings")) return "spine1";
        if (s.Contains("spine")) return "spine";
        if (s.Contains("pelvis") || s.Contains("hip") || s.Contains("waist")) return "pelvis";
        if (s == "hand l" || s == "l hand" || s.Contains("lefthand") || s.Contains("left hand")) return "l hand";
        if (s == "hand r" || s == "r hand" || s.Contains("righthand") || s.Contains("right hand") || s == "weapon") return "r hand";
        if (s == "l clavicle" || s.Contains("leftshoulder") || s.Contains("left shoulder")) return "l clavicle";
        if (s == "r clavicle" || s.Contains("rightshoulder") || s.Contains("right shoulder")) return "r clavicle";
        return s;
    }

    void SpawnSingleAccessory(AccessorySpec spec, Transform parentBone)
    {
        SpawnedAccessory inst = new SpawnedAccessory { Id = spec.Id };
        try
        {
            GameObject pivot = new GameObject("FarewellAcc_" + spec.Id);
            pivot.transform.SetParent(parentBone, false);
            pivot.transform.localPosition = spec.LocalPos;
            pivot.transform.localRotation = Quaternion.Euler(spec.LocalEuler);
            pivot.transform.localScale = spec.LocalScale;
            inst.Root = pivot;
            m_spawned.Add(inst); // ja na lista: se algo falhar daqui para baixo, o ClearSpawned ainda apaga

            string st = (spec.SourceType ?? "obj").ToLowerInvariant();
            if (st == "obj" && !string.IsNullOrEmpty(spec.ModelFile))
            {
                string objPath = Path.Combine(spec.BaseDir, spec.ModelFile);
                if (File.Exists(objPath))
                {
                    Mesh objMesh = LoadSimpleObjMesh(objPath);
                    if (objMesh != null)
                    {
                        inst.OwnedMeshes.Add(objMesh);
                        Material mat = CreateAccessoryMaterial(spec, inst);
                        GameObject part = new GameObject("AccMesh");
                        part.transform.SetParent(pivot.transform, false);
                        part.AddComponent<MeshFilter>().sharedMesh = objMesh;
                        MeshRenderer mr = part.AddComponent<MeshRenderer>();
                        mr.sharedMaterial = mat;
                        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                        return;
                    }
                }
            }
            else if (st == "bundle" && !string.IsNullOrEmpty(spec.ModelFile))
            {
                string bundlePath = Path.Combine(spec.BaseDir, spec.ModelFile);
                if (File.Exists(bundlePath))
                {
                    AssetBundle ab = AssetBundle.LoadFromFile(bundlePath);
                    if (ab != null)
                    {
                        try
                        {
                            GameObject prefab = !string.IsNullOrEmpty(spec.BundleAssetName)
                                ? ab.LoadAsset<GameObject>(spec.BundleAssetName)
                                : null;
                            if (prefab == null)
                            {
                                GameObject[] allGos = ab.LoadAllAssets<GameObject>();
                                if (allGos != null && allGos.Length > 0) prefab = allGos[0];
                            }
                            if (prefab != null)
                            {
                                GameObject child = (GameObject)UnityEngine.Object.Instantiate(prefab);
                                child.transform.SetParent(pivot.transform, false);
                                Collider[] cols = child.GetComponentsInChildren<Collider>(true);
                                for (int c = 0; c < cols.Length; c++)
                                    UnityEngine.Object.Destroy(cols[c]);
                                return;
                            }
                        }
                        finally
                        {
                            ab.Unload(false);
                        }
                    }
                }
            }

            if (st == "obj" || st == "bundle")
            {
                // Antes caia nas formas prontas e pendurava uma esfera enorme no personagem.
                Debug.LogWarning("[Farewell/Accessories] '" + spec.Id + "': modelo ausente ou invalido (" + (spec.ModelFile ?? "sem arquivo") + ").");
                pivot.SetActive(false);
                return;
            }

            // Formas procedurais leves (halo / crystal / sphere / cube) sem depender de arquivos externos
            PrimitiveType prim = st == "crystal" ? PrimitiveType.Cube : (st == "halo" ? PrimitiveType.Cylinder : PrimitiveType.Sphere);
            GameObject primGo = GameObject.CreatePrimitive(prim);
            primGo.name = "AccPrim";
            Collider col = primGo.GetComponent<Collider>();
            if (col != null) UnityEngine.Object.Destroy(col);
            primGo.transform.SetParent(pivot.transform, false);
            if (st == "crystal")
                primGo.transform.localRotation = Quaternion.Euler(45f, 0f, 45f);

            MeshRenderer pmr = primGo.GetComponent<MeshRenderer>();
            if (pmr != null)
            {
                pmr.sharedMaterial = CreateAccessoryMaterial(spec, inst);
                pmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }
        catch (Exception ex)
        {
            if (inst.Root != null) inst.Root.SetActive(false);
            Debug.LogWarning("[Farewell/Accessories] Falha ao anexar '" + spec.Id + "': " + ex.Message);
        }
    }

    Material CreateAccessoryMaterial(AccessorySpec spec, SpawnedAccessory owner)
    {
        Shader sh = Shader.Find("Unlit/Color");
        if (!string.IsNullOrEmpty(spec.TextureFile))
        {
            string texPath = Path.Combine(spec.BaseDir, spec.TextureFile);
            if (File.Exists(texPath))
            {
                Shader texSh = Shader.Find("Standard");
                if (texSh == null) texSh = Shader.Find("Legacy Shaders/Diffuse");
                if (texSh != null) sh = texSh;

                byte[] raw = File.ReadAllBytes(texPath);
                Texture2D tex = new Texture2D(2, 2, TextureFormat.ARGB32, true);
                if (tex.LoadImage(raw, true))
                {
                    owner.OwnedTexture = tex;
                }
                else
                {
                    UnityEngine.Object.Destroy(tex);
                }
            }
        }
        if (sh == null) sh = Shader.Find("Sprites/Default");
        Material m = new Material(sh);
        if (m.HasProperty("_Color")) m.SetColor("_Color", spec.Tint);
        if (m.HasProperty("_TintColor")) m.SetColor("_TintColor", spec.Tint);
        if (owner.OwnedTexture != null && m.HasProperty("_MainTex"))
            m.mainTexture = owner.OwnedTexture;
        owner.OwnedMaterials.Add(m);
        return m;
    }

    static Mesh LoadSimpleObjMesh(string path)
    {
        List<Vector3> pos = new List<Vector3>(256);
        List<Vector2> uvs = new List<Vector2>(256);
        List<Vector3> nrms = new List<Vector3>(256);

        List<Vector3> outV = new List<Vector3>(512);
        List<Vector2> outUv = new List<Vector2>(512);
        List<Vector3> outN = new List<Vector3>(512);
        List<int> outTri = new List<int>(768);

        CultureInfo inv = CultureInfo.InvariantCulture;
        string[] lines = File.ReadAllLines(path);
        int[] faceIdx = new int[8];

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length < 2 || line[0] == '#') continue;

            if (line.StartsWith("v "))
            {
                string[] p = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 4)
                {
                    float x, y, z;
                    if (float.TryParse(p[1], NumberStyles.Float, inv, out x) &&
                        float.TryParse(p[2], NumberStyles.Float, inv, out y) &&
                        float.TryParse(p[3], NumberStyles.Float, inv, out z))
                        pos.Add(new Vector3(-x, y, z));
                }
            }
            else if (line.StartsWith("vt "))
            {
                string[] p = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 3)
                {
                    float u, v;
                    if (float.TryParse(p[1], NumberStyles.Float, inv, out u) &&
                        float.TryParse(p[2], NumberStyles.Float, inv, out v))
                        uvs.Add(new Vector2(u, v));
                }
            }
            else if (line.StartsWith("vn "))
            {
                string[] p = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 4)
                {
                    float x, y, z;
                    if (float.TryParse(p[1], NumberStyles.Float, inv, out x) &&
                        float.TryParse(p[2], NumberStyles.Float, inv, out y) &&
                        float.TryParse(p[3], NumberStyles.Float, inv, out z))
                        nrms.Add(new Vector3(-x, y, z));
                }
            }
            else if (line.StartsWith("f "))
            {
                string[] p = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                int corners = Mathf.Min(p.Length - 1, faceIdx.Length);
                if (corners < 3 || outV.Count + corners >= 64000) continue;

                for (int c = 0; c < corners; c++)
                {
                    string[] tok = p[c + 1].Split('/');
                    int vi = ParseObjIdx(tok[0], pos.Count);
                    int ti = tok.Length > 1 ? ParseObjIdx(tok[1], uvs.Count) : -1;
                    int ni = tok.Length > 2 ? ParseObjIdx(tok[2], nrms.Count) : -1;

                    outV.Add(vi >= 0 && vi < pos.Count ? pos[vi] : Vector3.zero);
                    outUv.Add(ti >= 0 && ti < uvs.Count ? uvs[ti] : Vector2.zero);
                    outN.Add(ni >= 0 && ni < nrms.Count ? nrms[ni] : Vector3.up);
                    faceIdx[c] = outV.Count - 1;
                }
                for (int t = 1; t < corners - 1; t++)
                {
                    outTri.Add(faceIdx[0]);
                    outTri.Add(faceIdx[t + 1]);
                    outTri.Add(faceIdx[t]);
                }
            }
        }

        if (outV.Count == 0 || outTri.Count == 0) return null;
        Mesh mesh = new Mesh();
        mesh.vertices = outV.ToArray();
        mesh.uv = outUv.ToArray();
        mesh.triangles = outTri.ToArray();
        if (nrms.Count > 0) mesh.normals = outN.ToArray();
        else mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    static int ParseObjIdx(string token, int count)
    {
        if (string.IsNullOrEmpty(token)) return -1;
        int idx;
        if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out idx)) return -1;
        return idx > 0 ? idx - 1 : count + idx;
    }

    static AccessorySpec ParseIniAccessory(string path, string overrideId = null)
    {
        try
        {
            string id = overrideId ?? Path.GetFileNameWithoutExtension(path);
            AccessorySpec spec = new AccessorySpec
            {
                Id = id,
                DisplayName = id.Replace('_', ' '),
                BaseDir = Path.GetDirectoryName(path)
            };

            string[] lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i].Trim();
                if (raw.Length == 0 || raw[0] == '#' || raw[0] == ';') continue;
                int eq = raw.IndexOf('=');
                if (eq <= 0) continue;
                string k = raw.Substring(0, eq).Trim().ToLowerInvariant();
                string v = raw.Substring(eq + 1).Trim();
                ApplyKeyVal(spec, k, v);
            }
            return spec;
        }
        catch { return null; }
    }

    static AccessorySpec ParseSimpleJsonAccessory(string path, string overrideId = null)
    {
        try
        {
            string id = overrideId ?? Path.GetFileNameWithoutExtension(path);
            AccessorySpec spec = new AccessorySpec
            {
                Id = id,
                DisplayName = id.Replace('_', ' '),
                BaseDir = Path.GetDirectoryName(path)
            };

            string raw = File.ReadAllText(path);
            raw = raw.Replace("{", "\n").Replace("}", "\n");
            string[] lines = raw.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string l = lines[i].Trim().TrimEnd(',');
                int colon = l.IndexOf(':');
                if (colon <= 0) continue;
                string k = l.Substring(0, colon).Trim().Trim('"').ToLowerInvariant();
                string v = l.Substring(colon + 1).Trim().Trim('"', '[', ']');
                ApplyKeyVal(spec, k, v);
            }
            return spec;
        }
        catch { return null; }
    }

    static void ApplyKeyVal(AccessorySpec s, string k, string v)
    {
        switch (k)
        {
            case "name":
            case "displayname": if (!string.IsNullOrEmpty(v)) s.DisplayName = v; break;
            case "character":
            case "target": if (!string.IsNullOrEmpty(v)) s.TargetCharacter = v; break;
            case "bone":
            case "parent": if (!string.IsNullOrEmpty(v)) s.BoneName = v; break;
            case "type":
            case "kind": if (!string.IsNullOrEmpty(v)) s.SourceType = v; break;
            case "model":
            case "obj":
            case "bundle":
            case "assetbundle":
                s.ModelFile = v;
                if (k == "bundle" || k == "assetbundle") s.SourceType = "bundle";
                break;
            case "asset": s.BundleAssetName = v; break;
            case "texture":
            case "tex": s.TextureFile = v; break;
            case "pos":
            case "position": s.LocalPos = ParseVec3(v, s.LocalPos); break;
            case "rot":
            case "rotation":
            case "angles": s.LocalEuler = ParseVec3(v, s.LocalEuler); break;
            case "scale":
                if (v.IndexOf(',') < 0)
                {
                    float uni;
                    if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out uni))
                        s.LocalScale = Vector3.one * uni;
                }
                else
                {
                    s.LocalScale = ParseVec3(v, s.LocalScale);
                }
                break;
            case "color":
            case "tint": s.Tint = ParseColor(v, s.Tint); break;
        }
    }

    static Vector3 ParseVec3(string raw, Vector3 defVal)
    {
        string[] p = raw.Split(',');
        if (p.Length < 3) return defVal;
        float x, y, z;
        CultureInfo inv = CultureInfo.InvariantCulture;
        if (float.TryParse(p[0].Trim(), NumberStyles.Float, inv, out x) &&
            float.TryParse(p[1].Trim(), NumberStyles.Float, inv, out y) &&
            float.TryParse(p[2].Trim(), NumberStyles.Float, inv, out z))
            return new Vector3(x, y, z);
        return defVal;
    }

    static Color ParseColor(string raw, Color defVal)
    {
        if (string.IsNullOrEmpty(raw)) return defVal;
        if (raw[0] == '#' && raw.Length == 7)
        {
            try
            {
                int r = Convert.ToInt32(raw.Substring(1, 2), 16);
                int g = Convert.ToInt32(raw.Substring(3, 2), 16);
                int b = Convert.ToInt32(raw.Substring(5, 2), 16);
                return new Color(r / 255f, g / 255f, b / 255f, 1f);
            }
            catch { return defVal; }
        }
        Vector3 rgb = ParseVec3(raw, new Vector3(defVal.r, defVal.g, defVal.b));
        if (rgb.x > 1f || rgb.y > 1f || rgb.z > 1f) rgb /= 255f;
        return new Color(Mathf.Clamp01(rgb.x), Mathf.Clamp01(rgb.y), Mathf.Clamp01(rgb.z), 1f);
    }

    static HashSet<string> ParseCsvSet(string csv)
    {
        HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(csv)) return set;
        string[] parts = csv.Split(',');
        for (int i = 0; i < parts.Length; i++)
        {
            string t = parts[i].Trim();
            if (t.Length > 0) set.Add(t);
        }
        return set;
    }

    public void ClearSpawned()
    {
        for (int i = 0; i < m_spawned.Count; i++)
        {
            SpawnedAccessory s = m_spawned[i];
            if (s.Root != null) UnityEngine.Object.Destroy(s.Root);
            for (int m = 0; m < s.OwnedMeshes.Count; m++)
                if (s.OwnedMeshes[m] != null) UnityEngine.Object.Destroy(s.OwnedMeshes[m]);
            for (int mat = 0; mat < s.OwnedMaterials.Count; mat++)
                if (s.OwnedMaterials[mat] != null) UnityEngine.Object.Destroy(s.OwnedMaterials[mat]);
            if (s.OwnedTexture != null) UnityEngine.Object.Destroy(s.OwnedTexture);
        }
        m_spawned.Clear();
    }

    public void Dispose()
    {
        ClearSpawned();
    }
}
