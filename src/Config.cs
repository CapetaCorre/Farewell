using System;
using System.Globalization;
using System.IO;
using UnityEngine;

internal sealed class LuzConfig
{
    public bool VisualEnabled = true;
    public bool DisableVSync = true;
    public bool EnableLithiumPatches = true;

    // 1. Oclusao & GI (0=Off, 1=SSAO, 2=GTAO, 3=HBAO+, 4=SSGI)
    public bool EnableAo = true;
    public int AoMode = 2;
    public float AoIntensity = 1.15f;
    public float AoRadius = 0.55f;
    public float GiBounce = 0.35f;
    public int RayMarchSteps = 12;

    // 2. Luz & Sombras
    public float SunIntensity = 0.92f;
    public float SunTempKelvin = 6500f;
    public bool DynamicSun = true;
    public float SunSpeed = 1.2f;
    public float SunPitch = 48f;
    public bool DayNightCycle = true;
    public float TimeOfDay = 12.0f;
    public bool HoldTimeOfDay = false; // ciclo desligado com horario parado; false = luz original do mapa

    // O horario do Farewell comanda o sol (andando ou parado)?
    public bool UsesTimeOfDay { get { return DayNightCycle || HoldTimeOfDay; } }

    // Escolher um horario com o ciclo desligado deixa o horario parado nele.
    public void SetTimeOfDay(float hour)
    {
        TimeOfDay = Mathf.Repeat(hour, 24f);
        if (!DayNightCycle) HoldTimeOfDay = true;
    }

    // Desligar o ciclo para o relogio onde esta.
    public void SetDayNightCycle(bool on)
    {
        if (on == DayNightCycle) return;
        DayNightCycle = on;
        HoldTimeOfDay = !on;
    }
    public float DayDurationMinutes = 13.0f;
    public bool EnableGodRays = true;
    public float GodRays = 0.16f;
    public bool EnableAtmos = true;
    public float AtmosScatter = 0.15f;
    public bool EnableContactShadows = true;
    public float ContactShadows = 0.70f;
    public float ShadowStrength = 0.98f;
    public float ShadowDistance = 300f;
    public int ShadowCascades = 4;
    public int ShadowRes = 3; // 0=Low, 1=Med, 2=High, 3=VeryHigh

    // 3. Reflexos & Shaders
    public bool EnableSsr = true;
    public float SsrIntensity = 0.22f;
    public bool EnableFresnel = true;
    public float FresnelStrength = 0.25f;
    public bool EnableSss = true;
    public float SssStrength = 0.35f;
    public bool EnableTriplanar = true;
    public float TriplanarStrength = 0.40f;
    public bool EnableEmissive = true;
    public float EmissiveBoost = 0.65f;
    public bool EnableVolumetricFog = true;
    public float VolumetricFogDensity = 0.35f;
    public bool EnableWetReflection = true;
    public float Wetness = 0.0f;

    // Clima & Chuva Aleatoria (0=Limpo, 1=Chuva Fraca, 2=Chuva Forte, 3=Tempestade)
    public bool WeatherAuto = true;
    public int WeatherMode = 0;
    public float RainMinMinutes = 3.0f;
    public float RainMaxMinutes = 8.0f;
    public bool RainParticles = true;

    // 4. Pos-Processamento
    public int TonemapMode = 3; // 0=Natural, 1=ACES, 2=Uncharted2, 3=Neutral
    public float Exposure = 0.92f;
    public float Contrast = 1.10f;
    public float Saturation = 1.22f;
    public bool EnableBloom = true;
    public float BloomIntensity = 0.14f;
    public float BloomThreshold = 1.02f;
    public bool EnableDof = false;
    public float DofIntensity = 0.0f;
    public float DofFocusDist = 12.0f;
    public bool EnableChromaticAb = false;
    public float ChromaticAb = 0.0f;
    public bool EnableSharpen = true;
    public int RenderResolution = 0; // 0=nativa, 1=1440p, 2=1620p, 3=2160p
    public int TextureUpscaleMode = 0;
    public int TextureVramBudgetMB = 256;
    public bool DumpSceneTextures;
    public int NeuralRenderMode = 2;
    public float NeuralStrength = 0.75f;
    public float NeuralAntiAlias = 0.85f;
    public float Sharpen = 0.45f;
    public int GlassStyle = 1; // 0=Classico, 1=Forte
    public float GlassRefraction = 1.0f;
    public int MenuLayout = 1; // 0=Sidebar, 1=Dock VisionOS, 2=Quick Bar
    public int MenuFont = 0; // 0=Segoe UI Variable, 1=Bahnschrift, 2=Cascadia Code, 3=Corbel, 4=Padrao
    public int MenuFontSize = 1; // 0=Pequena, 1=Normal, 2=Grande
    public int MenuAccent = 0; // 0=Cristal, 1=Ruby, 2=Weiss, 3=Blake, 4=Yang, 5=Esmeralda, 6=Ciano

    // 5. Controle & HUD
    public bool Ps5Icons = true;
    public bool DualSenseTriggers = true;
    public float DualSenseRumble = 1.0f;
    public bool DualSenseLed = true;
    public bool DuoDirection = true;
    public bool DuoAura = true;
    public bool DuoSpecial = true;
    public bool DuoOnline = false;
    public bool DuoShareSkin = true;
    public bool DuoSynergyAlert = true;
    public float HudScale = 1.0f;
    public float HudOpacity = 1.0f;
    public int LowAuraThreshold = 25;
    public bool HudShowDistance = true;
    public bool HudCompactMode = false;
    public bool HudReduceMotion = false;
    public KeyCode PingKey = KeyCode.G;
    public KeyCode PingConfirmKey = KeyCode.H;
    public int PingControllerButton = 0; // 0=Touchpad, 1=DPadUp, 2=R3, 3=L3
    public bool PingMuted = false;

    // 6. Skins, Modo Foto & Rastro
    public bool SkinEnabled = false;
    public string ActiveSkin = "";
    public bool SkinHideWeapon = false;
    public bool SkinHideModWeapon = false;
    public bool SkinPerCharacter = false;
    public string SkinFilter = "All";
    public string SkinBindings = "";
    public bool SkinRandomPerMatch = false;
    public bool RandomizerEnabled = false;
    public int RandomizerMode = 0; // 0=Rando (Jogaveis), 1=Chaos (Todos)
    public float RandomizerMinSec = 15f;
    public float RandomizerMaxSec = 45f;
    public bool RandomizerIncludeOriginal = true;
    public bool RandomizerIncludePlayableChars = true;
    public bool RandomizerNoRepeat = true;
    public float RandomizerFadeSec = 0.45f;
    public bool RandomizerShowTimer = true;
    public int RandomizerThemeFilter = 0; // 0=Todos, 1=Festival, 2=Angelical, 3=Combate
    public bool RandomizerUseChallengeSeed = false;
    public string RandomizerChallengeCode = "";
    public bool AuraTransformEnabled = true;
    public float AuraTransformIntensity = 1.0f;
    public KeyCode PhotoModeKey = KeyCode.F12;
    public bool PhotoReplayBufferEnabled = true;
    public bool DodgeTrailEnabled = true;
    public float DodgeTrailIntensity = 0.65f;
    public float DodgeTrailDuration = 0.34f;
    public int DodgeTrailGhosts = 3;

    // 7. Gameplay, Acessórios & Sandbox Solo (Zero GVK)
    public int ConfigSchemaVersion = 2;
    public bool AllowInsertShortcut = true;
    public KeyCode MenuToggleKey = KeyCode.Insert;
    public bool AutoRealPauseSolo = true;
    public bool ShowGrimmHpNumbers = false;
    public bool ShowFloatingDamage = true;
    public string ActiveAccessories = "";
    public float SoloGameSpeed = 1.0f;
    public bool SoloGodMode = false;
    public bool SoloInfiniteSpecial = false;
    public bool SoloLowGravity = false;
    public bool SoloAirJump = false;

    // 8. Gráficos Extras da Engine (estilo ModGraphicsSettings / /gfx)
    public bool EngineCustomEnabled = false;
    public int EnginePreset = 0; // 0=Original, 1=Ultra+, 2=FPS Boost, 3=Max FPS
    public float EngineFov = 50f;
    public float EngineFarClip = 500f;
    public float EngineLodBias = 1.0f;
    public int EngineMaxLod = 0;
    public int EngineTextureLimit = 0; // 0=1/1, 1=1/2, 2=1/4
    public int EngineAnisoMode = 2; // 0=Off, 1=PerTexture, 2=ForceEnable
    public int EngineMsaa = 0; // 0, 2, 4, 8
    public int EnginePixelLights = 4;
    public int EngineBlendWeights = 4; // 1, 2, 4
    public bool EngineSoftVegetation = true;
    public float EngineTreeDistance = 2000f;
    public float EngineDetailDistance = 80f;
    public float EngineGrassWind = 1.0f;
    public bool EngineCameraShake = true;

    public void ResetDefaults()
    {
        var def = new LuzConfig();
        VisualEnabled = def.VisualEnabled; DisableVSync = def.DisableVSync;
        EnableAo = def.EnableAo; AoMode = def.AoMode; AoIntensity = def.AoIntensity; AoRadius = def.AoRadius; GiBounce = def.GiBounce; RayMarchSteps = def.RayMarchSteps;
        SunIntensity = def.SunIntensity; SunTempKelvin = def.SunTempKelvin;
        DynamicSun = def.DynamicSun; SunSpeed = def.SunSpeed; SunPitch = def.SunPitch;
        DayNightCycle = def.DayNightCycle; TimeOfDay = def.TimeOfDay; HoldTimeOfDay = def.HoldTimeOfDay; DayDurationMinutes = def.DayDurationMinutes;
        EnableGodRays = def.EnableGodRays; GodRays = def.GodRays; EnableAtmos = def.EnableAtmos; AtmosScatter = def.AtmosScatter;
        EnableContactShadows = def.EnableContactShadows; ContactShadows = def.ContactShadows; ShadowStrength = def.ShadowStrength; ShadowDistance = def.ShadowDistance;
        ShadowCascades = def.ShadowCascades; ShadowRes = def.ShadowRes;
        EnableSsr = def.EnableSsr; SsrIntensity = def.SsrIntensity; EnableFresnel = def.EnableFresnel; FresnelStrength = def.FresnelStrength;
        EnableSss = def.EnableSss; SssStrength = def.SssStrength; EnableTriplanar = def.EnableTriplanar; TriplanarStrength = def.TriplanarStrength;
        TonemapMode = def.TonemapMode; Exposure = def.Exposure; Contrast = def.Contrast; Saturation = def.Saturation;
        EnableBloom = def.EnableBloom; BloomIntensity = def.BloomIntensity; BloomThreshold = def.BloomThreshold;
        EnableDof = def.EnableDof; DofIntensity = def.DofIntensity; DofFocusDist = def.DofFocusDist;
        RenderResolution = def.RenderResolution;
        TextureUpscaleMode = def.TextureUpscaleMode;
        TextureVramBudgetMB = def.TextureVramBudgetMB;
        DumpSceneTextures = false;
        NeuralRenderMode = def.NeuralRenderMode;
        NeuralStrength = def.NeuralStrength;
        NeuralAntiAlias = def.NeuralAntiAlias;
        EnableChromaticAb = def.EnableChromaticAb; ChromaticAb = def.ChromaticAb; EnableSharpen = def.EnableSharpen; Sharpen = def.Sharpen;
        GlassStyle = def.GlassStyle; GlassRefraction = def.GlassRefraction;
        MenuLayout = def.MenuLayout; MenuFont = def.MenuFont; MenuFontSize = def.MenuFontSize; MenuAccent = def.MenuAccent;
        Ps5Icons = def.Ps5Icons; DualSenseTriggers = def.DualSenseTriggers; DualSenseRumble = def.DualSenseRumble; DualSenseLed = def.DualSenseLed;
        DuoDirection = def.DuoDirection; DuoAura = def.DuoAura; DuoSpecial = def.DuoSpecial; DuoOnline = def.DuoOnline; DuoShareSkin = def.DuoShareSkin; DuoSynergyAlert = def.DuoSynergyAlert;
        HudScale = def.HudScale; HudOpacity = def.HudOpacity; LowAuraThreshold = def.LowAuraThreshold;
        HudShowDistance = def.HudShowDistance; HudCompactMode = def.HudCompactMode; HudReduceMotion = def.HudReduceMotion;
        PingKey = def.PingKey; PingConfirmKey = def.PingConfirmKey; PingControllerButton = def.PingControllerButton; PingMuted = def.PingMuted;
        SkinEnabled = def.SkinEnabled; ActiveSkin = def.ActiveSkin;
        SkinHideWeapon = def.SkinHideWeapon; SkinHideModWeapon = def.SkinHideModWeapon; SkinPerCharacter = def.SkinPerCharacter;
        SkinFilter = def.SkinFilter; SkinBindings = def.SkinBindings; SkinRandomPerMatch = def.SkinRandomPerMatch;
        RandomizerEnabled = def.RandomizerEnabled; RandomizerMode = def.RandomizerMode;
        RandomizerMinSec = def.RandomizerMinSec; RandomizerMaxSec = def.RandomizerMaxSec;
        RandomizerIncludeOriginal = def.RandomizerIncludeOriginal; RandomizerIncludePlayableChars = def.RandomizerIncludePlayableChars;
        RandomizerNoRepeat = def.RandomizerNoRepeat; RandomizerFadeSec = def.RandomizerFadeSec; RandomizerShowTimer = def.RandomizerShowTimer;
        RandomizerThemeFilter = def.RandomizerThemeFilter; RandomizerUseChallengeSeed = def.RandomizerUseChallengeSeed; RandomizerChallengeCode = def.RandomizerChallengeCode;
        AuraTransformEnabled = def.AuraTransformEnabled; AuraTransformIntensity = def.AuraTransformIntensity;
        PhotoModeKey = def.PhotoModeKey; DodgeTrailEnabled = def.DodgeTrailEnabled;
        DodgeTrailIntensity = def.DodgeTrailIntensity; DodgeTrailDuration = def.DodgeTrailDuration; DodgeTrailGhosts = def.DodgeTrailGhosts;
        ConfigSchemaVersion = def.ConfigSchemaVersion; AllowInsertShortcut = def.AllowInsertShortcut; MenuToggleKey = def.MenuToggleKey;
        AutoRealPauseSolo = def.AutoRealPauseSolo; ShowGrimmHpNumbers = def.ShowGrimmHpNumbers; ShowFloatingDamage = def.ShowFloatingDamage;
        ActiveAccessories = def.ActiveAccessories;
        SoloGameSpeed = 1.0f; SoloGodMode = false; SoloInfiniteSpecial = false; SoloLowGravity = false; SoloAirJump = false;
        EngineCustomEnabled = def.EngineCustomEnabled; EnginePreset = def.EnginePreset;
        EngineFov = def.EngineFov; EngineFarClip = def.EngineFarClip; EngineLodBias = def.EngineLodBias; EngineMaxLod = def.EngineMaxLod;
        EngineTextureLimit = def.EngineTextureLimit; EngineAnisoMode = def.EngineAnisoMode; EngineMsaa = def.EngineMsaa;
        EnginePixelLights = def.EnginePixelLights; EngineBlendWeights = def.EngineBlendWeights; EngineSoftVegetation = def.EngineSoftVegetation;
        EngineTreeDistance = def.EngineTreeDistance; EngineDetailDistance = def.EngineDetailDistance; EngineGrassWind = def.EngineGrassWind;
        EngineCameraShake = def.EngineCameraShake;
    }

    public void Save(string path)
    {
        if (DuplaLocal.IsSecond) return;
        try
        {
            var inv = CultureInfo.InvariantCulture;
            var lines = new[]
            {
                "VisualEnabled=" + VisualEnabled,
                "DisableVSync=" + DisableVSync,
                "EnableLithiumPatches=" + EnableLithiumPatches,
                "EnableAo=" + EnableAo,
                "AoMode=" + AoMode,
                "AoIntensity=" + AoIntensity.ToString("F3", inv),
                "AoRadius=" + AoRadius.ToString("F3", inv),
                "GiBounce=" + GiBounce.ToString("F3", inv),
                "RayMarchSteps=" + RayMarchSteps,
                "SunIntensity=" + SunIntensity.ToString("F3", inv),
                "SunTempKelvin=" + SunTempKelvin.ToString("F1", inv),
                "DynamicSun=" + DynamicSun,
                "SunSpeed=" + SunSpeed.ToString("F2", inv),
                "SunPitch=" + SunPitch.ToString("F1", inv),
                "DayNightCycle=" + DayNightCycle,
                "TimeOfDay=" + TimeOfDay.ToString("F2", inv),
                "HoldTimeOfDay=" + HoldTimeOfDay,
                "DayDurationMinutes=" + DayDurationMinutes.ToString("F2", inv),
                "EnableGodRays=" + EnableGodRays,
                "GodRays=" + GodRays.ToString("F3", inv),
                "EnableAtmos=" + EnableAtmos,
                "AtmosScatter=" + AtmosScatter.ToString("F3", inv),
                "EnableContactShadows=" + EnableContactShadows,
                "ContactShadows=" + ContactShadows.ToString("F3", inv),
                "ShadowStrength=" + ShadowStrength.ToString("F3", inv),
                "ShadowDistance=" + ShadowDistance.ToString("F1", inv),
                "ShadowCascades=" + ShadowCascades,
                "ShadowRes=" + ShadowRes,
                "EnableSsr=" + EnableSsr,
                "SsrIntensity=" + SsrIntensity.ToString("F3", inv),
                "EnableFresnel=" + EnableFresnel,
                "FresnelStrength=" + FresnelStrength.ToString("F3", inv),
                "EnableSss=" + EnableSss,
                "SssStrength=" + SssStrength.ToString("F3", inv),
                "EnableTriplanar=" + EnableTriplanar,
                "TriplanarStrength=" + TriplanarStrength.ToString("F3", inv),
                "TonemapMode=" + TonemapMode,
                "Exposure=" + Exposure.ToString("F3", inv),
                "Contrast=" + Contrast.ToString("F3", inv),
                "Saturation=" + Saturation.ToString("F3", inv),
                "EnableBloom=" + EnableBloom,
                "BloomIntensity=" + BloomIntensity.ToString("F3", inv),
                "BloomThreshold=" + BloomThreshold.ToString("F3", inv),
                "EnableDof=" + EnableDof,
                "DofIntensity=" + DofIntensity.ToString("F3", inv),
                "DofFocusDist=" + DofFocusDist.ToString("F2", inv),
                "EnableChromaticAb=" + EnableChromaticAb,
                "ChromaticAb=" + ChromaticAb.ToString("F3", inv),
                "EnableSharpen=" + EnableSharpen,
                "RenderResolution=" + RenderResolution.ToString(inv),
                "TextureUpscaleMode=" + TextureUpscaleMode.ToString(inv),
                "TextureVramBudgetMB=" + TextureVramBudgetMB.ToString(inv),
                "NeuralRenderMode=" + NeuralRenderMode.ToString(inv),
                "NeuralStrength=" + NeuralStrength.ToString(inv),
                "NeuralAntiAlias=" + NeuralAntiAlias.ToString(inv),
                "Sharpen=" + Sharpen.ToString("F3", inv),
                "GlassStyle=" + GlassStyle,
                "GlassRefraction=" + GlassRefraction.ToString("F2", inv),
                "MenuLayout=" + MenuLayout,
                "MenuFont=" + MenuFont,
                "MenuFontSize=" + MenuFontSize,
                "MenuAccent=" + MenuAccent,
                "Ps5Icons=" + Ps5Icons,
                "DualSenseTriggers=" + DualSenseTriggers,
                "DualSenseRumble=" + DualSenseRumble.ToString("F3", inv),
                "DualSenseLed=" + DualSenseLed,
                "DuoDirection=" + DuoDirection,
                "DuoAura=" + DuoAura,
                "DuoSpecial=" + DuoSpecial,
                "DuoOnline=" + DuoOnline,
                "DuoShareSkin=" + DuoShareSkin,
                "DuoSynergyAlert=" + DuoSynergyAlert,
                "HudScale=" + HudScale.ToString("F2", inv),
                "HudOpacity=" + HudOpacity.ToString("F2", inv),
                "LowAuraThreshold=" + LowAuraThreshold,
                "HudShowDistance=" + HudShowDistance,
                "HudCompactMode=" + HudCompactMode,
                "HudReduceMotion=" + HudReduceMotion,
                "PingKey=" + PingKey,
                "PingConfirmKey=" + PingConfirmKey,
                "PingControllerButton=" + PingControllerButton,
                "PingMuted=" + PingMuted,
                "SkinEnabled=" + SkinEnabled,
                "ActiveSkin=" + (ActiveSkin ?? ""),
                "SkinHideWeapon=" + SkinHideWeapon,
                "SkinHideModWeapon=" + SkinHideModWeapon,
                "SkinPerCharacter=" + SkinPerCharacter,
                "SkinFilter=" + (SkinFilter ?? "All"),
                "SkinBindings=" + (SkinBindings ?? ""),
                "SkinRandomPerMatch=" + SkinRandomPerMatch,
                "RandomizerEnabled=" + RandomizerEnabled,
                "RandomizerMode=" + RandomizerMode,
                "RandomizerMinSec=" + RandomizerMinSec.ToString("F1", inv),
                "RandomizerMaxSec=" + RandomizerMaxSec.ToString("F1", inv),
                "RandomizerIncludeOriginal=" + RandomizerIncludeOriginal,
                "RandomizerIncludePlayableChars=" + RandomizerIncludePlayableChars,
                "RandomizerNoRepeat=" + RandomizerNoRepeat,
                "RandomizerFadeSec=" + RandomizerFadeSec.ToString("F2", inv),
                "RandomizerShowTimer=" + RandomizerShowTimer,
                "RandomizerThemeFilter=" + RandomizerThemeFilter,
                "RandomizerUseChallengeSeed=" + RandomizerUseChallengeSeed,
                "RandomizerChallengeCode=" + (RandomizerChallengeCode ?? ""),
                "AuraTransformEnabled=" + AuraTransformEnabled,
                "AuraTransformIntensity=" + AuraTransformIntensity.ToString("F2", inv),
                "PhotoModeKey=" + PhotoModeKey,
                "PhotoReplay5s=" + PhotoReplayBufferEnabled,
                "DodgeTrailEnabled=" + DodgeTrailEnabled,
                "DodgeTrailIntensity=" + DodgeTrailIntensity.ToString("F2", inv),
                "DodgeTrailDuration=" + DodgeTrailDuration.ToString("F2", inv),
                "DodgeTrailGhosts=" + DodgeTrailGhosts,
                "ConfigSchemaVersion=" + ConfigSchemaVersion,
                "AllowInsertShortcut=" + AllowInsertShortcut,
                "MenuToggleKey=" + MenuToggleKey,
                "AutoRealPauseSolo=" + AutoRealPauseSolo,
                "ShowGrimmHpNumbers=" + ShowGrimmHpNumbers,
                "ShowFloatingDamage=" + ShowFloatingDamage,
                "ActiveAccessories=" + (ActiveAccessories ?? ""),
                "EngineCustomEnabled=" + EngineCustomEnabled,
                "EnginePreset=" + EnginePreset,
                "EngineFov=" + EngineFov.ToString("F1", inv),
                "EngineFarClip=" + EngineFarClip.ToString("F1", inv),
                "EngineLodBias=" + EngineLodBias.ToString("F2", inv),
                "EngineMaxLod=" + EngineMaxLod,
                "EngineTextureLimit=" + EngineTextureLimit,
                "EngineAnisoMode=" + EngineAnisoMode,
                "EngineMsaa=" + EngineMsaa,
                "EnginePixelLights=" + EnginePixelLights,
                "EngineBlendWeights=" + EngineBlendWeights,
                "EngineSoftVegetation=" + EngineSoftVegetation,
                "EngineTreeDistance=" + EngineTreeDistance.ToString("F1", inv),
                "EngineDetailDistance=" + EngineDetailDistance.ToString("F1", inv),
                "EngineGrassWind=" + EngineGrassWind.ToString("F2", inv),
                "EngineCameraShake=" + EngineCameraShake
            };
            File.WriteAllLines(path, lines);
        }
        catch (Exception ex) { Debug.LogWarning("[Luz] Erro ao salvar config: " + ex.Message); }
    }

    public void Load(string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            var inv = CultureInfo.InvariantCulture;
            int loadedSchema = 1;
            foreach (string raw in File.ReadAllLines(path))
            {
                int eq = raw.IndexOf('=');
                if (eq <= 0) continue;
                string k = raw.Substring(0, eq).Trim();
                string v = raw.Substring(eq + 1).Trim();
                bool b; int i; float f;
                switch (k)
                {
                    case "VisualEnabled": if (bool.TryParse(v, out b)) VisualEnabled = b; break;
                    case "DisableVSync": if (bool.TryParse(v, out b)) DisableVSync = b; break;
                    case "EnableLithiumPatches": if (bool.TryParse(v, out b)) EnableLithiumPatches = b; break;
                    case "EnableAo": if (bool.TryParse(v, out b)) EnableAo = b; break;
                    case "AoMode": if (int.TryParse(v, out i)) AoMode = Mathf.Clamp(i, 0, 4); break;
                    case "AoIntensity": if (float.TryParse(v, NumberStyles.Float, inv, out f)) AoIntensity = f; break;
                    case "AoRadius": if (float.TryParse(v, NumberStyles.Float, inv, out f)) AoRadius = f; break;
                    case "GiBounce": if (float.TryParse(v, NumberStyles.Float, inv, out f)) GiBounce = f; break;
                    case "RayMarchSteps": if (int.TryParse(v, out i)) RayMarchSteps = Mathf.Clamp(i, 4, 20); break;
                    case "SunIntensity": if (float.TryParse(v, NumberStyles.Float, inv, out f)) SunIntensity = f; break;
                    case "SunTempKelvin": if (float.TryParse(v, NumberStyles.Float, inv, out f)) SunTempKelvin = f; break;
                    case "DynamicSun": if (bool.TryParse(v, out b)) DynamicSun = b; break;
                    case "SunSpeed": if (float.TryParse(v, NumberStyles.Float, inv, out f)) SunSpeed = f; break;
                    case "SunPitch": if (float.TryParse(v, NumberStyles.Float, inv, out f)) SunPitch = f; break;
                    case "DayNightCycle": if (bool.TryParse(v, out b)) DayNightCycle = b; break;
                    case "TimeOfDay": if (float.TryParse(v, NumberStyles.Float, inv, out f)) TimeOfDay = Mathf.Repeat(f, 24f); break;
                    case "HoldTimeOfDay": if (bool.TryParse(v, out b)) HoldTimeOfDay = b; break;
                    case "DayDurationMinutes": if (float.TryParse(v, NumberStyles.Float, inv, out f)) DayDurationMinutes = Mathf.Clamp(f, 0.5f, 60f); break;
                    case "EnableGodRays": if (bool.TryParse(v, out b)) EnableGodRays = b; break;
                    case "GodRays": if (float.TryParse(v, NumberStyles.Float, inv, out f)) GodRays = f; break;
                    case "EnableAtmos": if (bool.TryParse(v, out b)) EnableAtmos = b; break;
                    case "AtmosScatter": if (float.TryParse(v, NumberStyles.Float, inv, out f)) AtmosScatter = f; break;
                    case "EnableContactShadows": if (bool.TryParse(v, out b)) EnableContactShadows = b; break;
                    case "ContactShadows": if (float.TryParse(v, NumberStyles.Float, inv, out f)) ContactShadows = f; break;
                    case "ShadowStrength": if (float.TryParse(v, NumberStyles.Float, inv, out f)) ShadowStrength = f; break;
                    case "ShadowDistance": if (float.TryParse(v, NumberStyles.Float, inv, out f)) ShadowDistance = f; break;
                    case "ShadowCascades": if (int.TryParse(v, out i)) ShadowCascades = i == 2 ? 2 : 4; break;
                    case "ShadowRes": if (int.TryParse(v, out i)) ShadowRes = Mathf.Clamp(i, 0, 3); break;
                    case "EnableSsr": if (bool.TryParse(v, out b)) EnableSsr = b; break;
                    case "SsrIntensity": if (float.TryParse(v, NumberStyles.Float, inv, out f)) SsrIntensity = f; break;
                    case "EnableFresnel": if (bool.TryParse(v, out b)) EnableFresnel = b; break;
                    case "FresnelStrength": if (float.TryParse(v, NumberStyles.Float, inv, out f)) FresnelStrength = f; break;
                    case "EnableSss": if (bool.TryParse(v, out b)) EnableSss = b; break;
                    case "SssStrength": if (float.TryParse(v, NumberStyles.Float, inv, out f)) SssStrength = f; break;
                    case "EnableTriplanar": if (bool.TryParse(v, out b)) EnableTriplanar = b; break;
                    case "TriplanarStrength": if (float.TryParse(v, NumberStyles.Float, inv, out f)) TriplanarStrength = f; break;
                    case "TonemapMode": if (int.TryParse(v, out i)) TonemapMode = Mathf.Clamp(i, 0, 3); break;
                    case "Exposure": if (float.TryParse(v, NumberStyles.Float, inv, out f)) Exposure = f; break;
                    case "Contrast": if (float.TryParse(v, NumberStyles.Float, inv, out f)) Contrast = f; break;
                    case "Saturation": if (float.TryParse(v, NumberStyles.Float, inv, out f)) Saturation = f; break;
                    case "EnableBloom": if (bool.TryParse(v, out b)) EnableBloom = b; break;
                    case "BloomIntensity": if (float.TryParse(v, NumberStyles.Float, inv, out f)) BloomIntensity = f; break;
                    case "BloomThreshold": if (float.TryParse(v, NumberStyles.Float, inv, out f)) BloomThreshold = f; break;
                    case "EnableDof": if (bool.TryParse(v, out b)) EnableDof = b; break;
                    case "DofIntensity": if (float.TryParse(v, NumberStyles.Float, inv, out f)) DofIntensity = f; break;
                    case "DofFocusDist": if (float.TryParse(v, NumberStyles.Float, inv, out f)) DofFocusDist = f; break;
                    case "EnableChromaticAb": if (bool.TryParse(v, out b)) EnableChromaticAb = b; break;
                    case "ChromaticAb": if (float.TryParse(v, NumberStyles.Float, inv, out f)) ChromaticAb = f; break;
                    case "EnableSharpen": if (bool.TryParse(v, out b)) EnableSharpen = b; break;
                    case "RenderResolution": if (int.TryParse(v,out i)) RenderResolution = Mathf.Clamp(i,0,3); break;
                    case "TextureUpscaleMode": if (int.TryParse(v,out i)) TextureUpscaleMode = Mathf.Clamp(i,0,3); break;
                    case "TextureVramBudgetMB": if (int.TryParse(v,out i)) TextureVramBudgetMB = Mathf.Clamp(i,32,512); break;
                    case "NeuralRenderMode": if (int.TryParse(v, out i)) NeuralRenderMode = Mathf.Clamp(i, 0, 3); break;
                    case "NeuralStrength": if (float.TryParse(v, NumberStyles.Float, inv, out f) && !float.IsNaN(f)) NeuralStrength = Mathf.Clamp(f, 0, 1.5f); break;
                    case "NeuralAntiAlias": if (float.TryParse(v, NumberStyles.Float, inv, out f) && !float.IsNaN(f)) NeuralAntiAlias = Mathf.Clamp(f, 0, 1f); break;
                    case "Sharpen": if (float.TryParse(v, NumberStyles.Float, inv, out f)) Sharpen = f; break;
                    case "GlassStyle": if (int.TryParse(v, out i)) GlassStyle = Mathf.Clamp(i, 0, 1); break;
                    case "GlassRefraction": if (float.TryParse(v, NumberStyles.Float, inv, out f)) GlassRefraction = Mathf.Clamp(f, 0.2f, 2.0f); break;
                    case "MenuLayout": if (int.TryParse(v, out i)) MenuLayout = Mathf.Clamp(i, 0, 2); break;
                    case "MenuFont": if (int.TryParse(v, out i)) MenuFont = Mathf.Clamp(i, 0, 4); break;
                    case "MenuFontSize": if (int.TryParse(v, out i)) MenuFontSize = Mathf.Clamp(i, 0, 2); break;
                    case "MenuAccent": if (int.TryParse(v, out i)) MenuAccent = Mathf.Clamp(i, 0, 6); break;
                    case "Ps5Icons": if (bool.TryParse(v, out b)) Ps5Icons = b; break;
                    case "DualSenseTriggers": if (bool.TryParse(v, out b)) DualSenseTriggers = b; break;
                    case "DualSenseRumble": if (float.TryParse(v, NumberStyles.Float, inv, out f)) DualSenseRumble = f; break;
                    case "DualSenseLed": if (bool.TryParse(v, out b)) DualSenseLed = b; break;
                    case "DuoDirection": if (bool.TryParse(v, out b)) DuoDirection = b; break;
                    case "DuoAura": if (bool.TryParse(v, out b)) DuoAura = b; break;
                    case "DuoSpecial": if (bool.TryParse(v, out b)) DuoSpecial = b; break;
                    case "DuoOnline": if (bool.TryParse(v, out b)) DuoOnline = b; break;
                    case "DuoShareSkin": if (bool.TryParse(v, out b)) DuoShareSkin = b; break;
                    case "DuoSynergyAlert": if (bool.TryParse(v, out b)) DuoSynergyAlert = b; break;
                    case "HudScale": if (float.TryParse(v, NumberStyles.Float, inv, out f)) HudScale = Mathf.Clamp(f, 0.6f, 1.8f); break;
                    case "HudOpacity": if (float.TryParse(v, NumberStyles.Float, inv, out f)) HudOpacity = Mathf.Clamp(f, 0.2f, 1.0f); break;
                    case "LowAuraThreshold": if (int.TryParse(v, out i)) LowAuraThreshold = Mathf.Clamp(i, 10, 50); break;
                    case "HudShowDistance": if (bool.TryParse(v, out b)) HudShowDistance = b; break;
                    case "HudCompactMode": if (bool.TryParse(v, out b)) HudCompactMode = b; break;
                    case "HudReduceMotion": if (bool.TryParse(v, out b)) HudReduceMotion = b; break;
                    case "PingKey": try { PingKey = (KeyCode)Enum.Parse(typeof(KeyCode), v, true); } catch { } break;
                    case "PingConfirmKey": try { PingConfirmKey = (KeyCode)Enum.Parse(typeof(KeyCode), v, true); } catch { } break;
                    case "PingControllerButton": if (int.TryParse(v, out i)) PingControllerButton = Mathf.Clamp(i, 0, 3); break;
                    case "PingMuted": if (bool.TryParse(v, out b)) PingMuted = b; break;
                    case "SkinEnabled": if (bool.TryParse(v, out b)) SkinEnabled = b; break;
                    case "ActiveSkin": ActiveSkin = v; break;
                    case "SkinHideWeapon": if (bool.TryParse(v, out b)) SkinHideWeapon = b; break;
                    case "SkinHideModWeapon": if (bool.TryParse(v, out b)) SkinHideModWeapon = b; break;
                    case "SkinPerCharacter": if (bool.TryParse(v, out b)) SkinPerCharacter = b; break;
                    case "SkinFilter": SkinFilter = string.IsNullOrEmpty(v) ? "All" : v; break;
                    case "SkinBindings": SkinBindings = v; break;
                    case "SkinRandomPerMatch": if (bool.TryParse(v, out b)) SkinRandomPerMatch = b; break;
                    case "RandomizerEnabled": if (bool.TryParse(v, out b)) RandomizerEnabled = b; break;
                    case "RandomizerMode": if (int.TryParse(v, out i)) RandomizerMode = Mathf.Clamp(i, 0, 1); break;
                    case "RandomizerMinSec": if (float.TryParse(v, NumberStyles.Float, inv, out f)) RandomizerMinSec = Mathf.Clamp(f, 5f, 120f); break;
                    case "RandomizerMaxSec": if (float.TryParse(v, NumberStyles.Float, inv, out f)) RandomizerMaxSec = Mathf.Clamp(f, 10f, 180f); break;
                    case "RandomizerIncludeOriginal": if (bool.TryParse(v, out b)) RandomizerIncludeOriginal = b; break;
                    case "RandomizerIncludePlayableChars": if (bool.TryParse(v, out b)) RandomizerIncludePlayableChars = b; break;
                    case "RandomizerNoRepeat": if (bool.TryParse(v, out b)) RandomizerNoRepeat = b; break;
                    case "RandomizerFadeSec": if (float.TryParse(v, NumberStyles.Float, inv, out f)) RandomizerFadeSec = Mathf.Clamp(f, 0.0f, 1.5f); break;
                    case "RandomizerShowTimer": if (bool.TryParse(v, out b)) RandomizerShowTimer = b; break;
                    case "RandomizerThemeFilter": if (int.TryParse(v, out i)) RandomizerThemeFilter = Mathf.Clamp(i, 0, 3); break;
                    case "RandomizerUseChallengeSeed": if (bool.TryParse(v, out b)) RandomizerUseChallengeSeed = b; break;
                    case "RandomizerChallengeCode": RandomizerChallengeCode = v; break;
                    case "AuraTransformEnabled": if (bool.TryParse(v, out b)) AuraTransformEnabled = b; break;
                    case "AuraTransformIntensity": if (float.TryParse(v, NumberStyles.Float, inv, out f)) AuraTransformIntensity = Mathf.Clamp(f, 0.0f, 2.0f); break;
                    case "PhotoModeKey": try { PhotoModeKey = (KeyCode)Enum.Parse(typeof(KeyCode), v, true); } catch { } break;
                    // Nome novo de proposito: o antigo ficou gravado como False por padrao.
                    case "PhotoReplay5s": if (bool.TryParse(v, out b)) PhotoReplayBufferEnabled = b; break;
                    case "DodgeTrailEnabled": if (bool.TryParse(v, out b)) DodgeTrailEnabled = b; break;
                    case "DodgeTrailIntensity": if (float.TryParse(v, NumberStyles.Float, inv, out f)) DodgeTrailIntensity = Mathf.Clamp(f, 0.1f, 1.0f); break;
                    case "DodgeTrailDuration": if (float.TryParse(v, NumberStyles.Float, inv, out f)) DodgeTrailDuration = Mathf.Clamp(f, 0.15f, 0.80f); break;
                    case "DodgeTrailGhosts": if (int.TryParse(v, out i)) DodgeTrailGhosts = i <= 2 ? 2 : 3; break;
                    case "ConfigSchemaVersion": if (int.TryParse(v, out i)) loadedSchema = i; break;
                    case "AllowInsertShortcut": if (bool.TryParse(v, out b)) AllowInsertShortcut = b; break;
                    case "MenuToggleKey": try { MenuToggleKey = (KeyCode)Enum.Parse(typeof(KeyCode), v, true); } catch { } break;
                    case "AutoRealPauseSolo": if (bool.TryParse(v, out b)) AutoRealPauseSolo = b; break;
                    case "ShowGrimmHpNumbers": if (bool.TryParse(v, out b)) ShowGrimmHpNumbers = b; break;
                    case "ShowFloatingDamage": if (bool.TryParse(v, out b)) ShowFloatingDamage = b; break;
                    case "ActiveAccessories": ActiveAccessories = v; break;
                    case "EngineCustomEnabled": if (bool.TryParse(v, out b)) EngineCustomEnabled = b; break;
                    case "EnginePreset": if (int.TryParse(v, out i)) EnginePreset = Mathf.Clamp(i, 0, 3); break;
                    case "EngineFov": if (float.TryParse(v, NumberStyles.Float, inv, out f)) EngineFov = Mathf.Clamp(f, 38f, 95f); break;
                    case "EngineFarClip": if (float.TryParse(v, NumberStyles.Float, inv, out f)) EngineFarClip = Mathf.Clamp(f, 180f, 2500f); break;
                    case "EngineLodBias": if (float.TryParse(v, NumberStyles.Float, inv, out f)) EngineLodBias = Mathf.Clamp(f, 0.3f, 4.0f); break;
                    case "EngineMaxLod": if (int.TryParse(v, out i)) EngineMaxLod = Mathf.Clamp(i, 0, 2); break;
                    case "EngineTextureLimit": if (int.TryParse(v, out i)) EngineTextureLimit = Mathf.Clamp(i, 0, 2); break;
                    case "EngineAnisoMode": if (int.TryParse(v, out i)) EngineAnisoMode = Mathf.Clamp(i, 0, 2); break;
                    case "EngineMsaa": if (int.TryParse(v, out i)) EngineMsaa = (i >= 8 ? 8 : (i >= 4 ? 4 : (i >= 2 ? 2 : 0))); break;
                    case "EnginePixelLights": if (int.TryParse(v, out i)) EnginePixelLights = Mathf.Clamp(i, 0, 8); break;
                    case "EngineBlendWeights": if (int.TryParse(v, out i)) EngineBlendWeights = (i >= 4 ? 4 : (i >= 2 ? 2 : 1)); break;
                    case "EngineSoftVegetation": if (bool.TryParse(v, out b)) EngineSoftVegetation = b; break;
                    case "EngineTreeDistance": if (float.TryParse(v, NumberStyles.Float, inv, out f)) EngineTreeDistance = Mathf.Clamp(f, 250f, 3500f); break;
                    case "EngineDetailDistance": if (float.TryParse(v, NumberStyles.Float, inv, out f)) EngineDetailDistance = Mathf.Clamp(f, 0f, 220f); break;
                    case "EngineGrassWind": if (float.TryParse(v, NumberStyles.Float, inv, out f)) EngineGrassWind = Mathf.Clamp(f, 0f, 2.0f); break;
                    case "EngineCameraShake": if (bool.TryParse(v, out b)) EngineCameraShake = b; break;
                }
            }
            if (loadedSchema < 2)
            {
                AllowInsertShortcut = true;
                ConfigSchemaVersion = 2;
            }
            else
            {
                ConfigSchemaVersion = loadedSchema;
            }
        }
        catch (Exception ex) { Debug.LogWarning("[Luz] Erro ao ler config: " + ex.Message); }
    }
}
