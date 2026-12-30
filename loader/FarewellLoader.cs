using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// Mod Loader In-Game 100% Proprietario do Farewell (Zero GVK / Zero BepInEx / Zero .exe externo).
// Boot() e chamado de duas formas possiveis:
//  - pelo bootstrap Doorstop (install-m1.ps1, copia em Farewell\Core), via Postfix em ApplicationManager.Awake();
//  - pelo patch IL legado (install-loader.ps1, copia em Managed): 1 instrucao `call System.Void FarewellLoader::Boot()`
//    no final de ApplicationManager.Awake() na base limpa Steam (3939DA8A...).
public static class FarewellLoader
{
    public delegate void OpenUiCallback(int tabIndex);
    public delegate void ModuleToggleCallback(string moduleId, bool enabled);

    public sealed class ModRecord
    {
        public string Id;
        public string Name;
        public string Version;
        public string Side;
        public bool RequiresRestart;
        public bool IsVirtualModule;
        public string Description;
        public string DllPath;
        public bool Enabled;
        public bool Loaded;
        public bool Active;
        public string LastError;
        public Assembly LoadedAssembly;
        public Type PluginType;
        public MethodInfo StartMethod;
        public MethodInfo StopMethod;
        public Func<UnityAction, PanelController> ConfigCreator;
    }

    static readonly string[] IgnoredNativeDlls =
    {
        "csteamworks.dll",
        "steam_api.dll",
        "steam_api64.dll",
        "photonencryptorplugin.dll",
        "xinputinterface32.dll",
        "xinputinterface64.dll",
        "d3dcompiler_47.dll",
        "farewellloader.dll"
    };

    static bool s_bootScheduled;
    static bool s_initialized;
    static object s_uiHarmony;
    static FarewellLoaderHost s_host;
    static OpenUiCallback s_openMainUi;
    static ModuleToggleCallback s_moduleListener;
    static string s_iniPath;
    static string s_crashSuspectId = "";
    static string s_crashMessage = "";
    static bool s_crashSuspectDisabled;
    static bool s_showCrashGuard;
    static bool s_bootLockCleared;
    static readonly List<ModRecord> s_mods = new List<ModRecord>(8);
    static readonly Dictionary<string, bool> s_savedStates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, Func<UnityAction, PanelController>> s_configCreators = new Dictionary<string, Func<UnityAction, PanelController>>(StringComparer.OrdinalIgnoreCase);
    static string s_farewellHostDllPath = "";
    static GenericSelectionPanel s_activeModsPanel;

    public static bool IsInitialized { get { return s_initialized; } }
    public static int ModCount { get { return s_mods.Count; } }
    public static bool IsNativeUiOpen { get; private set; }

    // Versao do contrato lido por reflexao pelo farewell.dll (FarewellLoaderBridge). Aumentar ao mudar assinaturas publicas.
    public static readonly int ApiVersion = 2;

    public static void Boot()
    {
        if (s_bootScheduled) return;
        s_bootScheduled = true;

        try
        {
            string[] args = Environment.GetCommandLineArgs();
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "-nofarewell", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(args[i], "--safe-mode", StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.Log("[FarewellLoader] Modo seguro (-nofarewell) detectado; mods desativados nesta sessao.");
                        return;
                    }
                }
            }

            string disabledFlag = Path.Combine(Path.Combine(Application.dataPath, "Plugins"), "farewell.disabled");
            if (File.Exists(disabledFlag))
            {
                Debug.Log("[FarewellLoader] farewell.disabled encontrado; iniciando jogo limpo.");
                return;
            }

            GameObject go = new GameObject("Farewell_Loader");
            UnityEngine.Object.DontDestroyOnLoad(go);
            s_host = go.AddComponent<FarewellLoaderHost>();
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[FarewellLoader] Falha no Boot(): " + ex.Message);
        }
    }

    public static void RegisterMainUI(OpenUiCallback callback)
    {
        s_openMainUi = callback;
    }

    public static void RegisterModConfigPanel(string modId, Func<UnityAction, PanelController> creator)
    {
        if (string.IsNullOrEmpty(modId) || creator == null) return;
        s_configCreators[modId] = creator;
        ModRecord rec = FindRecord(modId);
        if (rec != null)
            rec.ConfigCreator = creator;
    }

    public static void RegisterModuleListener(ModuleToggleCallback listener)
    {
        s_moduleListener = listener;
        if (s_moduleListener != null)
        {
            for (int i = 0; i < s_mods.Count; i++)
            {
                if (s_mods[i].IsVirtualModule)
                {
                    try { s_moduleListener(s_mods[i].Id, s_mods[i].Enabled); }
                    catch (Exception ex) { Debug.LogWarning("[FarewellLoader] Listener de modulo falhou em " + s_mods[i].Id + ": " + ex.Message); }
                }
            }
        }
    }

    public static bool IsModuleEnabled(string moduleId)
    {
        if (string.IsNullOrEmpty(moduleId)) return true;
        ModRecord rec = FindRecord(moduleId);
        if (rec != null) return rec.Enabled;
        bool saved;
        if (s_savedStates.TryGetValue(moduleId, out saved)) return saved;
        return true;
    }

    public static void OpenModsUI(int preferredTab)
    {
        if (s_host != null)
            s_host.OpenNativeModsMenuFromMainMenu();
    }

    public static string[] GetModIds()
    {
        string[] arr = new string[s_mods.Count];
        for (int i = 0; i < s_mods.Count; i++) arr[i] = s_mods[i].Id;
        return arr;
    }

    public static bool GetModInfo(int index, out string id, out string name, out string desc, out bool enabled, out bool active, out string error)
    {
        if (index < 0 || index >= s_mods.Count)
        {
            id = name = desc = error = "";
            enabled = active = false;
            return false;
        }
        ModRecord m = s_mods[index];
        id = m.Id ?? "";
        name = m.Name ?? m.Id;
        desc = m.Description ?? "";
        enabled = m.Enabled;
        active = m.Active;
        error = m.LastError ?? "";
        return true;
    }

    public static bool SetModEnabled(string modId, bool enable)
    {
        for (int i = 0; i < s_mods.Count; i++)
        {
            ModRecord m = s_mods[i];
            if (!string.Equals(m.Id, modId, StringComparison.OrdinalIgnoreCase)) continue;
            m.Enabled = enable;
            s_savedStates[m.Id] = enable;
            SaveIni();
            if (m.IsVirtualModule)
            {
                m.Active = enable;
                m.LastError = "";
                if (s_moduleListener != null)
                {
                    try { s_moduleListener(m.Id, enable); }
                    catch (Exception ex) { m.LastError = ex.Message; }
                }
            }
            else
            {
                if (enable) StartMod(m);
                else StopMod(m);
            }
            return true;
        }
        return false;
    }

    public static void RefreshCatalog()
    {
        DiscoverMods();
    }

    public static string GetSyncedModsHash()
    {
        List<string> entries = new List<string>(s_mods.Count);
        for (int i = 0; i < s_mods.Count; i++)
        {
            ModRecord m = s_mods[i];
            if (m.Enabled && m.Active && string.Equals(m.Side, "coop-synced", StringComparison.OrdinalIgnoreCase))
            {
                string ver = string.IsNullOrEmpty(m.Version) ? "1.0.0" : m.Version;
                entries.Add((m.Id ?? "") + "@" + ver);
            }
        }
        if (entries.Count == 0) return "";
        entries.Sort(StringComparer.OrdinalIgnoreCase);
        string joined = string.Join("|", entries.ToArray());
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(joined);
        uint hash = 2166136261u;
        for (int i = 0; i < bytes.Length; i++)
        {
            hash ^= bytes[i];
            hash *= 16777619u;
        }
        return hash.ToString("x8");
    }

    public static void RequestRestartGame()
    {
        TryDeleteBootLock();
        try
        {
            Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < asms.Length; i++)
            {
                Type pt = asms[i].GetType("PhotonNetwork", false);
                if (pt != null)
                {
                    MethodInfo mi = pt.GetMethod("Disconnect", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                    if (mi != null) mi.Invoke(null, null);
                    break;
                }
            }
        }
        catch { }

        try
        {
            System.Diagnostics.Process.Start("steam://rungameid/418340");
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[FarewellLoader] Falha ao iniciar steam://rungameid/418340: " + ex.Message);
        }

        Application.Quit();
    }

    // Segunda copia do jogo (2 jogadores): usa os arquivos da primeira sem gravar nada.
    static readonly bool s_secondCopy = Array.Exists(Environment.GetCommandLineArgs(),
        delegate(string a) { return a.StartsWith("-farewell-p2=", StringComparison.Ordinal); });

    static string GetBootLockPath()
    {
        return Path.Combine(Path.Combine(Application.dataPath, "Farewell"), "farewell.booting.lock");
    }

    static void WriteBootLock(ModRecord rec)
    {
        if (rec == null || s_secondCopy) return;
        try
        {
            string lockPath = GetBootLockPath();
            string dir = Path.GetDirectoryName(lockPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            string payload = (rec.Id ?? "") + "|" + (rec.DllPath ?? "") + "|" + DateTime.UtcNow.Ticks;
            File.WriteAllText(lockPath, payload);
            s_bootLockCleared = false;
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[FarewellLoader] Falha ao gravar farewell.booting.lock: " + ex.Message);
        }
    }

    static void TryDeleteBootLock()
    {
        if (s_secondCopy) { s_bootLockCleared = true; return; }
        try
        {
            string lockPath = GetBootLockPath();
            if (File.Exists(lockPath))
                File.Delete(lockPath);
            s_bootLockCleared = true;
        }
        catch { }
    }

    static void DisableVisualInConfig()
    {
        try
        {
            string cfgPath = Path.Combine(Application.dataPath, "Farewell_Config.ini");
            List<string> lines = new List<string>();
            bool replaced = false;
            if (File.Exists(cfgPath))
            {
                string[] existing = File.ReadAllLines(cfgPath);
                for (int i = 0; i < existing.Length; i++)
                {
                    string raw = existing[i].Trim();
                    int eq = raw.IndexOf('=');
                    if (eq > 0 && string.Equals(raw.Substring(0, eq).Trim(), "VisualEnabled", StringComparison.OrdinalIgnoreCase))
                    {
                        lines.Add("VisualEnabled=false");
                        replaced = true;
                    }
                    else
                    {
                        lines.Add(existing[i]);
                    }
                }
            }
            if (!replaced)
                lines.Add("VisualEnabled=false");
            File.WriteAllLines(cfgPath, lines.ToArray());
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[FarewellLoader] Falha ao atualizar Farewell_Config.ini: " + ex.Message);
        }
    }

    static void EnableSafeModeAllDisabled()
    {
        for (int i = 0; i < s_mods.Count; i++)
        {
            s_mods[i].Enabled = false;
            s_savedStates[s_mods[i].Id] = false;
        }
        SaveIni();
        try
        {
            string disabledFlag = Path.Combine(Path.Combine(Application.dataPath, "Plugins"), "farewell.disabled");
            File.WriteAllText(disabledFlag, "Safe mode enabled by Crash Guard");
        }
        catch (Exception ex) { Debug.LogWarning("[FarewellLoader] Nao foi possivel gravar farewell.disabled (Modo Seguro nao persistiu): " + ex.Message); }
    }

    // O farewell.dll nao entra em s_mods, entao o Crash Guard nunca o desativa. O aviso so diz que desativou quando isso aconteceu.
    static string DescribeCrashAction(string suspectId, bool suspectDisabled)
    {
        if (suspectDisabled)
            return "Mod suspeito desativado: " + suspectId + ".";
        if (string.Equals(suspectId, "farewell", StringComparison.OrdinalIgnoreCase))
            return "O Farewell NAO foi desativado e continua ligado.";
        return "Nenhum mod foi desativado.";
    }

    internal static void InitializeAfterFirstFrame()
    {
        if (s_initialized) return;
        s_initialized = true;

        s_iniPath = Path.Combine(Application.dataPath, "Farewell_Loader.ini");
        LoadIni();
        DiscoverMods();

        string lockPath = GetBootLockPath();
        if (!s_secondCopy && File.Exists(lockPath))
        {
            string suspectId = "";
            string suspectDll = "";
            try
            {
                string content = File.ReadAllText(lockPath).Trim();
                string[] parts = content.Split('|');
                if (parts.Length > 0) suspectId = parts[0].Trim();
                if (parts.Length > 1) suspectDll = parts[1].Trim();
            }
            catch { }

            TryDeleteBootLock();
            s_crashSuspectId = suspectId;
            s_crashMessage = string.IsNullOrEmpty(suspectId)
                ? "O jogo fechou inesperadamente durante a inicializacao de um mod."
                : ("Falha anterior detectada ao iniciar '" + suspectId + "'" +
                   (string.IsNullOrEmpty(suspectDll) ? "." : (" (" + Path.GetFileName(suspectDll) + ").")));
            s_showCrashGuard = true;

            if (!string.IsNullOrEmpty(suspectId))
            {
                ModRecord suspect = FindRecord(suspectId);
                if (suspect != null)
                {
                    suspect.Enabled = false;
                    suspect.LastError = "Desativado pelo Crash Guard apos falha anterior";
                    s_crashSuspectDisabled = true;
                }
            }
            Debug.LogWarning("[FarewellLoader] Crash Guard acionado: " + s_crashMessage +
                " " + DescribeCrashAction(s_crashSuspectId, s_crashSuspectDisabled));
        }

        for (int i = 0; i < s_mods.Count; i++)
        {
            if (s_mods[i].IsVirtualModule)
            {
                s_mods[i].Active = s_mods[i].Enabled;
                continue;
            }
            if (s_mods[i].Enabled)
                StartMod(s_mods[i]);
        }
        StartFarewellHostIfPresent();
        try { ApplyNativeUiHarmonyPatches(); }
        catch (Exception ex) { Debug.LogWarning("[FarewellLoader] Harmony indisponivel; menu MODS nativo desativado: " + ex); }
        SaveIni();
        Debug.Log("[FarewellLoader] Ativo (" + s_mods.Count + " mod(s) descobertos).");
        try
        {
            Debug.Log("[FarewellLoader] ApiVersion=" + ApiVersion + " carregado de: " + typeof(FarewellLoader).Assembly.Location);
        }
        catch { }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void ApplyNativeUiHarmonyPatches()
    {
        if (s_uiHarmony != null) return;
        try
        {
            Harmony h = new Harmony("farewell.loader.nativeui");
            s_uiHarmony = h;

            MethodInfo mMainInit = AccessTools.Method(typeof(MainMenuController), "Initialize");
            if (mMainInit != null)
                h.Patch(mMainInit, null, new HarmonyMethod(typeof(FarewellLoaderHost), "PostfixMainMenuInitialize"), null, null, null);

            MethodInfo mPauseInit = AccessTools.Method(typeof(InGameMenuPanelController), "Initialize");
            if (mPauseInit != null)
                h.Patch(mPauseInit, null, new HarmonyMethod(typeof(FarewellLoaderHost), "PostfixInGameMenuInitialize"), null, null, null);

            MethodInfo mSettingsInit = AccessTools.Method(typeof(SettingsController), "Initialize");
            if (mSettingsInit != null)
                h.Patch(mSettingsInit, null, new HarmonyMethod(typeof(FarewellLoaderHost), "PostfixSettingsInitialize"), null, null, null);

            Debug.Log("[FarewellLoader] Hooks nativos aplicados em MainMenuController, InGameMenuPanelController e SettingsController.");
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[FarewellLoader] Falha ao aplicar hooks de UI nativa: " + ex);
        }
    }

    static void StartFarewellHostIfPresent()
    {
        if (string.IsNullOrEmpty(s_farewellHostDllPath) || !File.Exists(s_farewellHostDllPath)) return;
        ModRecord hostRec = new ModRecord
        {
            Id = "farewell",
            Name = "Farewell Host",
            Version = "2.1.1",
            Side = "client-only",
            RequiresRestart = true,
            DllPath = s_farewellHostDllPath,
            Enabled = true
        };
        StartMod(hostRec);
    }

    static void LoadIni()
    {
        s_savedStates.Clear();
        if (string.IsNullOrEmpty(s_iniPath) || !File.Exists(s_iniPath)) return;
        try
        {
            string[] lines = File.ReadAllLines(s_iniPath);
            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i].Trim();
                if (raw.Length == 0 || raw[0] == '#' || raw[0] == ';') continue;
                int eq = raw.IndexOf('=');
                if (eq <= 0) continue;
                string k = raw.Substring(0, eq).Trim();
                string v = raw.Substring(eq + 1).Trim();
                bool on;
                if (bool.TryParse(v, out on))
                    s_savedStates[k] = on;
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[FarewellLoader] Erro ao ler Farewell_Loader.ini: " + ex.Message);
        }
    }

    static void SaveIni()
    {
        if (s_secondCopy) return;
        if (string.IsNullOrEmpty(s_iniPath)) return;
        try
        {
            List<string> lines = new List<string>(s_mods.Count + 4);
            lines.Add("# Farewell In-Game Mod Loader");
            for (int i = 0; i < s_mods.Count; i++)
                lines.Add(s_mods[i].Id + "=" + s_mods[i].Enabled);
            File.WriteAllLines(s_iniPath, lines.ToArray());
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[FarewellLoader] Erro ao salvar Farewell_Loader.ini: " + ex.Message);
        }
    }

    static bool IsIgnoredDll(string fileName)
    {
        string lower = fileName.ToLowerInvariant();
        for (int i = 0; i < IgnoredNativeDlls.Length; i++)
            if (lower == IgnoredNativeDlls[i]) return true;
        return false;
    }

    static void AddBuiltInModule(string id, string name, string desc)
    {
        if (FindRecord(id) != null) return;
        bool savedOn;
        bool on = s_savedStates.TryGetValue(id, out savedOn) ? savedOn : true;
        Func<UnityAction, PanelController> cfgCreator;
        s_configCreators.TryGetValue(id, out cfgCreator);
        s_mods.Add(new ModRecord
        {
            Id = id,
            Name = name,
            Version = "2.1.1",
            Side = "client-only",
            RequiresRestart = false,
            IsVirtualModule = true,
            DllPath = s_farewellHostDllPath,
            Description = desc,
            Enabled = on,
            Loaded = true,
            Active = on,
            LastError = "",
            ConfigCreator = cfgCreator
        });
    }

    static void DiscoverMods()
    {
        string pluginsDir = Path.Combine(Application.dataPath, "Plugins");
        string modsRoot = Path.Combine(Path.Combine(Application.dataPath, "Farewell"), "Mods");

        try { if (!Directory.Exists(modsRoot)) Directory.CreateDirectory(modsRoot); }
        catch { }

        List<string> candidateDlls = new List<string>(8);
        if (Directory.Exists(pluginsDir))
        {
            string[] pDlls = Directory.GetFiles(pluginsDir, "*.dll");
            Array.Sort(pDlls, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pDlls.Length; i++)
            {
                string fn = Path.GetFileName(pDlls[i]);
                if (string.Equals(fn, "farewell.dll", StringComparison.OrdinalIgnoreCase))
                {
                    s_farewellHostDllPath = pDlls[i];
                    continue;
                }
                if (!IsIgnoredDll(fn)) candidateDlls.Add(pDlls[i]);
            }
        }
        if (Directory.Exists(modsRoot))
        {
            string[] subDirs = Directory.GetDirectories(modsRoot);
            Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);
            for (int d = 0; d < subDirs.Length; d++)
            {
                string[] mDlls = Directory.GetFiles(subDirs[d], "*.dll");
                for (int j = 0; j < mDlls.Length; j++)
                {
                    string fn = Path.GetFileName(mDlls[j]);
                    if (string.Equals(fn, "farewell.dll", StringComparison.OrdinalIgnoreCase))
                    {
                        if (string.IsNullOrEmpty(s_farewellHostDllPath)) s_farewellHostDllPath = mDlls[j];
                        continue;
                    }
                    if (!IsIgnoredDll(fn)) candidateDlls.Add(mDlls[j]);
                }
            }
        }

        // Registra os 4 modulos independentes do Farewell no gerenciador nativo MODS
        if (!string.IsNullOrEmpty(s_farewellHostDllPath))
        {
            AddBuiltInModule("farewell.skins", "Farewell: Skins & Provador (Insert)",
                "Painel Insert focado em Skins, Armas, Acessórios por Osso, Modo Foto e Provador 360°.");
            AddBuiltInModule("farewell.graphics", "Farewell: Shaders & Gráficos D3D11",
                "Shaders HLSL, Oclusão/SSGI, Reconstrução Neural, Texturas 3D e opções integradas no menu de Vídeo.");
            AddBuiltInModule("farewell.coop", "Farewell: HUD Coop, Ping & DualSense",
                "HUD da Dupla/Squad Online, marcação tática (Ping), suporte DualSense PS5 e ícones.");
            AddBuiltInModule("farewell.solo", "Farewell: Parceiras IA & Sandbox Solo",
                "Esquadrão de até 3 Parceiras Bot IA, troca de heroína mid-game, dano flutuante e pause real.");
        }

        candidateDlls.Sort(delegate(string a, string b)
        {
            return string.Compare(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase);
        });

        for (int i = 0; i < candidateDlls.Count; i++)
        {
            string dll = candidateDlls[i];
            string defaultId = Path.GetFileNameWithoutExtension(dll);

            ModRecord rec = new ModRecord
            {
                Id = defaultId,
                Name = defaultId,
                Version = "1.0.0",
                Side = "client-only",
                RequiresRestart = false,
                DllPath = dll,
                Description = "",
                Enabled = true,
                LastError = ""
            };

            TryApplyModJson(dll, rec);

            if (FindRecord(rec.Id) != null) continue;

            if (string.IsNullOrEmpty(rec.Description))
                rec.Description = ReadModDescription(dll, rec.Id);

            bool savedOn;
            if (s_savedStates.TryGetValue(rec.Id, out savedOn))
                rec.Enabled = savedOn;
            else
                rec.Enabled = true;

            Func<UnityAction, PanelController> cfgCreator;
            if (s_configCreators.TryGetValue(rec.Id, out cfgCreator))
                rec.ConfigCreator = cfgCreator;

            s_mods.Add(rec);
        }
    }

    static void TryApplyModJson(string dllPath, ModRecord rec)
    {
        try
        {
            string dir = Path.GetDirectoryName(dllPath);
            if (string.IsNullOrEmpty(dir)) return;
            string jsonPath = Path.Combine(dir, "farewell.mod.json");
            if (!File.Exists(jsonPath)) return;

            string json = File.ReadAllText(jsonPath);
            if (string.IsNullOrEmpty(json)) return;

            string val;
            if (TryReadJsonString(json, "id", out val) && !string.IsNullOrEmpty(val))
                rec.Id = val.Trim();
            if (TryReadJsonString(json, "name", out val) && !string.IsNullOrEmpty(val))
                rec.Name = val.Trim();
            if (TryReadJsonString(json, "version", out val) && !string.IsNullOrEmpty(val))
                rec.Version = val.Trim();
            if (TryReadJsonString(json, "side", out val) && !string.IsNullOrEmpty(val))
            {
                string s = val.Trim().ToLowerInvariant();
                if (s == "client-only" || s == "coop-synced")
                    rec.Side = s;
            }
            if (TryReadJsonString(json, "description", out val) && !string.IsNullOrEmpty(val))
                rec.Description = val.Trim();

            bool reqRestart;
            if (TryReadJsonBool(json, "requiresRestart", out reqRestart))
                rec.RequiresRestart = reqRestart;
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[FarewellLoader] Erro ao ler farewell.mod.json: " + ex.Message);
        }
    }

    static int FindJsonValueStart(string json, string key)
    {
        int n = json.Length;
        int i = 0;
        while (i < n)
        {
            if (json[i] == '"')
            {
                string token;
                int next = ReadJsonQuotedString(json, i, out token);
                if (next < 0) return -1;
                int j = next;
                while (j < n && char.IsWhiteSpace(json[j])) j++;
                if (j < n && json[j] == ':')
                {
                    if (string.Equals(token, key, StringComparison.OrdinalIgnoreCase))
                    {
                        j++;
                        while (j < n && char.IsWhiteSpace(json[j])) j++;
                        return j < n ? j : -1;
                    }
                }
                i = next;
                continue;
            }
            i++;
        }
        return -1;
    }

    static int ReadJsonQuotedString(string json, int startQuote, out string result)
    {
        result = "";
        int n = json.Length;
        if (startQuote < 0 || startQuote >= n || json[startQuote] != '"') return -1;
        System.Text.StringBuilder sb = new System.Text.StringBuilder();
        int i = startQuote + 1;
        while (i < n)
        {
            char c = json[i];
            if (c == '\\' && i + 1 < n)
            {
                char esc = json[i + 1];
                if (esc == '"' || esc == '\\' || esc == '/') sb.Append(esc);
                else if (esc == 'n') sb.Append('\n');
                else if (esc == 'r') sb.Append('\r');
                else if (esc == 't') sb.Append('\t');
                else sb.Append(esc);
                i += 2;
                continue;
            }
            if (c == '"')
            {
                result = sb.ToString();
                return i + 1;
            }
            sb.Append(c);
            i++;
        }
        return -1;
    }

    static bool TryReadJsonString(string json, string key, out string value)
    {
        value = null;
        int idx = FindJsonValueStart(json, key);
        if (idx < 0 || idx >= json.Length || json[idx] != '"') return false;
        return ReadJsonQuotedString(json, idx, out value) >= 0;
    }

    static bool TryReadJsonBool(string json, string key, out bool value)
    {
        value = false;
        int idx = FindJsonValueStart(json, key);
        if (idx < 0 || idx >= json.Length) return false;
        if (idx + 4 <= json.Length && string.Compare(json, idx, "true", 0, 4, StringComparison.OrdinalIgnoreCase) == 0)
        {
            value = true;
            return true;
        }
        if (idx + 5 <= json.Length && string.Compare(json, idx, "false", 0, 5, StringComparison.OrdinalIgnoreCase) == 0)
        {
            value = false;
            return true;
        }
        return false;
    }

    static ModRecord FindRecord(string id)
    {
        for (int i = 0; i < s_mods.Count; i++)
            if (string.Equals(s_mods[i].Id, id, StringComparison.OrdinalIgnoreCase))
                return s_mods[i];
        return null;
    }

    static string ReadModDescription(string dllPath, string id)
    {
        try
        {
            string dir = Path.GetDirectoryName(dllPath);
            string descTxt = Path.Combine(dir, id + "_description.txt");
            if (File.Exists(descTxt))
                return File.ReadAllText(descTxt).Trim();

            string iniPath = Path.Combine(dir, "mod.ini");
            if (File.Exists(iniPath))
            {
                string[] lines = File.ReadAllLines(iniPath);
                for (int i = 0; i < lines.Length; i++)
                {
                    int eq = lines[i].IndexOf('=');
                    if (eq > 0 && string.Equals(lines[i].Substring(0, eq).Trim(), "description", StringComparison.OrdinalIgnoreCase))
                        return lines[i].Substring(eq + 1).Trim();
                }
            }
        }
        catch { }

        if (string.Equals(id, "farewell", StringComparison.OrdinalIgnoreCase))
            return "Suite grafica D3D11, Skins, Modo Foto, Dupla & Sandbox Solo.";
        return "Modulo externo em Plugins/Mods (" + Path.GetFileName(dllPath) + ")";
    }

    static bool ResolvePluginEntry(ModRecord rec)
    {
        if (rec.Loaded && rec.StartMethod != null) return true;
        try
        {
            if (rec.LoadedAssembly == null)
                rec.LoadedAssembly = Assembly.LoadFrom(rec.DllPath);

            Type[] types = rec.LoadedAssembly.GetExportedTypes();
            Type bestType = null;
            MethodInfo bestStart = null;
            MethodInfo bestStop = null;

            for (int i = 0; i < types.Length; i++)
            {
                Type t = types[i];
                MethodInfo st = t.GetMethod("Start", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                if (st == null) continue;
                bestType = t;
                bestStart = st;
                bestStop = t.GetMethod("Stop", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                if (t.Name.IndexOf("Plugin", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    string.Equals(t.Name, rec.Id, StringComparison.OrdinalIgnoreCase))
                    break;
            }

            if (bestStart == null)
            {
                rec.LastError = "Sem metodo publico estatico Start()";
                return false;
            }

            rec.PluginType = bestType;
            rec.StartMethod = bestStart;
            rec.StopMethod = bestStop;
            rec.Loaded = true;
            rec.LastError = "";
            return true;
        }
        catch (Exception ex)
        {
            rec.LastError = ex.Message;
            Debug.LogWarning("[FarewellLoader] Falha ao carregar " + rec.Id + ": " + ex.Message);
            return false;
        }
    }

    static void StartMod(ModRecord rec)
    {
        if (rec == null || rec.Active) return;
        if (!File.Exists(rec.DllPath))
        {
            rec.LastError = "DLL ausente";
            return;
        }
        if (!ResolvePluginEntry(rec)) return;

        try
        {
            WriteBootLock(rec);
            rec.StartMethod.Invoke(null, null);
            rec.Active = true;
            rec.LastError = "";
            Debug.Log("[FarewellLoader] Mod iniciado: " + rec.Id + " (" + rec.PluginType.FullName + ".Start)");
        }
        catch (Exception ex)
        {
            Exception inner = ex.InnerException != null ? ex.InnerException : ex;
            rec.LastError = inner.Message;
            Debug.LogWarning("[FarewellLoader] Erro em " + rec.Id + ".Start(): " + inner.Message);
        }
    }

    static void StopMod(ModRecord rec)
    {
        if (rec == null || !rec.Active) return;
        if (rec.RequiresRestart)
        {
            rec.LastError = "Requer reinicio do jogo";
            return;
        }
        try
        {
            if (rec.StopMethod != null)
            {
                rec.StopMethod.Invoke(null, null);
                rec.Active = false;
                rec.LastError = "";
                if (string.Equals(rec.Id, "farewell", StringComparison.OrdinalIgnoreCase))
                    s_openMainUi = null;
                Debug.Log("[FarewellLoader] Mod parado: " + rec.Id);
            }
            else
            {
                rec.LastError = "Requer reinicio do jogo para descarregar";
            }
        }
        catch (Exception ex)
        {
            Exception inner = ex.InnerException != null ? ex.InnerException : ex;
            rec.LastError = inner.Message;
        }
    }

    // Host MonoBehaviour: aplica hooks HarmonyX nos menus nativos do jogo (MainMenu, ESC Pause, Opcoes)
    // e abre o Gerenciador de Mods estilo Forge (GenericSelectionPanel + PrestigeDetailsBox) sem janelas flutuantes.
    internal sealed class FarewellLoaderHost : MonoBehaviour
    {
        static readonly FieldInfo s_fiMainMenuPanel = typeof(MainMenuController).GetField("m_mainMenuPanel", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo s_fiInGamePanel = typeof(InGameMenuPanelController).GetField("m_inGameMenuPanel", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo s_fiSettingsPanel = typeof(SettingsController).GetField("m_settingsPanel", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo s_fiSelectionIdx = typeof(GenericSelectionPanel).GetField("m_selectionItemAllocationIndex", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo s_fiOfflinePanelCtrl = typeof(GameState_OfflineShellUI).GetField("m_panelController", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo s_fiDescLoc = typeof(ShellUIButton).GetField("m_descriptionLocalization", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo s_fiOnBtnSelected = typeof(ShellUIButton).GetField("event_OnButtonSelected", BindingFlags.Instance | BindingFlags.NonPublic);
        static PropertyInfo s_piTerm;

        int m_frameDelay;
        float m_stableTimer;
        bool m_initialScanDone;

        public void ToggleFallbackOverlay(bool open) { }
        public void CloseFallbackOverlay() { }

        public void OpenNativeModsMenuFromMainMenu()
        {
            MainMenuPanel mainPanel = UnityEngine.Object.FindObjectOfType<MainMenuPanel>();
            if (mainPanel == null) return;
            Transform existing = mainPanel.OptionsButton != null && mainPanel.OptionsButton.transform.parent != null
                ? mainPanel.OptionsButton.transform.parent.Find("Farewell_MainMenuModsBtn")
                : null;
            if (existing != null)
            {
                Button b = existing.GetComponent<Button>();
                if (b != null) b.onClick.Invoke();
            }
        }

        void Update()
        {
            if (m_frameDelay < 1)
            {
                m_frameDelay++;
                return;
            }
            if (!s_initialized)
                InitializeAfterFirstFrame();

            if (s_initialized && !m_initialScanDone)
            {
                m_initialScanDone = true;
                TryHookAlreadyOpenMainMenu();
            }

            if (s_initialized && !s_bootLockCleared && !s_showCrashGuard)
            {
                m_stableTimer += Time.unscaledDeltaTime;
                if (m_stableTimer >= 5.0f)
                {
                    m_stableTimer = 0f; // se o arquivo estiver preso, tenta de novo so daqui a 5 s
                    TryDeleteBootLock();
                }
            }

            if (IsNativeUiOpen && s_activeModsPanel == null)
                IsNativeUiOpen = false;
        }

        // Fechar o jogo logo no comeco nao e travamento: sem isto a proxima abertura acusava o Farewell.
        void OnApplicationQuit()
        {
            if (s_initialized && !s_bootLockCleared) TryDeleteBootLock();
        }

        static void TryHookAlreadyOpenMainMenu()
        {
            ApplicationManager app = ApplicationManager.Instance;
            GameState_MainMenu gs = app != null ? app.State as GameState_MainMenu : null;
            if (gs != null && s_fiOfflinePanelCtrl != null)
            {
                MainMenuController ctrl = s_fiOfflinePanelCtrl.GetValue(gs) as MainMenuController;
                if (ctrl != null)
                    PostfixMainMenuInitialize(ctrl);
            }
        }

        internal static void DisableLocalizeComponents(GameObject root)
        {
            if (!root) return;
            Component[] comps = root.GetComponentsInChildren<Component>(true);
            for (int i = 0; i < comps.Length; i++)
            {
                Component c = comps[i];
                if (!c) continue;
                Type ct = c.GetType();
                if (ct.Name == "Localize")
                {
                    Behaviour b = c as Behaviour;
                    if (b != null) b.enabled = false;
                    if (s_piTerm == null)
                        s_piTerm = ct.GetProperty("Term", BindingFlags.Instance | BindingFlags.Public);
                    if (s_piTerm != null && s_piTerm.CanWrite)
                    {
                        try { s_piTerm.SetValue(c, "", null); } catch { }
                    }
                    UnityEngine.Object.Destroy(c);
                }
                else if (ct == typeof(ShellUIButton))
                {
                    ShellUIButton sb = (ShellUIButton)c;
                    sb.SetDescriptionLocalizationKey("");
                    if (s_fiDescLoc != null)
                    {
                        try { s_fiDescLoc.SetValue(sb, null); } catch { }
                    }
                }
            }
        }

        internal static void SetButtonText(GameObject root, string caption)
        {
            if (!root) return;
            DisableLocalizeComponents(root);
            Text[] texts = root.GetComponentsInChildren<Text>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                if (texts[i] != null)
                    texts[i].text = caption;
            }
        }

        static PanelController CreateModsSubPanel(UnityAction onBack, UnityAction<string> onChoice)
        {
            UIManager ui = UIManager.Instance;
            GenericSelectionPanel panel = ui.CreatePanel<GenericSelectionPanel>(ui.PanelPrefabs.GenericSelectionPanel);
            return new NativeModsPanelController(panel, onBack);
        }

        static void PostfixMainMenuInitialize(MainMenuController __instance)
        {
            if (__instance == null || s_fiMainMenuPanel == null) return;
            MainMenuPanel mainPanel = s_fiMainMenuPanel.GetValue(__instance) as MainMenuPanel;
            if (mainPanel == null || mainPanel.OptionsButton == null) return;

            Transform parent = mainPanel.OptionsButton.transform.parent;
            if (parent != null && parent.Find("Farewell_MainMenuModsBtn") == null)
            {
                try
                {
                    Button template = mainPanel.OptionsButton;
                    GameObject clone = (GameObject)UnityEngine.Object.Instantiate(template.gameObject);
                    clone.name = "Farewell_MainMenuModsBtn";
                    clone.transform.SetParent(parent, false);
                    clone.transform.localScale = template.transform.localScale;
                    clone.SetActive(true);

                    if (mainPanel.ExitButton != null && mainPanel.ExitButton.transform.parent == parent)
                        clone.transform.SetSiblingIndex(Mathf.Max(0, mainPanel.ExitButton.transform.GetSiblingIndex()));
                    else
                        clone.transform.SetSiblingIndex(template.transform.GetSiblingIndex() + 1);

                    SetButtonText(clone, "MODS");

                    Button btn = clone.GetComponent<Button>();
                    if (btn != null)
                    {
                        btn.onClick = new Button.ButtonClickedEvent();
                        __instance.AddShellUIWidget(new SubPanelWidgetController<string>(
                            btn, mainPanel, null, CreateModsSubPanel));
                    }
                    Debug.Log("[FarewellLoader] Botao nativo 'MODS' integrado em MainMenuController.");
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[FarewellLoader] Falha ao injetar MODS no MainMenu: " + ex.Message);
                }
            }

            if (s_showCrashGuard)
            {
                s_showCrashGuard = false;
                string msg = (s_crashMessage ?? "Falha detectada na inicializacao anterior.") +
                    "\n" + DescribeCrashAction(s_crashSuspectId, s_crashSuspectDisabled) + "\nDeseja manter assim ou ativar Modo Seguro?";
                __instance.ShowDialog("FAREWELL CRASH GUARD", msg,
                    delegate
                    {
                        SaveIni();
                    },
                    delegate
                    {
                        EnableSafeModeAllDisabled();
                    });
            }
        }

        static void PostfixInGameMenuInitialize(InGameMenuPanelController __instance)
        {
            if (__instance == null || s_fiInGamePanel == null) return;
            GenericSelectionPanel pausePanel = s_fiInGamePanel.GetValue(__instance) as GenericSelectionPanel;
            if (pausePanel == null || pausePanel.SelectionItems == null || pausePanel.SelectionItems.Length == 0) return;

            Transform parent = pausePanel.SelectionItems[0].transform.parent;
            if (parent != null && parent.Find("Farewell_PauseModsItem") != null) return;

            try
            {
                GenericSelectionItem targetItem = null;
                int usedCount = pausePanel.SelectionItems.Length;
                if (s_fiSelectionIdx != null)
                {
                    object val = s_fiSelectionIdx.GetValue(pausePanel);
                    if (val is int) usedCount = (int)val;
                }

                if (usedCount >= 0 && usedCount < pausePanel.SelectionItems.Length)
                {
                    targetItem = pausePanel.AllocateGenericSelectionItem();
                }
                else if (parent != null)
                {
                    GameObject cloneGo = (GameObject)UnityEngine.Object.Instantiate(pausePanel.SelectionItems[0].gameObject);
                    cloneGo.transform.SetParent(parent, false);
                    cloneGo.transform.localScale = pausePanel.SelectionItems[0].transform.localScale;
                    cloneGo.SetActive(true);
                    targetItem = cloneGo.GetComponent<GenericSelectionItem>();
                }

                if (targetItem == null || targetItem.Button == null) return;
                targetItem.gameObject.name = "Farewell_PauseModsItem";

                // Posiciona logo abaixo de Settings/Opcoes (item 1 -> sibling index 2) sem estourar parent.childCount
                if (parent != null && parent.childCount > 1)
                {
                    int desiredIdx = 2;
                    if (pausePanel.SelectionItems.Length > 1 &&
                        pausePanel.SelectionItems[1] != null &&
                        pausePanel.SelectionItems[1].transform.parent == parent)
                    {
                        int settingsIdx = pausePanel.SelectionItems[1].transform.GetSiblingIndex();
                        int curIdx = targetItem.transform.GetSiblingIndex();
                        desiredIdx = (curIdx > settingsIdx) ? (settingsIdx + 1) : settingsIdx;
                    }
                    desiredIdx = Mathf.Clamp(desiredIdx, 0, parent.childCount - 1);
                    targetItem.transform.SetSiblingIndex(desiredIdx);
                }

                if (targetItem.Checkbox != null)
                    targetItem.Checkbox.SetActive(false);

                SetButtonText(targetItem.gameObject, "MODS");
                if (targetItem.Label != null)
                    targetItem.Label.text = "MODS";

                if (s_fiOnBtnSelected != null)
                {
                    try { s_fiOnBtnSelected.SetValue(targetItem.Button, null); } catch { }
                }
                targetItem.Button.onClick = new Button.ButtonClickedEvent();
                __instance.AddShellUIWidget(new SubPanelWidgetController<string>(
                    targetItem.Button, pausePanel, null, CreateModsSubPanel));

                Debug.Log("[FarewellLoader] Botao nativo 'MODS' integrado em InGameMenuPanelController (ESC).");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[FarewellLoader] Falha ao injetar MODS no menu ESC: " + ex.Message);
            }
        }

        static void PostfixSettingsInitialize(SettingsController __instance)
        {
            if (__instance == null || s_fiSettingsPanel == null) return;
            SettingsPanel panel = s_fiSettingsPanel.GetValue(__instance) as SettingsPanel;
            if (panel == null || panel.RevertToDefaultsButton == null) return;

            Transform buttonPanel = panel.RevertToDefaultsButton.transform.parent;
            if (buttonPanel == null || buttonPanel.Find("Farewell_SettingsModsBtn") != null) return;

            try
            {
                GameObject tplGo = panel.QualityButton != null
                    ? panel.QualityButton.gameObject
                    : panel.RevertToDefaultsButton.gameObject;

                // Remove sincronamente o espacador vazio da coluna esquerda antes do GridLayoutGroup calcular o frame 0,
                // mantendo exatamente 14 itens ativos na coluna 1 e evitando deslocar Audio Header para baixo!
                Transform emptySpacer = buttonPanel.Find("Empty (5)");
                if (emptySpacer == null)
                    emptySpacer = buttonPanel.Find("Empty (6)");
                if (emptySpacer != null)
                {
                    emptySpacer.gameObject.SetActive(false);
                    emptySpacer.SetParent(null, false);
                    UnityEngine.Object.Destroy(emptySpacer.gameObject);
                }

                GameObject clone = (GameObject)UnityEngine.Object.Instantiate(tplGo);
                clone.name = "Farewell_SettingsModsBtn";
                clone.transform.SetParent(buttonPanel, false);
                clone.transform.localScale = tplGo.transform.localScale;
                clone.SetActive(true);

                int insertIdx = panel.RevertToDefaultsButton.transform.GetSiblingIndex() + 1;
                if (buttonPanel.childCount > 0)
                    clone.transform.SetSiblingIndex(Mathf.Clamp(insertIdx, 0, buttonPanel.childCount - 1));

                SetButtonText(clone, "MODS");

                ShellUIButton btn = clone.GetComponent<ShellUIButton>();
                if (btn != null)
                {
                    btn.interactable = true;
                    if (s_fiOnBtnSelected != null)
                    {
                        try { s_fiOnBtnSelected.SetValue(btn, null); } catch { }
                    }
                    btn.onClick = new Button.ButtonClickedEvent();
                    __instance.AddShellUIWidget(new SubPanelWidgetController<string>(
                        btn, panel, null, CreateModsSubPanel));
                }
                Debug.Log("[FarewellLoader] Botao nativo 'MODS' integrado em SettingsPanel (Opcoes).");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[FarewellLoader] Falha ao injetar MODS em SettingsPanel: " + ex.Message);
            }
        }
    }

    // Painel uGUI 100% Nativo de Gerenciamento de Mods (estilo Forge: Lista com Checkboxes + PrestigeDetailsBox + Config por Mod)
    internal sealed class NativeModsPanelController : PanelController
    {
        static readonly FieldInfo s_fiDescLoc = typeof(ShellUIButton).GetField("m_descriptionLocalization", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo s_fiOnBtnSelected = typeof(ShellUIButton).GetField("event_OnButtonSelected", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo s_fiOnBtnDeselected = typeof(ShellUIButton).GetField("event_OnButtonDeselected", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo s_fiAllocIdx = typeof(GenericSelectionPanel).GetField("m_selectionItemAllocationIndex", BindingFlags.Instance | BindingFlags.NonPublic);

        static readonly Color ColorStatusActive = new Color(0.35f, 0.92f, 0.48f, 1f);
        static readonly Color ColorStatusAmber = new Color(1.0f, 0.76f, 0.24f, 1f);
        static readonly Color ColorStatusDisabled = new Color(0.65f, 0.68f, 0.72f, 1f);

        const string ControlHintText = "Clique/Enter: Ativar/Desativar  •  Direita/D ou Configurar: Opções  •  ESC: Voltar";
        const string ConfigButtonHoverText = "Abre as configurações nativas do mod selecionado.";
        const int PageSize = 6;

        readonly GenericSelectionPanel m_modsPanel;
        readonly UnityAction m_onBack;
        readonly List<ModRecord> m_visibleMods = new List<ModRecord>(8);
        readonly List<GameObject> m_visibleButtons = new List<GameObject>(8);
        PrestigeDetailsBox m_detailsBox;
        GenericSelectionItem m_configBtnItem;
        Text m_descText;
        ModRecord m_selectedMod;
        string m_selectedModId;
        int m_page;
        PanelController m_subController;

        public NativeModsPanelController(GenericSelectionPanel panel, UnityAction onBack)
            : base(panel)
        {
            m_modsPanel = panel;
            m_onBack = onBack;
            s_activeModsPanel = panel;
            IsNativeUiOpen = true;
            try
            {
                UIManager ui = UIManager.Instance;
                if (ui != null && ui.PanelPrefabs != null && ui.PanelPrefabs.PrestigeDetailsBox != null && panel != null)
                {
                    m_detailsBox = ui.CreateWidget<PrestigeDetailsBox>(ui.PanelPrefabs.PrestigeDetailsBox, panel.transform);
                    if (m_detailsBox != null)
                        FarewellLoaderHost.DisableLocalizeComponents(m_detailsBox.gameObject);
                }
            }
            catch (Exception ex) { Debug.LogWarning("[FarewellLoader] PrestigeDetailsBox indisponivel: " + ex.Message); }
        }

        public override void Initialize()
        {
            base.Initialize();
            s_activeModsPanel = m_modsPanel;
            IsNativeUiOpen = true;
            if (m_modsPanel == null) return;

            if (m_modsPanel.TitlePrefaceLocalization != null)
                m_modsPanel.TitlePrefaceLocalization.enabled = false;
            if (m_modsPanel.TitleLocalization != null)
                m_modsPanel.TitleLocalization.enabled = false;

            if (m_modsPanel.TitlePrefaceLabel != null)
                m_modsPanel.TitlePrefaceLabel.text = "GERENCIADOR DE";
            if (m_modsPanel.TitleLabel != null)
                m_modsPanel.TitleLabel.text = "MODS";

            if (m_modsPanel.DescriptionBar != null)
            {
                m_modsPanel.DescriptionBar.SetActive(true);
                FarewellLoaderHost.DisableLocalizeComponents(m_modsPanel.DescriptionBar);
                m_descText = m_modsPanel.DescriptionBar.GetComponentInChildren<Text>(true);
                if (m_descText != null)
                {
                    m_descText.gameObject.SetActive(true);
                    int maxSz = m_descText.fontSize > 0 ? m_descText.fontSize : 22;
                    m_descText.resizeTextForBestFit = true;
                    m_descText.resizeTextMinSize = 14;
                    m_descText.resizeTextMaxSize = maxSz;
                    m_descText.text = ControlHintText;
                }
            }

            if (m_modsPanel.BackButton != null)
            {
                m_modsPanel.BackButton.gameObject.SetActive(true);
                m_modsPanel.BackButton.onClick = new Button.ButtonClickedEvent();
                if (m_onBack != null)
                    m_modsPanel.BackButton.onClick.AddListener(m_onBack);
            }

            RebuildList();
        }

        void RebuildList()
        {
            if (m_modsPanel == null || m_modsPanel.SelectionItems == null || m_modsPanel.SelectionItems.Length == 0)
                return;

            if (s_fiAllocIdx != null)
                s_fiAllocIdx.SetValue(m_modsPanel, 0);

            for (int i = 0; i < m_modsPanel.SelectionItems.Length; i++)
            {
                GenericSelectionItem it = m_modsPanel.SelectionItems[i];
                if (it != null) it.gameObject.SetActive(false);
            }

            Transform bp = m_modsPanel.SelectionItems[0].transform.parent;
            if (bp != null)
            {
                VerticalLayoutGroup vlg = bp.GetComponent<VerticalLayoutGroup>();
                if (vlg != null) vlg.spacing = 10f;
            }

            m_visibleMods.Clear();
            m_visibleButtons.Clear();
            m_configBtnItem = null;

            int total = s_mods.Count;
            int totalPages = Mathf.Max(1, (total + PageSize - 1) / PageSize);
            m_page = Mathf.Clamp(m_page, 0, totalPages - 1);
            int start = m_page * PageSize;
            int end = Mathf.Min(total, start + PageSize);

            GenericSelectionItem firstItem = null;
            GenericSelectionItem focusItem = null;
            ModRecord focusMod = null;

            for (int idx = start; idx < end; idx++)
            {
                ModRecord rec = s_mods[idx];
                GenericSelectionItem item = m_modsPanel.AllocateGenericSelectionItem();
                if (item == null) break;

                PrepareItem(item, 54f);
                if (item.Checkbox != null) item.Checkbox.SetActive(true);
                if (item.CheckboxCheck != null) item.CheckboxCheck.SetActive(rec.Enabled);
                if (item.Label != null) item.Label.text = FormatModLabel(rec);

                ModRecord capturedRec = rec;
                GenericSelectionItem capturedItem = item;
                if (item.Button != null)
                {
                    item.Button.event_OnButtonSelected += delegate { SelectMod(capturedRec); };
                    item.Button.onClick = new Button.ButtonClickedEvent();
                    item.Button.onClick.AddListener(delegate
                    {
                        SetModEnabled(capturedRec.Id, !capturedRec.Enabled);
                        if (capturedItem.CheckboxCheck != null)
                            capturedItem.CheckboxCheck.SetActive(capturedRec.Enabled);
                        if (capturedItem.Label != null)
                            capturedItem.Label.text = FormatModLabel(capturedRec);
                        SelectMod(capturedRec);
                    });
                    m_visibleMods.Add(rec);
                    m_visibleButtons.Add(item.Button.gameObject);
                }

                if (firstItem == null) firstItem = item;
                if (!string.IsNullOrEmpty(m_selectedModId) &&
                    string.Equals(rec.Id, m_selectedModId, StringComparison.OrdinalIgnoreCase))
                {
                    focusItem = item;
                    focusMod = rec;
                }
            }

            // Botao nativo estilo Forge "Configurar Mod Selecionado" sensivel ao estado do mod focado
            m_configBtnItem = m_modsPanel.AllocateGenericSelectionItem();
            if (m_configBtnItem != null)
            {
                PrepareItem(m_configBtnItem, 50f);
                if (m_configBtnItem.Checkbox != null) m_configBtnItem.Checkbox.SetActive(false);
                if (m_configBtnItem.Label != null) m_configBtnItem.Label.text = "CONFIGURAR MOD SELECIONADO  ►";
                if (m_configBtnItem.Button != null)
                {
                    m_configBtnItem.Button.event_OnButtonSelected += delegate
                    {
                        SetDescriptionText(ConfigButtonHoverText);
                    };
                    m_configBtnItem.Button.onClick = new Button.ButtonClickedEvent();
                    m_configBtnItem.Button.onClick.AddListener(delegate
                    {
                        OpenSelectedModConfig();
                    });
                }
            }

            if (totalPages > 1)
            {
                GenericSelectionItem pageItem = m_modsPanel.AllocateGenericSelectionItem();
                if (pageItem != null)
                {
                    PrepareItem(pageItem, 48f);
                    if (pageItem.Checkbox != null) pageItem.Checkbox.SetActive(false);
                    if (pageItem.Label != null)
                        pageItem.Label.text = "PÁGINA " + (m_page + 1) + "/" + totalPages + "  (PRÓXIMA >>)";
                    if (pageItem.Button != null)
                    {
                        pageItem.Button.event_OnButtonSelected += delegate
                        {
                            SetDescriptionText("Clique para avançar para a próxima página de mods.");
                        };
                        pageItem.Button.onClick = new Button.ButtonClickedEvent();
                        pageItem.Button.onClick.AddListener(delegate
                        {
                            m_page = (m_page + 1) % totalPages;
                            m_selectedModId = null;
                            RebuildList();
                        });
                    }
                    if (firstItem == null) firstItem = pageItem;
                }
            }

            GenericSelectionItem targetItem = focusItem != null ? focusItem : firstItem;
            ModRecord targetMod = focusMod != null ? focusMod : ((start < end) ? s_mods[start] : null);
            if (targetItem != null && targetItem.Button != null)
            {
                m_modsPanel.FirstSelected = targetItem.Button;
                ForceSelection(targetItem.Button.gameObject);
                if (targetMod != null)
                    SelectMod(targetMod);
                else
                    UpdateConfigButtonState(null);
            }
            else
            {
                UpdateConfigButtonState(null);
            }
        }

        static bool CanConfigure(ModRecord rec)
        {
            return rec != null && rec.ConfigCreator != null && rec.Enabled && rec.Active;
        }

        void UpdateConfigButtonState(ModRecord rec)
        {
            if (m_configBtnItem == null) return;
            bool canConfig = CanConfigure(rec);
            if (m_configBtnItem.Button != null)
                m_configBtnItem.Button.interactable = canConfig;
            CanvasGroup cg = m_configBtnItem.GetComponent<CanvasGroup>();
            if (cg == null)
                cg = m_configBtnItem.gameObject.AddComponent<CanvasGroup>();
            cg.alpha = canConfig ? 1f : 0.45f;
        }

        static string FormatLocalizedSide(string rawSide)
        {
            if (string.Equals(rawSide, "coop-synced", StringComparison.OrdinalIgnoreCase))
                return "Sincronizado Coop";
            return "Somente Cliente";
        }

        void SelectMod(ModRecord rec)
        {
            m_selectedMod = rec;
            if (rec != null)
                m_selectedModId = rec.Id;

            UpdateConfigButtonState(rec);
            SetDescriptionText(ControlHintText);

            if (rec == null) return;

            bool hasConfig = CanConfigure(rec);
            bool restartPending = (rec.RequiresRestart && rec.Enabled != rec.Active) || (rec.Enabled && !rec.Active);
            bool hasWarning = !string.IsNullOrEmpty(rec.LastError);

            string statusText;
            Color statusColor;
            if (restartPending)
            {
                statusText = rec.Enabled ? "ATIVADO (REQUER REINÍCIO)" : "DESATIVADO (REQUER REINÍCIO)";
                statusColor = ColorStatusAmber;
            }
            else if (rec.Enabled && rec.Active)
            {
                if (hasWarning)
                {
                    statusText = "ATIVO (COM AVISO)";
                    statusColor = ColorStatusAmber;
                }
                else
                {
                    statusText = "ATIVO";
                    statusColor = ColorStatusActive;
                }
            }
            else
            {
                statusText = "DESATIVADO";
                statusColor = hasWarning ? ColorStatusAmber : ColorStatusDisabled;
            }

            string ver = string.IsNullOrEmpty(rec.Version) ? "1.0.0" : rec.Version;
            string sideLabel = FormatLocalizedSide(rec.Side);

            if (m_detailsBox != null)
            {
                if (m_detailsBox.DetailsLabel != null)
                {
                    string details =
                        (rec.Name ?? rec.Id) +
                        "\nVersão " + ver + "  •  " + sideLabel +
                        "\n\n" + (rec.Description ?? "");
                    if (hasWarning)
                        details += "\n\nAviso: " + rec.LastError;
                    else if (restartPending)
                        details += "\n\nAviso: Reinicie o jogo para aplicar a alteração deste mod.";
                    m_detailsBox.DetailsLabel.text = details;
                }
                if (m_detailsBox.ProgressLabel != null)
                {
                    m_detailsBox.ProgressLabel.color = statusColor;
                    m_detailsBox.ProgressLabel.text = "STATUS: " + statusText + (hasConfig ? "  •  [► OPÇÕES]" : "");
                }
            }
        }

        void OpenSelectedModConfig()
        {
            ModRecord target = m_selectedMod;
            if (target == null && m_visibleMods.Count > 0) target = m_visibleMods[0];
            if (target == null || target.ConfigCreator == null || m_modsPanel == null)
            {
                SetDescriptionText("Este mod não possui opções de configuração.");
                return;
            }
            if (!CanConfigure(target))
            {
                SetDescriptionText("Ative o mod para abrir as opções.");
                return;
            }

            m_selectedMod = target;
            m_selectedModId = target.Id;

            PanelController subCtrl = null;
            UnityAction onSubBack = delegate
            {
                if (subCtrl != null)
                {
                    subCtrl.CleanUp();
                    subCtrl = null;
                }
                m_subController = null;
                if (m_modsPanel != null) m_modsPanel.Show();
                RebuildList();
            };

            m_modsPanel.Hide();
            try
            {
                subCtrl = target.ConfigCreator(onSubBack);
                if (subCtrl != null)
                {
                    subCtrl.Initialize();
                    m_subController = subCtrl;
                }
                else
                {
                    m_modsPanel.Show();
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[FarewellLoader] Falha ao abrir as opcoes de '" + target.Id + "': " + ex);
                RecoverFromSubPanelFailure(subCtrl);
                subCtrl = null;
                SetDescriptionText("Falha ao abrir as opções deste mod. Veja o output_log.txt.");
            }
        }

        void RecoverFromSubPanelFailure(PanelController failed)
        {
            if (failed != null)
            {
                try { failed.CleanUp(); }
                catch (Exception ex2) { Debug.LogWarning("[FarewellLoader] CleanUp do painel com falha: " + ex2.Message); }
            }
            m_subController = null;
            try
            {
                if (m_modsPanel != null) m_modsPanel.Show();
                RebuildList();
            }
            catch (Exception ex3) { Debug.LogWarning("[FarewellLoader] Falha ao restaurar a lista de mods: " + ex3.Message); }
        }

        public override void CleanUp()
        {
            if (m_subController != null)
            {
                m_subController.CleanUp();
                m_subController = null;
            }
            if (s_activeModsPanel == m_modsPanel)
                s_activeModsPanel = null;
            IsNativeUiOpen = false;
            base.CleanUp();
        }

        static void PrepareItem(GenericSelectionItem item, float height)
        {
            if (item == null) return;
            FarewellLoaderHost.DisableLocalizeComponents(item.gameObject);
            if (item.Localization != null) item.Localization.enabled = false;

            CanvasGroup cg = item.GetComponent<CanvasGroup>();
            if (cg != null) cg.alpha = 1f;

            if (item.Button != null)
            {
                item.Button.interactable = true;
                item.Button.SetDescriptionLocalizationKey("");
                if (s_fiDescLoc != null)
                {
                    try { s_fiDescLoc.SetValue(item.Button, null); } catch { }
                }
                if (s_fiOnBtnSelected != null)
                {
                    try { s_fiOnBtnSelected.SetValue(item.Button, null); } catch { }
                }
                if (s_fiOnBtnDeselected != null)
                {
                    try { s_fiOnBtnDeselected.SetValue(item.Button, null); } catch { }
                }
            }

            HorizontalLayoutGroup hlg = item.GetComponentInChildren<HorizontalLayoutGroup>(true);
            if (hlg != null && hlg.padding != null && hlg.padding.right > 40)
            {
                hlg.padding.right = 40;
                LayoutRebuilder.MarkLayoutForRebuild(hlg.transform as RectTransform);
            }

            if (item.Label != null)
            {
                item.Label.resizeTextForBestFit = true;
                item.Label.resizeTextMinSize = 16;
                item.Label.resizeTextMaxSize = 26;
                item.Label.horizontalOverflow = HorizontalWrapMode.Wrap;
                item.Label.verticalOverflow = VerticalWrapMode.Truncate;
            }

            LayoutElement le = item.GetComponent<LayoutElement>();
            if (le == null) le = item.gameObject.AddComponent<LayoutElement>();
            le.preferredHeight = height;
            le.minHeight = height;
        }

        static string FormatModLabel(ModRecord rec)
        {
            if (rec == null) return "";
            string suffix = "";
            if (rec.RequiresRestart && rec.Enabled != rec.Active)
                suffix = "  [REINICIAR]";
            else if (!string.IsNullOrEmpty(rec.LastError))
                suffix = "  [AVISO]";
            return (rec.Name ?? rec.Id) + suffix;
        }

        void SetDescriptionText(string msg)
        {
            if (m_descText == null) return;
            if (m_modsPanel != null && m_modsPanel.DescriptionBar != null && !m_modsPanel.DescriptionBar.activeSelf)
                m_modsPanel.DescriptionBar.SetActive(true);
            if (!m_descText.gameObject.activeSelf)
                m_descText.gameObject.SetActive(true);
            m_descText.text = msg ?? "";
        }

        protected override void UpdateController()
        {
            if (m_subController != null)
            {
                PanelController sub = m_subController;
                try { sub.Update(); }
                catch (Exception ex)
                {
                    Debug.LogWarning("[FarewellLoader] Erro no painel de opcoes; voltando para a lista: " + ex);
                    RecoverFromSubPanelFailure(sub);
                    SetDescriptionText("O painel de opções falhou e foi fechado. Veja o output_log.txt.");
                }
                return;
            }

            base.UpdateController();
            ApplicationManager app = ApplicationManager.Instance;
            PlayerInput pi = app != null ? app.PlayerInput : null;
            bool closePressed = (pi != null && pi.MenuClose != null && pi.MenuClose.WasPressed) || Input.GetKeyDown(KeyCode.Escape);
            if (closePressed)
            {
                if (pi != null && pi.MenuClose != null)
                    pi.MenuClose.ClearInputState();
                if (m_onBack != null)
                    m_onBack.Invoke();
                return;
            }

            bool dpadRight = pi != null && pi.DPadRight != null && pi.DPadRight.WasPressed;
            bool openCfg = Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.D) || dpadRight;
            if (openCfg && EventSystem.current != null && EventSystem.current.currentSelectedGameObject != null)
            {
                GameObject sel = EventSystem.current.currentSelectedGameObject;
                for (int i = 0; i < m_visibleButtons.Count; i++)
                {
                    if (m_visibleButtons[i] == sel)
                    {
                        if (dpadRight)
                            pi.DPadRight.ClearInputState();
                        m_selectedMod = m_visibleMods[i];
                        if (m_selectedMod != null)
                            m_selectedModId = m_selectedMod.Id;
                        OpenSelectedModConfig();
                        break;
                    }
                }
            }
        }
    }
}
