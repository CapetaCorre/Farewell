using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

public static class FarewellPlugin
{
    static Farewell instance;

    public static void Start()
    {
        if (instance) return;
        var root = new GameObject("Farewell");
        UnityEngine.Object.DontDestroyOnLoad(root);
        instance = root.AddComponent<Farewell>();
    }

    public static void Stop()
    {
        if (!instance) return;
        instance.enabled = false;
        UnityEngine.Object.Destroy(instance.gameObject);
        instance = null;
    }
}

public sealed class Farewell : MonoBehaviour
{
    public const string BuildId = "v2.1.1";

    public static Farewell ActiveInstance { get; private set; }
    public static bool IsGraphicsModuleActive { get { return s_graphicsEnabled; } }

    static bool s_skinsEnabled = true;
    static bool s_graphicsEnabled = true;
    static bool s_coopEnabled = true;
    static bool s_soloEnabled = true;

    internal LuzConfig Config { get { return cfg; } }
    internal string ConfigPath { get { return configPath; } }
    internal SkinManager Skins { get { return skins; } }
    internal FarewellExtras Extras { get { return extras; } }
    internal Duo DuoMgr { get { return duo; } }
    internal DuoPing PingMgr { get { return ping; } }
    internal DuoSkinSync SkinSyncMgr { get { return skinSync; } }
    internal Icons IconsMgr { get { return icons; } }
    internal PlayerCharacter LocalPlayer { get { return local; } }
    // Os menus chamam isto a cada passo do controle ou do mouse; gravar o arquivo inteiro em cada um
    // engasgava ao segurar a seta. Grava uma vez, pouco depois da ultima mudanca.
    internal void SaveConfigSafe() { configSaveAt = Time.realtimeSinceStartup + 0.7f; }
    void FlushConfig()
    {
        if (configSaveAt < 0f) return;
        configSaveAt = -1f;
        if (!string.IsNullOrEmpty(configPath)) cfg.Save(configPath);
    }
    float configSaveAt = -1f;

    // Depois de carregar um perfil: o gerenciador de skins tem copia propria destas escolhas.
    internal void ApplySkinConfig()
    {
        skins.LoadPerCharacterBindings(cfg.SkinBindings);
        skins.HideOriginalWeapon = cfg.SkinHideWeapon;
        skins.UsePerCharacterSelection = cfg.SkinPerCharacter;
        if (!cfg.SkinEnabled) skins.Restore();
        else skins.ForceReload();
    }
    internal void NotifyPublic(string message) { Notify(message); }
    internal void SetVisualEnabledFromNative(bool on)
    {
        cfg.VisualEnabled = on;
        if (!on) visual.Restore();
        next = 0;
        Notify(on ? "Shaders Farewell: ON" : "Shaders Farewell: OFF");
    }
    internal void StepEnginePreset(int dir)
    {
        int nextPreset = (cfg.EnginePreset + 4 + dir) % 4;
        if (nextPreset == 0) engineGfx.RestoreOriginalGraphics(cfg, cameraInGame);
        else EngineGraphics.ApplyPresetToConfig(cfg, nextPreset);
    }
    internal void ReloadShaderFromNative()
    {
        if (!cfg.VisualEnabled) { Notify("Ative os Shaders Farewell primeiro"); return; }
        bool ok = visual.ReloadShader();
        Notify(ok ? "Shader HLSL recarregado" : "Erro ao compilar HLSL");
    }
    internal void RestoreOriginalGraphicsFromNative()
    {
        cfg.VisualEnabled = false;
        visual.Restore();
        engineGfx.RestoreOriginalGraphics(cfg, cameraInGame);
        Notify("Gráficos originais restaurados");
    }

    readonly LuzConfig cfg = new LuzConfig();
    readonly LuzMenu menu = new LuzMenu();
    readonly Visual visual = new Visual();
    readonly Icons icons = new Icons();
    readonly Duo duo = new Duo();
    readonly DuoPing ping = new DuoPing();
    readonly DuoSkinSync skinSync = new DuoSkinSync();
    readonly DualSenseManager dualSense = new DualSenseManager();
    readonly SkinManager skins = new SkinManager();
    readonly SkinManager[] remoteSkins = new SkinManager[3];
    readonly LuzConfig[] remoteSkinCfgs = new LuzConfig[3];
    readonly SkinRandomizer randomizer = new SkinRandomizer();
    readonly SkinThemesManager themes = new SkinThemesManager();
    readonly PhotoReplayManager photo = new PhotoReplayManager();
    readonly EngineGraphics engineGfx = new EngineGraphics();
    readonly FarewellExtras extras = new FarewellExtras();
    readonly BoneAccessoriesManager accessories = new BoneAccessoriesManager();
    readonly VasGuard vasGuard = new VasGuard();
    readonly PhotonModSync photonModSync = new PhotonModSync();
    Harmony m_harmony;
    int lastRandomSkinPlayerId;
    int lastIconScene = int.MinValue;
    int appliedVSync = -1;
    int oldVSync;
    int oldTargetFps;
    bool vsyncBackedUp;

    bool preview;
    float next, noticeUntil;
    string notice;
    Camera cameraInGame;
    PlayerCharacter local;
    readonly System.Diagnostics.Stopwatch clock = new System.Diagnostics.Stopwatch();
    readonly List<double> times = new List<double>();
    float recordingUntil, nextFrame, nextBenchVasSample;
    int benchGc0, benchGc1, benchGc2;
    float benchPeakVas, benchMinFreeBlock;
    int frame;
    string directory;
    string configPath;
    string mode;
    bool measuring;
    int lastMenuSceneHash = int.MinValue;
    Type lastMenuStateType;
    readonly FarewellInputLock overlayInput = new FarewellInputLock();
    bool nativeUiOpen;

    void Awake()
    {
        ActiveInstance = this;
        directory = Path.Combine(Application.dataPath, "Farewell");
        configPath = Path.Combine(Application.dataPath, "Farewell_Config.ini");
        cfg.Load(configPath);
        if (DuplaLocal.LightGraphics) cfg.VisualEnabled = false;
        skins.Initialize(directory);
        randomizer.Initialize(directory);
        randomizer.OnRollNotice = msg => Notify(msg);
        randomizer.ThemeFilter = cfg.RandomizerThemeFilter;
        randomizer.UseChallengeSeed = cfg.RandomizerUseChallengeSeed;
        if (!string.IsNullOrEmpty(cfg.RandomizerChallengeCode))
            randomizer.SetChallengeSeedOrCode(cfg.RandomizerChallengeCode, false);
        themes.Initialize(directory);
        themes.SyncWithCatalog(skins);
        themes.AuraTransformMasterEnabled = cfg.AuraTransformEnabled;
        themes.AuraTransformIntensity = cfg.AuraTransformIntensity;
        skins.LoadPerCharacterBindings(cfg.SkinBindings);
        skins.HideOriginalWeapon = cfg.SkinHideWeapon;
        skins.HideModWeapon = cfg.SkinHideModWeapon;
        skins.UsePerCharacterSelection = cfg.SkinPerCharacter;
        skins.FilterCharacter = cfg.SkinFilter;
        accessories.Initialize(directory, cfg.ActiveAccessories);
        photo.Initialize(directory);
        photo.OnSetTimeOfDay = h =>
        {
            cfg.SetTimeOfDay(h);
            if (cfg.VisualEnabled && local && cameraInGame)
                visual.Apply(cameraInGame, GameBridge.GetAllPlayers(), cfg);
        };
        photo.OnToggleShaders = () =>
        {
            if (!s_graphicsEnabled) return;
            cfg.VisualEnabled = !cfg.VisualEnabled;
            if (!cfg.VisualEnabled) visual.Restore();
            photo.ShadersOn = cfg.VisualEnabled;
            next = 0;
        };
        photo.OnToggleSkinCompare = () =>
        {
            cfg.SkinEnabled = !cfg.SkinEnabled;
            if (local)
            {
                if (!cfg.SkinEnabled) skins.Restore();
                else { skins.ForceReload(); skins.Apply(local, cfg); }
            }
        };
        duo.OnSynergyReady = () =>
        {
            dualSense.Pulse(0.15f, 0.70f, 0.14f);
            Notify("★ DUPLA PRONTA ★");
        };
        ping.OnPulse = (l, r, d) => dualSense.Pulse(l, r, d);
        ping.OnNotice = msg => Notify(msg);
        SyncDuoConfig();
        if (cfg.DuoOnline)
        {
            duo.ToggleSharing();
            ping.SetSharing(true);
            skinSync.SetSharing(cfg.DuoShareSkin);
        }

        Debug.Log("[Luz] " + BuildId + " ativo " + Screen.width + "x" + Screen.height + " " + SystemInfo.graphicsDeviceVersion);
        SyncModuleStatesFromLoader();
        if (s_graphicsEnabled && cfg.VisualEnabled) ShaderBridge.Prewarm(Visual.HlslPath);
        FarewellLoaderBridge.TryRegisterModuleListener(OnModuleToggled);
        NativeModConfigPanels.RegisterAll();
        TryApplyHarmonyPatches();
        if (s_coopEnabled && cfg.Ps5Icons)
        {
            icons.Scan();
            lastIconScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetHashCode();
        }
        Notify("Farewell " + BuildId + " integrado em ESC / Opções");
    }

    void SyncModuleStatesFromLoader()
    {
        s_skinsEnabled = FarewellLoaderBridge.IsModuleEnabled("farewell.skins");
        s_graphicsEnabled = FarewellLoaderBridge.IsModuleEnabled("farewell.graphics");
        s_coopEnabled = FarewellLoaderBridge.IsModuleEnabled("farewell.coop");
        s_soloEnabled = FarewellLoaderBridge.IsModuleEnabled("farewell.solo");
    }

    void OnModuleToggled(string moduleId, bool enabled)
    {
        if (string.Equals(moduleId, "farewell.skins", StringComparison.OrdinalIgnoreCase))
        {
            s_skinsEnabled = enabled;
            if (!enabled)
            {
                menu.Open = false;
                overlayInput.Release();
                if (photo.IsPhotoModeActive) photo.Dispose();
                randomizer.StopAndRestoreChaos();
                skins.Restore();
                RestoreAllRemoteSkins();
                accessories.Dispose();
            }
        }
        else if (string.Equals(moduleId, "farewell.graphics", StringComparison.OrdinalIgnoreCase))
        {
            s_graphicsEnabled = enabled;
            if (!enabled)
            {
                visual.Restore();
                engineGfx.RestoreOriginalGraphics(null, cameraInGame);
                LithiumPatches.Enabled = false;
            }
            else
            {
                LithiumPatches.Enabled = cfg.EnableLithiumPatches;
            }
        }
        else if (string.Equals(moduleId, "farewell.coop", StringComparison.OrdinalIgnoreCase))
        {
            s_coopEnabled = enabled;
            if (!enabled)
            {
                icons.Restore();
                duo.Clear();
                ping.Clear();
                RestoreAllRemoteSkins();
                dualSense.Dispose();
            }
        }
        else if (string.Equals(moduleId, "farewell.solo", StringComparison.OrdinalIgnoreCase))
        {
            s_soloEnabled = enabled;
            if (!enabled)
                extras.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void TryApplyHarmonyPatches()
    {
        try
        {
            if (m_harmony == null)
                m_harmony = new Harmony("farewell.core.runtime");
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Luz] Harmony indisponivel: " + ex);
            return;
        }
        GrimmLab.LuzBehaviourNotify = Notify;
        LithiumPatches.Enabled = s_graphicsEnabled && cfg.EnableLithiumPatches;
        // Cada grupo por si: antes, o primeiro que falhasse deixava todos os seguintes sem aplicar.
        ApplyPatchGroup("menu e controles", InputGatePatches.Apply);
        ApplyPatchGroup("menu de graficos", NativeGraphicsMenu.Apply);
        ApplyPatchGroup("melhorias", UpgradeGuard.Apply);
        ApplyPatchGroup("horda solo", HordaSolo.Apply);
        ApplyPatchGroup("dupla local", DuplaLocal.Apply);
        ApplyPatchGroup("laboratorio Grimm", GrimmLab.Apply);
        ApplyPatchGroup("missoes", Missoes.Apply);
        ApplyPatchGroup("primeira pessoa", FirstPerson.Apply);
        ApplyPatchGroup("desempenho", LithiumPatches.Apply);
    }

    delegate void PatchGroup(Harmony harmony);

    [MethodImpl(MethodImplOptions.NoInlining)]
    void ApplyPatchGroup(string name, PatchGroup apply)
    {
        try { apply(m_harmony); }
        catch (Exception ex) { Debug.LogWarning("[Luz] Falha ao aplicar patches (" + name + "): " + ex); }
    }

    // Um modulo com erro nao pode derrubar os que vem depois dele no quadro, nem encher o log (cada erro
    // gravado com a pilha inteira, 60 vezes por segundo, por si so ja travava o jogo).
    sealed class Fault { public int Count; public float NextLog; }
    readonly Dictionary<string, Fault> faults = new Dictionary<string, Fault>();

    void Report(string module, Exception ex)
    {
        Fault f;
        if (!faults.TryGetValue(module, out f)) faults[module] = f = new Fault();
        f.Count++;
        float now = Time.realtimeSinceStartup;
        if (now < f.NextLog) return;
        f.NextLog = now + (f.Count < 4 ? 2f : 60f);
        Debug.LogWarning("[Farewell] Erro em " + module + " (" + f.Count + "x). O resto do mod continua. " + ex);
    }

    void Notify(string message)
    {
        notice = message;
        noticeUntil = Time.realtimeSinceStartup + 2.5f;
    }

    void SyncDuoConfig()
    {
        duo.direction = cfg.DuoDirection;
        duo.aura = cfg.DuoAura;
        duo.special = cfg.DuoSpecial;
        duo.synergyAlert = cfg.DuoSynergyAlert;
        duo.scale = cfg.HudScale;
        duo.opacity = cfg.HudOpacity;
        duo.lowAuraThreshold = cfg.LowAuraThreshold;
        duo.showDistance = cfg.HudShowDistance;
        duo.compactMode = cfg.HudCompactMode;
        duo.reduceMotion = cfg.HudReduceMotion;
        duo.menuOpen = menu.Open || photo.IsPhotoModeActive;
        ping.Muted = cfg.PingMuted;
        ping.Scale = cfg.HudScale;
        ping.Opacity = cfg.HudOpacity;
        ping.MenuOrPhotoOpen = menu.Open || photo.IsPhotoModeActive || nativeUiOpen;
        photo.ToggleKey = cfg.PhotoModeKey;
        photo.ReplayBufferEnabled = cfg.PhotoReplayBufferEnabled;
        photo.ShadersOn = s_graphicsEnabled && cfg.VisualEnabled;
        photo.DodgeTrailEnabled = cfg.DodgeTrailEnabled;
        photo.DodgeTrailIntensity = cfg.DodgeTrailIntensity;
        photo.DodgeTrailDuration = cfg.DodgeTrailDuration;
    }

    void OnApplicationFocus(bool focused) { ShaderBridge.InvalidateNativePointers(); }

    void OnApplicationQuit()
    {
        FlushConfig();
        ShaderBridge.StopPrewarm();
        DuplaLocal.Shutdown();
    }

    void Update()
    {
        try { UpdateCore(); }
        catch (Exception ex) { Report("Update", ex); }
        finally { SyncMenuInputLock(); }
    }

    void LateUpdate()
    {
        if (configSaveAt >= 0f && Time.realtimeSinceStartup >= configSaveAt) FlushConfig();
        try { LateUpdateCore(); }
        catch (Exception ex) { Report("LateUpdate", ex); }
        finally { SyncMenuInputLock(); }
    }

    void UpdateCore()
    {
        if (s_coopEnabled)
        {
            try
            {
                dualSense.Update();
                dualSense.UpdateGameplay(local, cfg);
            }
            catch (Exception ex) { Report("DualSense", ex); }
        }
        if (s_graphicsEnabled && cfg.VisualEnabled)
        {
            try { visual.TickSun(cfg); }
            catch (Exception ex) { Report("luz do dia", ex); }
        }
        try { HordaSolo.Tick(s_soloEnabled); }
        catch (Exception ex) { Report("horda solo", ex); }
        try { DuplaLocal.Tick(s_coopEnabled); }
        catch (Exception ex) { Report("dupla local", ex); }
        try { GrimmLab.Tick(s_soloEnabled, menu.Open || photo.IsPhotoModeActive); }
        catch (Exception ex) { Report("laboratorio Grimm", ex); }
        try { Missoes.Tick(s_soloEnabled); }
        catch (Exception ex) { Report("missoes", ex); }
        try { FirstPerson.Tick(!s_soloEnabled || photo.IsPhotoModeActive); }
        catch (Exception ex) { Report("primeira pessoa", ex); }

        ApplicationManager app = ApplicationManager.Instance;
        GameState curState = app != null ? app.State : null;
        Type curStateType = curState != null ? curState.GetType() : null;
        int activeScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetHashCode();

        // Fecha o menu Insert automaticamente ao trocar de cena ou entrar em telas de load / selecao de personagem
        bool isTransitionOrLobby = (curState is GameState_Load) || (curState is GameState_CreateMatch) || (curState is GameState_LevelIntro);
        if (activeScene != lastMenuSceneHash || curStateType != lastMenuStateType)
        {
            lastMenuSceneHash = activeScene;
            lastMenuStateType = curStateType;
            if (menu.Open && !(curState is GameState_Main))
            {
                menu.Open = false;
                menu.ReleaseMirror();
                overlayInput.Release();
            }
        }
        if (menu.Open && isTransitionOrLobby)
        {
            menu.Open = false;
            menu.ReleaseMirror();
            overlayInput.Release();
        }

        nativeUiOpen = NativeModConfigPanels.IsAnyNativeUiOpen();
        if (s_skinsEnabled && cfg.AllowInsertShortcut && Input.GetKeyDown(cfg.MenuToggleKey) && !photo.IsPhotoModeActive
            && (menu.Open || !nativeUiOpen))
        {
            if (isTransitionOrLobby)
                Notify("Inicie a partida para abrir o painel " + cfg.MenuToggleKey);
            else
                menu.Open = !menu.Open;
        }
        if (menu.Open && Input.GetKeyDown(KeyCode.Escape))
            menu.Open = false;

        if (s_skinsEnabled)
        {
            try { photo.HandleInput(local, cameraInGame, skins, menu.Open || nativeUiOpen); }
            catch (Exception ex) { Report("modo foto", ex); }
        }
        SyncMenuInputLock();
        ping.MenuOrPhotoOpen = menu.Open || photo.IsPhotoModeActive || nativeUiOpen;
        if (s_coopEnabled)
        {
            try { ping.UpdateInput(cameraInGame, local, cfg.PingKey, cfg.PingConfirmKey, cfg.PingControllerButton); }
            catch (Exception ex) { Report("marcadores", ex); }
        }

        if (photo.IsPhotoModeActive) return;

        if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) ||
            Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) return;

        if (!nativeUiOpen)
        {
            if (s_graphicsEnabled && Input.GetKeyDown(KeyCode.F4))
            {
                cfg.VisualEnabled = !cfg.VisualEnabled;
                if (!cfg.VisualEnabled) visual.Restore();
                next = 0;
                Notify(cfg.VisualEnabled ? "Visual v3" : "Visual original");
            }
            if (s_coopEnabled && Input.GetKeyDown(KeyCode.F5))
            {
                cfg.Ps5Icons = !cfg.Ps5Icons;
                if (!cfg.Ps5Icons) icons.Restore();
                else lastIconScene = int.MinValue;
                next = 0;
                Notify(cfg.Ps5Icons ? "PlayStation 5" : "Ícones originais");
            }
            if (s_coopEnabled && Input.GetKeyDown(KeyCode.F6))
            {
                if (!preview)
                {
                    preview = true;
                    Notify("Prévia HUD (F6 alterna cenários)");
                }
                else
                {
                    duo.CyclePreviewScenario();
                }
            }
            if (s_graphicsEnabled && Input.GetKeyDown(KeyCode.F9) && cfg.VisualEnabled)
            {
                bool ok = visual.ReloadShader();
                Notify(ok ? "Shader HLSL recarregado" : "Erro ao compilar HLSL (mantido anterior)");
            }
            if (s_graphicsEnabled && Input.GetKeyDown(KeyCode.PageDown))
            {
                cfg.WeatherAuto = false;
                cfg.WeatherMode = (cfg.WeatherMode + 1) % 4;
                string[] wNames = { "Limpo", "Chuva Fraca", "Chuva Forte", "Tempestade" };
                Notify("Clima: " + wNames[cfg.WeatherMode] + " (Auto OFF)");
            }
            if (s_graphicsEnabled && Input.GetKeyDown(KeyCode.PageUp))
            {
                cfg.WeatherAuto = !cfg.WeatherAuto;
                Notify("Clima Aleatorio: " + (cfg.WeatherAuto ? "ON" : "OFF"));
            }
            if (s_coopEnabled && Input.GetKeyDown(KeyCode.F10) && cfg.Ps5Icons)
            {
                int count = icons.Export(Path.Combine(directory, "PS5"));
                Notify("Texturas exportadas " + count);
            }
            if (s_coopEnabled && Input.GetKeyDown(KeyCode.F1)) Notify("Direção " + (cfg.DuoDirection = duo.direction = !duo.direction));
            if (s_coopEnabled && Input.GetKeyDown(KeyCode.F2)) Notify("Aura " + (cfg.DuoAura = duo.aura = !duo.aura));
            if (s_coopEnabled && Input.GetKeyDown(KeyCode.F3)) Notify("Especial " + (cfg.DuoSpecial = duo.special = !duo.special));
            if (s_coopEnabled && Input.GetKeyDown(KeyCode.F11))
            {
                cfg.DuoOnline = duo.ToggleSharing();
                ping.SetSharing(cfg.DuoOnline);
                skinSync.SetSharing(cfg.DuoOnline && cfg.DuoShareSkin);
                if (!cfg.DuoOnline) RestoreAllRemoteSkins();
                Notify("Squad online " + cfg.DuoOnline);
            }
        }

        if (Input.GetKeyDown(KeyCode.F7) && local && frame == 0 && !measuring)
        {
            Directory.CreateDirectory(directory);
            mode = DateTime.Now.ToString("yyyyMMdd-HHmmss") + (cfg.VisualEnabled ? "-luz" : "-original");
            frame = 1;
            nextFrame = Time.realtimeSinceStartup;
            Debug.Log("[Luz] clip " + mode);
        }
        if (Input.GetKeyDown(KeyCode.F8) && local && !measuring && frame == 0)
        {
            Directory.CreateDirectory(directory);
            times.Clear();
            measuring = true;
            benchGc0 = GC.CollectionCount(0);
            benchGc1 = GC.CollectionCount(1);
            benchGc2 = GC.CollectionCount(2);
            VasGuard.VasSnapshot s0 = VasGuard.Sample();
            benchPeakVas = s0.UsedVirtualMB;
            benchMinFreeBlock = s0.LargestFreeBlockMB;
            nextBenchVasSample = Time.realtimeSinceStartup + 0.5f;
            clock.Reset();
            clock.Start();
            recordingUntil = Time.realtimeSinceStartup + 8;
            mode = cfg.VisualEnabled ? "luz" : "original";
            Notify("Benchmark F8 (8s) iniciado...");
        }
        if (frame > 0 && Time.realtimeSinceStartup >= nextFrame)
        {
            Application.CaptureScreenshot(Path.Combine(directory, mode + "-" + frame.ToString("000") + ".png"));
            nextFrame += 1f / 15;
            if (++frame > 45) frame = 0;
        }
        if (measuring)
        {
            double ms = clock.Elapsed.TotalMilliseconds;
            clock.Reset();
            clock.Start();
            if (ms > 0) times.Add(ms);
            float nowBench = Time.realtimeSinceStartup;
            if (nowBench >= nextBenchVasSample || nowBench >= recordingUntil)
            {
                nextBenchVasSample = nowBench + 0.5f;
                // Percorrer a memoria inteira no meio do teste derrubava o proprio 1% low que ele mede.
                VasGuard.VasSnapshot sv = nowBench >= recordingUntil ? VasGuard.Sample() : VasGuard.SampleUsage();
                if (sv.UsedVirtualMB > benchPeakVas) benchPeakVas = sv.UsedVirtualMB;
                if (sv.LargestFreeBlockMB > 0f && (benchMinFreeBlock <= 0f || sv.LargestFreeBlockMB < benchMinFreeBlock))
                    benchMinFreeBlock = sv.LargestFreeBlockMB;
            }
            if (nowBench >= recordingUntil)
            {
                measuring = false;
                if (times.Count > 0)
                {
                    times.Sort();
                    double total = 0;
                    for (int ti = 0; ti < times.Count; ti++) total += times[ti];
                    double avgMs = total / times.Count;
                    double avgFps = total > 0 ? (times.Count * 1000.0 / total) : 0.0;
                    double p95Ms = times[Math.Min(times.Count - 1, (int)(times.Count * 0.95))];
                    int worstCount = Math.Max(1, (int)Math.Ceiling(times.Count * 0.01));
                    double worstSum = 0;
                    for (int ti = times.Count - worstCount; ti < times.Count; ti++) worstSum += times[ti];
                    double onePctLowFps = worstSum > 0 ? (worstCount * 1000.0 / worstSum) : 0.0;
                    int dGc0 = GC.CollectionCount(0) - benchGc0;
                    int dGc1 = GC.CollectionCount(1) - benchGc1;
                    int dGc2 = GC.CollectionCount(2) - benchGc2;
                    System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
                    string summary = string.Format(inv,
                        "[Luz] {0} {1}x{2} frames={3} fps={4:F2} 1%low={5:F2} ms={6:F2} p95={7:F2} gc={8}/{9}/{10} peakVAS={11:F0}MB minFree={12:F0}MB shadows={13}/{14}/{15}",
                        mode, Screen.width, Screen.height, times.Count, avgFps, onePctLowFps, avgMs, p95Ms,
                        dGc0, dGc1, dGc2, benchPeakVas, benchMinFreeBlock,
                        QualitySettings.shadowDistance, QualitySettings.shadowCascades, QualitySettings.shadowResolution);
                    Debug.Log(summary);
                    try
                    {
                        string benchDir = Path.Combine(directory, "Benchmarks");
                        Directory.CreateDirectory(benchDir);
                        string csvPath = Path.Combine(benchDir, "benchmark_f8.csv");
                        if (!File.Exists(csvPath))
                            File.WriteAllText(csvPath, "timestamp,build,mode,width,height,frames,avg_fps,one_pct_low_fps,avg_ms,p95_ms,gc0,gc1,gc2,peak_vas_mb,min_free_block_mb,shadow_dist,shadow_cascades,shadow_res\n");
                        string row = string.Format(inv,
                            "{0},{1},{2},{3},{4},{5},{6:F2},{7:F2},{8:F2},{9:F2},{10},{11},{12},{13:F1},{14:F1},{15:F1},{16},{17}\n",
                            DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", inv), BuildId, mode, Screen.width, Screen.height,
                            times.Count, avgFps, onePctLowFps, avgMs, p95Ms, dGc0, dGc1, dGc2,
                            benchPeakVas, benchMinFreeBlock,
                            QualitySettings.shadowDistance, QualitySettings.shadowCascades, (int)QualitySettings.shadowResolution);
                        File.AppendAllText(csvPath, row);
                    }
                    catch (Exception ex) { Debug.LogWarning("[Luz] Falha ao gravar CSV F8: " + ex.Message); }
                    Notify(string.Format(inv, "F8: {0:F1} FPS | 1% {1:F1} | P95 {2:F1}ms | VAS {3:F0}MB", avgFps, onePctLowFps, p95Ms, benchPeakVas));
                }
                Application.CaptureScreenshot(Path.Combine(directory, mode + "-" + DateTime.Now.ToString("HHmmss") + ".png"));
            }
        }
    }

    void LateUpdateCore()
    {
        if (!vsyncBackedUp)
        {
            oldVSync = QualitySettings.vSyncCount;
            oldTargetFps = Application.targetFrameRate;
            vsyncBackedUp = true;
        }
        int wantVSync = (s_graphicsEnabled && cfg.DisableVSync) ? 0 : 1;
        if (wantVSync != appliedVSync)
        {
            appliedVSync = wantVSync;
            if (s_graphicsEnabled && cfg.DisableVSync)
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = -1;
            }
            else
            {
                QualitySettings.vSyncCount = oldVSync;
                Application.targetFrameRate = oldTargetFps;
            }
        }

        SyncDuoConfig();

        if (Time.realtimeSinceStartup >= next)
        {
            next = Time.realtimeSinceStartup + .25f;
            SlowTick();
        }
        if (s_coopEnabled && cfg.Ps5Icons)
        {
            try { icons.Refresh(); }
            catch (Exception ex) { Report("icones", ex); }
        }
        if (s_skinsEnabled)
        {
            try
            {
                themes.AuraTransformMasterEnabled = cfg.AuraTransformEnabled;
                themes.AuraTransformIntensity = cfg.AuraTransformIntensity;
                themes.Tick(cfg.SkinEnabled ? skins.AppliedSkin : "", local, false, false);
            }
            catch (Exception ex) { Report("temas", ex); }
            TickSkinManager(skins, "skin");
            for (int i = 0; i < remoteSkins.Length; i++) TickSkinManager(remoteSkins[i], "skin de parceiro");
            try { randomizer.TickChaosManagers(); }
            catch (Exception ex) { Report("sorteio", ex); }
            try { accessories.Tick(local, skins); }
            catch (Exception ex) { Report("acessorios", ex); }
        }
        if (s_graphicsEnabled)
        {
            try { engineGfx.Tick(cfg, cameraInGame, photo.IsPhotoModeActive); }
            catch (Exception ex) { Report("graficos", ex); }
        }
        if (s_soloEnabled)
        {
            try { extras.Tick(cfg, local, cameraInGame, photo.IsPhotoModeActive, menu.Open); }
            catch (Exception ex) { Report("extras solo", ex); }
        }
        if (s_skinsEnabled)
        {
            try { photo.LateTick(local, cameraInGame, skins); }
            catch (Exception ex) { Report("modo foto e replay", ex); }
        }
        SyncMenuInputLock();
        if (s_graphicsEnabled) visual.SetPhotoFilter(photo.IsPhotoModeActive ? photo.ActivePhotoFilter : 0, photo.ActiveAuraColor);
    }

    void TickSkinManager(SkinManager manager, string name)
    {
        if (manager == null) return;
        try { manager.Tick(); }
        catch (Exception ex) { Report(name, ex); }
    }

    VasGuard.TrimAction trimWarn, trimCritical;

    void TrimForMemory(bool critical)
    {
        SkinManager.TrimPrewarmCacheForMemoryPressure(cfg.ActiveSkin, critical ? 1 : 3);
        if (critical) visual.TrimTexturesForMemoryPressure();
        photo.TrimForMemoryPressure();
    }

    // Quatro vezes por segundo: acha o jogador e atualiza o que nao precisa de todo quadro.
    void SlowTick()
    {
        int activeScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetHashCode();
        if (s_coopEnabled && cfg.Ps5Icons && activeScene != lastIconScene)
        {
            lastIconScene = activeScene;
            try { icons.Scan(); }
            catch (Exception ex) { Report("icones", ex); }
        }
        if (trimWarn == null)
        {
            trimWarn = delegate { TrimForMemory(false); };
            trimCritical = delegate { TrimForMemory(true); };
        }
        try { vasGuard.Tick(Time.realtimeSinceStartup, trimWarn, trimCritical); }
        catch (Exception ex) { Report("memoria", ex); }
        LithiumPatches.Enabled = s_graphicsEnabled && cfg.EnableLithiumPatches;
        photonModSync.Update(s_coopEnabled && cfg.DuoOnline);
        var manager = GameBridge.GameManager;
        local = manager ? manager.LocalPlayer : null;
        cameraInGame = local && manager.PlayerCamera ? manager.PlayerCamera.Camera : null;
        if (!local || !cameraInGame)
        {
            lastRandomSkinPlayerId = 0;
            visual.Restore();
            RestoreAllRemoteSkins();
            randomizer.StopAndRestoreChaos();
            duo.Clear();
            ping.Clear();
            skinSync.ClearAllRemotes();
            return;
        }

        var players = GameBridge.GetAllPlayers();
        try
        {
            if (s_graphicsEnabled && cfg.VisualEnabled) visual.Apply(cameraInGame, players, cfg);
            else if (visual.IsActive) visual.Restore();
        }
        catch (Exception ex) { Report("visual", ex); }

        if (s_skinsEnabled)
        {
            try { SlowTickSkins(players); }
            catch (Exception ex) { Report("skins", ex); }
        }

        if (s_coopEnabled)
        {
            try
            {
                duo.Update(local, players, skins, skinSync);
                ping.SyncPartner(local, players);
                skinSync.SetSharing(cfg.DuoOnline && cfg.DuoShareSkin);
                skinSync.Update(local, players, cfg, skins);
            }
            catch (Exception ex) { Report("dupla", ex); }
        }

        for (int i = 0; i < remoteSkins.Length; i++)
        {
            try { SlowTickRemoteSkin(i); }
            catch (Exception ex) { Report("skin de parceiro", ex); }
        }
    }

    void SlowTickSkins(List<PlayerCharacter> players)
    {
        skins.HideOriginalWeapon = cfg.SkinHideWeapon;
        skins.HideModWeapon = cfg.SkinHideModWeapon;
        skins.UsePerCharacterSelection = cfg.SkinPerCharacter;
        skins.FilterCharacter = cfg.SkinFilter;
        skins.CrossfadeDuration = cfg.RandomizerFadeSec;
        if (cfg.SkinRandomPerMatch && !cfg.RandomizerEnabled)
        {
            int pid = local.GetInstanceID();
            if (pid != lastRandomSkinPlayerId)
            {
                lastRandomSkinPlayerId = pid;
                string picked = skins.PickRandomCompatibleSkin(local, cfg.ActiveSkin);
                if (!string.IsNullOrEmpty(picked))
                {
                    cfg.SkinEnabled = true;
                    cfg.ActiveSkin = picked;
                    skins.ForceReload();
                    Notify("Skin sorteada: " + picked);
                }
            }
        }
        skins.Apply(local, cfg);
        randomizer.ThemeFilter = cfg.RandomizerThemeFilter;
        randomizer.UseChallengeSeed = cfg.RandomizerUseChallengeSeed;
        if (cfg.RandomizerUseChallengeSeed && !string.IsNullOrEmpty(randomizer.ChallengeCode))
            cfg.RandomizerChallengeCode = randomizer.ChallengeCode;
        randomizer.Update(local, players, cfg, skins, skinSync, photo.IsPhotoModeActive);
    }

    void SlowTickRemoteSkin(int i)
    {
        var remotes = skinSync.ActiveRemotes;
        if (s_skinsEnabled && s_coopEnabled && cfg.DuoOnline && cfg.DuoShareSkin && i < remotes.Count && remotes[i].Player && remotes[i].HasSkin)
        {
            if (remoteSkins[i] == null)
            {
                remoteSkins[i] = new SkinManager();
                remoteSkins[i].InitializeShared(skins);
                remoteSkinCfgs[i] = new LuzConfig();
            }
            var r = remotes[i];
            var rCfg = remoteSkinCfgs[i];
            rCfg.SkinEnabled = true;
            rCfg.ActiveSkin = r.SkinId;
            rCfg.SkinHideWeapon = r.HideWeapon;
            rCfg.SkinPerCharacter = false;
            remoteSkins[i].HideOriginalWeapon = r.HideWeapon;
            remoteSkins[i].UsePerCharacterSelection = false;
            remoteSkins[i].CrossfadeDuration = cfg.RandomizerFadeSec;
            remoteSkins[i].Apply(r.Player, rCfg);
        }
        else if (remoteSkins[i] != null && (remoteSkins[i].IsApplied || remoteSkins[i].IsCrossfading))
        {
            remoteSkins[i].Restore();
        }
    }

    void OnGUI()
    {
        bool modal = menu.Open || photo.IsPhotoModeActive;
        if (modal) GUI.depth = -1000;
        try { DrawOverlay(); }
        finally
        {
            if (modal)
            {
                Event e = Event.current;
                if (e != null && (e.isMouse || e.isKey || e.type == EventType.ScrollWheel))
                    e.Use();
                if (!menu.Open && !photo.IsPhotoModeActive) overlayInput.Release();
            }
        }
    }

    void DrawOverlay()
    {
        if (menu.Open)
        {
            menu.Draw(cfg, configPath, visual.HasActiveGlass,
                on => { if (!on) visual.Restore(); next = 0; },
                on => { if (!on) icons.Restore(); next = 0; },
                () => { bool ok = visual.ReloadShader(); Notify(ok ? "Shader HLSL recarregado" : "Erro ao compilar HLSL (mantido anterior)"); },
                () => { preview = !preview; },
                () =>
                {
                    cfg.DuoOnline = duo.ToggleSharing();
                    ping.SetSharing(cfg.DuoOnline);
                    skinSync.SetSharing(cfg.DuoOnline && cfg.DuoShareSkin);
                    if (!cfg.DuoOnline) RestoreAllRemoteSkins();
                },
                skins,
                local,
                () =>
                {
                    if (local)
                    {
                        int n = skins.ExportTemplate(local);
                        Notify(n > 0 ? "Template exportado (" + n + " texturas)" : "Sem texturas para exportar");
                    }
                    else
                    {
                        Notify("Entre na partida para exportar o template");
                    }
                },
                () =>
                {
                    if (local && cameraInGame)
                    {
                        menu.Open = false;
                        photo.TogglePhotoMode(local, cameraInGame, skins);
                    }
                    else
                    {
                        Notify("Entre em partida solo para usar o Modo Foto");
                    }
                },
                () =>
                {
                    if (local && cameraInGame)
                    {
                        menu.Open = false;
                        photo.ToggleFittingRoom(local, cameraInGame, skins);
                    }
                    else
                    {
                        Notify("Entre em partida solo para usar o Provador 360°");
                    }
                },
                randomizer,
                skinSync,
                themes,
                duo,
                engineGfx,
                extras,
                accessories);
        }
        if (Event.current.type == EventType.Repaint) menu.SyncMirror(visual.HasActiveGlass);
        visual.SetMenuGlass(menu.Open, menu.WinRect, cfg.GlassStyle, cfg.GlassRefraction);

        photo.DrawGUI(skins);

        if (Event.current.type != EventType.Repaint) return;
        if (noticeUntil > Time.realtimeSinceStartup)
            Duo.Label(new Vector2(Screen.width / 2, 80), notice, Color.white);
        if (photo.IsPhotoModeActive && photo.HideHudInPhotoMode) return;
        if (s_coopEnabled && preview) { duo.DrawPreview(); return; }
        if (!local || !cameraInGame) return;
        if (s_soloEnabled)
        {
            try
            {
                extras.DrawOverlay(cfg, cameraInGame);
                GrimmLab.Draw(cameraInGame);
                Missoes.Draw();
            }
            catch (Exception ex) { Report("HUD solo", ex); }
        }
        if (Time.timeScale <= 0 && !(s_soloEnabled && extras.IsSoloPauseActive && !photo.IsPhotoModeActive)) return;
        try
        {
            if (s_coopEnabled) duo.Draw(cameraInGame);
            if (s_skinsEnabled)
            {
                duo.DrawRandomizerBanner(
                    randomizer.IsActive,
                    randomizer.ModeLabel,
                    randomizer.LastRolledName,
                    cfg.RandomizerShowTimer ? randomizer.TimeRemaining : -1f,
                    randomizer.IntervalTotal,
                    randomizer.BannerAlpha);
                themes.DrawFestivalOverlay(cameraInGame, local, null);
            }
            if (s_coopEnabled) ping.Draw(cameraInGame, false);
        }
        catch (Exception ex) { Report("HUD da dupla", ex); }
    }

    void SyncMenuInputLock()
    {
        if (menu.Open || photo.IsPhotoModeActive) overlayInput.Acquire(menu.Open);
        else overlayInput.Release();
    }

    internal bool ToggleDuoOnlineFromNative()
    {
        cfg.DuoOnline = duo.ToggleSharing();
        ping.SetSharing(cfg.DuoOnline);
        skinSync.SetSharing(cfg.DuoOnline && cfg.DuoShareSkin);
        if (!cfg.DuoOnline) RestoreAllRemoteSkins();
        return cfg.DuoOnline;
    }

    void RestoreAllRemoteSkins()
    {
        for (int i = 0; i < remoteSkins.Length; i++)
            if (remoteSkins[i] != null) remoteSkins[i].Restore();
    }

    void OnDisable()
    {
        if (ActiveInstance == this) ActiveInstance = null;
        FlushConfig();
        if (vsyncBackedUp)
        {
            QualitySettings.vSyncCount = oldVSync;
            Application.targetFrameRate = oldTargetFps;
            appliedVSync = -1;
            vsyncBackedUp = false;
        }
        ShaderBridge.StopPrewarm();
        // Um passo que falhe na saida nao pode impedir os outros de devolver o jogo ao normal.
        Shut("menu", delegate { overlayInput.Release(); menu.ReleaseMirror(); menu.ReleaseLogos(); });
        Shut("graficos", delegate { engineGfx.RestoreOriginalGraphics(null, cameraInGame); });
        Shut("extras", extras.Dispose);
        Shut("acessorios", accessories.Dispose);
        Shut("visual", visual.Restore);
        Shut("modo foto", photo.Dispose);
        Shut("sorteio", randomizer.Dispose);
        Shut("temas", themes.Dispose);
        Shut("skins", skins.Dispose);
        Shut("skins de parceiros", delegate
        {
            for (int i = 0; i < remoteSkins.Length; i++)
                if (remoteSkins[i] != null) remoteSkins[i].Dispose();
        });
        Shut("cache de skins", SkinManager.ClearGlobalPrewarmCache);
        Shut("icones", icons.Restore);
        Shut("dupla", delegate { duo.Dispose(); ping.Dispose(); skinSync.Dispose(); });
        Shut("DualSense", dualSense.Dispose);
        Shut("solo", delegate { FirstPerson.Leave(); GrimmLab.Shutdown(); Missoes.Reset(); });
        Shut("dupla local", DuplaLocal.Shutdown);
        Debug.Log("[Luz] parado");
    }

    delegate void Step();

    static void Shut(string name, Step step)
    {
        try { step(); }
        catch (Exception ex) { Debug.LogWarning("[Luz] Ao encerrar " + name + ": " + ex.Message); }
    }
}


