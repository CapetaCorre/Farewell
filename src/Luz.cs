using System;
using System.IO;
using System.Collections.Generic;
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
    public const string BuildId = "v1.3.3";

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
    int lastRandomSkinPlayerId;
    int appliedVSync = -1;
    int oldVSync;
    int oldTargetFps;
    bool vsyncBackedUp;

    bool preview;
    float next, nextIconScan, noticeUntil;
    string notice;
    Camera cameraInGame;
    PlayerCharacter local;
    readonly System.Diagnostics.Stopwatch clock = new System.Diagnostics.Stopwatch();
    readonly List<double> times = new List<double>();
    float recordingUntil, nextFrame;
    int frame;
    string directory;
    string configPath;
    string mode;
    bool measuring;
    readonly FarewellInputLock overlayInput = new FarewellInputLock();

    void Awake()
    {
        directory = Path.Combine(Application.dataPath, "Farewell");
        configPath = Path.Combine(Application.dataPath, "Farewell_Config.ini");
        cfg.Load(configPath);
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
            cfg.TimeOfDay = h;
            if (cfg.VisualEnabled && local && cameraInGame)
                visual.Apply(cameraInGame, GameBridge.GetAllPlayers(), cfg);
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
        if (cfg.Ps5Icons) icons.Scan();
        FarewellLoaderBridge.TryRegisterOpenHandler(OpenMenuFromNativeButton);
        Notify("Farewell  |  Botão MODS no Menu / ESC");
    }

    void OpenMenuFromNativeButton(int preferredTab)
    {
        if (photo.IsPhotoModeActive) return;
        if (cfg.MenuLayout == 2) cfg.MenuLayout = 1;
        if (preferredTab >= 0) menu.SelectTab(preferredTab);
        menu.Open = true;
        SyncMenuInputLock();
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
        ping.MenuOrPhotoOpen = menu.Open || photo.IsPhotoModeActive;
        photo.ToggleKey = cfg.PhotoModeKey;
        photo.DodgeTrailEnabled = cfg.DodgeTrailEnabled;
        photo.DodgeTrailIntensity = cfg.DodgeTrailIntensity;
        photo.DodgeTrailDuration = cfg.DodgeTrailDuration;
    }

    void Update()
    {
        dualSense.Update();
        dualSense.UpdateGameplay(local, cfg);
        if (cfg.VisualEnabled) visual.TickSun(cfg);

        if (cfg.AllowInsertShortcut && Input.GetKeyDown(KeyCode.Insert) && !photo.IsPhotoModeActive)
            menu.Open = !menu.Open;
        if (menu.Open && Input.GetKeyDown(KeyCode.Escape))
            menu.Open = false;

        photo.HandleInput(local, cameraInGame, skins, menu.Open);
        SyncMenuInputLock();
        ping.MenuOrPhotoOpen = menu.Open || photo.IsPhotoModeActive;
        ping.UpdateInput(cameraInGame, local, cfg.PingKey, cfg.PingConfirmKey, cfg.PingControllerButton);

        if (photo.IsPhotoModeActive) return;

        if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) ||
            Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) return;

        if (Input.GetKeyDown(KeyCode.F4))
        {
            cfg.VisualEnabled = !cfg.VisualEnabled;
            if (!cfg.VisualEnabled) visual.Restore();
            next = 0;
            Notify(cfg.VisualEnabled ? "Visual v3" : "Visual original");
        }
        if (Input.GetKeyDown(KeyCode.F5))
        {
            cfg.Ps5Icons = !cfg.Ps5Icons;
            if (!cfg.Ps5Icons) icons.Restore();
            next = 0;
            Notify(cfg.Ps5Icons ? "PlayStation 5" : "Ícones originais");
        }
        if (Input.GetKeyDown(KeyCode.F6))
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
        if (Input.GetKeyDown(KeyCode.F9) && cfg.VisualEnabled)
        {
            bool ok = visual.ReloadShader();
            Notify(ok ? "Shader HLSL recarregado" : "Erro ao compilar HLSL (mantido anterior)");
        }
        if (Input.GetKeyDown(KeyCode.PageDown))
        {
            cfg.WeatherAuto = false;
            cfg.WeatherMode = (cfg.WeatherMode + 1) % 4;
            string[] wNames = { "Limpo", "Chuva Fraca", "Chuva Forte", "Tempestade" };
            Notify("Clima: " + wNames[cfg.WeatherMode] + " (Auto OFF)");
        }
        if (Input.GetKeyDown(KeyCode.PageUp))
        {
            cfg.WeatherAuto = !cfg.WeatherAuto;
            Notify("Clima Aleatorio: " + (cfg.WeatherAuto ? "ON" : "OFF"));
        }
        if (Input.GetKeyDown(KeyCode.F10) && cfg.Ps5Icons)
        {
            int count = icons.Export(Path.Combine(directory, "PS5"));
            Notify("Texturas exportadas " + count);
        }
        if (Input.GetKeyDown(KeyCode.F1)) Notify("Direção " + (cfg.DuoDirection = duo.direction = !duo.direction));
        if (Input.GetKeyDown(KeyCode.F2)) Notify("Aura " + (cfg.DuoAura = duo.aura = !duo.aura));
        if (Input.GetKeyDown(KeyCode.F3)) Notify("Especial " + (cfg.DuoSpecial = duo.special = !duo.special));
        if (Input.GetKeyDown(KeyCode.F11))
        {
            cfg.DuoOnline = duo.ToggleSharing();
            ping.SetSharing(cfg.DuoOnline);
            skinSync.SetSharing(cfg.DuoOnline && cfg.DuoShareSkin);
            if (!cfg.DuoOnline) RestoreAllRemoteSkins();
            Notify("Squad online " + cfg.DuoOnline);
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
            clock.Reset();
            clock.Start();
            recordingUntil = Time.realtimeSinceStartup + 8;
            mode = cfg.VisualEnabled ? "luz" : "original";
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
            if (Time.realtimeSinceStartup >= recordingUntil)
            {
                measuring = false;
                times.Sort();
                double total = 0;
                foreach (double duration in times) total += duration;
                Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "[Luz] {0} {1}x{2} frames={3} fps={4:F2} ms={5:F2} p95={6:F2} shadows={7}/{8}/{9}",
                    mode, Screen.width, Screen.height, times.Count, times.Count * 1000 / total,
                    total / times.Count, times[(int)(times.Count * .95)], QualitySettings.shadowDistance,
                    QualitySettings.shadowCascades, QualitySettings.shadowResolution));
                Application.CaptureScreenshot(Path.Combine(directory, mode + "-" + DateTime.Now.ToString("HHmmss") + ".png"));
            }
        }
    }

    void LateUpdate()
    {
        if (!vsyncBackedUp)
        {
            oldVSync = QualitySettings.vSyncCount;
            oldTargetFps = Application.targetFrameRate;
            vsyncBackedUp = true;
        }
        int wantVSync = cfg.DisableVSync ? 0 : 1;
        if (wantVSync != appliedVSync)
        {
            appliedVSync = wantVSync;
            if (cfg.DisableVSync)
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
            if (cfg.Ps5Icons && Time.realtimeSinceStartup >= nextIconScan)
            {
                nextIconScan = Time.realtimeSinceStartup + 3.0f;
                icons.Scan();
            }
            var manager = GameBridge.GameManager;
            local = manager ? manager.LocalPlayer : null;
            cameraInGame = local && manager.PlayerCamera ? manager.PlayerCamera.Camera : null;
            if (local && cameraInGame)
            {
                var players = GameBridge.GetAllPlayers();
                if (cfg.VisualEnabled) visual.Apply(cameraInGame, players, cfg);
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
                duo.Update(local, players, skins, skinSync);
                ping.SyncPartner(local, players);
                skinSync.SetSharing(cfg.DuoOnline && cfg.DuoShareSkin);
                skinSync.Update(local, players, cfg, skins);
                randomizer.ThemeFilter = cfg.RandomizerThemeFilter;
                randomizer.UseChallengeSeed = cfg.RandomizerUseChallengeSeed;
                if (cfg.RandomizerUseChallengeSeed && !string.IsNullOrEmpty(randomizer.ChallengeCode))
                    cfg.RandomizerChallengeCode = randomizer.ChallengeCode;
                randomizer.Update(local, players, cfg, skins, skinSync, photo.IsPhotoModeActive);

                var remotes = skinSync.ActiveRemotes;
                for (int i = 0; i < remoteSkins.Length; i++)
                {
                    if (cfg.DuoOnline && cfg.DuoShareSkin && i < remotes.Count && remotes[i].Player && remotes[i].HasSkin)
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
            }
            else
            {
                lastRandomSkinPlayerId = 0;
                visual.Restore();
                RestoreAllRemoteSkins();
                randomizer.StopAndRestoreChaos();
                duo.Clear();
                ping.Clear();
                skinSync.ClearAllRemotes();
            }
        }
        if (cfg.Ps5Icons) icons.Refresh();
        themes.AuraTransformMasterEnabled = cfg.AuraTransformEnabled;
        themes.AuraTransformIntensity = cfg.AuraTransformIntensity;
        themes.Tick(cfg.SkinEnabled ? skins.AppliedSkin : "", local, false, false);
        skins.Tick();
        for (int i = 0; i < remoteSkins.Length; i++)
            if (remoteSkins[i] != null) remoteSkins[i].Tick();
        randomizer.TickChaosManagers();
        accessories.Tick(local, skins);
        engineGfx.Tick(cfg, cameraInGame, photo.IsPhotoModeActive);
        extras.Tick(cfg, local, cameraInGame, photo.IsPhotoModeActive, menu.Open);
        photo.LateTick(local, cameraInGame, skins);
        SyncMenuInputLock();
        visual.SetPhotoFilter(photo.IsPhotoModeActive ? photo.ActivePhotoFilter : 0, photo.ActiveAuraColor);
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
                if (e != null && (e.isMouse || e.type == EventType.ScrollWheel))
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
        if (!photo.IsPhotoModeActive || !photo.HideHudInPhotoMode)
        {
            if (preview) duo.DrawPreview();
            else if (local && cameraInGame)
            {
                extras.DrawOverlay(cfg, cameraInGame);
                if (Time.timeScale > 0 || extras.IsSoloPauseActive)
                {
                    duo.Draw(cameraInGame);
                    duo.DrawRandomizerBanner(
                        randomizer.IsActive,
                        randomizer.ModeLabel,
                        randomizer.LastRolledName,
                        cfg.RandomizerShowTimer ? randomizer.TimeRemaining : -1f,
                        randomizer.IntervalTotal,
                        randomizer.BannerAlpha);
                    themes.DrawFestivalOverlay(cameraInGame, local, null);
                    ping.Draw(cameraInGame, false);
                }
            }
        }
    }

    void SyncMenuInputLock()
    {
        if (menu.Open || photo.IsPhotoModeActive) overlayInput.Acquire(menu.Open);
        else overlayInput.Release();
    }

    void RestoreAllRemoteSkins()
    {
        for (int i = 0; i < remoteSkins.Length; i++)
            if (remoteSkins[i] != null) remoteSkins[i].Restore();
    }

    void OnDisable()
    {
        if (vsyncBackedUp)
        {
            QualitySettings.vSyncCount = oldVSync;
            Application.targetFrameRate = oldTargetFps;
            appliedVSync = -1;
            vsyncBackedUp = false;
        }
        overlayInput.Release();
        menu.ReleaseMirror();
        menu.ReleaseLogos();
        engineGfx.RestoreOriginalGraphics(null, cameraInGame);
        extras.Dispose();
        accessories.Dispose();
        visual.Restore();
        photo.Dispose();
        randomizer.Dispose();
        themes.Dispose();
        skins.Dispose();
        for (int i = 0; i < remoteSkins.Length; i++)
            if (remoteSkins[i] != null) remoteSkins[i].Dispose();
        SkinManager.ClearGlobalPrewarmCache();
        icons.Restore();
        duo.Dispose();
        ping.Dispose();
        skinSync.Dispose();
        dualSense.Dispose();
        Debug.Log("[Luz] parado");
    }
}


