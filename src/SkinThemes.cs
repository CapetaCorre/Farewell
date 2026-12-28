using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

internal sealed class SkinAnimPreset
{
    public string SkinId = "";
    public string ThemeName = "Original";
    public bool Enabled = true;
    public float Intensity = 1.0f;
    public float ArmSwing = 1.0f;
    public float TorsoTilt = 1.0f;
    public float HeadBob = 1.0f;
    public float Smoothness = 8.0f;
    public Color TrailColor = new Color(0.45f, 0.85f, 1.0f, 0.9f);
    public string StyleNote = "";
}

internal sealed class ArmoryWeaponBinding
{
    public string SkinId = "";
    public string WeaponId = ""; // "" = Original do jogo
    public string AttachBone = "R Hand";
    public Vector3 LocalPos = Vector3.zero;
    public Vector3 LocalEuler = Vector3.zero;
    public float Scale = 1.0f;
}

internal sealed class SkinThemesManager
{
    readonly Dictionary<string, SkinAnimPreset> presets = new Dictionary<string, SkinAnimPreset>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, ArmoryWeaponBinding> armoryBindings = new Dictionary<string, ArmoryWeaponBinding>(StringComparer.OrdinalIgnoreCase);
    readonly List<string> availableWeapons = new List<string>();

    string weaponsDir;
    string presetsPath;
    string armoryPath;

    // Runtime theme blend state (zero-GC)
    string activeSkinId = "";
    float blendWeight = 1f;
    float phaseTime;
    public bool ThemeMasterEnabled = true;
    public bool CompareOriginalMode = false;

    // Festival das Duplas state
    public bool FestivalEnabled = true;
    public float FestivalIntensity = 1.0f;
    public bool FestivalLocalPreview = false;
    public Color FestivalColorA = new Color(0.22f, 0.88f, 0.95f, 1f); // Miku cyan
    public Color FestivalColorB = new Color(0.96f, 0.30f, 0.48f, 1f); // Teto crimson-pink
    float festivalAlpha;
    float rescueBurstTimer;
    Texture2D whiteTex;

    public List<string> AvailableWeapons { get { return availableWeapons; } }
    public string ActiveThemeName { get { return GetPreset(activeSkinId).ThemeName; } }

    public void Initialize(string baseDir)
    {
        weaponsDir = Path.Combine(baseDir, "Weapons");
        presetsPath = Path.Combine(baseDir, "LuzDaDupla_AnimThemes.ini");
        armoryPath = Path.Combine(baseDir, "LuzDaDupla_Armory.ini");
        SeedDefaultThemes();
        LoadPresets();
        LoadArmory();
        RefreshWeapons();
    }

    void SeedDefaultThemes()
    {
        presets["Hatsune_Miku"] = new SkinAnimPreset
        {
            SkinId = "Hatsune_Miku",
            ThemeName = "Palco Idol (Miku)",
            ArmSwing = 1.25f, TorsoTilt = 0.85f, HeadBob = 1.35f, Intensity = 1.0f,
            TrailColor = new Color(0.20f, 0.90f, 0.96f, 0.92f),
            StyleNote = "Balanço leve de ombros, cabeça no ritmo e passada solta"
        };
        presets["Kasane_Teto"] = new SkinAnimPreset
        {
            SkinId = "Kasane_Teto",
            ThemeName = "Energia Synth (Teto)",
            ArmSwing = 1.40f, TorsoTilt = 1.15f, HeadBob = 1.20f, Intensity = 1.0f,
            TrailColor = new Color(0.98f, 0.28f, 0.45f, 0.92f),
            StyleNote = "Postura brincalhona, cotovelos marcados e recuperação elástica"
        };
        presets["Riven"] = new SkinAnimPreset
        {
            SkinId = "Riven",
            ThemeName = "Guarda Exilada (Riven)",
            ArmSwing = 0.85f, TorsoTilt = 1.35f, HeadBob = 0.65f, Intensity = 1.0f,
            TrailColor = new Color(0.35f, 0.95f, 0.72f, 0.92f),
            StyleNote = "Guarda baixa, ombros firmes e tronco inclinado no combate"
        };
        presets["Labubu_Red_Bull"] = new SkinAnimPreset
        {
            SkinId = "Labubu_Red_Bull",
            ThemeName = "Mascote Elétrico (Labubu)",
            ArmSwing = 1.15f, TorsoTilt = 1.10f, HeadBob = 1.60f, Intensity = 1.0f,
            TrailColor = new Color(0.95f, 0.76f, 0.20f, 0.92f),
            StyleNote = "Cabeça inclinada curiosa, balanço lateral e passos curtos"
        };
        presets["Tung_Tung_Tung_Sahur_Angelical"] = new SkinAnimPreset
        {
            SkinId = "Tung_Tung_Tung_Sahur_Angelical",
            ThemeName = "Postura Celestial (Tung)",
            ArmSwing = 0.90f, TorsoTilt = 0.70f, HeadBob = 0.80f, Intensity = 1.0f,
            TrailColor = new Color(1.00f, 0.94f, 0.65f, 0.92f),
            StyleNote = "Postura ereta, braços abertos e aura dourada de resgate"
        };
        presets["Tung_Tung_Tung_Sahur"] = new SkinAnimPreset
        {
            SkinId = "Tung_Tung_Tung_Sahur",
            ThemeName = "Ritmo Sahur (Tung)",
            ArmSwing = 1.20f, TorsoTilt = 1.00f, HeadBob = 1.15f, Intensity = 1.0f,
            TrailColor = new Color(0.92f, 0.62f, 0.28f, 0.92f),
            StyleNote = "Balanço ritmado com taco e gingado lateral"
        };
    }

    public SkinAnimPreset GetPreset(string skinId)
    {
        if (string.IsNullOrEmpty(skinId))
            return new SkinAnimPreset { SkinId = "", ThemeName = "Original", Enabled = false };
        SkinAnimPreset p;
        if (presets.TryGetValue(skinId, out p)) return p;
        p = new SkinAnimPreset { SkinId = skinId, ThemeName = "Padrão (" + skinId + ")", Enabled = true };
        presets[skinId] = p;
        return p;
    }

    public void ResetPresetToDefault(string skinId)
    {
        if (string.IsNullOrEmpty(skinId)) return;
        presets.Remove(skinId);
        SeedDefaultThemes();
        SavePresets();
    }

    public void RefreshWeapons()
    {
        availableWeapons.Clear();
        availableWeapons.Add(""); // Original do jogo
        if (!Directory.Exists(weaponsDir)) return;
        string[] dirs = Directory.GetDirectories(weaponsDir);
        for (int i = 0; i < dirs.Length; i++)
        {
            string obj = Path.Combine(dirs[i], "model.obj");
            if (File.Exists(obj))
                availableWeapons.Add(Path.GetFileName(dirs[i]));
        }
    }

    public ArmoryWeaponBinding GetArmoryBinding(string skinId)
    {
        string key = string.IsNullOrEmpty(skinId) ? "Original" : skinId;
        ArmoryWeaponBinding b;
        if (!armoryBindings.TryGetValue(key, out b))
        {
            b = new ArmoryWeaponBinding { SkinId = key, WeaponId = "", AttachBone = "R Hand", Scale = 1.0f };
            armoryBindings[key] = b;
        }
        return b;
    }

    public void SavePresets()
    {
        try
        {
            var inv = CultureInfo.InvariantCulture;
            var lines = new List<string>();
            foreach (var kv in presets)
            {
                var p = kv.Value;
                lines.Add(string.Format(inv, "{0}|{1}|{2:F2}|{3:F2}|{4:F2}|{5:F2}",
                    p.SkinId, p.Enabled ? 1 : 0, p.Intensity, p.ArmSwing, p.TorsoTilt, p.HeadBob));
            }
            File.WriteAllLines(presetsPath, lines.ToArray());
        }
        catch { }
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
                if (float.TryParse(parts[2], NumberStyles.Float, inv, out f)) p.Intensity = Mathf.Clamp(f, 0f, 2f);
                if (float.TryParse(parts[3], NumberStyles.Float, inv, out f)) p.ArmSwing = Mathf.Clamp(f, 0f, 2f);
                if (float.TryParse(parts[4], NumberStyles.Float, inv, out f)) p.TorsoTilt = Mathf.Clamp(f, 0f, 2f);
                if (float.TryParse(parts[5], NumberStyles.Float, inv, out f)) p.HeadBob = Mathf.Clamp(f, 0f, 2f);
            }
        }
        catch { }
    }

    public void SaveArmory()
    {
        try
        {
            var inv = CultureInfo.InvariantCulture;
            var lines = new List<string>();
            foreach (var kv in armoryBindings)
            {
                var b = kv.Value;
                lines.Add(string.Format(inv, "{0}|{1}|{2}|{3:F3},{4:F3},{5:F3}|{6:F1},{7:F1},{8:F1}|{9:F3}",
                    b.SkinId, b.WeaponId ?? "", b.AttachBone ?? "R Hand",
                    b.LocalPos.x, b.LocalPos.y, b.LocalPos.z,
                    b.LocalEuler.x, b.LocalEuler.y, b.LocalEuler.z, b.Scale));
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
                var b = GetArmoryBinding(parts[0].Trim());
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

    public void Tick(string currentSkinId, bool bothSpecialsReady, bool rescueJustCompleted)
    {
        float dt = Mathf.Min(0.05f, Time.unscaledDeltaTime);
        phaseTime += dt;
        if (!string.Equals(activeSkinId, currentSkinId ?? "", StringComparison.OrdinalIgnoreCase))
        {
            activeSkinId = currentSkinId ?? "";
            blendWeight = 0f;
        }
        blendWeight = Mathf.MoveTowards(blendWeight, 1f, dt * 3.5f);

        bool festActive = FestivalEnabled && (bothSpecialsReady || FestivalLocalPreview);
        festivalAlpha = Mathf.MoveTowards(festivalAlpha, festActive ? 1f : 0f, dt * 2.2f);
        if (rescueJustCompleted) rescueBurstTimer = 2.5f;
        if (rescueBurstTimer > 0f) rescueBurstTimer = Mathf.Max(0f, rescueBurstTimer - dt);
    }

    /// Calcula delta de rotacao nao-acumulativo para cada osso do ProxyBoneRig conforme o tema da skin.
    public Quaternion EvaluateBoneDelta(string skinId, string boneName, bool isMoving, bool isAttacking)
    {
        if (!ThemeMasterEnabled || CompareOriginalMode || string.IsNullOrEmpty(skinId))
            return Quaternion.identity;

        SkinAnimPreset p = GetPreset(skinId);
        if (!p.Enabled || p.Intensity <= 0.01f) return Quaternion.identity;

        // Durante ataques, reduz amplitude nos bracos para preservar pegada da arma
        float atkAtten = isAttacking ? 0.25f : 1.0f;
        float w = p.Intensity * blendWeight;
        string bn = (boneName ?? "").ToLowerInvariant();
        float speed = isMoving ? 8.5f : 2.6f;
        float s1 = Mathf.Sin(phaseTime * speed);
        float c1 = Mathf.Cos(phaseTime * speed * 0.5f);

        if (bn.Contains("head") || bn.Contains("neck"))
        {
            float roll = s1 * 5.5f * p.HeadBob * w * atkAtten;
            float pitch = c1 * 3.2f * p.HeadBob * w * atkAtten;
            if (skinId.IndexOf("Labubu", StringComparison.OrdinalIgnoreCase) >= 0)
                roll += 11f * p.HeadBob * w; // cabeca inclinada curiosa
            return Quaternion.Euler(pitch, 0f, roll);
        }
        if (bn.Contains("spine"))
        {
            float lean = (isMoving ? 6.0f : 1.5f) * p.TorsoTilt * w;
            if (skinId.IndexOf("Riven", StringComparison.OrdinalIgnoreCase) >= 0)
                lean += 7.5f * p.TorsoTilt * w; // guarda baixa de combate
            else if (skinId.IndexOf("Angelical", StringComparison.OrdinalIgnoreCase) >= 0)
                lean -= 4.5f * p.TorsoTilt * w; // postura ereta celestial
            float sway = s1 * 3.0f * p.TorsoTilt * w * atkAtten;
            return Quaternion.Euler(lean, sway, 0f);
        }
        if (bn.Contains("upperarm") || bn.Contains("clavicle"))
        {
            float sign = bn.Contains(" l ") || bn.Contains("_l") ? 1f : -1f;
            float swing = s1 * 9.0f * p.ArmSwing * w * atkAtten * sign;
            float spread = (skinId.IndexOf("Angelical", StringComparison.OrdinalIgnoreCase) >= 0 && !isMoving) ? (12f * sign * w) : 0f;
            return Quaternion.Euler(swing, 0f, spread);
        }
        return Quaternion.identity;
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
        }

        Color prev = GUI.color;
        if (festivalAlpha > 0.01f)
        {
            float a = festivalAlpha * Mathf.Clamp01(FestivalIntensity) * 0.24f;
            float pulse = 0.85f + 0.15f * Mathf.Sin(phaseTime * 5.2f);
            // Stage edge spotlights (left = ColorA Miku, right = ColorB Teto)
            GUI.color = new Color(FestivalColorA.r, FestivalColorA.g, FestivalColorA.b, a * pulse);
            GUI.DrawTexture(new Rect(0, 0, Screen.width * 0.22f, 10f), whiteTex);
            GUI.color = new Color(FestivalColorB.r, FestivalColorB.g, FestivalColorB.b, a * pulse);
            GUI.DrawTexture(new Rect(Screen.width * 0.78f, 0, Screen.width * 0.22f, 10f), whiteTex);

            // Converging stage banner
            string lbl = FestivalLocalPreview
                ? "★ FESTIVAL DAS DUPLAS (PRÉVIA LOCAL: MIKU × TETO) ★"
                : "★ FESTIVAL DAS DUPLAS ATIVO — ESPECIAIS EM SINERGIA ★";
            Color mix = Color.Lerp(FestivalColorA, FestivalColorB, 0.5f + 0.5f * Mathf.Sin(phaseTime * 3.0f));
            mix.a = festivalAlpha * 0.95f;
            Duo.Label(new Vector2(Screen.width * 0.5f, 44f), lbl, mix);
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
        if (whiteTex != null) { UnityEngine.Object.Destroy(whiteTex); whiteTex = null; }
    }
}
