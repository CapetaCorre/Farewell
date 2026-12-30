using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

internal enum SkinThemeCategory
{
    Todos = 0,
    Festival = 1,
    Angelical = 2,
    Combate = 3
}

internal sealed class SkinAnimPreset
{
    public string SkinId = "";
    public string ThemeName = "Original";
    public SkinThemeCategory Category = SkinThemeCategory.Combate;
    public bool Enabled = true;
    public bool IsAutoDerived = false;
    public float Intensity = 1.0f;
    public float ArmSwing = 1.0f;
    public float TorsoTilt = 1.0f;
    public float HeadBob = 1.0f;
    public float Smoothness = 8.0f;
    public Color TrailColor = new Color(0.45f, 0.85f, 1.0f, 0.9f);
    public Color AuraColor = new Color(0.45f, 0.85f, 1.0f, 1.0f);
    public bool AuraTransformEnabled = true;
    public float AuraGlowStrength = 0.65f;
    public string StyleNote = "";
    public int SampledThumbId; // miniatura de onde a cor ja foi lida (a leitura para a GPU, so vale uma vez)
}

internal sealed class ArmoryWeaponBinding
{
    public string SkinId = "";
    public string Grip = "Single";
    public string WeaponId = ""; // "" = Original do jogo
    public string AttachBone = "R Hand";
    public Vector3 LocalPos = Vector3.zero;
    public Vector3 LocalEuler = Vector3.zero;
    public float Scale = 1.0f;
}

internal sealed class SkinThemesManager
{
    public static SkinThemesManager ActiveInstance { get; private set; }

    public static readonly string[] CategoryFilterLabels =
    {
        "Todos", "Festival", "Angelical", "Combate"
    };

    readonly Dictionary<string, SkinAnimPreset> presets = new Dictionary<string, SkinAnimPreset>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, ArmoryWeaponBinding> armoryBindings = new Dictionary<string, ArmoryWeaponBinding>(StringComparer.OrdinalIgnoreCase);
    readonly List<string> availableWeapons = new List<string>();

    string baseDirectory;
    string skinsDir;
    string weaponsDir;
    string presetsPath;
    string armoryPath;

    // Runtime theme blend state (zero-GC)
    string activeSkinId = "";
    float blendWeight = 1f;
    float phaseTime;
    public bool ThemeMasterEnabled = true;
    public bool CompareOriginalMode = false;

    // Transformacao por Aura (Ideia #6): brilho emissivo/rim reativo a porcentagem de escudo
    public bool AuraTransformMasterEnabled = true;
    public float AuraTransformIntensity = 1.0f;
    float smoothedShieldRatio = 1f;
    float auraBreakWaveTimer;
    bool wasAuraBroken;
    Color currentAuraGlow = Color.black;
    float currentRimStrength;

    // Festival das Duplas state
    public bool FestivalEnabled = true;
    public float FestivalIntensity = 1.0f;
    public bool FestivalLocalPreview = false;
    public Color FestivalColorA = new Color(0.22f, 0.88f, 0.95f, 1f); // Miku cyan
    public Color FestivalColorB = new Color(0.96f, 0.30f, 0.48f, 1f); // Teto crimson-pink
    float festivalAlpha;
    float rescueBurstTimer;
    Texture2D whiteTex;
    string cachedFestivalBanner = "";
    bool cachedFestivalPreviewFlag;

    public List<string> AvailableWeapons { get { return availableWeapons; } }
    public string ActiveThemeName { get { return GetPreset(activeSkinId).ThemeName; } }
    public Color CurrentAuraGlowColor { get { return currentAuraGlow; } }
    public float CurrentAuraRimStrength { get { return currentRimStrength; } }
    public float CurrentShieldRatio { get { return smoothedShieldRatio; } }

    public void Initialize(string baseDir)
    {
        ActiveInstance = this;
        baseDirectory = baseDir;
        skinsDir = Path.Combine(baseDir, "Skins");
        weaponsDir = Path.Combine(baseDir, "Weapons");
        presetsPath = Path.Combine(baseDir, "Farewell_AnimThemes.ini");
        armoryPath = Path.Combine(baseDir, "Farewell_Armory.ini");
        SeedDefaultThemes();
        AutoDiscoverSkinFolderThemes();
        LoadPresets();
        LoadArmory();
        RefreshWeapons();
    }

    /// <summary>
    /// Varre todas as subpastas em Skins\ e garante que qualquer skin nova adicionada pelo usuario
    /// receba automaticamente tema, categoria, paleta e cor de aura (lendo skin.ini ou derivando da textura/nome).
    /// </summary>
    public void SyncWithCatalog(SkinManager skins)
    {
        if (skins == null)
        {
            AutoDiscoverSkinFolderThemes();
            return;
        }

        for (int i = 0; i < skins.Catalog.Count; i++)
        {
            SkinCatalogEntry entry = skins.Catalog[i];
            if (entry == null || string.IsNullOrEmpty(entry.Id)) continue;
            EnsureSkinPresetExists(entry.Id, entry);
        }
    }

    void AutoDiscoverSkinFolderThemes()
    {
        if (string.IsNullOrEmpty(skinsDir) || !Directory.Exists(skinsDir)) return;
        try
        {
            string[] dirs = Directory.GetDirectories(skinsDir);
            for (int i = 0; i < dirs.Length; i++)
            {
                string id = Path.GetFileName(dirs[i]);
                if (string.IsNullOrEmpty(id) || id[0] == '_') continue;
                EnsureSkinPresetExists(id, null);
            }
        }
        catch { }
    }

    void SeedDefaultThemes()
    {
        presets["Hatsune_Miku"] = new SkinAnimPreset
        {
            SkinId = "Hatsune_Miku",
            ThemeName = "Palco Idol (Miku)",
            Category = SkinThemeCategory.Festival,
            ArmSwing = 1.25f, TorsoTilt = 0.85f, HeadBob = 1.35f, Intensity = 1.0f,
            TrailColor = new Color(0.20f, 0.90f, 0.96f, 0.92f),
            AuraColor = new Color(0.18f, 0.92f, 0.98f, 1.0f),
            AuraGlowStrength = 0.72f,
            StyleNote = "Balanço leve de ombros, cabeça no ritmo e passada solta"
        };
        presets["Kasane_Teto"] = new SkinAnimPreset
        {
            SkinId = "Kasane_Teto",
            ThemeName = "Energia Synth (Teto)",
            Category = SkinThemeCategory.Festival,
            ArmSwing = 1.40f, TorsoTilt = 1.15f, HeadBob = 1.20f, Intensity = 1.0f,
            TrailColor = new Color(0.98f, 0.28f, 0.45f, 0.92f),
            AuraColor = new Color(1.00f, 0.30f, 0.48f, 1.0f),
            AuraGlowStrength = 0.72f,
            StyleNote = "Postura brincalhona, cotovelos marcados e recuperação elástica"
        };
        presets["Riven_Dawnbringer"] = new SkinAnimPreset
        {
            SkinId = "Riven_Dawnbringer",
            ThemeName = "Emissária da Luz (Riven)",
            Category = SkinThemeCategory.Angelical,
            ArmSwing = 0.88f, TorsoTilt = 1.32f, HeadBob = 0.62f, Intensity = 1.0f,
            TrailColor = new Color(0.38f, 0.86f, 1.00f, 0.94f),
            AuraColor = new Color(0.42f, 0.88f, 1.00f, 1.0f),
            AuraGlowStrength = 0.82f,
            StyleNote = "Guarda baixa de espadachim, tronco angulado e investida firme"
        };
        presets["Riven"] = new SkinAnimPreset
        {
            SkinId = "Riven",
            ThemeName = "Guarda Exilada (Riven)",
            Category = SkinThemeCategory.Combate,
            ArmSwing = 0.85f, TorsoTilt = 1.35f, HeadBob = 0.65f, Intensity = 1.0f,
            TrailColor = new Color(0.35f, 0.95f, 0.72f, 0.92f),
            AuraColor = new Color(0.30f, 0.98f, 0.70f, 1.0f),
            AuraGlowStrength = 0.78f,
            StyleNote = "Guarda baixa, ombros firmes e tronco inclinado no combate"
        };
        presets["Labubu_Red_Bull"] = new SkinAnimPreset
        {
            SkinId = "Labubu_Red_Bull",
            ThemeName = "Mascote Elétrico (Labubu)",
            Category = SkinThemeCategory.Festival,
            ArmSwing = 1.15f, TorsoTilt = 1.10f, HeadBob = 1.60f, Intensity = 1.0f,
            TrailColor = new Color(0.95f, 0.76f, 0.20f, 0.92f),
            AuraColor = new Color(0.98f, 0.78f, 0.22f, 1.0f),
            AuraGlowStrength = 0.62f,
            StyleNote = "Cabeça inclinada curiosa, balanço lateral e passos curtos"
        };
        presets["Tung_Tung_Tung_Sahur_Angelical"] = new SkinAnimPreset
        {
            SkinId = "Tung_Tung_Tung_Sahur_Angelical",
            ThemeName = "Postura Celestial (Tung)",
            Category = SkinThemeCategory.Angelical,
            ArmSwing = 0.90f, TorsoTilt = 0.70f, HeadBob = 0.80f, Intensity = 1.0f,
            TrailColor = new Color(1.00f, 0.94f, 0.65f, 0.92f),
            AuraColor = new Color(1.00f, 0.95f, 0.68f, 1.0f),
            AuraGlowStrength = 0.85f,
            StyleNote = "Postura ereta, braços abertos e aura dourada de resgate"
        };
        presets["Tung_Tung_Tung_Sahur"] = new SkinAnimPreset
        {
            SkinId = "Tung_Tung_Tung_Sahur",
            ThemeName = "Ritmo Sahur (Tung)",
            Category = SkinThemeCategory.Combate,
            ArmSwing = 1.20f, TorsoTilt = 1.00f, HeadBob = 1.15f, Intensity = 1.0f,
            TrailColor = new Color(0.92f, 0.62f, 0.28f, 0.92f),
            AuraColor = new Color(0.96f, 0.64f, 0.26f, 1.0f),
            AuraGlowStrength = 0.60f,
            StyleNote = "Balanço ritmado com taco e gingado lateral"
        };
    }

    public SkinAnimPreset GetPreset(string skinId)
    {
        if (string.IsNullOrEmpty(skinId))
            return new SkinAnimPreset { SkinId = "", ThemeName = "Original", Category = SkinThemeCategory.Combate, Enabled = false, AuraTransformEnabled = false };

        SkinAnimPreset p;
        if (presets.TryGetValue(skinId, out p)) return p;

        p = EnsureSkinPresetExists(skinId, null);
        return p;
    }

    SkinAnimPreset EnsureSkinPresetExists(string skinId, SkinCatalogEntry entry)
    {
        SkinAnimPreset existing;
        if (presets.TryGetValue(skinId, out existing))
        {
            if (entry != null) ApplyCatalogOverridesToPreset(existing, entry);
            return existing;
        }

        var auto = BuildAutoPresetForSkin(skinId, entry);
        presets[skinId] = auto;
        return auto;
    }

    SkinAnimPreset BuildAutoPresetForSkin(string skinId, SkinCatalogEntry entry)
    {
        // 1) Personagens jogaveis licenciados (@Char:Ruby .. @Char:Ren)
        if (skinId.StartsWith(SkinManager.PlayableSkinPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string charName = skinId.Substring(SkinManager.PlayableSkinPrefix.Length).Trim();
            Color c = GetPlayableCharacterColor(charName);
            SkinThemeCategory cat = ResolvePlayableCategory(charName);
            return new SkinAnimPreset
            {
                SkinId = skinId,
                ThemeName = "Caçador (" + charName + ")",
                Category = cat,
                Enabled = false, // Mantem animacao nativa limpa para clones RWBY/JNPR por padrao
                IsAutoDerived = true,
                TrailColor = new Color(c.r, c.g, c.b, 0.90f),
                AuraColor = c,
                AuraTransformEnabled = true,
                AuraGlowStrength = 0.58f,
                StyleNote = "Aura nativa de Beacon (" + CategoryFilterLabels[(int)cat] + ")"
            };
        }

        string folder = (entry != null && !string.IsNullOrEmpty(entry.FolderPath))
            ? entry.FolderPath
            : (!string.IsNullOrEmpty(skinsDir) ? Path.Combine(skinsDir, skinId) : null);

        string iniTheme = entry != null ? entry.ThemeTag : null;
        Color? iniAura = (entry != null && entry.HasAuraColor) ? (Color?)entry.AuraColor : null;
        bool hasExplicitAuraToggle = entry != null && entry.HasExplicitAuraTransform;
        bool iniAuraEnabled = entry == null || entry.AuraTransformDefault;
        float iniAuraGlow = (entry != null && entry.AuraGlowDefault > 0f) ? entry.AuraGlowDefault : -1f;

        if (entry == null && !string.IsNullOrEmpty(folder) && Directory.Exists(folder))
        {
            string iniPath = Path.Combine(folder, "skin.ini");
            if (!File.Exists(iniPath)) iniPath = Path.Combine(folder, "manifest.txt");
            if (File.Exists(iniPath))
                ReadThemeHintsFromIni(iniPath, out iniTheme, out iniAura, out hasExplicitAuraToggle, out iniAuraEnabled, out iniAuraGlow);
        }

        // 2) Categoria tematica: skin.ini theme= tem prioridade; fallback por palavras-chave ou hash estavel
        SkinThemeCategory category = ClassifySkinCategory(skinId, iniTheme);

        // 3) Cor da aura / paleta: skin.ini auraColor= -> cor dominante vibrante da miniatura/textura -> HSV deterministico pelo nome
        Color auraCol;
        if (iniAura.HasValue)
        {
            auraCol = iniAura.Value;
        }
        else if (!TryExtractVibrantColorFromEntryOrDisk(entry, folder, out auraCol))
        {
            auraCol = DeriveColorFromNameAndCategory(skinId, category);
        }

        // Ajusta dinamica corporal conforme a categoria auto-detectada
        float arm = 1.05f, torso = 1.0f, head = 1.05f, glow = 0.65f;
        string catTitle;
        string note;
        switch (category)
        {
            case SkinThemeCategory.Festival:
                arm = 1.24f; torso = 0.95f; head = 1.32f; glow = 0.72f;
                catTitle = "Palco Festival";
                note = "Auto-tema Festival: passada ritmada, balanço leve e brilho reativo à aura";
                break;
            case SkinThemeCategory.Angelical:
                arm = 0.92f; torso = 0.76f; head = 0.84f; glow = 0.82f;
                catTitle = "Graça Angelical";
                note = "Auto-tema Angelical: postura elevada, halo suave e fulgor celestial com aura cheia";
                break;
            default:
                arm = 0.96f; torso = 1.22f; head = 0.78f; glow = 0.68f;
                catTitle = "Guarda de Combate";
                note = "Auto-tema Combate: guarda firme, tronco inclinado e pulso de aura em batalha";
                break;
        }

        string displayTitle = (!string.IsNullOrEmpty(iniTheme) && !IsStandardCategoryWord(iniTheme))
            ? iniTheme
            : (catTitle + " (" + skinId.Replace('_', ' ') + ")");

        return new SkinAnimPreset
        {
            SkinId = skinId,
            ThemeName = displayTitle,
            Category = category,
            Enabled = true,
            IsAutoDerived = true,
            Intensity = 0.85f,
            ArmSwing = arm,
            TorsoTilt = torso,
            HeadBob = head,
            TrailColor = new Color(auraCol.r, auraCol.g, auraCol.b, 0.92f),
            AuraColor = new Color(auraCol.r, auraCol.g, auraCol.b, 1.0f),
            AuraTransformEnabled = !hasExplicitAuraToggle || iniAuraEnabled,
            AuraGlowStrength = iniAuraGlow > 0f ? Mathf.Clamp(iniAuraGlow, 0.1f, 1.5f) : glow,
            StyleNote = note
        };
    }

    static void ApplyCatalogOverridesToPreset(SkinAnimPreset p, SkinCatalogEntry entry)
    {
        if (p == null || entry == null) return;
        if (!string.IsNullOrEmpty(entry.ThemeTag))
        {
            p.Category = ClassifySkinCategory(entry.Id, entry.ThemeTag);
            if (p.IsAutoDerived && !IsStandardCategoryWord(entry.ThemeTag))
                p.ThemeName = entry.ThemeTag;
        }
        if (entry.HasAuraColor)
        {
            p.AuraColor = entry.AuraColor;
            p.TrailColor = new Color(entry.AuraColor.r, entry.AuraColor.g, entry.AuraColor.b, 0.92f);
        }
        else if (p.IsAutoDerived && entry.Thumbnail != null && p.SampledThumbId != entry.Thumbnail.GetInstanceID())
        {
            p.SampledThumbId = entry.Thumbnail.GetInstanceID();
            Color dom;
            if (TrySampleDominantVibrantColor(entry.Thumbnail, out dom))
            {
                p.AuraColor = dom;
                p.TrailColor = new Color(dom.r, dom.g, dom.b, 0.92f);
            }
        }
        if (entry.HasExplicitAuraTransform)
            p.AuraTransformEnabled = entry.AuraTransformDefault;
        if (entry.AuraGlowDefault > 0f)
            p.AuraGlowStrength = Mathf.Clamp(entry.AuraGlowDefault, 0.1f, 1.5f);
    }

    static bool IsStandardCategoryWord(string s)
    {
        if (string.IsNullOrEmpty(s)) return true;
        string low = s.Trim().ToLowerInvariant();
        return low == "festival" || low == "idol" || low == "angelical" || low == "angel" ||
               low == "celestial" || low == "combate" || low == "combat" || low == "todos" || low == "all";
    }

    public static SkinThemeCategory ClassifySkinCategory(string skinId, string explicitThemeTag)
    {
        string probe = ((explicitThemeTag ?? "") + " " + (skinId ?? "")).ToLowerInvariant();

        if (probe.Contains("angel") || probe.Contains("celest") || probe.Contains("wing") ||
            probe.Contains("halo") || probe.Contains("holy") || probe.Contains("divin") ||
            probe.Contains("seraph") || probe.Contains("valkyr") || probe.Contains("weiss") || probe.Contains("pyrrha"))
            return SkinThemeCategory.Angelical;

        if (probe.Contains("fest") || probe.Contains("idol") || probe.Contains("miku") ||
            probe.Contains("teto") || probe.Contains("vocal") || probe.Contains("music") ||
            probe.Contains("dance") || probe.Contains("party") || probe.Contains("mascot") ||
            probe.Contains("labubu") || probe.Contains("neon") || probe.Contains("synth") || probe.Contains("nora"))
            return SkinThemeCategory.Festival;

        if (probe.Contains("combat") || probe.Contains("riven") || probe.Contains("sword") ||
            probe.Contains("blade") || probe.Contains("knight") || probe.Contains("armor") ||
            probe.Contains("warrior") || probe.Contains("tung") || probe.Contains("sahur") ||
            probe.Contains("samurai") || probe.Contains("hunter") || probe.Contains("ruby") ||
            probe.Contains("blake") || probe.Contains("yang") || probe.Contains("jaune") || probe.Contains("ren"))
            return SkinThemeCategory.Combate;

        // Para qualquer skin inedita sem palavra-chave conhecida, distribui deterministicamente pelo hash do ID
        uint h = ComputeStableHash(skinId ?? "");
        int bucket = (int)(h % 3u);
        if (bucket == 0) return SkinThemeCategory.Festival;
        if (bucket == 1) return SkinThemeCategory.Angelical;
        return SkinThemeCategory.Combate;
    }

    public SkinThemeCategory GetSkinCategory(string skinId, SkinCatalogEntry entry = null)
    {
        if (string.IsNullOrEmpty(skinId))
            return SkinThemeCategory.Combate;
        SkinAnimPreset p = EnsureSkinPresetExists(skinId, entry);
        return p != null ? p.Category : ClassifySkinCategory(skinId, entry != null ? entry.ThemeTag : null);
    }

    public bool MatchesCategoryFilter(string skinId, int filterIndex, SkinCatalogEntry entry = null)
    {
        if (filterIndex <= 0) return true; // 0 = Todos
        if (string.IsNullOrEmpty(skinId))
        {
            // Visual original entra em Combate (e Todos)
            return filterIndex == (int)SkinThemeCategory.Combate;
        }
        SkinThemeCategory cat = GetSkinCategory(skinId, entry);
        return (int)cat == filterIndex;
    }

    static SkinThemeCategory ResolvePlayableCategory(string charName)
    {
        if (string.Equals(charName, "Weiss", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(charName, "Pyrrha", StringComparison.OrdinalIgnoreCase))
            return SkinThemeCategory.Angelical;
        if (string.Equals(charName, "Nora", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(charName, "Neon", StringComparison.OrdinalIgnoreCase))
            return SkinThemeCategory.Festival;
        return SkinThemeCategory.Combate;
    }

    static Color GetPlayableCharacterColor(string charName)
    {
        if (string.IsNullOrEmpty(charName)) return new Color(0.55f, 0.82f, 1.0f, 1f);
        string n = charName.ToLowerInvariant();
        if (n.Contains("ruby")) return new Color(0.95f, 0.18f, 0.25f, 1f);
        if (n.Contains("weiss")) return new Color(0.58f, 0.88f, 1.00f, 1f);
        if (n.Contains("blake")) return new Color(0.68f, 0.32f, 0.96f, 1f);
        if (n.Contains("yang")) return new Color(1.00f, 0.76f, 0.16f, 1f);
        if (n.Contains("jaune")) return new Color(0.98f, 0.86f, 0.38f, 1f);
        if (n.Contains("nora")) return new Color(1.00f, 0.38f, 0.68f, 1f);
        if (n.Contains("pyrrha")) return new Color(0.92f, 0.26f, 0.18f, 1f);
        if (n.Contains("ren")) return new Color(0.24f, 0.90f, 0.56f, 1f);
        return new Color(0.55f, 0.82f, 1.0f, 1f);
    }

    static bool TryExtractVibrantColorFromEntryOrDisk(SkinCatalogEntry entry, string folder, out Color result)
    {
        result = Color.white;
        if (entry != null && entry.Thumbnail != null && TrySampleDominantVibrantColor(entry.Thumbnail, out result))
            return true;

        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            return false;

        string candidate = null;
        string[] preferred = { "skin.png", "main.png", "diffuse.png", "preview.png", "thumb.png", "face.png" };
        for (int i = 0; i < preferred.Length; i++)
        {
            string p = Path.Combine(folder, preferred[i]);
            if (File.Exists(p)) { candidate = p; break; }
        }
        if (candidate == null)
        {
            string[] pngs = Directory.GetFiles(folder, "*.png");
            if (pngs.Length > 0) candidate = pngs[0];
        }
        if (candidate == null) return false;

        Texture2D tmp = null;
        try
        {
            byte[] bytes = File.ReadAllBytes(candidate);
            tmp = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tmp.LoadImage(bytes)) return false;
            return TrySampleDominantVibrantColor(tmp, out result);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (tmp != null) UnityEngine.Object.Destroy(tmp);
        }
    }

    static bool TrySampleDominantVibrantColor(Texture2D tex, out Color vibrant)
    {
        vibrant = new Color(0.45f, 0.85f, 1f, 1f);
        if (tex == null) return false;

        RenderTexture rt = null;
        Texture2D tiny = null;
        RenderTexture prev = RenderTexture.active;
        try
        {
            const int S = 24;
            rt = RenderTexture.GetTemporary(S, S, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(tex, rt);
            RenderTexture.active = rt;
            tiny = new Texture2D(S, S, TextureFormat.RGBA32, false);
            tiny.ReadPixels(new Rect(0, 0, S, S), 0, 0);

            Color32[] px = tiny.GetPixels32();
            if (px == null || px.Length == 0) return false;

            // Histograma de 12 faixas de matiz (ponderado por saturacao e brilho para evitar cinza/preto/fundo branco)
            float[] binWeight = new float[12];
            float[] binR = new float[12];
            float[] binG = new float[12];
            float[] binB = new float[12];
            float totalW = 0f;

            for (int i = 0; i < px.Length; i++)
            {
                Color32 c = px[i];
                if (c.a < 64) continue;
                float r = c.r / 255f;
                float g = c.g / 255f;
                float b = c.b / 255f;
                float maxC = Mathf.Max(r, Mathf.Max(g, b));
                float minC = Mathf.Min(r, Mathf.Min(g, b));
                float delta = maxC - minC;
                if (maxC < 0.14f) continue;
                float sat = maxC > 1e-4f ? (delta / maxC) : 0f;
                if (sat < 0.16f) continue;

                float hue = ComputeHue01(r, g, b, maxC, delta);
                int bin = Mathf.Clamp((int)(hue * 12f), 0, 11);
                float w = (0.35f + sat) * (0.30f + maxC);
                binWeight[bin] += w;
                binR[bin] += r * w;
                binG[bin] += g * w;
                binB[bin] += b * w;
                totalW += w;
            }

            if (totalW <= 0.05f) return false;

            int bestBin = 0;
            for (int b = 1; b < 12; b++)
            {
                if (binWeight[b] > binWeight[bestBin])
                    bestBin = b;
            }

            float bw = Mathf.Max(1e-4f, binWeight[bestBin]);
            Color avg = new Color(binR[bestBin] / bw, binG[bestBin] / bw, binB[bestBin] / bw, 1f);
            vibrant = BoostAuraVibrance(avg);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            RenderTexture.active = prev;
            if (rt != null) RenderTexture.ReleaseTemporary(rt);
            if (tiny != null) UnityEngine.Object.Destroy(tiny);
        }
    }

    static float ComputeHue01(float r, float g, float b, float maxC, float delta)
    {
        if (delta <= 1e-5f) return 0f;
        float h;
        if (maxC == r) h = ((g - b) / delta) % 6f;
        else if (maxC == g) h = ((b - r) / delta) + 2f;
        else h = ((r - g) / delta) + 4f;
        h /= 6f;
        if (h < 0f) h += 1f;
        return h;
    }

    static Color BoostAuraVibrance(Color c)
    {
        float maxC = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
        float minC = Mathf.Min(c.r, Mathf.Min(c.g, c.b));
        float delta = maxC - minC;
        float hue = ComputeHue01(c.r, c.g, c.b, maxC, delta);
        float sat = maxC > 1e-4f ? Mathf.Clamp(delta / maxC, 0.52f, 0.94f) : 0.72f;
        float val = Mathf.Clamp(maxC, 0.82f, 1.0f);
        return HsvToRgb(hue, sat, val);
    }

    static Color DeriveColorFromNameAndCategory(string skinId, SkinThemeCategory cat)
    {
        uint h = ComputeStableHash(skinId ?? "skin");
        float jitter = ((h & 0xFFu) / 255f) * 0.14f - 0.07f;
        float baseHue;
        float sat;
        switch (cat)
        {
            case SkinThemeCategory.Angelical:
                baseHue = 0.13f + jitter * 0.5f; // Dourado / perola celestial
                sat = 0.52f;
                break;
            case SkinThemeCategory.Festival:
                baseHue = Mathf.Repeat(0.52f + ((h >> 8) & 0xFFu) / 255f * 0.45f, 1f); // Ciano / magenta / neon
                sat = 0.84f;
                break;
            default:
                baseHue = Mathf.Repeat(((h >> 4) & 0xFFu) / 255f, 1f);
                sat = 0.78f;
                break;
        }
        return HsvToRgb(Mathf.Repeat(baseHue, 1f), sat, 0.96f);
    }

    static Color HsvToRgb(float h, float s, float v)
    {
        float c = v * s;
        float x = c * (1f - Mathf.Abs(((h * 6f) % 2f) - 1f));
        float m = v - c;
        float r, g, b;
        int seg = Mathf.FloorToInt(h * 6f) % 6;
        switch (seg)
        {
            case 0: r = c; g = x; b = 0f; break;
            case 1: r = x; g = c; b = 0f; break;
            case 2: r = 0f; g = c; b = x; break;
            case 3: r = 0f; g = x; b = c; break;
            case 4: r = x; g = 0f; b = c; break;
            default: r = c; g = 0f; b = x; break;
        }
        return new Color(r + m, g + m, b + m, 1f);
    }

    public static bool TryParseColorValue(string raw, out Color col)
    {
        col = Color.white;
        if (string.IsNullOrEmpty(raw)) return false;
        string s = raw.Trim();
        if (s.Length == 0) return false;
        if (s[0] == '#' && (s.Length == 7 || s.Length == 9))
        {
            try
            {
                int r = Convert.ToInt32(s.Substring(1, 2), 16);
                int g = Convert.ToInt32(s.Substring(3, 2), 16);
                int b = Convert.ToInt32(s.Substring(5, 2), 16);
                int a = s.Length == 9 ? Convert.ToInt32(s.Substring(7, 2), 16) : 255;
                col = new Color(r / 255f, g / 255f, b / 255f, a / 255f);
                return true;
            }
            catch { return false; }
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
                col = new Color(Mathf.Clamp01(r), Mathf.Clamp01(g), Mathf.Clamp01(b), 1f);
                return true;
            }
        }
        return false;
    }

    static void ReadThemeHintsFromIni(string path, out string themeTag, out Color? auraCol, out bool hasExplicitAura, out bool auraEnabled, out float auraGlow)
    {
        themeTag = null;
        auraCol = null;
        hasExplicitAura = false;
        auraEnabled = true;
        auraGlow = -1f;
        try
        {
            var inv = CultureInfo.InvariantCulture;
            string[] lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i].Trim();
                if (raw.Length == 0 || raw[0] == '#' || raw[0] == ';') continue;
                int eq = raw.IndexOf('=');
                if (eq <= 0) continue;
                string k = raw.Substring(0, eq).Trim().ToLowerInvariant();
                string v = raw.Substring(eq + 1).Trim();
                Color parsedCol;
                bool b;
                float f;
                switch (k)
                {
                    case "theme":
                    case "category":
                        if (v.Length > 0) themeTag = v;
                        break;
                    case "auracolor":
                    case "aura_color":
                    case "trailcolor":
                        if (TryParseColorValue(v, out parsedCol)) auraCol = parsedCol;
                        break;
                    case "auratransform":
                    case "aura_transform":
                        if (bool.TryParse(v, out b)) { hasExplicitAura = true; auraEnabled = b; }
                        break;
                    case "auraglow":
                    case "aura_glow":
                        if (float.TryParse(v, NumberStyles.Float, inv, out f)) auraGlow = f;
                        break;
                }
            }
        }
        catch { }
    }

    static uint ComputeStableHash(string text)
    {
        uint h = 2166136261u;
        for (int i = 0; i < text.Length; i++)
        {
            char c = char.ToLowerInvariant(text[i]);
            h = (h ^ c) * 16777619u;
        }
        return h;
    }

    public void ResetPresetToDefault(string skinId)
    {
        if (string.IsNullOrEmpty(skinId)) return;
        presets.Remove(skinId);
        SeedDefaultThemes();
        EnsureSkinPresetExists(skinId, null);
        SavePresets();
    }

    public void RefreshWeapons()
    {
        availableWeapons.Clear();
        availableWeapons.Add(""); // Original do jogo
        if (string.IsNullOrEmpty(weaponsDir) || !Directory.Exists(weaponsDir)) return;
        string[] dirs = Directory.GetDirectories(weaponsDir);
        for (int i = 0; i < dirs.Length; i++)
        {
            string obj = Path.Combine(dirs[i], "model.obj");
            if (File.Exists(obj))
                availableWeapons.Add(Path.GetFileName(dirs[i]));
        }
    }

    public ArmoryWeaponBinding GetArmoryBinding(string skinId, string character = "")
    {
        string key = string.IsNullOrEmpty(skinId) ? "Original" : skinId;
        string legacy = key;
        if (!string.IsNullOrEmpty(character)) key += "@" + character;
        ArmoryWeaponBinding b;
        if (!armoryBindings.TryGetValue(key, out b))
        {
            b = new ArmoryWeaponBinding { SkinId = key, WeaponId = "", AttachBone = "R Hand", Scale = 1.0f };
            if (character=="Ruby") { b.LocalEuler=new Vector3(-78,0,-12); b.Scale=1.07f; b.Grip="Two"; }
            else if (character=="Blake") { b.LocalEuler=new Vector3(-104,0,8); b.Scale=.88f; b.Grip="Dynamic"; }
            else if (character=="Yang") { b.LocalEuler=new Vector3(-68,0,-18); b.Scale=.78f; b.Grip="Dynamic"; }
            else if (character!="")
            {
                b.LocalEuler=new Vector3(-90,0,0);
                if (character=="Nora") b.Grip="Two";
                if (character=="Ren" || character=="Pyrrha" || character=="Jaune") b.Grip="Dynamic";
            }
            if (character!="") b.LocalPos=new Vector3(character=="Yang"?.075f:.045f,-.015f,0);
            ArmoryWeaponBinding old;
            if (character!="" && armoryBindings.TryGetValue(legacy,out old))
            {
                b.WeaponId=old.WeaponId;
                b.AttachBone=old.AttachBone;
                if (old.LocalPos!=Vector3.zero) b.LocalPos=old.LocalPos;
                if (old.LocalEuler!=Vector3.zero) b.LocalEuler=old.LocalEuler;
                if (old.Scale!=1) b.Scale=old.Scale;
            }
            armoryBindings[key] = b;
        }
        return b;
    }

    public void SavePresets()
    {
        if (DuplaLocal.IsSecond) return;
        try
        {
            var inv = CultureInfo.InvariantCulture;
            var lines = new List<string>(presets.Count);
            foreach (var kv in presets)
            {
                var p = kv.Value;
                string hex = ColorToHexRgb(p.AuraColor);
                lines.Add(string.Format(inv, "{0}|{1}|{2:F2}|{3:F2}|{4:F2}|{5:F2}|{6}|{7}|{8}|{9:F2}",
                    p.SkinId, p.Enabled ? 1 : 0, p.Intensity, p.ArmSwing, p.TorsoTilt, p.HeadBob,
                    (int)p.Category, hex, p.AuraTransformEnabled ? 1 : 0, p.AuraGlowStrength));
            }
            File.WriteAllLines(presetsPath, lines.ToArray());
        }
        catch { }
    }

    static string ColorToHexRgb(Color c)
    {
        int r = Mathf.Clamp(Mathf.RoundToInt(c.r * 255f), 0, 255);
        int g = Mathf.Clamp(Mathf.RoundToInt(c.g * 255f), 0, 255);
        int b = Mathf.Clamp(Mathf.RoundToInt(c.b * 255f), 0, 255);
        return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", r, g, b);
    }

    void LoadPresets()
    {
        if (!File.Exists(presetsPath)) return;
        try
        {
            var inv = CultureInfo.InvariantCulture;
            foreach (string raw in File.ReadAllLines(presetsPath))
            {
                string[] parts = raw.Split('|');
                if (parts.Length < 6) continue;
                var p = GetPreset(parts[0].Trim());
                p.Enabled = parts[1] == "1";
                float f;
                int catInt;
                Color col;
                if (float.TryParse(parts[2], NumberStyles.Float, inv, out f)) p.Intensity = Mathf.Clamp(f, 0f, 2f);
                if (float.TryParse(parts[3], NumberStyles.Float, inv, out f)) p.ArmSwing = Mathf.Clamp(f, 0f, 2f);
                if (float.TryParse(parts[4], NumberStyles.Float, inv, out f)) p.TorsoTilt = Mathf.Clamp(f, 0f, 2f);
                if (float.TryParse(parts[5], NumberStyles.Float, inv, out f)) p.HeadBob = Mathf.Clamp(f, 0f, 2f);
                if (parts.Length >= 7 && int.TryParse(parts[6], out catInt) && catInt >= 1 && catInt <= 3)
                    p.Category = (SkinThemeCategory)catInt;
                if (parts.Length >= 8 && TryParseColorValue(parts[7], out col))
                {
                    p.AuraColor = col;
                    p.TrailColor = new Color(col.r, col.g, col.b, 0.92f);
                }
                if (parts.Length >= 9)
                    p.AuraTransformEnabled = parts[8] == "1";
                if (parts.Length >= 10 && float.TryParse(parts[9], NumberStyles.Float, inv, out f))
                    p.AuraGlowStrength = Mathf.Clamp(f, 0.1f, 1.5f);
            }
        }
        catch { }
    }

    public void SaveArmory()
    {
        if (DuplaLocal.IsSecond) return;
        try
        {
            var inv = CultureInfo.InvariantCulture;
            var lines = new List<string>(armoryBindings.Count);
            foreach (var kv in armoryBindings)
            {
                var b = kv.Value;
                lines.Add(string.Format(inv, "{0}|{1}|{2}|{3:F3},{4:F3},{5:F3}|{6:F1},{7:F1},{8:F1}|{9:F3}|{10}",
                    b.SkinId, b.WeaponId ?? "", b.AttachBone ?? "R Hand",
                    b.LocalPos.x, b.LocalPos.y, b.LocalPos.z,
                    b.LocalEuler.x, b.LocalEuler.y, b.LocalEuler.z, b.Scale, b.Grip));
            }
            File.WriteAllLines(armoryPath, lines.ToArray());
        }
        catch { }
    }

    void LoadArmory()
    {
        if (!File.Exists(armoryPath)) return;
        try
        {
            var inv = CultureInfo.InvariantCulture;
            foreach (string raw in File.ReadAllLines(armoryPath))
            {
                string[] parts = raw.Split('|');
                if (parts.Length < 6) continue;
                string key = parts[0].Trim();
                int at = key.LastIndexOf('@');
                var b = at>0 ? GetArmoryBinding(key.Substring(0,at),key.Substring(at+1)) : GetArmoryBinding(key);
                if (parts.Length>6) b.Grip=parts[6].Trim();
                b.WeaponId = parts[1].Trim();
                b.AttachBone = string.IsNullOrEmpty(parts[2]) ? "R Hand" : parts[2].Trim();
                string[] pos = parts[3].Split(',');
                if (pos.Length == 3)
                {
                    float x, y, z;
                    if (float.TryParse(pos[0], NumberStyles.Float, inv, out x) &&
                        float.TryParse(pos[1], NumberStyles.Float, inv, out y) &&
                        float.TryParse(pos[2], NumberStyles.Float, inv, out z))
                        b.LocalPos = new Vector3(x, y, z);
                }
                string[] rot = parts[4].Split(',');
                if (rot.Length == 3)
                {
                    float x, y, z;
                    if (float.TryParse(rot[0], NumberStyles.Float, inv, out x) &&
                        float.TryParse(rot[1], NumberStyles.Float, inv, out y) &&
                        float.TryParse(rot[2], NumberStyles.Float, inv, out z))
                        b.LocalEuler = new Vector3(x, y, z);
                }
                float sc;
                if (float.TryParse(parts[5], NumberStyles.Float, inv, out sc)) b.Scale = Mathf.Clamp(sc, 0.2f, 3.0f);
            }
        }
        catch { }
    }

    /// <summary>
    /// Overload retrocompativel chamado pelo Luz.cs atual (auto-consulta GameBridge.GameManager.LocalPlayer para a porcentagem de Aura!).
    /// </summary>
    public void Tick(string currentSkinId, bool bothSpecialsReady, bool rescueJustCompleted)
    {
        PlayerCharacter lp = null;
        var gm = GameBridge.GameManager;
        if (gm != null) lp = gm.LocalPlayer;
        Tick(currentSkinId, lp, bothSpecialsReady, rescueJustCompleted);
    }

    public void Tick(string currentSkinId, PlayerCharacter localPlayer, bool bothSpecialsReady, bool rescueJustCompleted)
    {
        float dt = Mathf.Min(0.05f, Time.unscaledDeltaTime);
        phaseTime += dt;
        if (!string.Equals(activeSkinId, currentSkinId ?? "", StringComparison.OrdinalIgnoreCase))
        {
            activeSkinId = currentSkinId ?? "";
            blendWeight = 0f;
        }
        blendWeight = Mathf.MoveTowards(blendWeight, 1f, dt * 3.5f);

        // Atualiza Transformacao por Aura (Ideia #6) conforme escudo real do jogador
        UpdateAuraTransformationState(activeSkinId, localPlayer, dt);

        bool festActive = FestivalEnabled && (bothSpecialsReady || FestivalLocalPreview);
        festivalAlpha = Mathf.MoveTowards(festivalAlpha, festActive ? 1f : 0f, dt * 2.2f);
        if (rescueJustCompleted) rescueBurstTimer = 2.5f;
        if (rescueBurstTimer > 0f) rescueBurstTimer = Mathf.Max(0f, rescueBurstTimer - dt);
    }

    void UpdateAuraTransformationState(string skinId, PlayerCharacter localPlayer, float dt)
    {
        if (!AuraTransformMasterEnabled || CompareOriginalMode || string.IsNullOrEmpty(skinId))
        {
            currentAuraGlow = Color.black;
            currentRimStrength = 0f;
            return;
        }

        SkinAnimPreset preset = GetPreset(skinId);
        if (preset == null || !preset.AuraTransformEnabled || preset.AuraGlowStrength <= 0.01f)
        {
            currentAuraGlow = Color.black;
            currentRimStrength = 0f;
            return;
        }

        float rawShield = 1f;
        if (localPlayer != null)
        {
            if (localPlayer.IsDead)
                rawShield = 0f;
            else if (localPlayer.Stats != null && localPlayer.Stats.MaxShield > 0f)
                rawShield = Mathf.Clamp01(localPlayer.Stats.ShieldPercentage);
        }

        bool brokenNow = rawShield <= 0.03f;
        if (brokenNow && !wasAuraBroken)
            auraBreakWaveTimer = 0.55f; // Onda rapida de extincao quando a aura quebra
        wasAuraBroken = brokenNow;

        if (auraBreakWaveTimer > 0f)
            auraBreakWaveTimer = Mathf.Max(0f, auraBreakWaveTimer - dt);

        float lerpRate = brokenNow ? 7.5f : 4.2f;
        smoothedShieldRatio = Mathf.MoveTowards(smoothedShieldRatio, rawShield, dt * lerpRate);

        EvaluateActorAuraEmission(skinId, smoothedShieldRatio, auraBreakWaveTimer, out currentAuraGlow, out currentRimStrength);
    }

    /// <summary>
    /// Calcula brilho emissivo e intensidade de rim para qualquer ator (jogador local, aliado online ou inimigo no Chaos)
    /// sem alocacoes de memoria por quadro. Acende com aura cheia e apaga quando o escudo quebra.
    /// </summary>
    public void EvaluateActorAuraEmission(string skinId, Component actor, out Color emissionColor, out float rimStrength)
    {
        emissionColor = Color.black;
        rimStrength = 0f;
        if (!AuraTransformMasterEnabled || CompareOriginalMode || string.IsNullOrEmpty(skinId) || !actor)
            return;

        // Para o jogador local usa o valor suavizado com flicker de quebra
        var gm = GameBridge.GameManager;
        if (gm != null && gm.LocalPlayer != null && ReferenceEquals(actor, gm.LocalPlayer))
        {
            emissionColor = currentAuraGlow;
            rimStrength = currentRimStrength;
            return;
        }

        float shieldPct = 1f;
        var pc = actor as PlayerCharacter;
        if (pc != null)
        {
            if (pc.IsDead) shieldPct = 0f;
            else if (pc.Stats != null && pc.Stats.MaxShield > 0f)
                shieldPct = Mathf.Clamp01(pc.Stats.ShieldPercentage);
        }
        else
        {
            var bc = actor as BaseCharacter;
            if (bc != null && bc.IsDead) shieldPct = 0f;
        }

        EvaluateActorAuraEmission(skinId, shieldPct, 0f, out emissionColor, out rimStrength);
    }

    void EvaluateActorAuraEmission(string skinId, float shieldRatio, float breakTimer, out Color emissionColor, out float rimStrength)
    {
        emissionColor = Color.black;
        rimStrength = 0f;
        SkinAnimPreset p = GetPreset(skinId);
        if (p == null || !p.AuraTransformEnabled) return;

        float master = Mathf.Clamp(AuraTransformIntensity, 0f, 2f) * Mathf.Clamp(p.AuraGlowStrength, 0f, 1.5f);
        if (master <= 0.005f) return;

        float power;
        if (shieldRatio <= 0.03f)
        {
            // Aura quebrada: luz apaga completamente apos o breve lampejo de descarga
            if (breakTimer > 0.01f)
            {
                float norm = breakTimer / 0.55f;
                float flicker = 0.5f + 0.5f * Mathf.Sin(phaseTime * 38f);
                power = norm * norm * flicker * 0.65f;
            }
            else
            {
                power = 0f;
            }
        }
        else if (shieldRatio >= 0.85f)
        {
            // Aura cheia (85%..100%): respiracao luminosa viva nos detalhes da roupa/contorno
            float fullT = (shieldRatio - 0.85f) / 0.15f;
            float breathe = 0.88f + 0.12f * Mathf.Sin(phaseTime * 3.2f);
            power = Mathf.Lerp(0.68f, 1.0f, fullT) * breathe;
        }
        else if (shieldRatio <= 0.25f)
        {
            // Aura critica (< 25%): pulso tenso fraco avisando que esta prestes a apagar
            float pulse = 0.55f + 0.45f * Mathf.Sin(phaseTime * 9.5f);
            power = (shieldRatio / 0.25f) * 0.34f * pulse;
        }
        else
        {
            // Faixa intermediaria (25%..85%): curva quadratica suave proporcional ao escudo restante
            float midT = (shieldRatio - 0.25f) / 0.60f;
            power = Mathf.Lerp(0.18f, 0.68f, midT * midT);
        }

        float finalE = power * master * 0.52f;
        if (finalE <= 0.002f)
        {
            emissionColor = Color.black;
            rimStrength = 0f;
            return;
        }

        Color ac = p.AuraColor;
        emissionColor = new Color(ac.r * finalE, ac.g * finalE, ac.b * finalE, 1f);
        rimStrength = Mathf.Clamp01(power * master * 0.85f);
    }

    // Estados de animacao detectados em tempo real (0=Idle, 1=Move, 2=Dodge, 3=Air, 4=Attack, 5=Taunt)
    public const int AnimStateIdle = 0;
    public const int AnimStateMove = 1;
    public const int AnimStateDodge = 2;
    public const int AnimStateAir = 3;
    public const int AnimStateAttack = 4;
    public const int AnimStateTaunt = 5;

    public string WeaponsDirectory { get { return weaponsDir; } }
    public float MotionWeight(SkinAnimPreset p)
    {
        return ThemeMasterEnabled && !CompareOriginalMode && p.Enabled ? p.Intensity*blendWeight : 0;
    }

    public void DrawFestivalOverlay(Camera cam, PlayerCharacter local, PlayerCharacter partner)
    {
        if (festivalAlpha <= 0.01f && rescueBurstTimer <= 0.01f) return;
        if (Event.current.type != EventType.Repaint) return;
        if (whiteTex == null)
        {
            whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            whiteTex.SetPixel(0, 0, Color.white);
            whiteTex.Apply();
            whiteTex.hideFlags = HideFlags.HideAndDontSave;
        }

        Color prev = GUI.color;
        if (festivalAlpha > 0.01f)
        {
            float a = festivalAlpha * Mathf.Clamp01(FestivalIntensity) * 0.24f;
            float pulse = 0.85f + 0.15f * Mathf.Sin(phaseTime * 5.2f);
            GUI.color = new Color(FestivalColorA.r, FestivalColorA.g, FestivalColorA.b, a * pulse);
            GUI.DrawTexture(new Rect(0, 0, Screen.width * 0.22f, 10f), whiteTex);
            GUI.color = new Color(FestivalColorB.r, FestivalColorB.g, FestivalColorB.b, a * pulse);
            GUI.DrawTexture(new Rect(Screen.width * 0.78f, 0, Screen.width * 0.22f, 10f), whiteTex);

            if (string.IsNullOrEmpty(cachedFestivalBanner) || cachedFestivalPreviewFlag != FestivalLocalPreview)
            {
                cachedFestivalPreviewFlag = FestivalLocalPreview;
                cachedFestivalBanner = FestivalLocalPreview
                    ? "★ FESTIVAL DAS DUPLAS (PRÉVIA LOCAL: MIKU × TETO) ★"
                    : "★ FESTIVAL DAS DUPLAS ATIVO — ESPECIAIS EM SINERGIA ★";
            }
            Color mix = Color.Lerp(FestivalColorA, FestivalColorB, 0.5f + 0.5f * Mathf.Sin(phaseTime * 3.0f));
            mix.a = festivalAlpha * 0.95f;
            Duo.Label(new Vector2(Screen.width * 0.5f, 44f), cachedFestivalBanner, mix);
        }

        if (rescueBurstTimer > 0.01f)
        {
            float ra = Mathf.Clamp01(rescueBurstTimer * 0.8f);
            Duo.Label(new Vector2(Screen.width * 0.5f, 110f), "✦ ASAS DE RESGATE ATIVADAS ✦", new Color(1f, 0.94f, 0.62f, ra));
        }
        GUI.color = prev;
    }

    public void Dispose()
    {
        if (ReferenceEquals(ActiveInstance, this))
            ActiveInstance = null;
        if (whiteTex != null) { UnityEngine.Object.Destroy(whiteTex); whiteTex = null; }
    }
}
