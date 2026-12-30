using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Steamworks;
using UnityEngine;
using Debug = UnityEngine.Debug;

internal enum SkinKind
{
    TextureOverride = 0,
    SkinnedModel = 1,
    StaticModel = 2,
    PlayableCharacterClone = 3
}

internal enum SkinCompatStatus
{
    Unknown = 0,
    Compatible = 1,
    CrossCharacterCompatible = 2,
    StaticMode = 3,
    Incompatible = 4
}

internal sealed class SkinCatalogEntry
{
    public string Id;
    public string DisplayName;
    public string FolderPath;
    public string TargetCharacter; // "Any", "Ruby", "Weiss", "Blake", "Yang", "Jaune", "Nora", "Pyrrha", "Ren"
    public SkinKind Kind;
    public bool HideWeaponDefault;
    public bool HasExplicitHideWeapon;
    public string ModWeaponFor;      // so esta personagem usa a arma da skin; as outras ficam com a propria
    public bool HasModWeaponVariant; // true se existir model_no_weapon.obj na pasta da skin
    public string Author;
    public string Notes;
    public string ThemeTag = "";
    public bool HasAuraColor;
    public Color AuraColor = new Color(0.45f, 0.85f, 1.0f, 1.0f);
    public bool HasExplicitAuraTransform;
    public bool AuraTransformDefault = true;
    public float AuraGlowDefault = -1f;
    public Texture2D Thumbnail;
    public SkinCompatStatus LastCompat = SkinCompatStatus.Unknown;
    public string LastCompatNote = "";
}

internal sealed partial class SkinManager
{
    public static readonly string[] KnownCharacters =
    {
        "Ruby", "Weiss", "Blake", "Yang", "Jaune", "Nora", "Pyrrha", "Ren"
    };

    static readonly string[] EssentialHumanoidSlots =
    {
        "pelvis", "spine", "spine1", "neck", "head",
        "l clavicle", "l upperarm", "l forearm", "l hand",
        "r clavicle", "r upperarm", "r forearm", "r hand",
        "l thigh", "l calf", "l foot",
        "r thigh", "r calf", "r foot"
    };

    public readonly List<string> AvailableSkins = new List<string>();
    public readonly List<SkinCatalogEntry> Catalog = new List<SkinCatalogEntry>();
    public string SkinsDir { get; private set; }
    public string LastStatus = "Nenhuma skin carregada.";
    public string LastDiagnostics = "";
    public string LastMeshStats = "";
    public string CurrentCharacterKey { get; private set; }

    // Opcoes globais / por personagem sincronizaveis com Config.cs / Menu.cs
    public bool HideOriginalWeapon = false;
    public bool HideModWeapon = false; // Quando true e existir model_no_weapon.obj, usa a malha sem a arma embutida da skin
    public bool UsePerCharacterSelection = false;
    public string FilterCharacter = "All"; // "All", "Current", ou nome de KnownCharacters
    public float CrossfadeDuration = 0.45f; // 0 = troca seca, >0 = crossfade suave com pulso de aura
    readonly Dictionary<string, string> perCharacterSkin = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public const string PlayableSkinPrefix = "@Char:";

    // ---- Cache Global Zero-Travada (compartilhado entre instancias local/parceiros/chaos sem reler disco!) ----
    sealed class PrewarmedSkinPackage
    {
        public string SkinId;
        public string FolderPath;
        public SkinKind Kind;
        public List<ObjSubmeshData> Parts;
        public Mesh[] SharedStaticMeshes; // usado quando Kind == StaticModel
        public string[] BoneNames;
        public int[] ParentIdx;
        public Vector3[] HeadPos;
        public Dictionary<string, Texture2D> TexByName;
        public List<Texture2D> OwnedTextures;
        public Texture2D FallbackMain;
        public Texture2D FallbackNormal;
        public Texture2D FallbackEmission;
        public Color? Tint;
        public string MeshStats;
        public long EstimatedBytes;
        public int LastUsedTick;
        public SkinPackageFile.MaterialDef[] FwmMaterials; // so em pacote .fwm
        public Texture2D[] FwmTextures;
    }

    internal sealed class PlayableCloneTemplate
    {
        public string CharKey;
        public string DisplayName;
        public Mesh BodyMesh;
        public Material[] SharedMaterials;
        public string[] BoneNames;
        public int[] ParentIdx;
        public Vector3[] HeadPos; // Posicoes de descanso dos ossos no espaco local da raiz do prefab
        public Matrix4x4 MeshToRoot = Matrix4x4.identity;
    }

    static readonly Dictionary<string, PrewarmedSkinPackage> s_prewarmedCache = new Dictionary<string, PrewarmedSkinPackage>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, PlayableCloneTemplate> s_playableCache = new Dictionary<string, PlayableCloneTemplate>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, string> s_hashCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    static int s_prewarmTick;
    // Pacotes vestidos agora (jogador, parceiros, modo Chaos): as texturas sao as do cache, entao
    // liberar um deles deixava o modelo branco ou sem malha no meio da partida.
    static readonly Dictionary<string, int> s_packagesInUse = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    static int s_cacheGeneration;
    string heldPackage;
    int heldGeneration;

    void HoldPackage(string key)
    {
        ReleaseHeldPackage();
        heldPackage = key;
        heldGeneration = s_cacheGeneration;
        int n;
        s_packagesInUse.TryGetValue(key, out n);
        s_packagesInUse[key] = n + 1;
    }

    void ReleaseHeldPackage()
    {
        if (heldPackage == null) return;
        int n;
        if (s_packagesInUse.TryGetValue(heldPackage, out n))
        {
            if (n > 1) s_packagesInUse[heldPackage] = n - 1;
            else s_packagesInUse.Remove(heldPackage);
        }
        heldPackage = null;
    }

    /// <summary>O cache foi recarregado do disco: o que esta vestido aponta para texturas ja destruidas.</summary>
    public bool IsStale { get { return isApplied && heldPackage != null && heldGeneration != s_cacheGeneration; } }
    static long PrewarmSoftBudgetBytes { get { return IntPtr.Size == 8 ? (1024L * 1024L * 1024L) : (256L * 1024L * 1024L); } }
    static int PrewarmMaxEntries { get { return IntPtr.Size == 8 ? 24 : 8; } }
    static bool s_playableScanned;

    sealed class CrossfadeGhostState
    {
        public GameObject OutgoingRoot;
        public Material OutgoingMat;
        public ProxyBoneRig OutgoingRig;
        public Material IncomingOverlayMat;
        public readonly List<Renderer> IncomingRenderers = new List<Renderer>(4);
        public readonly List<Material[]> IncomingRealMats = new List<Material[]>(4);
        public readonly List<Material[]> IncomingBlendMats = new List<Material[]>(4);
        public float StartTime;
        public float Duration;
        public Color AuraColor;
        public bool Active;
    }

    sealed class MaterialStateBackup
    {
        public Material Target;
        public Texture MainTex;
        public bool HasMainTex;
        public Texture BumpMap;
        public bool HasBumpMap;
        public Texture EmissionMap;
        public bool HasEmissionMap;
        public Color Color;
        public bool HasColor;
        public string[] Keywords;
    }

    sealed class RendererStateBackup
    {
        public Renderer Target;
        public bool WasEnabled;
        public bool HadOffscreenFlag;
        public bool WasUpdateWhenOffscreen;
        public Material[] OriginalSharedMaterials;
    }

    sealed class AnimatorStateBackup
    {
        public Animator Target;
        public AnimatorCullingMode PreviousCulling;
    }

    sealed class LegacyAnimStateBackup
    {
        public Animation Target;
        public AnimationCullingType PreviousCulling;
    }

    sealed class ProxyBoneRig
    {
        public Transform PlayerTf;
        public PlayerCharacter CachedOwner;
        public bool OwnerResolved;
        public Transform[] ProxyBones;
        public Transform[] SourceBones;
        public string[] BoneNames;
        public int[] ParentIdx;
        public Vector3[] HeadPos;
        public Vector3[] CharRestPos;
        public Quaternion[] CharRestRot;
        public Quaternion[] QPoseFix;
        public Vector3 LastActorWorldPos;
        public bool HasLastActorPos;
        public Animation LegacyAnim;
        public AnimationState[] CachedStates;
        public int[] CachedStateKinds;
        public FarewellMotion Motion;
        public int DetectedAnimState;
        public float AnimSyncPhase = -1f;
    }

    sealed class ObjSubmeshData
    {
        public string MaterialName;
        public Vector3[] Vertices;
        public Vector3[] Normals;
        public Vector2[] UVs;
        public BoneWeight[] BoneWeights;
        public int[] Triangles;
        public Vector4[] Tangents;   // so em pacote .fwm com normal map
        public int FwmMaterial = -1;
    }

    sealed class ValidatedObjPlan
    {
        public SkinKind Kind;
        public List<ObjSubmeshData> Parts;
        public Mesh[] SharedStaticMeshes;
        public PlayableCloneTemplate PlayableTpl;
        public string[] BoneNames;
        public int[] ParentIdx;
        public Vector3[] HeadPos;
        public Transform[] MatchedSourceBones;
        public int[] MatchedSmrIndices;
        public SkinnedMeshRenderer BodySmr;
        public List<Renderer> BodyRenderers;
        public List<Renderer> WeaponRenderers;
        public int MatchedCount;
        public int TotalBones;
        public int EssentialMatched;
        public int EssentialRequired;
        public string MeshStats;
        public string Diagnostics;
        public SkinPackageFile.MaterialDef[] FwmMaterials;
        public Texture2D[] FwmTextures;
    }

    struct DedupKey : IEquatable<DedupKey>
    {
        public int PosIdx;
        public int UQ, VQ;
        public int NX, NY, NZ;

        public bool Equals(DedupKey other)
        {
            return PosIdx == other.PosIdx &&
                   UQ == other.UQ && VQ == other.VQ &&
                   NX == other.NX && NY == other.NY && NZ == other.NZ;
        }

        public override bool Equals(object obj)
        {
            return obj is DedupKey && Equals((DedupKey)obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int h = PosIdx;
                h = (h * 397) ^ UQ;
                h = (h * 397) ^ VQ;
                h = (h * 397) ^ NX;
                h = (h * 397) ^ NY;
                h = (h * 397) ^ NZ;
                return h;
            }
        }
    }

    readonly Dictionary<string, SkinCatalogEntry> catalogById = new Dictionary<string, SkinCatalogEntry>(StringComparer.OrdinalIgnoreCase);
    readonly List<Texture2D> catalogThumbnails = new List<Texture2D>();
    readonly List<SkinCatalogEntry> filteredCatalogCache = new List<SkinCatalogEntry>();
    int catalogRevision;
    int cachedFilterRevision = -1;
    string cachedFilterKey = null;
    string cachedFilterCharKey = null;
    int cachedCompatPlayerId = -1;
    int cachedCompatRevision = -1;

    // Estado ativo da skin aplicada (restaurado integralmente no Restore)
    readonly List<RendererStateBackup> rendererBackups = new List<RendererStateBackup>();
    readonly List<Renderer> hiddenRenderers = new List<Renderer>();
    readonly List<AnimatorStateBackup> animatorBackups = new List<AnimatorStateBackup>();
    readonly List<LegacyAnimStateBackup> legacyAnimBackups = new List<LegacyAnimStateBackup>();
    readonly Dictionary<Material, MaterialStateBackup> materialBackups = new Dictionary<Material, MaterialStateBackup>();
    readonly List<Renderer> textureOverriddenRenderers = new List<Renderer>();
    readonly Dictionary<Renderer, Material[]> lastSeenSharedMats = new Dictionary<Renderer, Material[]>();

    readonly List<Texture2D> loadedTextures = new List<Texture2D>();
    readonly List<GameObject> spawnedObjects = new List<GameObject>();
    readonly List<Mesh> loadedMeshes = new List<Mesh>();
    readonly List<Material> spawnedMaterials = new List<Material>();

    ProxyBoneRig activeRig;
    Component trackedActor; // PlayerCharacter ou BaseEntity/GrimmCharacter (modo Chaos)
    readonly CrossfadeGhostState crossfade = new CrossfadeGhostState();
    static Shader s_crossfadeShader;
    static readonly int PropTintColor = Shader.PropertyToID("_TintColor");
    static readonly int PropColor = Shader.PropertyToID("_Color");
    static readonly int PropEmissionColor = Shader.PropertyToID("_EmissionColor");
    static readonly int PropRimColor = Shader.PropertyToID("_RimColor");

    struct AuraReactiveMaterialSlot
    {
        public Material Mat;
        public bool HasEmissionProp;
        public bool HasRimProp;
        public bool HadEmissionKeyword;
        public Color BaseEmission;
        public Color BaseRim;
    }
    readonly List<AuraReactiveMaterialSlot> auraReactiveMats = new List<AuraReactiveMaterialSlot>(6);
    Color lastAppliedAuraEmission = new Color(-1f, -1f, -1f, -1f);
    float lastAppliedAuraRim = -1f;

    public bool IsCrossfading { get { return crossfade.Active; } }

    // Seta cor de aura sem lookup de string por quadro (antes: 2 HasProperty(string) + SetColor(string) por material/quadro)
    static void SetAuraColor(Material m, Color c)
    {
        if (m.HasProperty(PropTintColor)) m.SetColor(PropTintColor, c);
        if (m.HasProperty(PropColor)) m.SetColor(PropColor, c);
    }
    Dictionary<string, Texture2D> activeTexMap;
    Texture2D activeFallbackMain;
    Texture2D activeFallbackNormal;
    Texture2D activeFallbackEmission;
    Color? activeTint;
    bool activeIsTextureSkin;

    string appliedSkin;
    int appliedPlayerId;
    bool appliedHideWeapon;
    bool appliedHideModWeapon;
    bool isApplied;
    string failedSkinKey;

    public int AppliedVersion { get; private set; }
    public bool IsApplied { get { return isApplied; } }
    public string AppliedSkin { get { return appliedSkin; } }

    public int AppliedRevision { get { return AppliedVersion; } }

    /// <summary>
    /// Atualiza imediatamente a miniatura (preview.png) da skin no catálogo sem recarregar a malha 3D.
    /// </summary>
    public bool ReloadEntryThumbnail(string skinId)
    {
        SkinCatalogEntry entry = GetEntry(skinId);
        if (entry == null || string.IsNullOrEmpty(entry.FolderPath) || !Directory.Exists(entry.FolderPath))
            return false;

        string thumbPath = FindFirstFile(entry.FolderPath, "preview.png", "thumb.png", "thumbnail.png", "icon.png", "skin.png", "main.png", "diffuse.png");
        if (thumbPath == null) return false;

        Texture2D newThumb = LoadThumbnail(thumbPath, 96);
        if (newThumb == null) return false;

        if (entry.Thumbnail != null)
        {
            catalogThumbnails.Remove(entry.Thumbnail);
            UnityEngine.Object.Destroy(entry.Thumbnail);
        }
        entry.Thumbnail = newThumb;
        catalogThumbnails.Add(newThumb);
        return true;
    }

    public bool HasCustomPreviewFile(string skinId)
    {
        SkinCatalogEntry entry = GetEntry(skinId);
        if (entry == null || string.IsNullOrEmpty(entry.FolderPath)) return false;
        return File.Exists(Path.Combine(entry.FolderPath, "preview.png"));
    }

    public string GetSkinFolderPath(string skinId)
    {
        SkinCatalogEntry entry = GetEntry(skinId);
        if (entry != null && !string.IsNullOrEmpty(entry.FolderPath))
            return entry.FolderPath;
        if (!string.IsNullOrEmpty(SkinsDir) && !string.IsNullOrEmpty(skinId))
            return Path.Combine(SkinsDir, skinId);
        return null;
    }

    bool sharesCatalog;

    public void Initialize(string baseDirectory)
    {
        sharesCatalog = false;
        SkinsDir = Path.Combine(baseDirectory, "Skins");
        try
        {
            if (!Directory.Exists(SkinsDir))
                Directory.CreateDirectory(SkinsDir);
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Luz/Skins] Falha ao criar pasta Skins: " + ex.Message);
        }
        RefreshList();
    }

    public void InitializeShared(SkinManager master)
    {
        if (master == null) return;
        sharesCatalog = true;
        SkinsDir = master.SkinsDir;
        AvailableSkins.Clear();
        Catalog.Clear();
        catalogById.Clear();
        for (int i = 0; i < master.AvailableSkins.Count; i++)
            AvailableSkins.Add(master.AvailableSkins[i]);
        for (int i = 0; i < master.Catalog.Count; i++)
        {
            SkinCatalogEntry e = master.Catalog[i];
            if (e == null) continue;
            Catalog.Add(e);
            if (!string.IsNullOrEmpty(e.Id))
                catalogById[e.Id] = e;
        }
        catalogRevision = master.catalogRevision;
        cachedFilterRevision = -1;
        cachedCompatRevision = -1;
    }

    public void RefreshList()
    {
        AvailableSkins.Clear();
        Catalog.Clear();
        catalogById.Clear();
        ClearThumbnails();
        catalogRevision++;
        cachedFilterRevision = -1;
        cachedCompatRevision = -1;

        if (string.IsNullOrEmpty(SkinsDir) || !Directory.Exists(SkinsDir)) return;

        try
        {
            string[] dirs = Directory.GetDirectories(SkinsDir);
            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < dirs.Length; i++)
            {
                string dir = dirs[i];
                string id = Path.GetFileName(dir);
                if (string.IsNullOrEmpty(id) || id.StartsWith("_")) continue;

                AvailableSkins.Add(id);
                SkinCatalogEntry entry = BuildCatalogEntry(id, dir);
                Catalog.Add(entry);
                catalogById[id] = entry;
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Luz/Skins] Erro ao listar skins: " + ex.Message);
        }
        s_hashCache.Clear();
        failedSkinKey = null;
        if (SkinThemesManager.ActiveInstance != null)
            SkinThemesManager.ActiveInstance.SyncWithCatalog(this);
    }

    void ClearThumbnails()
    {
        for (int i = 0; i < catalogThumbnails.Count; i++)
        {
            if (catalogThumbnails[i] != null)
                UnityEngine.Object.Destroy(catalogThumbnails[i]);
        }
        catalogThumbnails.Clear();
    }

    SkinCatalogEntry BuildCatalogEntry(string id, string folder)
    {
        var entry = new SkinCatalogEntry
        {
            Id = id,
            DisplayName = id.Replace('_', ' '),
            FolderPath = folder,
            TargetCharacter = "Any",
            Kind = SkinKind.TextureOverride,
            HideWeaponDefault = false
        };

        string objPath = Path.Combine(folder, "model.obj");
        string noWepObjPath = Path.Combine(folder, "model_no_weapon.obj");
        string weightsPath = Path.Combine(folder, "weights.txt");
        string bonesPath = Path.Combine(folder, "bones.txt");
        bool hasObj = File.Exists(objPath);
        bool hasWeights = File.Exists(weightsPath) && File.Exists(bonesPath);

        entry.HasModWeaponVariant = File.Exists(noWepObjPath);
        if (hasObj)
            entry.Kind = hasWeights ? SkinKind.SkinnedModel : SkinKind.StaticModel;
        SkinPackageFile fwm = TryReadFwmHeader(folder);
        if (fwm != null)
        {
            hasObj = true;
            hasWeights = false; // o personagem do pacote vem do skin.ini
            entry.Kind = fwm.Skinned ? SkinKind.SkinnedModel : SkinKind.StaticModel;
            entry.HasModWeaponVariant = File.Exists(FwmPath(folder, true));
        }

        // Inferencia inicial pelo nome da pasta ou header de weights.txt
        for (int i = 0; i < KnownCharacters.Length; i++)
        {
            string kc = KnownCharacters[i];
            if (id.StartsWith(kc + "_", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(id, kc, StringComparison.OrdinalIgnoreCase))
            {
                entry.TargetCharacter = kc;
                break;
            }
        }
        if (entry.TargetCharacter == "Any" && hasWeights)
        {
            try
            {
                using (var sr = new StreamReader(weightsPath))
                {
                    string first = sr.ReadLine();
                    if (first != null && first.StartsWith("BONES:"))
                    {
                        for (int i = 0; i < KnownCharacters.Length; i++)
                        {
                            if (first.IndexOf(KnownCharacters[i] + " ", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                entry.TargetCharacter = KnownCharacters[i];
                                break;
                            }
                        }
                        if (entry.TargetCharacter == "Any" && first.IndexOf("Bip001", StringComparison.OrdinalIgnoreCase) >= 0)
                            entry.TargetCharacter = "Ruby";
                    }
                }
            }
            catch { }
        }

        // Manifesto opcional skin.ini (ou manifest.txt)
        string iniPath = Path.Combine(folder, "skin.ini");
        if (!File.Exists(iniPath)) iniPath = Path.Combine(folder, "manifest.txt");
        if (File.Exists(iniPath))
            ParseSkinManifest(iniPath, entry, hasObj);

        // Miniatura leve (prioriza preview/thumb/icon, fallback para skin.png reduzida)
        string thumbPath = FindFirstFile(folder, "preview.png", "thumb.png", "thumbnail.png", "icon.png", "skin.png", "main.png", "diffuse.png");
        if (thumbPath == null)
        {
            string[] pngs = Directory.GetFiles(folder, "*.png");
            if (pngs.Length > 0) thumbPath = pngs[0];
        }
        if (thumbPath != null)
        {
            Texture2D thumb = LoadThumbnail(thumbPath, 96);
            if (thumb != null)
            {
                entry.Thumbnail = thumb;
                catalogThumbnails.Add(thumb);
            }
        }

        return entry;
    }

    static void ParseSkinManifest(string path, SkinCatalogEntry entry, bool hasObj)
    {
        try
        {
            string[] lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i].Trim();
                if (raw.Length == 0 || raw[0] == '#' || raw[0] == ';') continue;
                int eq = raw.IndexOf('=');
                if (eq <= 0) continue;
                string k = raw.Substring(0, eq).Trim().ToLowerInvariant();
                string v = raw.Substring(eq + 1).Trim();
                bool b;
                switch (k)
                {
                    case "name":
                    case "title":
                        if (v.Length > 0) entry.DisplayName = v;
                        break;
                    case "character":
                    case "target":
                        entry.TargetCharacter = NormalizeCharacterFilter(v);
                        break;
                    case "mode":
                    case "type":
                        if (hasObj && (v.Equals("static", StringComparison.OrdinalIgnoreCase) || v.Equals("rigid", StringComparison.OrdinalIgnoreCase)))
                            entry.Kind = SkinKind.StaticModel;
                        else if (hasObj && v.Equals("skinned", StringComparison.OrdinalIgnoreCase))
                            entry.Kind = SkinKind.SkinnedModel;
                        break;
                    case "hideweapon":
                    case "hide_weapon":
                        if (bool.TryParse(v, out b))
                        {
                            entry.HideWeaponDefault = b;
                            entry.HasExplicitHideWeapon = true;
                        }
                        break;
                    case "modweapon":
                    case "mod_weapon":
                        entry.ModWeaponFor = NormalizeCharacterFilter(v);
                        break;
                    case "author":
                        entry.Author = v;
                        break;
                    case "notes":
                    case "description":
                        entry.Notes = v;
                        break;
                    case "theme":
                    case "category":
                        entry.ThemeTag = v;
                        break;
                    case "auracolor":
                    case "aura_color":
                    case "trailcolor":
                        Color parsedAura;
                        if (SkinThemesManager.TryParseColorValue(v, out parsedAura))
                        {
                            entry.AuraColor = parsedAura;
                            entry.HasAuraColor = true;
                        }
                        break;
                    case "auratransform":
                    case "aura_transform":
                        if (bool.TryParse(v, out b))
                        {
                            entry.AuraTransformDefault = b;
                            entry.HasExplicitAuraTransform = true;
                        }
                        break;
                    case "auraglow":
                    case "aura_glow":
                        float glowVal;
                        if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out glowVal))
                            entry.AuraGlowDefault = glowVal;
                        break;
                }
            }
        }
        catch { }
    }

    static string NormalizeCharacterFilter(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "Any";
        if (raw.Equals("any", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("all", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("*", StringComparison.OrdinalIgnoreCase))
            return "Any";
        for (int i = 0; i < KnownCharacters.Length; i++)
        {
            if (raw.IndexOf(KnownCharacters[i], StringComparison.OrdinalIgnoreCase) >= 0)
                return KnownCharacters[i];
        }
        return raw;
    }

    // ---- Contrato para Menu.cs / Config.cs / Luz.cs ----

    public SkinCatalogEntry GetEntry(string skinId)
    {
        if (string.IsNullOrEmpty(skinId)) return null;
        SkinCatalogEntry e;
        return catalogById.TryGetValue(skinId, out e) ? e : null;
    }

    public List<SkinCatalogEntry> GetFilteredCatalog(string filter, PlayerCharacter currentPlayer = null)
    {
        string charKey = currentPlayer ? DetectCharacterKey(currentPlayer) : CurrentCharacterKey;
        string eff = string.IsNullOrEmpty(filter) ? FilterCharacter : filter;
        int playerId = currentPlayer != null ? currentPlayer.GetInstanceID() : 0;

        bool needCompat = (currentPlayer != null) &&
            (cachedCompatRevision != catalogRevision || cachedCompatPlayerId != playerId);
        if (needCompat)
        {
            for (int i = 0; i < Catalog.Count; i++)
            {
                SkinCatalogEntry e = Catalog[i];
                EvaluateCompatibility(e, currentPlayer, out e.LastCompat, out e.LastCompatNote);
            }
            cachedCompatRevision = catalogRevision;
            cachedCompatPlayerId = playerId;
        }

        if (cachedFilterRevision == catalogRevision &&
            string.Equals(cachedFilterKey, eff, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(cachedFilterCharKey, charKey, StringComparison.OrdinalIgnoreCase))
        {
            return filteredCatalogCache;
        }

        filteredCatalogCache.Clear();
        for (int i = 0; i < Catalog.Count; i++)
        {
            SkinCatalogEntry e = Catalog[i];
            if (string.IsNullOrEmpty(eff) || eff.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                filteredCatalogCache.Add(e);
                continue;
            }

            string targetChar = eff.Equals("Current", StringComparison.OrdinalIgnoreCase) ? charKey : eff;
            if (string.IsNullOrEmpty(targetChar))
            {
                filteredCatalogCache.Add(e);
                continue;
            }

            // Mostra skins da personagem filtrada, skins universais ("Any") e modelos rigged humanoides (retargeting cruzado)
            bool matchTarget = string.Equals(e.TargetCharacter, "Any", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(e.TargetCharacter, targetChar, StringComparison.OrdinalIgnoreCase) ||
                               e.Kind == SkinKind.SkinnedModel;
            if (matchTarget)
                filteredCatalogCache.Add(e);
        }

        cachedFilterRevision = catalogRevision;
        cachedFilterKey = eff;
        cachedFilterCharKey = charKey;
        return filteredCatalogCache;
    }

    public SkinCompatStatus EvaluateCompatibility(string skinId, PlayerCharacter player, out string reason)
    {
        reason = "";
        SkinCatalogEntry entry = GetEntry(skinId);
        if (entry == null)
        {
            reason = "Skin não encontrada.";
            return SkinCompatStatus.Incompatible;
        }
        SkinCompatStatus st;
        EvaluateCompatibility(entry, player, out st, out reason);
        entry.LastCompat = st;
        entry.LastCompatNote = reason;
        return st;
    }

    void EvaluateCompatibility(SkinCatalogEntry entry, PlayerCharacter player, out SkinCompatStatus status, out string note)
    {
        if (entry == null)
        {
            status = SkinCompatStatus.Incompatible;
            note = "Entrada inválida.";
            return;
        }

        string pChar = player ? DetectCharacterKey(player) : CurrentCharacterKey;
        if (entry.Kind == SkinKind.StaticModel)
        {
            string bonesPath = Path.Combine(entry.FolderPath, "bones.txt");
            string weightsPath = Path.Combine(entry.FolderPath, "weights.txt");
            bool partialRig = File.Exists(bonesPath) ^ File.Exists(weightsPath);
            if (partialRig)
            {
                status = SkinCompatStatus.Incompatible;
                note = "Rig incompleto (falta weights.txt ou bones.txt); defina mode=static em skin.ini para objeto rígido.";
                return;
            }
            status = SkinCompatStatus.StaticMode;
            note = "Modo estático explícito (objeto rígido sem deformação de ossos).";
            return;
        }

        if (entry.Kind == SkinKind.TextureOverride)
        {
            if (string.IsNullOrEmpty(pChar) || string.Equals(entry.TargetCharacter, "Any", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(entry.TargetCharacter, pChar, StringComparison.OrdinalIgnoreCase))
            {
                status = SkinCompatStatus.Compatible;
                note = string.Equals(entry.TargetCharacter, "Any", StringComparison.OrdinalIgnoreCase)
                    ? "Textura universal"
                    : "Textura para " + entry.TargetCharacter;
            }
            else
            {
                status = SkinCompatStatus.CrossCharacterCompatible;
                note = "Textura feita para " + entry.TargetCharacter + " (UV pode divergir em " + pChar + ")";
            }
            return;
        }

        // SkinnedModel: confere ossos reais se player estiver presente
        if (!player)
        {
            status = string.Equals(entry.TargetCharacter, "Any", StringComparison.OrdinalIgnoreCase)
                ? SkinCompatStatus.Compatible
                : SkinCompatStatus.Compatible;
            note = string.Equals(entry.TargetCharacter, "Any", StringComparison.OrdinalIgnoreCase)
                ? "Modelo 3D rigged (universal)"
                : "Modelo 3D rigged (base " + entry.TargetCharacter + ", compatível com os 8 personagens)";
            return;
        }

        string[] boneNames;
        SkinPackageFile fwm = TryReadFwmHeader(entry.FolderPath);
        if (fwm != null)
            boneNames = fwm.BoneNames;
        else if (!TryReadWeightsHeader(Path.Combine(entry.FolderPath, "weights.txt"), out boneNames) || boneNames == null || boneNames.Length < 2)
        {
            status = SkinCompatStatus.Incompatible;
            note = "weights.txt ausente ou com menos de 2 ossos.";
            return;
        }

        List<Renderer> bodyR, weaponR;
        SkinnedMeshRenderer bodySmr = ClassifyCharacterRenderers(player, out bodyR, out weaponR);
        Transform[] smrBones = bodySmr != null ? bodySmr.bones : null;
        Transform[] allTf = player.GetComponentsInChildren<Transform>(true);

        int matched = 0;
        int missingEssential = 0;
        for (int i = 0; i < boneNames.Length; i++)
        {
            int idx;
            string err;
            Transform found = ResolveCharacterBone(boneNames[i], smrBones, allTf, out idx, out err);
            if (found != null) matched++;
            else if (CanonicalHumanoidSlot(boneNames[i]) != null) missingEssential++;
        }

        if (matched < 2 || missingEssential > 0)
        {
            status = SkinCompatStatus.Incompatible;
            note = "Incompatível com " + pChar + " (ossos " + matched + "/" + boneNames.Length + ", essenciais faltando: " + missingEssential + ").";
            return;
        }

        if (!string.Equals(entry.TargetCharacter, "Any", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(entry.TargetCharacter, pChar, StringComparison.OrdinalIgnoreCase))
        {
            status = SkinCompatStatus.CrossCharacterCompatible;
            note = "Retargeting ativo (" + entry.TargetCharacter + " -> " + pChar + ", ossos " + matched + "/" + boneNames.Length + ").";
            return;
        }

        status = SkinCompatStatus.Compatible;
        note = "Compatível com " + pChar + " (ossos " + matched + "/" + boneNames.Length + ").";
    }

    public void LoadPerCharacterBindings(string serialized)
    {
        perCharacterSkin.Clear();
        if (string.IsNullOrEmpty(serialized)) return;
        string[] pairs = serialized.Split(new[] { ';', '|' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < pairs.Length; i++)
        {
            int colon = pairs[i].IndexOf(':');
            if (colon <= 0) continue;
            string c = pairs[i].Substring(0, colon).Trim();
            string s = pairs[i].Substring(colon + 1).Trim();
            if (c.Length > 0 && s.Length > 0)
                perCharacterSkin[c] = s;
        }
    }

    public string SavePerCharacterBindings()
    {
        if (perCharacterSkin.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (var kv in perCharacterSkin)
        {
            if (string.IsNullOrEmpty(kv.Key) || string.IsNullOrEmpty(kv.Value)) continue;
            if (sb.Length > 0) sb.Append(';');
            sb.Append(kv.Key).Append(':').Append(kv.Value);
        }
        return sb.ToString();
    }

    public string GetSkinForCharacter(string charKey)
    {
        if (string.IsNullOrEmpty(charKey)) return "";
        string s;
        return perCharacterSkin.TryGetValue(charKey, out s) ? s : "";
    }

    public void SetSkinForCharacter(string charKey, string skinId)
    {
        if (string.IsNullOrEmpty(charKey)) return;
        if (string.IsNullOrEmpty(skinId)) perCharacterSkin.Remove(charKey);
        else perCharacterSkin[charKey] = skinId;
    }

    public string PickRandomCompatibleSkin(PlayerCharacter local, string currentSkinId)
    {
        if (Catalog.Count == 0) RefreshList();
        if (Catalog.Count == 0) return "";

        var compatible = new List<string>(Catalog.Count);
        var different = new List<string>(Catalog.Count);
        string pChar = local ? DetectCharacterKey(local) : CurrentCharacterKey;

        for (int i = 0; i < Catalog.Count; i++)
        {
            SkinCatalogEntry e = Catalog[i];
            if (e == null || string.IsNullOrEmpty(e.Id)) continue;

            SkinCompatStatus st;
            string note;
            EvaluateCompatibility(e, local, out st, out note);
            e.LastCompat = st;
            e.LastCompatNote = note;

            if (st == SkinCompatStatus.Incompatible) continue;

            // Para skins apenas de textura feitas para outra personagem especifica, evita sortear UV errada
            if (e.Kind == SkinKind.TextureOverride &&
                !string.IsNullOrEmpty(pChar) &&
                !string.Equals(e.TargetCharacter, "Any", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(e.TargetCharacter, pChar, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            compatible.Add(e.Id);
            if (!string.Equals(e.Id, currentSkinId, StringComparison.OrdinalIgnoreCase))
                different.Add(e.Id);
        }

        if (compatible.Count == 0) return "";
        List<string> pool = different.Count > 0 ? different : compatible;
        int pick = UnityEngine.Random.Range(0, pool.Count);
        return pool[Mathf.Clamp(pick, 0, pool.Count - 1)];
    }

    public static string DetectCharacterKey(PlayerCharacter player)
    {
        if (!player) return "";
        string pname = player.name ?? "";
        string defName = player.PlayableCharacterDefinition != null ? player.PlayableCharacterDefinition.name : null;

        // Sem concatenacao: busca nos dois nomes separadamente (chamado varias vezes por segundo)
        for (int i = 0; i < KnownCharacters.Length; i++)
        {
            string k = KnownCharacters[i];
            if (pname.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0 ||
                (!string.IsNullOrEmpty(defName) && defName.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0))
                return k;
        }
        return CleanName(player.name);
    }

    public static string DetectActorKey(Component actor)
    {
        if (!actor) return "";
        var pc = actor as PlayerCharacter;
        if (pc != null) return DetectCharacterKey(pc);
        return CleanName(actor.name);
    }

    // ---- Hash Curto de Integridade (4 Jogadores) & Pre-Cache Zero-Travada ----

    public string ComputeSkinShortHash(string skinId)
    {
        if (string.IsNullOrEmpty(skinId)) return "";
        if (skinId.StartsWith(PlayableSkinPrefix, StringComparison.OrdinalIgnoreCase))
            return "BUILTIN";

        string cached;
        if (s_hashCache.TryGetValue(skinId, out cached))
            return cached;

        string folder = GetSkinFolderPath(skinId);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            return "";

        try
        {
            // Skin do importador: vale o codigo do arquivo original, igual nos dois PCs mesmo com outra
            // qualidade de textura ou outro anims.ini
            SkinPackageFile fwm = TryReadFwmHeader(folder);
            if (fwm != null && fwm.SyncId.Length >= 8)
            {
                string sync = fwm.SyncId.Substring(0, 8).ToUpperInvariant();
                s_hashCache[skinId] = sync;
                return sync;
            }

            // FNV-1a 32-bit ultra-rapido sobre metadados + amostras dos arquivos essenciais (model.obj, weights.txt, bones.txt, skin.ini, *.png)
            uint h = 2166136261u;
            string[] files = Directory.GetFiles(folder);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            byte[] buf = new byte[4096];

            for (int i = 0; i < files.Length; i++)
            {
                string fn = Path.GetFileName(files[i]);
                if (string.IsNullOrEmpty(fn)) continue;
                string ext = Path.GetExtension(fn).ToLowerInvariant();
                if (ext != ".obj" && ext != ".txt" && ext != ".ini" && ext != ".png") continue;
                if (fn.Equals("preview.png", StringComparison.OrdinalIgnoreCase) ||
                    fn.Equals("report.json", StringComparison.OrdinalIgnoreCase))
                    continue;

                string lowName = fn.ToLowerInvariant();
                for (int c = 0; c < lowName.Length; c++)
                    h = (h ^ lowName[c]) * 16777619u;

                var fi = new FileInfo(files[i]);
                long len = fi.Length;
                h = (h ^ (uint)(len & 0xFFFFFFFF)) * 16777619u;

                using (var fs = new FileStream(files[i], FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    int r1 = fs.Read(buf, 0, buf.Length);
                    for (int b = 0; b < r1; b++)
                        h = (h ^ buf[b]) * 16777619u;

                    if (len > 8192)
                    {
                        fs.Seek(len / 2, SeekOrigin.Begin);
                        int r2 = fs.Read(buf, 0, buf.Length);
                        for (int b = 0; b < r2; b++)
                            h = (h ^ buf[b]) * 16777619u;
                    }
                }
            }

            string hex = h.ToString("X8", CultureInfo.InvariantCulture);
            s_hashCache[skinId] = hex;
            return hex;
        }
        catch
        {
            return "ERR00000";
        }
    }

    public string BuildCatalogHashManifest()
    {
        if (Catalog.Count == 0) return "";
        // Manifesto cacheado: so remonta quando o catalogo muda (antes: StringBuilder a cada 5s)
        if (cachedManifest != null && cachedManifestCount == Catalog.Count && ReferenceEquals(cachedManifestFirst, Catalog[0]))
            return cachedManifest;
        var sb = new StringBuilder(Catalog.Count * 24);
        for (int i = 0; i < Catalog.Count; i++)
        {
            string id = Catalog[i].Id;
            if (string.IsNullOrEmpty(id)) continue;
            string sh = ComputeSkinShortHash(id);
            if (string.IsNullOrEmpty(sh)) continue;
            if (sb.Length > 0) sb.Append(';');
            sb.Append(id).Append('=').Append(sh);
        }
        cachedManifest = sb.ToString();
        cachedManifestCount = Catalog.Count;
        cachedManifestFirst = Catalog[0];
        return cachedManifest;
    }

    string cachedManifest;
    int cachedManifestCount;
    SkinCatalogEntry cachedManifestFirst;

    /// <summary>
    /// Pre-carrega em RAM malhas deduplicadas, pesos, ossos e texturas das skins do pool para trocas em 0 ms sem disco!
    /// </summary>
    public int PrewarmSkinAssets(IList<string> skinIds = null)
    {
        int newlyLoaded = 0;
        if (skinIds == null)
        {
            for (int i = 0; i < Catalog.Count; i++)
            {
                SkinCatalogEntry ce = Catalog[i];
                if (PrewarmSingleSkin(ce.Id, useNoWeaponVariant: false) != null)
                    newlyLoaded++;
                if (ce.HasModWeaponVariant && PrewarmSingleSkin(ce.Id, useNoWeaponVariant: true) != null)
                    newlyLoaded++;
            }
        }
        else
        {
            for (int i = 0; i < skinIds.Count; i++)
            {
                string id = skinIds[i];
                if (string.IsNullOrEmpty(id)) continue;
                if (id.StartsWith(PlayableSkinPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    EnsurePlayableTemplatesScanned();
                    continue;
                }
                // Cache cheio: carregar mais so expulsaria as que acabaram de entrar.
                if (s_prewarmedCache.Count >= PrewarmMaxEntries) break;
                if (!s_prewarmedCache.ContainsKey(id) && PrewarmSingleSkin(id, useNoWeaponVariant: false) != null)
                    newlyLoaded++;
                SkinCatalogEntry ce = GetEntry(id);
                if (ce != null && ce.HasModWeaponVariant && !s_prewarmedCache.ContainsKey(id + "|nobat") &&
                    PrewarmSingleSkin(id, useNoWeaponVariant: true) != null)
                    newlyLoaded++;
            }
        }
        EnsurePlayableTemplatesScanned();
        return newlyLoaded;
    }

    PrewarmedSkinPackage PrewarmSingleSkin(string skinId, bool useNoWeaponVariant = false)
    {
        if (string.IsNullOrEmpty(skinId)) return null;
        string folder = GetSkinFolderPath(skinId);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            return null;

        bool hasFwm = File.Exists(FwmPath(folder, false));
        string noWepObjPath = hasFwm ? FwmPath(folder, true) : Path.Combine(folder, "model_no_weapon.obj");
        bool actualNoWep = useNoWeaponVariant && File.Exists(noWepObjPath);
        string cacheKey = actualNoWep ? (skinId + "|nobat") : skinId;

        PrewarmedSkinPackage pkg;
        if (s_prewarmedCache.TryGetValue(cacheKey, out pkg))
        {
            pkg.LastUsedTick = ++s_prewarmTick;
            return pkg;
        }

        // Reaproveita texturas ja carregadas da variante base (evita duplicar skin.png de 2K na VRAM!)
        PrewarmedSkinPackage basePkg = null;
        if (actualNoWep)
            s_prewarmedCache.TryGetValue(skinId, out basePkg);
        else
            s_prewarmedCache.TryGetValue(skinId + "|nobat", out basePkg);

        SkinCatalogEntry entry = GetEntry(skinId);
        string objPath = actualNoWep ? noWepObjPath : Path.Combine(folder, "model.obj");
        bool hasObj = File.Exists(objPath);

        pkg = new PrewarmedSkinPackage
        {
            SkinId = cacheKey,
            FolderPath = folder,
            OwnedTextures = new List<Texture2D>()
        };

        if (hasFwm)
        {
            hasObj = true;
            if (!LoadFwmInto(pkg, FwmPath(folder, actualNoWep), entry != null && entry.Kind == SkinKind.StaticModel, basePkg))
                return null;
            if (pkg.Kind == SkinKind.StaticModel) pkg.SharedStaticMeshes = BuildSharedStaticMeshes(pkg.Parts, cacheKey);
        }
        else if (hasObj)
        {
            string noWepWeights = Path.Combine(folder, "weights_no_weapon.txt");
            string weightsPath = (actualNoWep && File.Exists(noWepWeights)) ? noWepWeights : Path.Combine(folder, "weights.txt");
            string bonesPath = Path.Combine(folder, "bones.txt");
            bool hasW = File.Exists(weightsPath);
            bool hasB = File.Exists(bonesPath);
            bool explicitStatic = (entry != null && entry.Kind == SkinKind.StaticModel) || (!hasW && !hasB);
            if (!explicitStatic && (hasW ^ hasB))
                return null;

            pkg.Kind = explicitStatic ? SkinKind.StaticModel : SkinKind.SkinnedModel;
            string[] bNames = null;
            BoneWeight[] rawW = null;
            int[] pIdx = null;
            Vector3[] hPos = null;

            if (!explicitStatic)
            {
                string err;
                if (!LoadAndValidateWeights(weightsPath, out bNames, out rawW, out err) || bNames == null || bNames.Length < 2)
                    return null;
                if (!LoadAndValidateBonesDef(bonesPath, bNames.Length, out pIdx, out hPos, out err))
                    return null;
            }

            string mStats, oErr;
            List<ObjSubmeshData> parts = LoadAndDeduplicateObj(objPath, explicitStatic ? null : rawW, explicitStatic ? 0 : bNames.Length, out mStats, out oErr);
            if (parts == null || parts.Count == 0)
                return null;

            pkg.Parts = parts;
            pkg.BoneNames = bNames;
            pkg.ParentIdx = pIdx;
            pkg.HeadPos = hPos;
            pkg.MeshStats = mStats;

            if (explicitStatic)
            {
                pkg.SharedStaticMeshes = BuildSharedStaticMeshes(parts, cacheKey);
            }
        }
        else
        {
            pkg.Kind = SkinKind.TextureOverride;
        }

        if (hasFwm)
        {
            pkg.Tint = TryLoadTint(Path.Combine(folder, "tint.txt"));
        }
        else if (basePkg != null && basePkg.TexByName != null)
        {
            pkg.TexByName = basePkg.TexByName;
            pkg.Tint = basePkg.Tint;
            pkg.FallbackMain = basePkg.FallbackMain;
            pkg.FallbackNormal = basePkg.FallbackNormal;
            pkg.FallbackEmission = basePkg.FallbackEmission;
        }
        else
        {
            pkg.TexByName = LoadSkinTextures(folder, pkg.OwnedTextures);
            for (int i = 0; i < pkg.OwnedTextures.Count; i++)
            {
                if (pkg.OwnedTextures[i] != null)
                    pkg.OwnedTextures[i].hideFlags = HideFlags.HideAndDontSave;
            }
            pkg.Tint = TryLoadTint(Path.Combine(folder, "tint.txt"));
            pkg.FallbackMain = GetFirst(pkg.TexByName, "skin", "main", "diffuse", "albedo");
            if (pkg.FallbackMain == null && pkg.OwnedTextures.Count > 0)
                pkg.FallbackMain = pkg.OwnedTextures[0];
            pkg.FallbackNormal = GetFirst(pkg.TexByName, "normal", "bump");
            pkg.FallbackEmission = GetFirst(pkg.TexByName, "emission", "emissive", "glow");
        }

        if (!hasObj && pkg.TexByName.Count == 0 && !pkg.Tint.HasValue)
            return null;

        pkg.EstimatedBytes = EstimatePrewarmBytes(pkg);
        pkg.LastUsedTick = ++s_prewarmTick;
        s_prewarmedCache[cacheKey] = pkg;
        TrimPrewarmCache(cacheKey, PrewarmMaxEntries, PrewarmSoftBudgetBytes);
        return pkg;
    }

    static Mesh[] BuildSharedStaticMeshes(List<ObjSubmeshData> parts, string cacheKey)
    {
        var meshes = new Mesh[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            var m = new Mesh();
            m.name = "LuzCachedStatic_" + cacheKey + "_" + i;
            m.vertices = parts[i].Vertices;
            m.normals = parts[i].Normals;
            m.uv = parts[i].UVs;
            if (parts[i].Tangents != null) m.tangents = parts[i].Tangents;
            m.triangles = parts[i].Triangles;
            m.RecalculateBounds();
            m.hideFlags = HideFlags.HideAndDontSave;
            meshes[i] = m;
        }
        return meshes;
    }

    static long EstimatePrewarmBytes(PrewarmedSkinPackage pkg)
    {
        long bytes = 0;
        if (pkg.OwnedTextures != null)
        {
            for (int i = 0; i < pkg.OwnedTextures.Count; i++)
            {
                Texture2D t = pkg.OwnedTextures[i];
                if (t != null)
                {
                    long full = ((long)t.width * t.height * 4L * 4L) / 3L;
                    bytes += t.format == TextureFormat.DXT1 ? full / 8L : t.format == TextureFormat.DXT5 ? full / 4L : full;
                }
            }
        }
        if (pkg.Parts != null)
        {
            for (int i = 0; i < pkg.Parts.Count; i++)
            {
                ObjSubmeshData part = pkg.Parts[i];
                if (part == null) continue;
                if (part.Vertices != null) bytes += part.Vertices.Length * (part.Tangents != null ? 64L : 48L);
                if (part.Triangles != null) bytes += part.Triangles.Length * 4L;
            }
        }
        return bytes;
    }

    static void DestroyPrewarmPackage(PrewarmedSkinPackage p, string removingKey)
    {
        if (p == null) return;
        if (p.SharedStaticMeshes != null)
        {
            for (int i = 0; i < p.SharedStaticMeshes.Length; i++)
                if (p.SharedStaticMeshes[i] != null) UnityEngine.Object.Destroy(p.SharedStaticMeshes[i]);
        }
        if (p.OwnedTextures != null && p.OwnedTextures.Count > 0)
        {
            // Se a variante irma ainda compartilha TexByName, transfere posse das texturas para ela
            PrewarmedSkinPackage sibling = null;
            foreach (var kv in s_prewarmedCache)
            {
                if (!string.Equals(kv.Key, removingKey, StringComparison.OrdinalIgnoreCase) &&
                    kv.Value != null && object.ReferenceEquals(kv.Value.TexByName, p.TexByName))
                {
                    sibling = kv.Value;
                    break;
                }
            }
            if (sibling != null)
            {
                if (sibling.OwnedTextures == null) sibling.OwnedTextures = new List<Texture2D>();
                sibling.OwnedTextures.AddRange(p.OwnedTextures);
                sibling.EstimatedBytes = EstimatePrewarmBytes(sibling);
            }
            else
            {
                for (int i = 0; i < p.OwnedTextures.Count; i++)
                    if (p.OwnedTextures[i] != null) UnityEngine.Object.Destroy(p.OwnedTextures[i]);
            }
            p.OwnedTextures.Clear();
        }
    }

    static int TrimPrewarmCache(string protectedKey, int maxEntries, long maxBytes)
    {
        int evicted = 0;
        while (s_prewarmedCache.Count > 0)
        {
            long totalBytes = 0;
            foreach (var kv in s_prewarmedCache)
                totalBytes += kv.Value.EstimatedBytes;

            if (s_prewarmedCache.Count <= maxEntries && totalBytes <= maxBytes)
                break;

            string oldestKey = null;
            int oldestTick = int.MaxValue;
            foreach (var kv in s_prewarmedCache)
            {
                if (!string.IsNullOrEmpty(protectedKey) &&
                    (string.Equals(kv.Key, protectedKey, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(kv.Key, protectedKey + "|nobat", StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (s_packagesInUse.ContainsKey(kv.Key)) continue;
                if (kv.Value.LastUsedTick < oldestTick)
                {
                    oldestTick = kv.Value.LastUsedTick;
                    oldestKey = kv.Key;
                }
            }
            if (oldestKey == null) break;

            PrewarmedSkinPackage victim = s_prewarmedCache[oldestKey];
            s_prewarmedCache.Remove(oldestKey);
            DestroyPrewarmPackage(victim, oldestKey);
            evicted++;
        }
        return evicted;
    }

    public static int TrimPrewarmCacheForMemoryPressure(string keepSkinId, int targetEntries)
    {
        return TrimPrewarmCache(keepSkinId, Math.Max(1, targetEntries), 64L * 1024L * 1024L);
    }

    public static void ClearGlobalPrewarmCache()
    {
        foreach (var kv in s_prewarmedCache)
        {
            PrewarmedSkinPackage p = kv.Value;
            if (p.SharedStaticMeshes != null)
            {
                for (int i = 0; i < p.SharedStaticMeshes.Length; i++)
                    if (p.SharedStaticMeshes[i] != null) UnityEngine.Object.Destroy(p.SharedStaticMeshes[i]);
            }
            if (p.OwnedTextures != null)
            {
                for (int i = 0; i < p.OwnedTextures.Count; i++)
                    if (p.OwnedTextures[i] != null) UnityEngine.Object.Destroy(p.OwnedTextures[i]);
            }
        }
        s_prewarmedCache.Clear();
        s_playableCache.Clear();
        s_playableScanned = false;
        s_cacheGeneration++;
    }

    // ---- Pool de Personagens Jogaveis Licenciados (Respeito Estrito a DLC Steam!) ----

    public static List<string> GetLicensedPlayableSkinIds()
    {
        EnsurePlayableTemplatesScanned();
        var list = new List<string>(s_playableCache.Count);
        for (int i = 0; i < KnownCharacters.Length; i++)
        {
            string k = KnownCharacters[i];
            if (s_playableCache.ContainsKey(k))
                list.Add(PlayableSkinPrefix + k);
        }
        return list;
    }

    public static string FormatSkinDisplayName(string skinId)
    {
        if (string.IsNullOrEmpty(skinId)) return "Original";
        if (skinId.StartsWith(PlayableSkinPrefix, StringComparison.OrdinalIgnoreCase))
            return "Personagem: " + skinId.Substring(PlayableSkinPrefix.Length);
        return skinId.Replace('_', ' ');
    }

    static void EnsurePlayableTemplatesScanned()
    {
        if (s_playableScanned && s_playableCache.Count >= 4) return;

        var db = GameBridge.GameplayDatabase;
        if (db == null || db.PlayableTeams == null) return;

        s_playableScanned = true;
        PlayableTeamDefinition[] teams = db.PlayableTeams.GetOrderedPlayableTeamDefinitions();
        if (teams == null) return;

        for (int t = 0; t < teams.Length; t++)
        {
            PlayableTeamDefinition team = teams[t];
            if (team == null || team.TeamRoster == null) continue;

            // RESPEITO ESTRITO A DLC: se o time exigir ProductDefinition com SteamAppID > 0 (ex: Team JNPR DLC),
            // consulta SteamApps.BIsSubscribedApp(AppId_t) e ignora completamente caso a conta nao possua a DLC!
            if (team.Product != null && team.Product.SteamAppID > 0)
            {
                bool owned = false;
                try
                {
                    owned = SteamApps.BIsSubscribedApp(new AppId_t((uint)team.Product.SteamAppID));
                }
                catch
                {
                    owned = false;
                }
                if (!owned) continue;
            }

            for (int c = 0; c < team.TeamRoster.Length; c++)
            {
                PlayableCharacterDefinition def = team.TeamRoster[c];
                if (def == null || def.Prefab == null) continue;

                string charKey = null;
                string rawName = (def.name ?? "") + " " + (def.Name ?? "") + " " + (def.Prefab.name ?? "");
                for (int k = 0; k < KnownCharacters.Length; k++)
                {
                    if (rawName.IndexOf(KnownCharacters[k], StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        charKey = KnownCharacters[k];
                        break;
                    }
                }
                if (string.IsNullOrEmpty(charKey) || s_playableCache.ContainsKey(charKey))
                    continue;

                PlayableCloneTemplate tpl = BuildPlayableTemplateFromPrefab(charKey, def.Prefab.gameObject);
                if (tpl != null)
                    s_playableCache[charKey] = tpl;
            }
        }
    }

    static PlayableCloneTemplate BuildPlayableTemplateFromPrefab(string charKey, GameObject prefabRoot)
    {
        if (!prefabRoot) return null;
        List<Renderer> bodyR, weaponR;
        SkinnedMeshRenderer bodySmr = ClassifyActorRenderers(prefabRoot.transform, out bodyR, out weaponR);
        if (bodySmr == null || bodySmr.sharedMesh == null || bodySmr.bones == null || bodySmr.bones.Length < 10)
            return null;

        Transform[] bones = bodySmr.bones;
        int n = bones.Length;
        var bNames = new string[n];
        var pIdx = new int[n];
        var hPos = new Vector3[n];

        var indexMap = new Dictionary<Transform, int>(n);
        for (int i = 0; i < n; i++)
        {
            if (bones[i] != null) indexMap[bones[i]] = i;
        }

        Matrix4x4[] bp = bodySmr.sharedMesh.bindposes;
        Matrix4x4 meshToRoot = prefabRoot.transform.worldToLocalMatrix * bodySmr.transform.localToWorldMatrix;
        bool hasBp = bp != null && bp.Length == n;

        for (int i = 0; i < n; i++)
        {
            Transform b = bones[i];
            bNames[i] = b != null ? b.name : ("Bone_" + i);

            // Sobe na hierarquia ate achar o ancestral mais proximo que tambem esta em smr.bones
            int parentIndex = -1;
            if (b != null)
            {
                Transform cur = b.parent;
                int guard = 0;
                while (cur != null && cur != prefabRoot.transform && guard++ < 32)
                {
                    if (indexMap.TryGetValue(cur, out parentIndex))
                        break;
                    cur = cur.parent;
                }
            }
            pIdx[i] = parentIndex;

            if (hasBp)
            {
                Matrix4x4 mRest = meshToRoot * bp[i].inverse;
                hPos[i] = new Vector3(mRest.m03, mRest.m13, mRest.m23);
            }
            else if (b != null)
            {
                hPos[i] = prefabRoot.transform.InverseTransformPoint(b.position);
            }
        }

        return new PlayableCloneTemplate
        {
            CharKey = charKey,
            DisplayName = charKey,
            BodyMesh = bodySmr.sharedMesh,
            SharedMaterials = bodySmr.sharedMaterials,
            BoneNames = bNames,
            ParentIdx = pIdx,
            HeadPos = hPos,
            MeshToRoot = meshToRoot
        };
    }

    // ---- Ciclo de Vida Principal (Apply / ApplyToActor / Crossfade / Tick / Restore) ----

    public void Apply(PlayerCharacter player, LuzConfig cfg)
    {
        if (!player)
        {
            if (isApplied) Restore();
            CurrentCharacterKey = "";
            return;
        }

        CurrentCharacterKey = DetectCharacterKey(player);
        CrossfadeDuration = cfg != null ? Mathf.Clamp(cfg.RandomizerFadeSec, 0f, 1.5f) : 0.45f;

        string targetSkin = (cfg != null && cfg.SkinEnabled) ? (cfg.ActiveSkin ?? "") : "";
        if (cfg != null && cfg.SkinEnabled && UsePerCharacterSelection && !string.IsNullOrEmpty(CurrentCharacterKey))
        {
            string charBound = GetSkinForCharacter(CurrentCharacterKey);
            if (!string.IsNullOrEmpty(charBound))
                targetSkin = charBound;
        }

        ApplyToActor(player, targetSkin, HideOriginalWeapon, CrossfadeDuration);
    }

    /// <summary>
    /// Aplica qualquer skin do pool (Original "", pasta customizada, ou "@Char:Ruby".."@Char:Ren") em um PlayerCharacter ou Grimm/NPC (modo Chaos),
    /// utilizando o Pre-Cache Zero-Travada e Crossfade suave com pulso de aura.
    /// </summary>
    public bool ApplyToActor(Component actor, string targetSkin, bool hideWeaponOverride, float crossfadeSec = 0.45f)
    {
        if (!actor)
        {
            if (isApplied) Restore();
            CurrentCharacterKey = "";
            return false;
        }

        string actorKey = DetectActorKey(actor);
        if (actor is PlayerCharacter)
            CurrentCharacterKey = actorKey;

        // Skin vazia "" = restaurar visual original (com crossfade opcional se havia skin aplicada no mesmo ator)
        if (string.IsNullOrEmpty(targetSkin))
        {
            if (isApplied)
            {
                CrossfadeGhostState outGhost = null;
                if (crossfadeSec > 0.04f && trackedActor == actor)
                    outGhost = CaptureOutgoingCrossfadeSnapshot(actor, crossfadeSec);
                Restore();
                if (outGhost != null)
                    ActivateCrossfade(outGhost, actor, gatherIncoming: true);
            }
            failedSkinKey = null;
            return true;
        }

        // 1) Suporte a Personagens Jogaveis Licenciados como skin ("@Char:Ruby" .. "@Char:Ren")
        if (targetSkin.StartsWith(PlayableSkinPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string charId = targetSkin.Substring(PlayableSkinPrefix.Length).Trim();
            // Se o personagem alvo ja for nativamente essa mesma personagem (ex: Ruby usando @Char:Ruby), basta restaurar o original!
            if (actor is PlayerCharacter && string.Equals(actorKey, charId, StringComparison.OrdinalIgnoreCase))
            {
                if (isApplied)
                {
                    CrossfadeGhostState outGhost = crossfadeSec > 0.04f && trackedActor == actor
                        ? CaptureOutgoingCrossfadeSnapshot(actor, crossfadeSec) : null;
                    Restore();
                    if (outGhost != null) ActivateCrossfade(outGhost, actor, gatherIncoming: true);
                }
                failedSkinKey = null;
                return true;
            }
            return ApplyPlayableCharacterSkinToActor(actor, targetSkin, charId, hideWeaponOverride, crossfadeSec);
        }

        SkinCatalogEntry entry = GetEntry(targetSkin);
        bool limited = entry != null && entry.HasModWeaponVariant && !string.IsNullOrEmpty(entry.ModWeaponFor) && entry.ModWeaponFor != "Any";
        bool effectiveHideModWeapon = entry != null && entry.HasModWeaponVariant &&
            (HideModWeapon || HasArmoryReplacement(targetSkin,actorKey) || (limited && entry.ModWeaponFor != actorKey));
        // Com a arma da skin na mao, a do jogo sai
        bool effectiveHideWeapon = hideWeaponOverride || (limited && !effectiveHideModWeapon) || (weaponPivot && appliedSkin==targetSkin && trackedActor==actor) || (entry != null && entry.HasExplicitHideWeapon && entry.HideWeaponDefault);

        int aid = actor.GetInstanceID();

        if (isApplied && appliedSkin == targetSkin && appliedPlayerId == aid && appliedHideModWeapon == effectiveHideModWeapon && !IsStale)
        {
            if (appliedHideWeapon != effectiveHideWeapon)
                UpdateWeaponVisibilityLive(actor.transform, effectiveHideWeapon);
            EnsureTextureOverridesAlive();
            return true;
        }

        // Chave so e montada fora do caminho quente (antes: 1 string concat por chamada, 4 managers x 4Hz)
        string attemptKey = aid + "|" + targetSkin + "|" + (effectiveHideWeapon ? "1" : "0") + "|" + (effectiveHideModWeapon ? "1" : "0");

        if (failedSkinKey == attemptKey)
            return false;

        // 2) Tenta obter do Pre-Cache Zero-Travada (chave separada skinId + "|nobat" quando effectiveHideModWeapon == true!)
        PrewarmedSkinPackage pkg = null;
        try { pkg = PrewarmSingleSkin(targetSkin, effectiveHideModWeapon); }
        catch (Exception ex)
        {
            // Sem isto a skin com arquivo ruim era relida do disco 4 vezes por segundo.
            Debug.LogWarning("[Luz/Skins] Falha ao carregar '" + targetSkin + "': " + ex.Message);
        }
        if (pkg == null)
        {
            failedSkinKey = attemptKey;
            LastStatus = "Skin inválida ou não encontrada: " + targetSkin;
            LastDiagnostics = "Verifique a pasta '" + targetSkin + "' em Skins.";
            return false;
        }

        if (pkg.Kind == SkinKind.SkinnedModel || pkg.Kind == SkinKind.StaticModel)
        {
            ValidatedObjPlan plan;
            string validationError;
            if (!ValidatePrewarmedObjForActor(actor.transform, pkg, out plan, out validationError))
            {
                failedSkinKey = attemptKey;
                LastStatus = "Skin '" + targetSkin + "' rejeitada em " + actorKey + ": " + validationError;
                LastDiagnostics = plan != null ? plan.Diagnostics : validationError;
                return false;
            }

            CrossfadeGhostState outGhost = (crossfadeSec > 0.04f && (trackedActor == actor || !isApplied))
                ? CaptureOutgoingCrossfadeSnapshot(actor, crossfadeSec)
                : null;

            Restore(silent: true);

            try
            {
                HoldPackage(pkg.SkinId);
                CommitValidatedObjPlan(actor.transform, plan, pkg.TexByName, pkg.FallbackMain, pkg.FallbackNormal, pkg.FallbackEmission, pkg.Tint, effectiveHideWeapon);
            }
            catch (Exception ex)
            {
                Restore(silent: true); // devolve o corpo original em vez de deixar o personagem pela metade
                ActivateCrossfade(outGhost, null, gatherIncoming: false); // sem ator: so descarta o fantasma
                failedSkinKey = attemptKey;
                LastStatus = "Erro ao aplicar skin: " + ex.Message;
                LastDiagnostics = ex.ToString();
                Debug.LogWarning("[Luz/Skins] Falha ao vestir '" + targetSkin + "': " + ex);
                return false;
            }

            trackedActor = actor;
            appliedSkin = targetSkin;
            appliedPlayerId = aid;
            appliedHideWeapon = effectiveHideWeapon;
            appliedHideModWeapon = effectiveHideModWeapon;
            activeIsTextureSkin = false;
            isApplied = true;
            AppliedVersion++;
            failedSkinKey = null;
            LastMeshStats = plan.MeshStats;
            LastDiagnostics = plan.Diagnostics;

            if (outGhost != null)
                ActivateCrossfade(outGhost, actor, gatherIncoming: true);

            LastStatus = plan.Kind == SkinKind.StaticModel
                ? ("Modelo estático '" + targetSkin + "' (" + plan.Parts.Count + " parte(s)).")
                : ("Modelo 3D '" + targetSkin + "'" + (effectiveHideModWeapon ? " [Sem Arma Mod]" : "") + " em " + actorKey + " (ossos " + plan.MatchedCount + "/" + plan.TotalBones + ").");
            return true;
        }

        // Modo TextureOverride (cacheado em pkg.TexByName)
        try
        {
            CrossfadeGhostState outGhost = (crossfadeSec > 0.04f && (trackedActor == actor || !isApplied))
                ? CaptureOutgoingCrossfadeSnapshot(actor, crossfadeSec)
                : null;

            Restore(silent: true);

            HoldPackage(pkg.SkinId);
            activeTexMap = pkg.TexByName;
            activeFallbackMain = pkg.FallbackMain;
            activeFallbackNormal = pkg.FallbackNormal;
            activeFallbackEmission = pkg.FallbackEmission;
            activeTint = pkg.Tint;

            int count = ApplyTextureOverridesToActor(actor.transform, effectiveHideWeapon);

            trackedActor = actor;
            appliedSkin = targetSkin;
            appliedPlayerId = aid;
            appliedHideWeapon = effectiveHideWeapon;
            appliedHideModWeapon = false;
            activeIsTextureSkin = true;
            isApplied = true;
            AppliedVersion++;
            failedSkinKey = null;
            LastMeshStats = "";
            LastDiagnostics = "Texturas aplicadas em " + actorKey + " (" + count + " propriedade(s)).";
            LastStatus = "Skin '" + targetSkin + "' aplicada (" + count + " materiais).";

            if (outGhost != null)
                ActivateCrossfade(outGhost, actor, gatherIncoming: true);
            return true;
        }
        catch (Exception ex)
        {
            failedSkinKey = attemptKey;
            LastStatus = "Erro ao aplicar skin: " + ex.Message;
            LastDiagnostics = ex.ToString();
            return false;
        }
    }

    bool ApplyPlayableCharacterSkinToActor(Component actor, string fullSkinId, string charId, bool hideWeapon, float crossfadeSec)
    {
        int aid = actor.GetInstanceID();
        string attemptKey = aid + "|" + fullSkinId + "|" + (hideWeapon ? "1" : "0");
        if (isApplied && appliedSkin == fullSkinId && appliedPlayerId == aid)
        {
            if (appliedHideWeapon != hideWeapon)
                UpdateWeaponVisibilityLive(actor.transform, hideWeapon);
            return true;
        }
        if (failedSkinKey == attemptKey) return false;

        EnsurePlayableTemplatesScanned();
        PlayableCloneTemplate tpl;
        if (!s_playableCache.TryGetValue(charId, out tpl) || tpl == null || tpl.BodyMesh == null)
        {
            failedSkinKey = attemptKey;
            LastStatus = "Personagem '" + charId + "' indisponível ou DLC não instalada.";
            return false;
        }

        ValidatedObjPlan plan;
        string err;
        if (!ValidateBoneRigForActor(actor.transform, tpl.BoneNames, tpl.ParentIdx, tpl.HeadPos, out plan, out err))
        {
            failedSkinKey = attemptKey;
            LastStatus = "Personagem '" + charId + "' incompatível com esqueleto alvo: " + err;
            LastDiagnostics = plan != null ? plan.Diagnostics : err;
            return false;
        }
        plan.Kind = SkinKind.PlayableCharacterClone;
        plan.PlayableTpl = tpl;
        plan.MeshStats = "Prefab nativo '" + charId + "' (zero leitura de disco)";

        CrossfadeGhostState outGhost = (crossfadeSec > 0.04f && (trackedActor == actor || !isApplied))
            ? CaptureOutgoingCrossfadeSnapshot(actor, crossfadeSec)
            : null;

        Restore(silent: true);

        CommitValidatedObjPlan(actor.transform, plan, null, null, null, null, null, hideWeapon);

        trackedActor = actor;
        appliedSkin = fullSkinId;
        appliedPlayerId = aid;
        appliedHideWeapon = hideWeapon;
        appliedHideModWeapon = false;
        activeIsTextureSkin = false;
        isApplied = true;
        AppliedVersion++;
        failedSkinKey = null;
        LastMeshStats = plan.MeshStats;
        LastDiagnostics = plan.Diagnostics;

        if (outGhost != null)
            ActivateCrossfade(outGhost, actor, gatherIncoming: true);

        LastStatus = "Visual de '" + charId + "' aplicado em " + DetectActorKey(actor) + " (ossos " + plan.MatchedCount + "/" + plan.TotalBones + ").";
        return true;
    }

    int ApplyTextureOverridesToActor(Transform actorRoot, bool hideWeapon)
    {
        List<Renderer> bodyRenderers, weaponRenderers;
        ClassifyActorRenderers(actorRoot, out bodyRenderers, out weaponRenderers);

        if (hideWeapon)
        {
            for (int i = 0; i < weaponRenderers.Count; i++)
                HideAndBackupRenderer(weaponRenderers[i]);
        }

        int count = 0;
        var targets = new List<Renderer>(bodyRenderers.Count + weaponRenderers.Count);
        targets.AddRange(bodyRenderers);
        if (!hideWeapon) targets.AddRange(weaponRenderers);

        for (int i = 0; i < targets.Count; i++)
        {
            Renderer r = targets[i];
            if (!r) continue;
            bool isWeapon = weaponRenderers.Contains(r);
            BackupRendererStateIfNeeded(r);
            count += ApplyTexturesToRendererMaterials(r, isWeapon);
            if (!textureOverriddenRenderers.Contains(r))
                textureOverriddenRenderers.Add(r);
            lastSeenSharedMats[r] = r.sharedMaterials;
        }
        return count;
    }

    int ApplyTexturesToRendererMaterials(Renderer r, bool isWeapon)
    {
        if (!r || activeTexMap == null) return 0;
        Material[] shared = r.sharedMaterials;
        if (shared == null || shared.Length == 0) return 0;

        Material[] working = null;
        int count = 0;
        string rName = CleanName(r.name);
        for (int i = 0; i < shared.Length; i++)
        {
            Material srcMat = shared[i];
            if (!srcMat) continue;

            string matName = CleanName(srcMat.name);
            // Em armas, nao aplica fallbackMain do corpo por acidente (apenas se houver textura casando com o nome da arma/material)
            Texture2D mainTex = FindMatching(activeTexMap, matName, rName) ?? (isWeapon ? null : activeFallbackMain);
            Texture2D normTex = isWeapon ? null : activeFallbackNormal;
            Texture2D emisTex = isWeapon ? null : activeFallbackEmission;
            Color? tint = isWeapon ? null : activeTint;

            if (mainTex == null && normTex == null && emisTex == null && !tint.HasValue)
                continue;

            // Clona o material exclusivamente para este Renderer/instancia de SkinManager (evita vazamento entre jogador local e parceiro online!)
            Material m = srcMat;
            if (!spawnedMaterials.Contains(srcMat))
            {
                if (working == null) working = (Material[])shared.Clone();
                m = new Material(srcMat);
                m.name = srcMat.name;
                spawnedMaterials.Add(m);
                working[i] = m;
            }

            if (mainTex != null && m.HasProperty("_MainTex"))
            {
                m.mainTexture = mainTex;
                count++;
            }
            if (normTex != null && m.HasProperty("_BumpMap"))
            {
                m.SetTexture("_BumpMap", normTex);
                m.EnableKeyword("_NORMALMAP");
            }
            if (emisTex != null && m.HasProperty("_EmissionMap"))
            {
                m.SetTexture("_EmissionMap", emisTex);
                m.EnableKeyword("_EMISSION");
            }
            if (tint.HasValue && m.HasProperty("_Color"))
            {
                m.color = tint.Value;
                count++;
            }
        }
            if (working != null)
            {
                r.sharedMaterials = working;
                for (int k = 0; k < working.Length; k++)
                    RegisterAuraReactiveMaterial(working[k]);
            }
            else
            {
                for (int k = 0; k < shared.Length; k++)
                {
                    if (spawnedMaterials.Contains(shared[k]))
                        RegisterAuraReactiveMaterial(shared[k]);
                }
            }
        return count;
    }

    // Reaplica texturas caso Visual.cs (F4 ON/OFF) troque r.sharedMaterials em qualquer ordem
    void EnsureTextureOverridesAlive()
    {
        if (!isApplied || !activeIsTextureSkin || !trackedActor || crossfade.Active) return;
        for (int i = 0; i < textureOverriddenRenderers.Count; i++)
        {
            Renderer r = textureOverriddenRenderers[i];
            if (!r) continue;
            Material[] current = r.sharedMaterials;
            Material[] prev;
            if (!lastSeenSharedMats.TryGetValue(r, out prev) || !SameMaterialArray(prev, current))
            {
                bool isWeapon = IsWeaponOrAccessoryRenderer(r, null);
                ApplyTexturesToRendererMaterials(r, isWeapon);
                lastSeenSharedMats[r] = r.sharedMaterials;
            }
        }
    }

    static bool SameMaterialArray(Material[] a, Material[] b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i]) return false;
        }
        return true;
    }

    void UpdateWeaponVisibilityLive(Transform actorRoot, bool hideWeapon)
    {
        appliedHideWeapon = hideWeapon;
        List<Renderer> bodyR, weaponR;
        ClassifyActorRenderers(actorRoot, out bodyR, out weaponR);

        if (hideWeapon)
        {
            for (int i = 0; i < weaponR.Count; i++)
                HideAndBackupRenderer(weaponR[i]);
        }
        else
        {
            for (int i = 0; i < weaponR.Count; i++)
            {
                Renderer wr = weaponR[i];
                if (!wr) continue;
                hiddenRenderers.Remove(wr);
                RestoreSingleRendererVisibility(wr);
            }
        }
        ShowGauntlets(!hideWeapon);
    }

    // ---- Crossfade Zero-Travada (~0.45s: Outgoing Dissolve + Incoming Aura Pulse) ----

    static Material CreateCrossfadeAuraMaterial(Color auraCol, float initialAlpha)
    {
        if (s_crossfadeShader == null)
        {
            s_crossfadeShader = PhotoReplayManager.FindSupportedShader("Particles/Additive","Legacy Shaders/Particles/Additive","Sprites/Default");
        }
        if (s_crossfadeShader == null) return null;

        var m = new Material(s_crossfadeShader);
        m.hideFlags = HideFlags.HideAndDontSave;
        Color c = new Color(auraCol.r, auraCol.g, auraCol.b, initialAlpha);
        SetAuraColor(m, c);
        return m;
    }

    static Color GetActorAuraColor(Component actor)
    {
        var pc = actor as PlayerCharacter;
        if (pc != null)
            return PhotoReplayManager.GetCharacterAuraColor(pc);
        // No modo Chaos, inimigos Grimm usam pulso carmesim/ambar
        return new Color(0.96f, 0.22f, 0.18f, 1f);
    }

    CrossfadeGhostState CaptureOutgoingCrossfadeSnapshot(Component actor, float duration)
    {
        if (!actor || duration <= 0.04f) return null;

        Color aura = GetActorAuraColor(actor);
        Material outMat = CreateCrossfadeAuraMaterial(aura, 0.52f);
        if (outMat == null) return null;

        var snap = new CrossfadeGhostState
        {
            OutgoingMat = outMat,
            Duration = Mathf.Clamp(duration, 0.12f, 1.5f),
            AuraColor = aura
        };

        // Caso A: ja havia uma skin 3D customizada ativa ("LuzCustomSkinModel") -> promove ela para LuzOutgoingFadeModel (zero alocacao de Mesh!)
        if (isApplied && spawnedObjects.Count > 0 && spawnedObjects[0] != null)
        {
            GameObject prevRoot = spawnedObjects[0];
            spawnedObjects.RemoveAt(0);
            prevRoot.name = "LuzOutgoingFadeModel";
            snap.OutgoingRoot = prevRoot;
            snap.OutgoingRig = activeRig;
            auraReactiveMats.Clear();
        lastAppliedAuraEmission = new Color(-1f, -1f, -1f, -1f);
        lastAppliedAuraRim = -1f;
        activeRig = null;

            Renderer[] rs = prevRoot.GetComponentsInChildren<Renderer>(false);
            for (int i = 0; i < rs.Length; i++)
            {
                Renderer r = rs[i];
                if (!r) continue;
                int mc = Mathf.Max(1, r.sharedMaterials != null ? r.sharedMaterials.Length : 1);
                var mats = new Material[mc];
                for (int k = 0; k < mc; k++) mats[k] = outMat;
                r.sharedMaterials = mats;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
            }
            return snap;
        }

        // Caso B: visual anterior era o corpo original (ou textura override) -> clona apenas o componente SkinnedMeshRenderer apontando para sharedMesh/bones reais!
        List<Renderer> bodyR, weaponR;
        ClassifyActorRenderers(actor.transform, out bodyR, out weaponR);
        if (bodyR.Count == 0)
        {
            UnityEngine.Object.Destroy(outMat);
            return null;
        }

        var ghostRoot = new GameObject("LuzOutgoingFadeModel");
        ghostRoot.transform.SetParent(actor.transform, false);
        int cloned = 0;
        for (int i = 0; i < bodyR.Count; i++)
        {
            var srcSmr = bodyR[i] as SkinnedMeshRenderer;
            if (srcSmr != null && srcSmr.sharedMesh != null && srcSmr.enabled)
            {
                var pgo = new GameObject("OutPart_" + i);
                pgo.transform.SetParent(ghostRoot.transform, false);
                var dstSmr = pgo.AddComponent<SkinnedMeshRenderer>();
                dstSmr.sharedMesh = srcSmr.sharedMesh;
                dstSmr.bones = srcSmr.bones;
                dstSmr.rootBone = srcSmr.rootBone;
                int mc = Mathf.Max(1, srcSmr.sharedMaterials != null ? srcSmr.sharedMaterials.Length : 1);
                var mats = new Material[mc];
                for (int k = 0; k < mc; k++) mats[k] = outMat;
                dstSmr.sharedMaterials = mats;
                dstSmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                dstSmr.receiveShadows = false;
                dstSmr.updateWhenOffscreen = true;
                cloned++;
            }
        }
        if (cloned == 0)
        {
            UnityEngine.Object.Destroy(ghostRoot);
            UnityEngine.Object.Destroy(outMat);
            return null;
        }
        snap.OutgoingRoot = ghostRoot;
        return snap;
    }

    void ActivateCrossfade(CrossfadeGhostState outSnap, Component actor, bool gatherIncoming)
    {
        ClearCrossfadeImmediate();
        if (outSnap == null || !actor)
        {
            if (outSnap != null)
            {
                if (outSnap.OutgoingRoot != null) UnityEngine.Object.Destroy(outSnap.OutgoingRoot);
                if (outSnap.OutgoingMat != null) UnityEngine.Object.Destroy(outSnap.OutgoingMat);
            }
            return;
        }

        crossfade.OutgoingRoot = outSnap.OutgoingRoot;
        crossfade.OutgoingMat = outSnap.OutgoingMat;
        crossfade.OutgoingRig = outSnap.OutgoingRig;
        crossfade.AuraColor = outSnap.AuraColor;
        crossfade.Duration = outSnap.Duration;
        crossfade.StartTime = Time.realtimeSinceStartup;
        crossfade.Active = true;

        if (gatherIncoming)
        {
            Material inOverlay = CreateCrossfadeAuraMaterial(outSnap.AuraColor, 0.45f);
            crossfade.IncomingOverlayMat = inOverlay;
            if (inOverlay != null)
            {
                // Adiciona 1 passe aditivo temporario sobre os renderers da nova skin para o pulso suave de aura na entrada
                if (isApplied && spawnedObjects.Count > 0 && spawnedObjects[0] != null && !activeIsTextureSkin)
                {
                    Renderer[] newRs = spawnedObjects[0].GetComponentsInChildren<Renderer>(false);
                    for (int i = 0; i < newRs.Length; i++)
                        AttachIncomingOverlayPass(newRs[i], inOverlay);
                }
                else
                {
                    List<Renderer> bodyR, weaponR;
                    ClassifyActorRenderers(actor.transform, out bodyR, out weaponR);
                    for (int i = 0; i < bodyR.Count; i++)
                    {
                        if (bodyR[i] != null && bodyR[i].enabled)
                            AttachIncomingOverlayPass(bodyR[i], inOverlay);
                    }
                }
            }
        }
    }

    void AttachIncomingOverlayPass(Renderer r, Material overlayMat)
    {
        if (!r || !overlayMat) return;
        Material[] realMats = r.sharedMaterials;
        if (realMats == null || realMats.Length == 0) return;

        var blendMats = new Material[realMats.Length + 1];
        for (int i = 0; i < realMats.Length; i++)
            blendMats[i] = realMats[i];
        blendMats[realMats.Length] = overlayMat;

        r.sharedMaterials = blendMats;
        crossfade.IncomingRenderers.Add(r);
        crossfade.IncomingRealMats.Add(realMats);
        crossfade.IncomingBlendMats.Add(blendMats);
    }

    void UpdateCrossfadeTick()
    {
        if (!crossfade.Active) return;

        float elapsed = Time.realtimeSinceStartup - crossfade.StartTime;
        float dur = Mathf.Max(0.08f, crossfade.Duration);
        if (elapsed >= dur || trackedActor == null && !isApplied && crossfade.OutgoingRoot == null)
        {
            ClearCrossfadeImmediate();
            return;
        }

        float t = Mathf.Clamp01(elapsed / dur);
        // Outgoing: fade-out quadratico suave (1 -> 0)
        float outAlpha = (1f - t) * (1f - t) * 0.54f;
        if (crossfade.OutgoingMat != null)
        {
            Color oc = crossfade.AuraColor;
            oc.a = outAlpha;
            SetAuraColor(crossfade.OutgoingMat, oc);
        }

        // Continua animando o rig da skin 3D anterior enquanto ela dissolve!
        if (crossfade.OutgoingRig != null && crossfade.OutgoingRig.PlayerTf != null)
            UpdateProxyRigTransforms(crossfade.OutgoingRig, null, applyThemeDelta: false);

        // Incoming: pulso senoidal de aura (sobe ate metade da transicao e zera limpo no final)
        if (crossfade.IncomingOverlayMat != null)
        {
            float pulse = Mathf.Sin(t * Mathf.PI) * (1f - t * 0.35f) * 0.46f;
            Color ic = Color.Lerp(crossfade.AuraColor, Color.white, 0.25f);
            ic.a = pulse;
            SetAuraColor(crossfade.IncomingOverlayMat, ic);
        }
    }

    internal void ClearCrossfadeImmediate()
    {
        for (int i = 0; i < crossfade.IncomingRenderers.Count; i++)
        {
            Renderer r = crossfade.IncomingRenderers[i];
            if (r != null && SameMaterialArray(r.sharedMaterials, crossfade.IncomingBlendMats[i]))
                r.sharedMaterials = crossfade.IncomingRealMats[i];
        }
        crossfade.IncomingRenderers.Clear();
        crossfade.IncomingRealMats.Clear();
        crossfade.IncomingBlendMats.Clear();

        if (crossfade.OutgoingRoot != null)
        {
            crossfade.OutgoingRoot.SetActive(false);
            UnityEngine.Object.Destroy(crossfade.OutgoingRoot);
            crossfade.OutgoingRoot = null;
        }
        if (crossfade.OutgoingMat != null)
        {
            UnityEngine.Object.Destroy(crossfade.OutgoingMat);
            crossfade.OutgoingMat = null;
        }
        if (crossfade.IncomingOverlayMat != null)
        {
            UnityEngine.Object.Destroy(crossfade.IncomingOverlayMat);
            crossfade.IncomingOverlayMat = null;
        }
        crossfade.OutgoingRig = null;
        crossfade.Active = false;
    }

    static int ClassifyLegacyClipKind(string clipName)
    {
        if (string.IsNullOrEmpty(clipName)) return SkinThemesManager.AnimStateIdle;
        string n = clipName.ToLowerInvariant();
        if (n.Contains("special") || n.Contains("ultimate")) return 6;
        if (n.Contains("attack") || n.Contains("combo") || n.Contains("heavy") || n.Contains("light") ||
            n.Contains("special") || n.Contains("ult") || n.Contains("shoot") || n.Contains("fire") ||
            n.Contains("slash") || n.Contains("strike") || n.Contains("punch") || n.Contains("kick") || n.Contains("barrage"))
            return SkinThemesManager.AnimStateAttack;
        if (n.Contains("dodge") || n.Contains("evade") || n.Contains("dash") || n.Contains("roll"))
            return SkinThemesManager.AnimStateDodge;
        if (n.Contains("jump") || n.Contains("fall") || n.Contains("air") || n.Contains("hover"))
            return SkinThemesManager.AnimStateAir;
        if (n.Contains("run") || n.Contains("walk") || n.Contains("sprint") || n.Contains("jog") || n.Contains("move"))
            return SkinThemesManager.AnimStateMove;
        if (n.Contains("taunt") || n.Contains("victory") || n.Contains("win") || n.Contains("emote"))
            return SkinThemesManager.AnimStateTaunt;
        return SkinThemesManager.AnimStateIdle;
    }

    static void CacheLegacyAnimStates(ProxyBoneRig rig)
    {
        if (rig == null || !rig.PlayerTf) return;
        PlayerCharacter pc = rig.PlayerTf.GetComponent<PlayerCharacter>();
        Animation anim = pc && pc.Animation ? pc.Animation : rig.PlayerTf.GetComponentInChildren<Animation>();
        rig.LegacyAnim = anim;
        if (!anim) return;
        var states = new List<AnimationState>(32);
        var kinds = new List<int>(32);
        try
        {
            foreach (AnimationState st in anim)
            {
                if (st == null) continue;
                states.Add(st);
                kinds.Add(ClassifyLegacyClipKind(st.name));
            }
        }
        catch { }
        rig.CachedStates = states.ToArray();
        rig.CachedStateKinds = kinds.ToArray();
    }

    static void ProbeLiveAnimState(ProxyBoneRig rig, bool isMovingFallback, out int animState, out bool isAttacking, out float syncPhase)
    {
        if (rig.CachedStates != null && rig.CachedStates.Length > 0 && rig.LegacyAnim != null)
        {
            float best = .05f;
            rig.DetectedAnimState = isMovingFallback ? 1 : 0;
            rig.AnimSyncPhase = -1;
            for (int i=0;i<rig.CachedStates.Length;i++)
            {
                AnimationState st = rig.CachedStates[i];
                if (st==null || !st.enabled || st.weight<=best) continue;
                best=st.weight;
                rig.DetectedAnimState=rig.CachedStateKinds[i];
                rig.AnimSyncPhase=st.normalizedTime;
            }
            animState = rig.DetectedAnimState;
            isAttacking = animState == SkinThemesManager.AnimStateAttack;
            syncPhase = rig.AnimSyncPhase;
            return;
        }

        animState = isMovingFallback ? SkinThemesManager.AnimStateMove : SkinThemesManager.AnimStateIdle;
        isAttacking = false;
        syncPhase = -1f;
    }

    static void UpdateProxyRigTransforms(ProxyBoneRig rig, string skinId, bool applyThemeDelta)
    {
        Transform pTf = rig.PlayerTf;
        if (!pTf) return;
        Quaternion playerRot = pTf.rotation;
        Quaternion invPlayerRot = Quaternion.Inverse(playerRot);

        bool isMoving = false;
        int animState = -1;
        bool isAttacking = false;
        float syncPhase = -1f;
        if (applyThemeDelta)
        {
            Vector3 curPos = pTf.position;
            if (rig.HasLastActorPos)
            {
                float dt = Mathf.Max(0.001f, Time.deltaTime);
                float spdSqr = (curPos - rig.LastActorWorldPos).sqrMagnitude / (dt * dt);
                isMoving = spdSqr > 0.35f;
            }
            rig.LastActorWorldPos = curPos;
            rig.HasLastActorPos = true;
            ProbeLiveAnimState(rig, isMoving, out animState, out isAttacking, out syncPhase);
        }

        SkinThemesManager tm = applyThemeDelta ? SkinThemesManager.ActiveInstance : null;
        int n = rig.ProxyBones.Length;
        for (int i = 0; i < n; i++)
        {
            Transform src = rig.SourceBones[i];
            Transform dst = rig.ProxyBones[i];
            if (src == null || dst == null) continue;

            Quaternion liveRotInPlayer = invPlayerRot * src.rotation;
            Quaternion deltaR = liveRotInPlayer * Quaternion.Inverse(rig.CharRestRot[i]);
            Quaternion rProxy = deltaR * rig.QPoseFix[i];

            if (rig.ParentIdx[i] < 0)
            {
                Vector3 livePosInPlayer = pTf.InverseTransformPoint(src.position);
                float sy = rig.HeadPos[i].y / Mathf.Max(rig.CharRestPos[i].y, 0.1f);
                dst.localPosition = livePosInPlayer * sy;
            }
            dst.rotation = playerRot * rProxy;
        }
        if (tm!=null && rig.Motion!=null)
        {
            SkinAnimPreset preset = tm.GetPreset(skinId);
            if (!rig.OwnerResolved)
            {
                rig.CachedOwner = pTf.GetComponent<PlayerCharacter>();
                rig.OwnerResolved = true;
            }
            PlayerCharacter owner = rig.CachedOwner;
            bool tired=owner && owner.Stats!=null && owner.Stats.MaxShield>0 && owner.Stats.ShieldPercentage<.25f;
            rig.Motion.Apply(rig.ProxyBones,animState,syncPhase,preset,tm.MotionWeight(preset),tired);
        }
    }

    void RegisterAuraReactiveMaterial(Material mat)
    {
        if (!mat) return;
        for (int i = 0; i < auraReactiveMats.Count; i++)
        {
            if (ReferenceEquals(auraReactiveMats[i].Mat, mat))
                return;
        }
        bool hasEmis = mat.HasProperty(PropEmissionColor);
        // Evita uma camada opaca de cor sobre toda a textura.
        if (hasEmis && mat.HasProperty("_EmissionMap") && !mat.GetTexture("_EmissionMap") &&
            mat.HasProperty("_MainTex") && mat.mainTexture)
            mat.SetTexture("_EmissionMap",mat.mainTexture);
        bool hasRim = mat.HasProperty(PropRimColor);
        if (!hasEmis && !hasRim) return;

        var slot = new AuraReactiveMaterialSlot
        {
            Mat = mat,
            HasEmissionProp = hasEmis,
            HasRimProp = hasRim,
            HadEmissionKeyword = mat.IsKeywordEnabled("_EMISSION"),
            BaseEmission = hasEmis ? mat.GetColor(PropEmissionColor) : Color.black,
            BaseRim = hasRim ? mat.GetColor(PropRimColor) : Color.black
        };
        auraReactiveMats.Add(slot);
    }

    void UpdateAuraReactiveMaterialsTick()
    {
        if (auraReactiveMats.Count == 0 || crossfade.Active) return;

        Color glow = Color.black;
        float rimStr = 0f;
        SkinThemesManager tm = SkinThemesManager.ActiveInstance;
        if (tm != null && !string.IsNullOrEmpty(appliedSkin) && trackedActor != null)
            tm.EvaluateActorAuraEmission(appliedSkin, trackedActor, out glow, out rimStr);

        // Evita SetColor redundante se o valor praticamente nao mudou neste quadro
        float diff = Mathf.Abs(glow.r - lastAppliedAuraEmission.r) +
                     Mathf.Abs(glow.g - lastAppliedAuraEmission.g) +
                     Mathf.Abs(glow.b - lastAppliedAuraEmission.b) +
                     Mathf.Abs(rimStr - lastAppliedAuraRim);
        if (diff < 0.004f) return;

        lastAppliedAuraEmission = glow;
        lastAppliedAuraRim = rimStr;
        bool activeGlow = (glow.r + glow.g + glow.b) > 0.004f;

        for (int i = 0; i < auraReactiveMats.Count; i++)
        {
            AuraReactiveMaterialSlot s = auraReactiveMats[i];
            if (!s.Mat) continue;

            if (s.HasEmissionProp)
            {
                Color accent=glow*.18f;
                Color targetEmis = new Color(
                    Mathf.Clamp01(s.BaseEmission.r + accent.r),
                    Mathf.Clamp01(s.BaseEmission.g + accent.g),
                    Mathf.Clamp01(s.BaseEmission.b + accent.b),
                    s.BaseEmission.a);
                s.Mat.SetColor(PropEmissionColor, targetEmis);
                if (activeGlow || s.HadEmissionKeyword)
                    s.Mat.EnableKeyword("_EMISSION");
                else
                    s.Mat.DisableKeyword("_EMISSION");
            }
            if (s.HasRimProp)
            {
                Color targetRim = activeGlow
                    ? new Color(
                        Mathf.Clamp01(s.BaseRim.r + glow.r * 1.35f),
                        Mathf.Clamp01(s.BaseRim.g + glow.g * 1.35f),
                        Mathf.Clamp01(s.BaseRim.b + glow.b * 1.35f),
                        Mathf.Max(s.BaseRim.a, rimStr * 0.75f))
                    : s.BaseRim;
                s.Mat.SetColor(PropRimColor, targetRim);
            }
        }
    }

    public void Tick()
    {
        if (crossfade.Active)
            UpdateCrossfadeTick();

        if (!isApplied) return;

        // Se o ator foi destruido (morreu/despawnou/saiu da cena), limpa recursos imediatamente
        if (trackedActor == null)
        {
            Restore(silent: true);
            return;
        }

        for (int i = 0; i < hiddenRenderers.Count; i++)
        {
            Renderer r = hiddenRenderers[i];
            if (r != null && r.enabled) r.enabled = false;
        }

        if (activeRig != null && activeRig.PlayerTf != null)
        {
            bool allowTheme = !string.IsNullOrEmpty(appliedSkin) && !appliedSkin.StartsWith(PlayableSkinPrefix, StringComparison.OrdinalIgnoreCase);
            if (allowTheme && SkinThemesManager.ActiveInstance!=null)
            {
                if (activeRig.Motion==null)
                {
                    string[] slots=Array.ConvertAll<string,string>(activeRig.BoneNames,CanonicalHumanoidSlot);
                    activeRig.Motion=new FarewellMotion(GetSkinFolderPath(appliedSkin),slots,
                        SkinThemesManager.ActiveInstance.GetArmoryBinding(appliedSkin,CurrentCharacterKey));
                }
                UpdateArmory(activeRig.Motion.Binding);
            }
            UpdateProxyRigTransforms(activeRig, appliedSkin, allowTheme);
            FollowWeapons();
        }

        UpdateAuraReactiveMaterialsTick();
    }

    public void ForceReload()
    {
        appliedSkin = null;
        isApplied = false;
        failedSkinKey = null;
    }

    public void Restore()
    {
        Restore(silent: false);
    }

    void Restore(bool silent)
    {
        ReleaseHeldPackage();
        ClearArmory();
        ReleaseWeapons();
        ClearCrossfadeImmediate();

        // 1) Restaura materiais modificados (texturas, cores e keywords exatas anteriores)
        foreach (var kv in materialBackups)
        {
            Material m = kv.Key;
            if (!m) continue;
            MaterialStateBackup b = kv.Value;
            if (b.HasMainTex && m.HasProperty("_MainTex")) m.mainTexture = b.MainTex;
            if (b.HasBumpMap && m.HasProperty("_BumpMap")) m.SetTexture("_BumpMap", b.BumpMap);
            if (b.HasEmissionMap && m.HasProperty("_EmissionMap")) m.SetTexture("_EmissionMap", b.EmissionMap);
            if (b.HasColor && m.HasProperty("_Color")) m.color = b.Color;
            if (b.Keywords != null) m.shaderKeywords = b.Keywords;
        }
        materialBackups.Clear();
        textureOverriddenRenderers.Clear();
        lastSeenSharedMats.Clear();

        // 2) Restaura visibilidade, sharedMaterials e flags de cada renderer original
        for (int i = 0; i < rendererBackups.Count; i++)
        {
            RendererStateBackup rb = rendererBackups[i];
            if (rb.Target == null) continue;
            rb.Target.enabled = rb.WasEnabled;
            if (rb.HadOffscreenFlag && rb.Target is SkinnedMeshRenderer)
                ((SkinnedMeshRenderer)rb.Target).updateWhenOffscreen = rb.WasUpdateWhenOffscreen;
            if (rb.OriginalSharedMaterials != null && IsCurrentSharedMatsOwnedByUs(rb.Target.sharedMaterials))
                rb.Target.sharedMaterials = rb.OriginalSharedMaterials;
        }
        rendererBackups.Clear();
        hiddenRenderers.Clear();

        // 3) Restaura culling de Animator e Legacy Animation
        for (int i = 0; i < animatorBackups.Count; i++)
        {
            if (animatorBackups[i].Target != null)
                animatorBackups[i].Target.cullingMode = animatorBackups[i].PreviousCulling;
        }
        animatorBackups.Clear();

        for (int i = 0; i < legacyAnimBackups.Count; i++)
        {
            if (legacyAnimBackups[i].Target != null)
                legacyAnimBackups[i].Target.cullingType = legacyAnimBackups[i].PreviousCulling;
        }
        legacyAnimBackups.Clear();

        // 4) Destroi GameObjects, Meshes, Materials e Textures exclusivos desta instancia (preserva cache global Prewarm!)
        for (int i = 0; i < spawnedObjects.Count; i++)
        {
            if (spawnedObjects[i] != null)
                UnityEngine.Object.Destroy(spawnedObjects[i]);
        }
        spawnedObjects.Clear();

        for (int i = 0; i < loadedMeshes.Count; i++)
        {
            if (loadedMeshes[i] != null)
                UnityEngine.Object.Destroy(loadedMeshes[i]);
        }
        loadedMeshes.Clear();

        for (int i = 0; i < spawnedMaterials.Count; i++)
        {
            if (spawnedMaterials[i] != null)
                UnityEngine.Object.Destroy(spawnedMaterials[i]);
        }
        spawnedMaterials.Clear();

        for (int i = 0; i < loadedTextures.Count; i++)
        {
            if (loadedTextures[i] != null)
                UnityEngine.Object.Destroy(loadedTextures[i]);
        }
        loadedTextures.Clear();

        auraReactiveMats.Clear();
        lastAppliedAuraEmission = new Color(-1f, -1f, -1f, -1f);
        lastAppliedAuraRim = -1f;
        activeRig = null;
        trackedActor = null;
        activeTexMap = null;
        activeFallbackMain = null;
        activeFallbackNormal = null;
        activeFallbackEmission = null;
        activeTint = null;
        activeIsTextureSkin = false;

        appliedSkin = null;
        appliedPlayerId = 0;
        isApplied = false;
        AppliedVersion++;
        if (!silent)
        {
            LastStatus = "Visual original restaurado.";
            LastDiagnostics = "";
        }
    }

    bool IsCurrentSharedMatsOwnedByUs(Material[] mats)
    {
        if (mats == null) return false;
        for (int i = 0; i < mats.Length; i++)
        {
            if (mats[i] != null && spawnedMaterials.Contains(mats[i]))
                return true;
        }
        return false;
    }

    public void Dispose()
    {
        Restore(silent: true);
        if (!sharesCatalog)
            ClearThumbnails();
    }

    // ---- Identificacao de Corpo vs Armas/Acessorios e Resolucao de Ossos ----

    static SkinnedMeshRenderer ClassifyCharacterRenderers(PlayerCharacter player, out List<Renderer> bodyRenderers, out List<Renderer> weaponRenderers)
    {
        return ClassifyActorRenderers(player ? player.transform : null, out bodyRenderers, out weaponRenderers);
    }

    internal static SkinnedMeshRenderer ClassifyActorRenderers(Transform actorRoot, out List<Renderer> bodyRenderers, out List<Renderer> weaponRenderers)
    {
        bodyRenderers = new List<Renderer>();
        weaponRenderers = new List<Renderer>();
        if (!actorRoot) return null;

        Renderer[] all = actorRoot.GetComponentsInChildren<Renderer>(true);
        SkinnedMeshRenderer primaryBodySmr = null;
        int bestScore = -1;

        for (int i = 0; i < all.Length; i++)
        {
            SkinnedMeshRenderer smr = all[i] as SkinnedMeshRenderer;
            if (!smr) continue;
            if (HasAncestorNamed(smr.transform, "LuzCustomSkinModel") || HasAncestorNamed(smr.transform, "LuzOutgoingFadeModel"))
                continue;

            int humanoidScore = CountHumanoidSlots(smr.bones);
            bool hasValidBindposes = smr.sharedMesh != null && smr.sharedMesh.bindposes != null &&
                                     smr.bones != null && smr.sharedMesh.bindposes.Length == smr.bones.Length &&
                                     smr.bones.Length > 0;
            int totalScore = humanoidScore * 10 + (hasValidBindposes ? 25 : 0) + (smr.bones != null ? Mathf.Min(smr.bones.Length, 30) : 0);

            if (humanoidScore >= 10 && totalScore > bestScore)
            {
                bestScore = totalScore;
                primaryBodySmr = smr;
            }
        }

        for (int i = 0; i < all.Length; i++)
        {
            Renderer r = all[i];
            if (!r) continue;
            if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
            if (r.GetComponentInParent<Canvas>() != null) continue;
            if (HasAncestorNamed(r.transform, "LuzCustomSkinModel") || HasAncestorNamed(r.transform, "LuzOutgoingFadeModel")) continue;

            if (r == primaryBodySmr)
            {
                bodyRenderers.Add(r);
                continue;
            }

            if (IsWeaponOrAccessoryRenderer(r, primaryBodySmr))
            {
                weaponRenderers.Add(r);
                continue;
            }

            SkinnedMeshRenderer smr = r as SkinnedMeshRenderer;
            if (smr != null && CountHumanoidSlots(smr.bones) >= 10)
                bodyRenderers.Add(r);
            else
                weaponRenderers.Add(r);
        }

        if (primaryBodySmr == null)
        {
            for (int i = 0; i < all.Length; i++)
            {
                SkinnedMeshRenderer smr = all[i] as SkinnedMeshRenderer;
                if (smr == null || HasAncestorNamed(smr.transform, "LuzCustomSkinModel") || HasAncestorNamed(smr.transform, "LuzOutgoingFadeModel"))
                    continue;
                if (primaryBodySmr == null || (smr.bones != null && smr.bones.Length > (primaryBodySmr.bones != null ? primaryBodySmr.bones.Length : 0)))
                    primaryBodySmr = smr;
            }
            if (primaryBodySmr != null && !bodyRenderers.Contains(primaryBodySmr))
            {
                weaponRenderers.Remove(primaryBodySmr);
                bodyRenderers.Add(primaryBodySmr);
            }
        }

        return primaryBodySmr;
    }

    static bool IsWeaponOrAccessoryRenderer(Renderer r, SkinnedMeshRenderer primaryBodySmr)
    {
        if (!r) return false;
        if (r == primaryBodySmr) return false;

        string n = (r.name ?? "").ToLowerInvariant();
        if (n.Contains("weapon") || n.Contains("sword") || n.Contains("shield") ||
            n.Contains("gun") || n.Contains("rifle") || n.Contains("spear") ||
            n.Contains("sheathe") || n.Contains("blade") || n.Contains("ribbon") ||
            n.Contains("gauntlet") || n.Contains("crescentrose") || n.Contains("myrtenaster") ||
            n.Contains("gambol") || n.Contains("magnhild") || n.Contains("launcher") ||
            n.Contains("stormflower") || n.Contains("ember"))
            return true;

        // MeshRenderer estatico parentado em osso de mao/antebraco (padrao de todas as armas nos prefabs)
        if (r is MeshRenderer)
        {
            Transform p = r.transform.parent;
            while (p != null)
            {
                string slot = CanonicalHumanoidSlot(p.name);
                if (slot == "l hand" || slot == "r hand" || slot == "l forearm" || slot == "r forearm")
                    return true;
                p = p.parent;
            }
            return true;
        }

        // SMR secundario com poucos ossos ou sem pelvis/spine/head (ex: Blake GambolShroud_Ribbon = 8 ossos, Yang_Gauntlet_Mesh = 16 ossos de braco/dedos)
        SkinnedMeshRenderer smr = r as SkinnedMeshRenderer;
        if (smr != null)
        {
            int hum = CountHumanoidSlots(smr.bones);
            if (hum < 10) return true;
        }

        return false;
    }

    internal static bool HasAncestorNamed(Transform t, string ancestorName)
    {
        while (t != null)
        {
            if (t.name == ancestorName) return true;
            t = t.parent;
        }
        return false;
    }

    static int CountHumanoidSlots(Transform[] bones)
    {
        if (bones == null || bones.Length == 0) return 0;
        var found = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < bones.Length; i++)
        {
            if (bones[i] == null) continue;
            string slot = CanonicalHumanoidSlot(bones[i].name);
            if (slot != null) found.Add(slot);
        }
        return found.Count;
    }

    // Normaliza nomes de ossos lidando com "Bip001 L Hand" (Ruby), "Jaune  L Hand" (espaco duplo no Jaune) e "<Char> L Hand"
    static string NormalizeBoneString(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var sb = new StringBuilder(raw.Length);
        bool prevSpace = true;
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c == '\'' || c == '"') continue;
            if (c == '_' || char.IsWhiteSpace(c))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(char.ToLowerInvariant(c));
                prevSpace = false;
            }
        }
        if (sb.Length > 0 && sb[sb.Length - 1] == ' ')
            sb.Length--;
        return sb.ToString();
    }

    static string CanonicalHumanoidSlot(string boneName)
    {
        string s = NormalizeBoneString(boneName);
        if (s.Length == 0) return null;

        // Ordem importa: spine1 antes de spine; evita falsos positivos como headnub, footsteps, foretwist, finger
        for (int i = 0; i < EssentialHumanoidSlots.Length; i++)
        {
            string slot = EssentialHumanoidSlots[i];
            if (s == slot || (s.Length > slot.Length && s[s.Length - slot.Length - 1] == ' ' && s.EndsWith(slot, StringComparison.Ordinal)))
                return slot;
        }
        if (s == "hips" || s.EndsWith(" hips", StringComparison.Ordinal))
            return "pelvis";
        if (s == "chest" || s.EndsWith(" chest", StringComparison.Ordinal))
            return "spine1";
        return null;
    }

    static string ExtractNormalizedSuffix(string boneName)
    {
        string s = NormalizeBoneString(boneName);
        int sp = s.IndexOf(' ');
        return sp >= 0 ? s.Substring(sp + 1) : s;
    }

    static Transform ResolveCharacterBone(string targetBoneName, Transform[] smrBones, Transform[] allTf, out int smrIndex, out string diagnostic)
    {
        smrIndex = -1;
        diagnostic = null;
        string normTarget = NormalizeBoneString(targetBoneName);
        string targetSlot = CanonicalHumanoidSlot(targetBoneName);
        string targetSuffix = ExtractNormalizedSuffix(targetBoneName);

        // 1) Busca prioritaria nos ossos do SMR do corpo (garante indice de bindpose exato!)
        if (smrBones != null && smrBones.Length > 0)
        {
            // 1a) Nome normalizado exato
            for (int i = 0; i < smrBones.Length; i++)
            {
                if (smrBones[i] != null && NormalizeBoneString(smrBones[i].name) == normTarget)
                {
                    smrIndex = i;
                    return smrBones[i];
                }
            }
            // 1b) Slot humanoide canonico (ex: "Weiss L Hand" -> slot "l hand" -> casa com "Bip001 L Hand" e "Jaune  L Hand")
            if (targetSlot != null)
            {
                int foundIdx = -1;
                int matches = 0;
                for (int i = 0; i < smrBones.Length; i++)
                {
                    if (smrBones[i] == null) continue;
                    if (CanonicalHumanoidSlot(smrBones[i].name) == targetSlot)
                    {
                        foundIdx = i;
                        matches++;
                    }
                }
                if (matches == 1)
                {
                    smrIndex = foundIdx;
                    return smrBones[foundIdx];
                }
                if (matches > 1)
                {
                    diagnostic = "Osso ambíguo no SMR para '" + targetBoneName + "' (slot '" + targetSlot + "' casou " + matches + " ossos)";
                    return null;
                }
            }
            // 1c) Sufixo normalizado por token completo (ex: "l finger0", "skirtbone00")
            if (!string.IsNullOrEmpty(targetSuffix))
            {
                int foundIdx = -1;
                int matches = 0;
                for (int i = 0; i < smrBones.Length; i++)
                {
                    if (smrBones[i] == null) continue;
                    string cand = NormalizeBoneString(smrBones[i].name);
                    if (cand == targetSuffix || (cand.Length > targetSuffix.Length &&
                        cand[cand.Length - targetSuffix.Length - 1] == ' ' && cand.EndsWith(targetSuffix, StringComparison.Ordinal)))
                    {
                        foundIdx = i;
                        matches++;
                    }
                }
                if (matches == 1)
                {
                    smrIndex = foundIdx;
                    return smrBones[foundIdx];
                }
                if (matches > 1)
                {
                    diagnostic = "Sufixo ambíguo no SMR para '" + targetBoneName + "' ('" + targetSuffix + "' casou " + matches + " ossos)";
                    return null;
                }
            }
        }

        // 2) Fallback na hierarquia viva de Transforms do PlayerCharacter (ignorando proxies antigos)
        if (allTf != null && allTf.Length > 0)
        {
            for (int i = 0; i < allTf.Length; i++)
            {
                Transform t = allTf[i];
                if (t == null || t.name.StartsWith("Proxy_", StringComparison.Ordinal)) continue;
                if (NormalizeBoneString(t.name) == normTarget)
                    return t;
            }
            if (targetSlot != null)
            {
                Transform found = null;
                int matches = 0;
                for (int i = 0; i < allTf.Length; i++)
                {
                    Transform t = allTf[i];
                    if (t == null || t.name.StartsWith("Proxy_", StringComparison.Ordinal)) continue;
                    if (CanonicalHumanoidSlot(t.name) == targetSlot)
                    {
                        found = t;
                        matches++;
                    }
                }
                if (matches == 1) return found;
                if (matches > 1)
                {
                    diagnostic = "Osso ambíguo na hierarquia para '" + targetBoneName + "' (slot '" + targetSlot + "' casou " + matches + " transforms)";
                    return null;
                }
            }
        }

        diagnostic = "Osso ausente: '" + targetBoneName + "'";
        return null;
    }

    // ---- Validacao Rapida a partir do Pre-Cache Zero-Travada & Commit Unificado ----

    static bool ValidatePrewarmedObjForActor(
        Transform actorRoot,
        PrewarmedSkinPackage pkg,
        out ValidatedObjPlan plan,
        out string error)
    {
        if (pkg.Kind == SkinKind.StaticModel)
        {
            plan = new ValidatedObjPlan
            {
                Kind = SkinKind.StaticModel,
                Parts = pkg.Parts,
                SharedStaticMeshes = pkg.SharedStaticMeshes,
                MeshStats = pkg.MeshStats,
                FwmMaterials = pkg.FwmMaterials,
                FwmTextures = pkg.FwmTextures
            };
            error = null;
            List<Renderer> bodyR, weaponR;
            plan.BodySmr = ClassifyActorRenderers(actorRoot, out bodyR, out weaponR);
            plan.BodyRenderers = bodyR;
            plan.WeaponRenderers = weaponR;
            plan.Diagnostics = "Modo estático (cache RAM, " + pkg.Parts.Count + " parte(s)).";
            return true;
        }

        bool ok = ValidateBoneRigForActor(actorRoot, pkg.BoneNames, pkg.ParentIdx, pkg.HeadPos, out plan, out error);
        if (plan != null)
        {
            plan.Kind = SkinKind.SkinnedModel;
            plan.Parts = pkg.Parts;
            plan.MeshStats = pkg.MeshStats;
            plan.FwmMaterials = pkg.FwmMaterials;
            plan.FwmTextures = pkg.FwmTextures;
        }
        return ok;
    }

    static bool ValidateBoneRigForActor(
        Transform actorRoot,
        string[] boneNames,
        int[] parentIdx,
        Vector3[] headPos,
        out ValidatedObjPlan plan,
        out string error)
    {
        plan = new ValidatedObjPlan();
        error = null;

        if (!actorRoot || boneNames == null || boneNames.Length < 2)
        {
            error = "Esqueleto inválido (< 2 ossos).";
            plan.Diagnostics = error;
            return false;
        }

        List<Renderer> bodyRenderers, weaponRenderers;
        SkinnedMeshRenderer bodySmr = ClassifyActorRenderers(actorRoot, out bodyRenderers, out weaponRenderers);
        plan.BodySmr = bodySmr;
        plan.BodyRenderers = bodyRenderers;
        plan.WeaponRenderers = weaponRenderers;

        Transform[] smrBones = bodySmr != null ? bodySmr.bones : null;
        Transform[] allTf = actorRoot.GetComponentsInChildren<Transform>(true);
        bool isPlayerTarget = actorRoot.GetComponent<PlayerCharacter>() != null;

        int total = boneNames.Length;
        var matchedTf = new Transform[total];
        var matchedSmrIdx = new int[total];
        var missingList = new List<string>();
        var missingEssential = new List<string>();
        int matchedCount = 0;
        int essentialReq = 0;
        int essentialHit = 0;
        bool hasPelvisOrSpine = false;

        for (int i = 0; i < total; i++)
        {
            int sIdx;
            string diag;
            Transform found = ResolveCharacterBone(boneNames[i], smrBones, allTf, out sIdx, out diag);
            matchedTf[i] = found;
            matchedSmrIdx[i] = sIdx;

            string cSlot = CanonicalHumanoidSlot(boneNames[i]);
            bool isEssential = cSlot != null || parentIdx[i] < 0;
            if (isEssential) essentialReq++;

            if (found != null)
            {
                matchedCount++;
                if (isEssential) essentialHit++;
                if (cSlot == "pelvis" || cSlot == "spine" || parentIdx[i] < 0)
                    hasPelvisOrSpine = true;
            }
            else
            {
                string msg = diag ?? ("'" + boneNames[i] + "' não encontrado");
                missingList.Add(msg);
                if (isEssential) missingEssential.Add(msg);
            }
        }

        plan.BoneNames = boneNames;
        plan.ParentIdx = parentIdx;
        plan.HeadPos = headPos;
        plan.MatchedSourceBones = matchedTf;
        plan.MatchedSmrIndices = matchedSmrIdx;
        plan.MatchedCount = matchedCount;
        plan.TotalBones = total;
        plan.EssentialMatched = essentialHit;
        plan.EssentialRequired = essentialReq;

        var diagSb = new StringBuilder();
        diagSb.Append("Corpo SMR='").Append(bodySmr ? bodySmr.name : "nenhum").Append("', ");
        diagSb.Append("Ossos=").Append(matchedCount).Append('/').Append(total);
        diagSb.Append(" (essenciais=").Append(essentialHit).Append('/').Append(essentialReq).Append(").");
        plan.Diagnostics = diagSb.ToString();

        if (matchedCount < 2)
        {
            error = "Apenas " + matchedCount + " osso(s) encontrado(s).";
            return false;
        }

        if (isPlayerTarget)
        {
            if (missingEssential.Count > 0)
            {
                error = "Ossos essenciais ausentes (" + missingEssential.Count + "): " + missingEssential[0];
                return false;
            }
        }
        else
        {
            // No modo Chaos (Grimm/NPCs), exige Pelvis/Spine + pelo menos 11 ossos essenciais (cobre Androids, Beowolf, Ursa, Creep, Shopkeep mantendo filhos nao mapeados rigidos no pai!)
            if (!hasPelvisOrSpine || essentialHit < Mathf.Min(11, essentialReq))
            {
                error = "Criatura sem ossos humanoides suficientes (" + essentialHit + "/" + essentialReq + ").";
                return false;
            }
        }

        return true;
    }

    void CommitValidatedObjPlan(
        Transform actorRoot,
        ValidatedObjPlan plan,
        Dictionary<string, Texture2D> texByName,
        Texture2D fallbackMain,
        Texture2D fallbackNormal,
        Texture2D fallbackEmission,
        Color? tint,
        bool hideWeapon)
    {
        // 1) Salva estado anterior e ajusta culling de Animator / Animation
        Animator[] animators = actorRoot.GetComponentsInChildren<Animator>(true);
        for (int i = 0; i < animators.Length; i++)
        {
            Animator a = animators[i];
            if (!a) continue;
            animatorBackups.Add(new AnimatorStateBackup { Target = a, PreviousCulling = a.cullingMode });
            a.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        }
        Animation[] legacyAnims = actorRoot.GetComponentsInChildren<Animation>(true);
        for (int i = 0; i < legacyAnims.Length; i++)
        {
            Animation a = legacyAnims[i];
            if (!a) continue;
            legacyAnimBackups.Add(new LegacyAnimStateBackup { Target = a, PreviousCulling = a.cullingType });
            a.cullingType = AnimationCullingType.AlwaysAnimate;
        }

        // 2) Oculta renderers do CORPO (e armas se solicitado)
        for (int i = 0; i < plan.BodyRenderers.Count; i++)
            HideAndBackupRenderer(plan.BodyRenderers[i]);

        if (hideWeapon)
        {
            for (int i = 0; i < plan.WeaponRenderers.Count; i++)
                HideAndBackupRenderer(plan.WeaponRenderers[i]);
        }

        // 3) Raiz do modelo customizado
        GameObject root = new GameObject("LuzCustomSkinModel");
        root.transform.SetParent(actorRoot, false);
        root.transform.localPosition = Vector3.zero;
        root.transform.localRotation = Quaternion.identity;
        root.transform.localScale = Vector3.one;
        spawnedObjects.Add(root);

        Transform[] skinBones = null;
        Matrix4x4[] bindPoses = null;
        Transform rootBone = root.transform;

        // 4) Constroi esqueleto proxy para SkinnedModel ou PlayableCharacterClone
        if (plan.Kind == SkinKind.SkinnedModel || plan.Kind == SkinKind.PlayableCharacterClone)
        {
            int totalBones = plan.TotalBones;
            SkinnedMeshRenderer origSmr = plan.BodySmr;
            Matrix4x4[] origBp = (origSmr != null && origSmr.sharedMesh != null) ? origSmr.sharedMesh.bindposes : null;
            Matrix4x4 meshToPlayer = origSmr != null
                ? (actorRoot.worldToLocalMatrix * origSmr.transform.localToWorldMatrix)
                : Matrix4x4.identity;

            var rig = new ProxyBoneRig
            {
                PlayerTf = actorRoot,
                ProxyBones = new Transform[totalBones],
                SourceBones = plan.MatchedSourceBones,
                BoneNames = plan.BoneNames,
                ParentIdx = plan.ParentIdx,
                HeadPos = plan.HeadPos,
                CharRestPos = new Vector3[totalBones],
                CharRestRot = new Quaternion[totalBones],
                QPoseFix = new Quaternion[totalBones]
            };

            skinBones = rig.ProxyBones;
            bindPoses = new Matrix4x4[totalBones];
            Matrix4x4 playerL2W = actorRoot.localToWorldMatrix;

            for (int i = 0; i < totalBones; i++)
            {
                GameObject bgo = new GameObject("Proxy_" + plan.BoneNames[i]);
                bgo.transform.SetParent(root.transform, false);
                bgo.transform.localPosition = plan.HeadPos[i];
                bgo.transform.localRotation = Quaternion.identity;
                bgo.transform.localScale = Vector3.one;
                rig.ProxyBones[i] = bgo.transform;
                bindPoses[i] = bgo.transform.worldToLocalMatrix * playerL2W;
                if (plan.ParentIdx[i] < 0 && rootBone == root.transform)
                    rootBone = bgo.transform;
            }

            for (int i = 0; i < totalBones; i++)
            {
                int p = plan.ParentIdx[i];
                if (p >= 0 && p < totalBones)
                    rig.ProxyBones[i].SetParent(rig.ProxyBones[p], true);
            }

            Quaternion invPlayerRot = Quaternion.Inverse(actorRoot.rotation);
            for (int i = 0; i < totalBones; i++)
            {
                int origIdx = plan.MatchedSmrIndices[i];
                Transform found = plan.MatchedSourceBones[i];

                if (origIdx >= 0 && origBp != null && origIdx < origBp.Length)
                {
                    Matrix4x4 mRest = meshToPlayer * origBp[origIdx].inverse;
                    rig.CharRestPos[i] = new Vector3(mRest.m03, mRest.m13, mRest.m23);
                    rig.CharRestRot[i] = QuaternionFromMatrix(mRest);
                }
                else if (found != null)
                {
                    rig.CharRestPos[i] = actorRoot.InverseTransformPoint(found.position);
                    rig.CharRestRot[i] = invPlayerRot * found.rotation;
                }
                else
                {
                    rig.CharRestPos[i] = plan.HeadPos[i];
                    rig.CharRestRot[i] = Quaternion.identity;
                }
                rig.QPoseFix[i] = Quaternion.identity;
            }

            for (int i = 0; i < totalBones; i++)
            {
                if (plan.MatchedSourceBones[i] == null) continue;
                string slot = CanonicalHumanoidSlot(plan.BoneNames[i]) ?? "";
                bool isLimbSeg = slot.EndsWith("clavicle", StringComparison.Ordinal) ||
                                 slot.EndsWith("upperarm", StringComparison.Ordinal) ||
                                 slot.EndsWith("forearm", StringComparison.Ordinal) ||
                                 slot.EndsWith("thigh", StringComparison.Ordinal) ||
                                 slot.EndsWith("calf", StringComparison.Ordinal);
                if (!isLimbSeg) continue;
                for (int c = 0; c < totalBones; c++)
                {
                    if (plan.ParentIdx[c] == i && plan.MatchedSourceBones[c] != null)
                    {
                        Vector3 dSkin = plan.HeadPos[c] - plan.HeadPos[i];
                        Vector3 dChar = rig.CharRestPos[c] - rig.CharRestPos[i];
                        if (dSkin.sqrMagnitude > 1e-6f && dChar.sqrMagnitude > 1e-6f)
                            rig.QPoseFix[i] = Quaternion.FromToRotation(dSkin.normalized, dChar.normalized);
                        break;
                    }
                }
            }
            for (int i = 0; i < totalBones; i++)
            {
                string slot = CanonicalHumanoidSlot(plan.BoneNames[i]) ?? "";
                if ((slot.EndsWith("hand", StringComparison.Ordinal) || slot.EndsWith("foot", StringComparison.Ordinal)) &&
                    plan.ParentIdx[i] >= 0)
                {
                    rig.QPoseFix[i] = rig.QPoseFix[plan.ParentIdx[i]];
                }
            }

            CacheLegacyAnimStates(rig);
            activeRig = rig;
            BindWeapons(rig, plan);
            AddGauntlets(rig, plan, root.transform, hideWeapon);
        }

        // 5a) Caso PlayableCharacterClone: reaproveita Mesh + SharedMaterials nativos com bindposes leves em clone de Mesh (sem disco!)
        if (plan.Kind == SkinKind.PlayableCharacterClone && plan.PlayableTpl != null)
        {
            Mesh meshCopy = UnityEngine.Object.Instantiate(plan.PlayableTpl.BodyMesh);
            meshCopy.name = "LuzPlayableClone_" + plan.PlayableTpl.CharKey;
            Matrix4x4 m2r = plan.PlayableTpl.MeshToRoot;
            var adjustedBp = new Matrix4x4[bindPoses.Length];
            for (int bi = 0; bi < bindPoses.Length; bi++)
                adjustedBp[bi] = bindPoses[bi] * m2r;
            meshCopy.bindposes = adjustedBp;
            loadedMeshes.Add(meshCopy);

            GameObject part = new GameObject("Part_0");
            part.transform.SetParent(root.transform, false);
            SkinnedMeshRenderer smr = part.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = meshCopy;
            smr.bones = skinBones;
            smr.rootBone = rootBone;

            // Clona materiais nativos para esta instancia (permite Transformacao por Aura sem poluir o prefab compartilhado!)
            Material[] tplMats = plan.PlayableTpl.SharedMaterials;
            if (tplMats != null && tplMats.Length > 0)
            {
                var clonedMats = new Material[tplMats.Length];
                for (int mi = 0; mi < tplMats.Length; mi++)
                {
                    if (tplMats[mi] != null)
                    {
                        var cm = new Material(tplMats[mi]);
                        cm.name = tplMats[mi].name;
                        spawnedMaterials.Add(cm);
                        RegisterAuraReactiveMaterial(cm);
                        clonedMats[mi] = cm;
                    }
                }
                smr.sharedMaterials = clonedMats;
            }
            smr.updateWhenOffscreen = true;
            Tick();
            return;
        }

        // 5b) Caso OBJ Skinned ou Static (usa SharedStaticMeshes do Pre-Cache se estatico!)
        Material[] fwmMats = null;
        if (plan.FwmMaterials != null)
        {
            fwmMats = new Material[plan.FwmMaterials.Length];
            for (int i = 0; i < fwmMats.Length; i++)
                fwmMats[i] = BuildFwmMaterial(plan.FwmMaterials[i], plan.FwmTextures, tint);
        }
        Material defaultMat = fwmMats != null ? null : BuildCustomSkinMaterial(fallbackMain, fallbackNormal, fallbackEmission, tint);
        var matBySubmesh = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < plan.Parts.Count; i++)
        {
            ObjSubmeshData sub = plan.Parts[i];
            Material partMat = defaultMat;
            if (fwmMats != null)
            {
                partMat = fwmMats[sub.FwmMaterial];
            }
            else if (!string.IsNullOrEmpty(sub.MaterialName) && texByName != null)
            {
                if (!matBySubmesh.TryGetValue(sub.MaterialName, out partMat))
                {
                    Texture2D subMain = FindMatching(texByName, CleanName(sub.MaterialName), "Part_" + i) ?? fallbackMain;
                    if (subMain != fallbackMain && subMain != null)
                    {
                        partMat = BuildCustomSkinMaterial(subMain, fallbackNormal, fallbackEmission, tint);
                        matBySubmesh[sub.MaterialName] = partMat;
                    }
                    else
                    {
                        partMat = defaultMat;
                        matBySubmesh[sub.MaterialName] = defaultMat;
                    }
                }
            }

            GameObject part = new GameObject("Part_" + i);
            part.transform.SetParent(root.transform, false);
            if (skinBones != null && sub.BoneWeights != null && sub.BoneWeights.Length == sub.Vertices.Length)
            {
                var mesh = new Mesh();
                mesh.name = "LuzSkinMesh_" + i;
                mesh.vertices = sub.Vertices;
                mesh.normals = sub.Normals;
                mesh.uv = sub.UVs;
                if (sub.Tangents != null) mesh.tangents = sub.Tangents;
                mesh.boneWeights = sub.BoneWeights;
                mesh.bindposes = bindPoses;
                mesh.triangles = sub.Triangles;
                mesh.RecalculateBounds();
                loadedMeshes.Add(mesh);

                SkinnedMeshRenderer smr = part.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = mesh;
                smr.bones = skinBones;
                smr.rootBone = rootBone;
                smr.sharedMaterial = partMat;
                smr.updateWhenOffscreen = true;
            }
            else
            {
                Mesh staticMesh = (plan.SharedStaticMeshes != null && i < plan.SharedStaticMeshes.Length && plan.SharedStaticMeshes[i] != null)
                    ? plan.SharedStaticMeshes[i]
                    : null;
                if (staticMesh == null)
                {
                    staticMesh = new Mesh();
                    staticMesh.name = "LuzStaticMesh_" + i;
                    staticMesh.vertices = sub.Vertices;
                    staticMesh.normals = sub.Normals;
                    staticMesh.uv = sub.UVs;
                    if (sub.Tangents != null) staticMesh.tangents = sub.Tangents;
                    staticMesh.triangles = sub.Triangles;
                    staticMesh.RecalculateBounds();
                    loadedMeshes.Add(staticMesh);
                }

                MeshFilter mf = part.AddComponent<MeshFilter>();
                mf.sharedMesh = staticMesh;
                MeshRenderer mr = part.AddComponent<MeshRenderer>();
                mr.sharedMaterial = partMat;
            }
        }

        Tick();
    }

    static Shader s_actorFallbackShader;

    Shader FindActorTexturedShader()
    {
        if (s_actorFallbackShader) return s_actorFallbackShader;
        if (!trackedActor) return null;
        Renderer[] rs = trackedActor.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < rs.Length; i++)
        {
            Material[] ms = rs[i] ? rs[i].sharedMaterials : null;
            if (ms == null) continue;
            for (int k = 0; k < ms.Length; k++)
            {
                Material m = ms[k];
                if (m && m.shader && m.shader.isSupported && m.HasProperty("_MainTex") && !spawnedMaterials.Contains(m))
                {
                    s_actorFallbackShader = m.shader;
                    return s_actorFallbackShader;
                }
            }
        }
        return null;
    }

    Material BuildCustomSkinMaterial(Texture2D mainTex, Texture2D normalTex, Texture2D emissionTex, Color? tint)
    {
        Shader sh = Shader.Find("Standard");
        if (!sh || !sh.isSupported) sh = Shader.Find("Diffuse");
        if (!sh || !sh.isSupported) sh = Shader.Find("Legacy Shaders/Diffuse");
        // Fallback anti-magenta: shaders nao incluidos no build do jogo retornam null/unsupported.
        // Reaproveita o shader real do corpo do personagem (garantidamente presente e compilado).
        if (!sh || !sh.isSupported) sh = FindActorTexturedShader();
        if (!sh) sh = Shader.Find("Unlit/Texture");
        var mat = new Material(sh);
        if (mainTex != null && mat.HasProperty("_MainTex")) mat.mainTexture = mainTex;
        if (normalTex != null && mat.HasProperty("_BumpMap"))
        {
            mat.SetTexture("_BumpMap", normalTex);
            mat.EnableKeyword("_NORMALMAP");
        }
        if (emissionTex != null && mat.HasProperty("_EmissionMap"))
        {
            mat.SetTexture("_EmissionMap", emissionTex);
            // A cor de brilho comeca preta no Standard e apagava o mapa
            if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", Color.white);
            mat.EnableKeyword("_EMISSION");
        }
        if (tint.HasValue && mat.HasProperty("_Color")) mat.color = tint.Value;
        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.25f);
        spawnedMaterials.Add(mat);
        RegisterAuraReactiveMaterial(mat);
        return mat;
    }

    void BackupRendererStateIfNeeded(Renderer r)
    {
        if (!r) return;
        for (int i = 0; i < rendererBackups.Count; i++)
        {
            if (rendererBackups[i].Target == r) return;
        }
        var smr = r as SkinnedMeshRenderer;
        rendererBackups.Add(new RendererStateBackup
        {
            Target = r,
            WasEnabled = r.enabled,
            HadOffscreenFlag = smr != null,
            WasUpdateWhenOffscreen = smr != null && smr.updateWhenOffscreen,
            OriginalSharedMaterials = r.sharedMaterials
        });
    }

    void HideAndBackupRenderer(Renderer r)
    {
        if (!r) return;
        BackupRendererStateIfNeeded(r);
        if (r.enabled) r.enabled = false;
        if (!hiddenRenderers.Contains(r))
            hiddenRenderers.Add(r);
    }

    void RestoreSingleRendererVisibility(Renderer r)
    {
        if (!r) return;
        for (int i = 0; i < rendererBackups.Count; i++)
        {
            if (rendererBackups[i].Target == r)
            {
                r.enabled = rendererBackups[i].WasEnabled;
                return;
            }
        }
        r.enabled = true;
    }

    void BackupMaterialIfNeeded(Material m)
    {
        if (!m || materialBackups.ContainsKey(m)) return;
        string[] kw = m.shaderKeywords;
        string[] kwCopy = kw != null ? (string[])kw.Clone() : new string[0];
        materialBackups[m] = new MaterialStateBackup
        {
            Target = m,
            HasMainTex = m.HasProperty("_MainTex"),
            MainTex = m.HasProperty("_MainTex") ? m.mainTexture : null,
            HasBumpMap = m.HasProperty("_BumpMap"),
            BumpMap = m.HasProperty("_BumpMap") ? m.GetTexture("_BumpMap") : null,
            HasEmissionMap = m.HasProperty("_EmissionMap"),
            EmissionMap = m.HasProperty("_EmissionMap") ? m.GetTexture("_EmissionMap") : null,
            HasColor = m.HasProperty("_Color"),
            Color = m.HasProperty("_Color") ? m.color : Color.white,
            Keywords = kwCopy
        };
    }

    // ---- Loaders & Validadores de Pesos, Ossos e OBJ com Deduplicacao por Valor ----

    static bool TryReadWeightsHeader(string path, out string[] boneNames)
    {
        boneNames = null;
        if (!File.Exists(path)) return false;
        try
        {
            using (var sr = new StreamReader(path))
            {
                string line = sr.ReadLine();
                if (line == null || !line.StartsWith("BONES:")) return false;
                boneNames = line.Substring(6).Split('|');
                return boneNames.Length > 0;
            }
        }
        catch { return false; }
    }

    static bool LoadAndValidateWeights(string path, out string[] boneNames, out BoneWeight[] weights, out string error)
    {
        boneNames = null;
        weights = null;
        error = null;
        try
        {
            var list = new List<BoneWeight>(18000);
            var inv = CultureInfo.InvariantCulture;
            using (var sr = new StreamReader(path))
            {
                string line = sr.ReadLine();
                if (line == null || !line.StartsWith("BONES:"))
                {
                    error = "weights.txt sem cabeçalho BONES:.";
                    return false;
                }
                boneNames = line.Substring(6).Split('|');
                int boneCount = boneNames.Length;
                if (boneCount == 0)
                {
                    error = "weights.txt não declara nenhum osso.";
                    return false;
                }

                int row = 0;
                while ((line = sr.ReadLine()) != null)
                {
                    if (line.Length == 0) continue;
                    row++;
                    string[] p = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length < 8)
                    {
                        error = "weights.txt linha " + (row + 1) + " incompleta (esperado 8 colunas).";
                        return false;
                    }
                    int i0, i1, i2, i3;
                    float w0, w1, w2, w3;
                    if (!int.TryParse(p[0], out i0) || !float.TryParse(p[1], NumberStyles.Float, inv, out w0) ||
                        !int.TryParse(p[2], out i1) || !float.TryParse(p[3], NumberStyles.Float, inv, out w1) ||
                        !int.TryParse(p[4], out i2) || !float.TryParse(p[5], NumberStyles.Float, inv, out w2) ||
                        !int.TryParse(p[6], out i3) || !float.TryParse(p[7], NumberStyles.Float, inv, out w3))
                    {
                        error = "weights.txt linha " + (row + 1) + " contém número inválido.";
                        return false;
                    }

                    if (i0 < 0 || i0 >= boneCount || i1 < 0 || i1 >= boneCount ||
                        i2 < 0 || i2 >= boneCount || i3 < 0 || i3 >= boneCount)
                    {
                        error = "weights.txt linha " + (row + 1) + " referencia índice de osso fora de 0.." + (boneCount - 1) + ".";
                        return false;
                    }

                    w0 = Mathf.Max(0f, w0); w1 = Mathf.Max(0f, w1); w2 = Mathf.Max(0f, w2); w3 = Mathf.Max(0f, w3);
                    float sum = w0 + w1 + w2 + w3;
                    if (sum <= 1e-6f)
                    {
                        i0 = 0; w0 = 1f; w1 = w2 = w3 = 0f;
                    }
                    else
                    {
                        float invSum = 1f / sum;
                        w0 *= invSum; w1 *= invSum; w2 *= invSum; w3 *= invSum;
                    }

                    list.Add(new BoneWeight
                    {
                        boneIndex0 = i0, weight0 = w0,
                        boneIndex1 = i1, weight1 = w1,
                        boneIndex2 = i2, weight2 = w2,
                        boneIndex3 = i3, weight3 = w3
                    });
                }
            }
            if (list.Count == 0)
            {
                error = "weights.txt não possui pesos de vértices.";
                return false;
            }
            weights = list.ToArray();
            return true;
        }
        catch (Exception ex)
        {
            error = "Falha ao ler weights.txt: " + ex.Message;
            return false;
        }
    }

    static bool LoadAndValidateBonesDef(string path, int expectedCount, out int[] parentIdx, out Vector3[] headPos, out string error)
    {
        parentIdx = new int[expectedCount];
        headPos = new Vector3[expectedCount];
        error = null;
        try
        {
            var inv = CultureInfo.InvariantCulture;
            string[] lines = File.ReadAllLines(path);
            int idx = 0;
            int rootCount = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i].Trim();
                if (raw.Length == 0) continue;
                string[] p = raw.Split('|');
                if (p.Length < 5)
                {
                    error = "bones.txt linha " + (i + 1) + " inválida (esperado Nome|Pai|X|Y|Z).";
                    return false;
                }
                if (idx >= expectedCount)
                {
                    error = "bones.txt tem mais ossos que o cabeçalho de weights.txt (" + expectedCount + ").";
                    return false;
                }

                int parent;
                float hx, hy, hz;
                if (!int.TryParse(p[1], out parent) ||
                    !float.TryParse(p[2], NumberStyles.Float, inv, out hx) ||
                    !float.TryParse(p[3], NumberStyles.Float, inv, out hy) ||
                    !float.TryParse(p[4], NumberStyles.Float, inv, out hz))
                {
                    error = "bones.txt linha " + (i + 1) + " contém valores numéricos inválidos.";
                    return false;
                }
                if (parent < -1 || parent >= expectedCount || parent == idx)
                {
                    error = "bones.txt osso #" + idx + " tem índice de pai inválido (" + parent + ").";
                    return false;
                }
                if (parent < 0) rootCount++;

                parentIdx[idx] = parent;
                headPos[idx] = new Vector3(hx, hy, hz);
                idx++;
            }

            if (idx != expectedCount)
            {
                error = "bones.txt declara " + idx + " osso(s), mas weights.txt espera " + expectedCount + ".";
                return false;
            }
            if (rootCount == 0)
            {
                error = "bones.txt não possui osso raiz (pai -1).";
                return false;
            }

            // Verifica ciclos na hierarquia pai->filho
            for (int i = 0; i < expectedCount; i++)
            {
                int cur = parentIdx[i];
                int hops = 0;
                while (cur >= 0)
                {
                    if (++hops > expectedCount)
                    {
                        error = "bones.txt contém ciclo de hierarquia no osso #" + i + ".";
                        return false;
                    }
                    cur = parentIdx[cur];
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            error = "Falha ao ler bones.txt: " + ex.Message;
            return false;
        }
    }

    static List<ObjSubmeshData> LoadAndDeduplicateObj(string path, BoneWeight[] rawWeights, int boneCount, out string statsReport, out string error)
    {
        statsReport = "";
        error = null;

        var sw = Stopwatch.StartNew();
        var rawV = new List<Vector3>(18000);
        var rawVn = new List<Vector3>(18000);
        var rawVt = new List<Vector2>(36000);

        // Agrupa triangulos por material (usemtl) mantendo ordem e deduplicando globalmente antes de particionar em <= 65000 vertices
        var trisByMat = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        var matOrder = new List<string>();
        string currentMat = "";

        var globalVerts = new List<Vector3>(24000);
        var globalNorms = new List<Vector3>(24000);
        var globalUvs = new List<Vector2>(24000);
        var globalBws = new List<BoneWeight>(rawWeights != null ? 24000 : 0);
        var dedupMap = new Dictionary<DedupKey, int>(24000);

        int faceCorners = 0;
        bool hasAnyUv = false;
        bool hasAnyNormal = false;
        int[] fIdxBuf = new int[16];

        try
        {
            using (var sr = new StreamReader(path))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    int len = line.Length;
                    if (len < 2) continue;

                    char c0 = line[0];
                    if (c0 == 'v')
                    {
                        char c1 = line[1];
                        if (c1 == ' ')
                        {
                            float x, y, z;
                            if (TryParseVec3Fast(line, 2, out x, out y, out z))
                                rawV.Add(new Vector3(x, y, z));
                        }
                        else if (c1 == 'n' && len > 3 && line[2] == ' ')
                        {
                            float x, y, z;
                            if (TryParseVec3Fast(line, 3, out x, out y, out z))
                                rawVn.Add(new Vector3(x, y, z));
                        }
                        else if (c1 == 't' && len > 3 && line[2] == ' ')
                        {
                            float u, v;
                            if (TryParseVec2Fast(line, 3, out u, out v))
                                rawVt.Add(new Vector2(u, v));
                        }
                    }
                    else if (c0 == 'u' && line.StartsWith("usemtl ", StringComparison.Ordinal))
                    {
                        currentMat = line.Substring(7).Trim();
                    }
                    else if (c0 == 'f' && line[1] == ' ')
                    {
                        List<int> matTris;
                        if (!trisByMat.TryGetValue(currentMat, out matTris))
                        {
                            matTris = new List<int>(36000);
                            trisByMat[currentMat] = matTris;
                            matOrder.Add(currentMat);
                        }

                        int cornerCount = 0;
                        int pos = 2;
                        while (pos < len)
                        {
                            while (pos < len && (line[pos] == ' ' || line[pos] == '\t')) pos++;
                            if (pos >= len) break;
                            int start = pos;
                            while (pos < len && line[pos] != ' ' && line[pos] != '\t') pos++;

                            string tok = line.Substring(start, pos - start);
                            faceCorners++;

                            int vi, ti, ni;
                            if (!TryParseFaceToken(tok, rawV.Count, rawVt.Count, rawVn.Count, out vi, out ti, out ni))
                            {
                                error = "Índice de face fora dos limites em model.obj ('" + tok + "').";
                                return null;
                            }

                            Vector2 uv = Vector2.zero;
                            if (ti >= 0)
                            {
                                uv = rawVt[ti];
                                hasAnyUv = true;
                            }

                            Vector3 norm = Vector3.up;
                            if (ni >= 0)
                            {
                                norm = rawVn[ni];
                                hasAnyNormal = true;
                            }

                            var key = new DedupKey
                            {
                                PosIdx = vi,
                                UQ = ti >= 0 ? Mathf.RoundToInt(uv.x * 1000000f) : int.MinValue,
                                VQ = ti >= 0 ? Mathf.RoundToInt(uv.y * 1000000f) : int.MinValue,
                                NX = ni >= 0 ? Mathf.RoundToInt(norm.x * 100000f) : int.MinValue,
                                NY = ni >= 0 ? Mathf.RoundToInt(norm.y * 100000f) : int.MinValue,
                                NZ = ni >= 0 ? Mathf.RoundToInt(norm.z * 100000f) : int.MinValue
                            };

                            int gIdx;
                            if (!dedupMap.TryGetValue(key, out gIdx))
                            {
                                gIdx = globalVerts.Count;
                                dedupMap[key] = gIdx;
                                globalVerts.Add(rawV[vi]);
                                globalUvs.Add(uv);
                                globalNorms.Add(norm);
                                if (rawWeights != null)
                                {
                                    if (vi >= rawWeights.Length)
                                    {
                                        error = "weights.txt tem " + rawWeights.Length + " vértices, mas model.obj referencia o vértice #" + (vi + 1) + ".";
                                        return null;
                                    }
                                    globalBws.Add(rawWeights[vi]);
                                }
                            }

                            if (cornerCount >= fIdxBuf.Length)
                                Array.Resize(ref fIdxBuf, fIdxBuf.Length * 2);
                            fIdxBuf[cornerCount++] = gIdx;
                        }

                        if (cornerCount < 3) continue;
                        // Preserva orientacao exata das faces (winding order original: 0, i+1, i)
                        for (int i = 1; i + 1 < cornerCount; i++)
                        {
                            matTris.Add(fIdxBuf[0]);
                            matTris.Add(fIdxBuf[i + 1]);
                            matTris.Add(fIdxBuf[i]);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            error = "Erro ao ler model.obj: " + ex.Message;
            return null;
        }

        if (rawV.Count == 0 || globalVerts.Count == 0 || matOrder.Count == 0)
        {
            error = "model.obj vazio ou sem faces válidas.";
            return null;
        }

        if (rawWeights != null && rawWeights.Length != rawV.Count)
        {
            error = "Contagem divergente: model.obj possui " + rawV.Count + " posições ('v'), mas weights.txt possui " + rawWeights.Length + " linhas.";
            return null;
        }

        // Particiona os vertices deduplicados em partes <= 64998 vertices (limite Mesh 16-bit do Unity 5.x)
        const int MaxVertsPerPart = 64998;
        var parts = new List<ObjSubmeshData>();
        var localMap = new Dictionary<int, int>(Math.Min(globalVerts.Count, MaxVertsPerPart));

        for (int m = 0; m < matOrder.Count; m++)
        {
            string matName = matOrder[m];
            List<int> srcTris = trisByMat[matName];
            if (srcTris.Count < 3) continue;

            // Caso comum e ultra-rapido: tudo cabe em 1 unica malha e so existe 1 material!
            if (matOrder.Count == 1 && globalVerts.Count <= MaxVertsPerPart)
            {
                Vector3[] nArr = globalNorms.ToArray();
                if (!hasAnyNormal) RecalculateNormalsCPU(globalVerts, srcTris, nArr);

                parts.Add(new ObjSubmeshData
                {
                    MaterialName = matName,
                    Vertices = globalVerts.ToArray(),
                    Normals = nArr,
                    UVs = hasAnyUv ? globalUvs.ToArray() : new Vector2[globalVerts.Count],
                    BoneWeights = rawWeights != null ? globalBws.ToArray() : null,
                    Triangles = srcTris.ToArray()
                });
                break;
            }

            localMap.Clear();
            var pVerts = new List<Vector3>();
            var pNorms = new List<Vector3>();
            var pUvs = new List<Vector2>();
            var pBws = rawWeights != null ? new List<BoneWeight>() : null;
            var pTris = new List<int>();

            for (int t = 0; t + 2 < srcTris.Count; t += 3)
            {
                if (pVerts.Count + 3 > MaxVertsPerPart)
                {
                    FlushSubmeshPart(parts, matName, pVerts, pNorms, pUvs, pBws, pTris, hasAnyNormal, hasAnyUv);
                    localMap.Clear();
                }

                for (int k = 0; k < 3; k++)
                {
                    int gIdx = srcTris[t + k];
                    int lIdx;
                    if (!localMap.TryGetValue(gIdx, out lIdx))
                    {
                        lIdx = pVerts.Count;
                        localMap[gIdx] = lIdx;
                        pVerts.Add(globalVerts[gIdx]);
                        pNorms.Add(globalNorms[gIdx]);
                        pUvs.Add(globalUvs[gIdx]);
                        if (pBws != null) pBws.Add(globalBws[gIdx]);
                    }
                    pTris.Add(lIdx);
                }
            }
            FlushSubmeshPart(parts, matName, pVerts, pNorms, pUvs, pBws, pTris, hasAnyNormal, hasAnyUv);
        }

        sw.Stop();
        int afterVerts = 0;
        for (int i = 0; i < parts.Count; i++) afterVerts += parts[i].Vertices.Length;

        statsReport = string.Format(CultureInfo.InvariantCulture,
            "OBJ: cantos={0} -> {1} verts/{2} parte(s) | carga={3:F1} ms",
            faceCorners, afterVerts, parts.Count, sw.Elapsed.TotalMilliseconds);

        return parts;
    }

    static void FlushSubmeshPart(
        List<ObjSubmeshData> parts,
        string matName,
        List<Vector3> pVerts,
        List<Vector3> pNorms,
        List<Vector2> pUvs,
        List<BoneWeight> pBws,
        List<int> pTris,
        bool hasAnyNormal,
        bool hasAnyUv)
    {
        if (pVerts.Count == 0 || pTris.Count == 0) return;
        Vector3[] nArr = pNorms.ToArray();
        if (!hasAnyNormal) RecalculateNormalsCPU(pVerts, pTris, nArr);

        parts.Add(new ObjSubmeshData
        {
            MaterialName = matName,
            Vertices = pVerts.ToArray(),
            Normals = nArr,
            UVs = hasAnyUv ? pUvs.ToArray() : new Vector2[pVerts.Count],
            BoneWeights = pBws != null ? pBws.ToArray() : null,
            Triangles = pTris.ToArray()
        });

        pVerts.Clear();
        pNorms.Clear();
        pUvs.Clear();
        if (pBws != null) pBws.Clear();
        pTris.Clear();
    }

    static void RecalculateNormalsCPU(List<Vector3> verts, List<int> tris, Vector3[] outNormals)
    {
        for (int i = 0; i < outNormals.Length; i++) outNormals[i] = Vector3.zero;
        for (int t = 0; t + 2 < tris.Count; t += 3)
        {
            int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
            Vector3 n = Vector3.Cross(verts[i1] - verts[i0], verts[i2] - verts[i0]);
            outNormals[i0] += n;
            outNormals[i1] += n;
            outNormals[i2] += n;
        }
        for (int i = 0; i < outNormals.Length; i++)
        {
            float m = outNormals[i].sqrMagnitude;
            outNormals[i] = m > 1e-12f ? outNormals[i].normalized : Vector3.up;
        }
    }

    static bool TryParseFaceToken(string tok, int vCount, int vtCount, int vnCount, out int vi, out int ti, out int ni)
    {
        vi = -1; ti = -1; ni = -1;
        int s1 = tok.IndexOf('/');
        if (s1 < 0)
        {
            if (!TryParseIntFast(tok, 0, tok.Length, out vi)) return false;
        }
        else
        {
            if (!TryParseIntFast(tok, 0, s1, out vi)) return false;
            int s2 = tok.IndexOf('/', s1 + 1);
            if (s2 < 0)
            {
                if (s1 + 1 < tok.Length && !TryParseIntFast(tok, s1 + 1, tok.Length, out ti)) return false;
            }
            else
            {
                if (s2 > s1 + 1 && !TryParseIntFast(tok, s1 + 1, s2, out ti)) return false;
                if (s2 + 1 < tok.Length && !TryParseIntFast(tok, s2 + 1, tok.Length, out ni)) return false;
            }
        }

        vi = vi > 0 ? vi - 1 : vCount + vi;
        if (vi < 0 || vi >= vCount) return false;

        if (ti != -1)
        {
            ti = ti > 0 ? ti - 1 : vtCount + ti;
            if (ti < 0 || ti >= vtCount) return false;
        }
        if (ni != -1)
        {
            ni = ni > 0 ? ni - 1 : vnCount + ni;
            if (ni < 0 || ni >= vnCount) return false;
        }
        return true;
    }

    static bool TryParseIntFast(string s, int start, int end, out int result)
    {
        result = 0;
        if (start >= end) return false;
        bool neg = false;
        int i = start;
        if (s[i] == '-') { neg = true; i++; }
        else if (s[i] == '+') { i++; }
        if (i >= end) return false;
        int val = 0;
        for (; i < end; i++)
        {
            int d = s[i] - '0';
            if (d < 0 || d > 9) return false;
            val = val * 10 + d;
        }
        result = neg ? -val : val;
        return true;
    }

    static bool TryParseVec3Fast(string line, int startIdx, out float x, out float y, out float z)
    {
        x = y = z = 0f;
        int p = startIdx;
        return TryNextFloat(line, ref p, out x) &&
               TryNextFloat(line, ref p, out y) &&
               TryNextFloat(line, ref p, out z);
    }

    static bool TryParseVec2Fast(string line, int startIdx, out float u, out float v)
    {
        u = v = 0f;
        int p = startIdx;
        return TryNextFloat(line, ref p, out u) &&
               TryNextFloat(line, ref p, out v);
    }

    static bool TryNextFloat(string s, ref int pos, out float val)
    {
        val = 0f;
        int len = s.Length;
        while (pos < len && (s[pos] == ' ' || s[pos] == '\t')) pos++;
        if (pos >= len) return false;

        int start = pos;
        bool neg = false;
        if (s[pos] == '-') { neg = true; pos++; }
        else if (s[pos] == '+') { pos++; }

        double intPart = 0.0;
        bool hasDigits = false;
        while (pos < len && s[pos] >= '0' && s[pos] <= '9')
        {
            intPart = intPart * 10.0 + (s[pos] - '0');
            pos++;
            hasDigits = true;
        }

        double fracPart = 0.0;
        double fracDiv = 1.0;
        if (pos < len && s[pos] == '.')
        {
            pos++;
            while (pos < len && s[pos] >= '0' && s[pos] <= '9')
            {
                fracPart = fracPart * 10.0 + (s[pos] - '0');
                fracDiv *= 10.0;
                pos++;
                hasDigits = true;
            }
        }

        if (!hasDigits) return false;

        // Notacao cientifica rara (ex: 1.2e-05) usa fallback seguro InvariantCulture apenas nesse token
        if (pos < len && (s[pos] == 'e' || s[pos] == 'E'))
        {
            while (pos < len && s[pos] != ' ' && s[pos] != '\t') pos++;
            return float.TryParse(s.Substring(start, pos - start), NumberStyles.Float, CultureInfo.InvariantCulture, out val);
        }

        double res = intPart + (fracPart / fracDiv);
        val = (float)(neg ? -res : res);
        return true;
    }

    // ---- Utilitarios de Textura, Exportacao de Template e Matematica ----

    public int ExportTemplate(PlayerCharacter player)
    {
        if (!player || string.IsNullOrEmpty(SkinsDir)) return 0;
        string charName = DetectCharacterKey(player);
        if (string.IsNullOrEmpty(charName)) charName = CleanName(player.name);
        string outDir = Path.Combine(SkinsDir, "_Template_" + charName);
        Directory.CreateDirectory(outDir);

        int exported = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Renderer[] renderers = player.GetComponentsInChildren<Renderer>(true);
        foreach (Renderer r in renderers)
        {
            if (!r) continue;
            if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
            Material[] mats = r.sharedMaterials;
            if (mats == null) continue;
            foreach (Material m in mats)
            {
                if (!m || !m.HasProperty("_MainTex") || m.mainTexture == null) continue;
                string name = CleanName(m.name);
                if (!seen.Add(name)) continue;
                if (SaveTextureToPng(m.mainTexture, Path.Combine(outDir, name + ".png")))
                    exported++;
            }
        }
        LastStatus = exported > 0
            ? "Exportado " + exported + " texturas em _Template_" + charName
            : "Nenhuma textura encontrada para exportar.";
        return exported;
    }

    static Dictionary<string, Texture2D> LoadSkinTextures(string skinFolder, List<Texture2D> ownerList)
    {
        var texByName = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        string[] pngs = Directory.GetFiles(skinFolder, "*.png");
        for (int i = 0; i < pngs.Length; i++)
        {
            string key = Path.GetFileNameWithoutExtension(pngs[i]);
            if (key.Equals("preview", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("thumb", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("thumbnail", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("icon", StringComparison.OrdinalIgnoreCase))
                continue;

            Texture2D tex = LoadPng(pngs[i]);
            if (tex != null)
            {
                texByName[key] = tex;
                ownerList.Add(tex);
            }
        }
        return texByName;
    }

    static string FindFirstFile(string folder, params string[] names)
    {
        for (int i = 0; i < names.Length; i++)
        {
            string p = Path.Combine(folder, names[i]);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    static string GetThumbCachePath(string sourcePath, int maxDim)
    {
        try
        {
            string dir = Path.GetDirectoryName(sourcePath);
            if (string.IsNullOrEmpty(dir)) return null;
            string parent = Path.GetDirectoryName(dir);
            if (string.IsNullOrEmpty(parent)) return null;
            string cacheDir = Path.Combine(parent, "_thumbcache");
            long ticks = File.GetLastWriteTimeUtc(sourcePath).Ticks;
            ulong hash = 14695981039346656037UL;
            string key = sourcePath.ToLowerInvariant() + "|" + maxDim + "|" + ticks;
            for (int i = 0; i < key.Length; i++)
            {
                hash ^= key[i];
                hash *= 1099511628211UL;
            }
            return Path.Combine(cacheDir, hash.ToString("x16") + ".png");
        }
        catch { return null; }
    }

    static Texture2D LoadThumbnail(string path, int maxDim)
    {
        Texture2D full = null;
        Texture2D small = null;
        try
        {
            string cachedPath = GetThumbCachePath(path, maxDim);
            if (!string.IsNullOrEmpty(cachedPath) && File.Exists(cachedPath))
            {
                byte[] cbytes = File.ReadAllBytes(cachedPath);
                small = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (small.LoadImage(cbytes, true))
                {
                    small.name = "fw_skin_thumb";
                    small.wrapMode = TextureWrapMode.Clamp;
                    small.filterMode = FilterMode.Bilinear;
                    Texture2D hit = small;
                    small = null;
                    return hit;
                }
                UnityEngine.Object.Destroy(small);
                small = null;
            }

            byte[] bytes = File.ReadAllBytes(path);
            full = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!full.LoadImage(bytes, false))
            {
                UnityEngine.Object.Destroy(full);
                full = null;
                return null;
            }
            if (full.width <= maxDim && full.height <= maxDim)
            {
                full.name = "fw_skin_thumb";
                full.wrapMode = TextureWrapMode.Clamp;
                full.filterMode = FilterMode.Bilinear;
                full.Apply(false, true);
                Texture2D ret = full;
                full = null; // transfere posse para o chamador
                return ret;
            }

            int w = full.width >= full.height ? maxDim : Mathf.Max(1, Mathf.RoundToInt(maxDim * (full.width / (float)full.height)));
            int h = full.height > full.width ? maxDim : Mathf.Max(1, Mathf.RoundToInt(maxDim * (full.height / (float)full.width)));

            // O catálogo também é montado fora do ciclo de renderização.
            // Evita ler um RenderTexture sem conteúdo ou copiar um atlas inteiro para o heap.
            small = new Texture2D(w, h, TextureFormat.RGBA32, false);
            var pixels = new Color32[w * h];
            for (int y = 0; y < h; ++y)
            {
                float v = (y + 0.5f) / h;
                for (int x = 0; x < w; ++x)
                    pixels[y * w + x] = full.GetPixelBilinear((x + 0.5f) / w, v);
            }
            small.SetPixels32(pixels);
            if (!string.IsNullOrEmpty(cachedPath))
            {
                try
                {
                    small.Apply(false, false);
                    byte[] encoded = small.EncodeToPNG();
                    if (encoded != null && encoded.Length > 0)
                    {
                        string cacheDir = Path.GetDirectoryName(cachedPath);
                        if (!string.IsNullOrEmpty(cacheDir) && !Directory.Exists(cacheDir))
                            Directory.CreateDirectory(cacheDir);
                        File.WriteAllBytes(cachedPath, encoded);
                    }
                }
                catch { }
            }
            small.Apply(false, true);
            small.name = "fw_skin_thumb";
            small.wrapMode = TextureWrapMode.Clamp;
            small.filterMode = FilterMode.Bilinear;
            Texture2D result = small;
            small = null;
            return result;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (small != null) UnityEngine.Object.Destroy(small);
            if (full != null) UnityEngine.Object.Destroy(full);
        }
    }

    static bool SaveTextureToPng(Texture tex, string path)
    {
        if (!tex) return false;
        RenderTexture tmp = null;
        Texture2D copy = null;
        RenderTexture prev = RenderTexture.active;
        try
        {
            tmp = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(tex, tmp);
            RenderTexture.active = tmp;
            copy = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false);
            copy.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0);
            copy.Apply();

            byte[] png = copy.EncodeToPNG();
            if (png != null && png.Length > 0)
            {
                File.WriteAllBytes(path, png);
                return true;
            }
            return false;
        }
        finally
        {
            RenderTexture.active = prev;
            if (tmp != null) RenderTexture.ReleaseTemporary(tmp);
            if (copy != null) UnityEngine.Object.Destroy(copy);
        }
    }

    static Texture2D LoadPng(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true);
        if (!tex.LoadImage(bytes, true))
        {
            UnityEngine.Object.Destroy(tex);
            return null;
        }
        tex.name = "fw_skin_" + Path.GetFileNameWithoutExtension(path);
        tex.wrapMode = TextureWrapMode.Repeat;
        tex.filterMode = FilterMode.Trilinear;
        tex.anisoLevel = 8;
        return tex;
    }

    static Texture2D GetFirst(Dictionary<string, Texture2D> map, params string[] keys)
    {
        if (map == null) return null;
        for (int i = 0; i < keys.Length; i++)
        {
            Texture2D t;
            if (map.TryGetValue(keys[i], out t)) return t;
        }
        return null;
    }

    static Texture2D FindMatching(Dictionary<string, Texture2D> map, string matName, string rendererName)
    {
        if (map == null) return null;
        Texture2D t;
        if (!string.IsNullOrEmpty(matName) && map.TryGetValue(matName, out t)) return t;
        if (!string.IsNullOrEmpty(rendererName) && map.TryGetValue(rendererName, out t)) return t;
        foreach (var kv in map)
        {
            if (kv.Key.Equals("skin", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("main", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("diffuse", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("albedo", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("normal", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("bump", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("emission", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("emissive", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("glow", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!string.IsNullOrEmpty(matName) && matName.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0)
                return kv.Value;
        }
        return null;
    }

    static Color? TryLoadTint(string path)
    {
        if (!File.Exists(path)) return null;
        string s;
        try { s = File.ReadAllText(path).Trim(); }
        catch { return null; }
        if (s.Length == 7 && s[0] == '#')
        {
            int rgb;
            if (!int.TryParse(s.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb)) return null;
            return new Color(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1f);
        }
        string[] parts = s.Split(',');
        if (parts.Length >= 3)
        {
            float r, g, b;
            var inv = CultureInfo.InvariantCulture;
            if (float.TryParse(parts[0].Trim(), NumberStyles.Float, inv, out r) &&
                float.TryParse(parts[1].Trim(), NumberStyles.Float, inv, out g) &&
                float.TryParse(parts[2].Trim(), NumberStyles.Float, inv, out b))
            {
                if (r > 1f || g > 1f || b > 1f) { r /= 255f; g /= 255f; b /= 255f; }
                return new Color(Mathf.Clamp01(r), Mathf.Clamp01(g), Mathf.Clamp01(b), 1f);
            }
        }
        return null;
    }

    static Quaternion QuaternionFromMatrix(Matrix4x4 m)
    {
        // Normaliza as 3 colunas de base para imunizar contra escala do FBX/prefab (ex: 0.01 ou 0.99999994)
        Vector3 c0 = new Vector3(m.m00, m.m10, m.m20);
        Vector3 c1 = new Vector3(m.m01, m.m11, m.m21);
        Vector3 c2 = new Vector3(m.m02, m.m12, m.m22);
        float l0 = c0.magnitude;
        float l1 = c1.magnitude;
        float l2 = c2.magnitude;
        if (l0 > 1e-6f) c0 /= l0; else c0 = new Vector3(1f, 0f, 0f);
        if (l1 > 1e-6f) c1 /= l1; else c1 = new Vector3(0f, 1f, 0f);
        if (l2 > 1e-6f) c2 /= l2; else c2 = new Vector3(0f, 0f, 1f);
        if (Vector3.Dot(Vector3.Cross(c0, c1), c2) < 0f)
            c2 = -c2;

        float m00 = c0.x, m10 = c0.y, m20 = c0.z;
        float m01 = c1.x, m11 = c1.y, m21 = c1.z;
        float m02 = c2.x, m12 = c2.y, m22 = c2.z;

        float tr = m00 + m11 + m22;
        Quaternion q;
        if (tr > 0f)
        {
            float s = Mathf.Sqrt(tr + 1f) * 2f;
            q = new Quaternion((m21 - m12) / s, (m02 - m20) / s, (m10 - m01) / s, 0.25f * s);
        }
        else if (m00 > m11 && m00 > m22)
        {
            float s = Mathf.Sqrt(1f + m00 - m11 - m22) * 2f;
            q = new Quaternion(0.25f * s, (m01 + m10) / s, (m02 + m20) / s, (m21 - m12) / s);
        }
        else if (m11 > m22)
        {
            float s = Mathf.Sqrt(1f + m11 - m00 - m22) * 2f;
            q = new Quaternion((m01 + m10) / s, 0.25f * s, (m12 + m21) / s, (m02 - m20) / s);
        }
        else
        {
            float s = Mathf.Sqrt(1f + m22 - m00 - m11) * 2f;
            q = new Quaternion((m02 + m20) / s, (m12 + m21) / s, 0.25f * s, (m10 - m01) / s);
        }
        float mag = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
        if (mag > 1e-6f) { q.x /= mag; q.y /= mag; q.z /= mag; q.w /= mag; }
        return q;
    }

    static string CleanName(string s)
    {
        if (string.IsNullOrEmpty(s)) return "material";
        int idx = s.IndexOf(" (Instance)", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0) s = s.Substring(0, idx);
        int cloneIdx = s.IndexOf("(Clone)", StringComparison.OrdinalIgnoreCase);
        if (cloneIdx >= 0) s = s.Substring(0, cloneIdx);
        char[] invalid = Path.GetInvalidFileNameChars();
        for (int i = 0; i < invalid.Length; i++)
            s = s.Replace(invalid[i], '_');
        return s.Trim();
    }
}
