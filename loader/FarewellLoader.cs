using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

// Mod Loader In-Game 100% Proprietario do Farewell (Zero GVK / Zero BepInEx / Zero .exe externo).
// Chamado cirurgicamente por 1 unica instrucao `call System.Void FarewellLoader::Boot()`
// no final de ApplicationManager.Awake() na base limpa Steam (3939DA8A...).
public static class FarewellLoader
{
    public delegate void OpenUiCallback(int tabIndex);

    public sealed class ModRecord
    {
        public string Id;
        public string Name;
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
    static FarewellLoaderHost s_host;
    static OpenUiCallback s_openMainUi;
    static string s_iniPath;
    static readonly List<ModRecord> s_mods = new List<ModRecord>(8);
    static readonly Dictionary<string, bool> s_savedStates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

    public static bool IsInitialized { get { return s_initialized; } }
    public static int ModCount { get { return s_mods.Count; } }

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
        if (s_host != null)
            s_host.CloseFallbackOverlay();
    }

    public static void OpenModsUI(int preferredTab)
    {
        if (s_openMainUi != null)
        {
            try
            {
                s_openMainUi(preferredTab);
                return;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[FarewellLoader] Erro ao abrir UI principal: " + ex.Message);
            }
        }
        if (s_host != null)
            s_host.ToggleFallbackOverlay(true);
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
            if (enable) StartMod(m);
            else StopMod(m);
            return true;
        }
        return false;
    }

    public static void RefreshCatalog()
    {
        DiscoverMods();
    }

    internal static void InitializeAfterFirstFrame()
    {
        if (s_initialized) return;
        s_initialized = true;

        s_iniPath = Path.Combine(Application.dataPath, "Farewell_Loader.ini");
        LoadIni();
        DiscoverMods();

        for (int i = 0; i < s_mods.Count; i++)
        {
            if (s_mods[i].Enabled)
                StartMod(s_mods[i]);
        }
        SaveIni();
        Debug.Log("[FarewellLoader] Ativo (" + s_mods.Count + " mod(s) descobertos).");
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
                    if (!IsIgnoredDll(fn)) candidateDlls.Add(mDlls[j]);
                }
            }
        }

        // Garante que farewell.dll seja sempre o primeiro da lista
        candidateDlls.Sort(delegate(string a, string b)
        {
            bool aFw = string.Equals(Path.GetFileNameWithoutExtension(a), "farewell", StringComparison.OrdinalIgnoreCase);
            bool bFw = string.Equals(Path.GetFileNameWithoutExtension(b), "farewell", StringComparison.OrdinalIgnoreCase);
            if (aFw != bFw) return aFw ? -1 : 1;
            return string.Compare(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase);
        });

        for (int i = 0; i < candidateDlls.Count; i++)
        {
            string dll = candidateDlls[i];
            string id = Path.GetFileNameWithoutExtension(dll);
            if (FindRecord(id) != null) continue;

            ModRecord rec = new ModRecord
            {
                Id = id,
                Name = string.Equals(id, "farewell", StringComparison.OrdinalIgnoreCase) ? "Farewell Core" : id,
                DllPath = dll,
                Description = ReadModDescription(dll, id),
                Enabled = true,
                LastError = ""
            };

            bool savedOn;
            if (s_savedStates.TryGetValue(id, out savedOn))
                rec.Enabled = savedOn;
            else
                rec.Enabled = true;

            s_mods.Add(rec);
        }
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

    // Host MonoBehaviour: aguarda 1 frame, injeta botao nativo "MODS / FAREWELL" no MainMenuPanel e no ESC,
    // e oferece um painel fallback leve caso farewell.dll esteja desligado pelo usuario!
    internal sealed class FarewellLoaderHost : MonoBehaviour
    {
        static FieldInfo s_fiInGameCtrl;
        static FieldInfo s_fiInGamePanel;
        static FieldInfo s_fiSelectionIdx;
        static PropertyInfo s_piTerm;
        static bool s_reflReady;

        int m_frameDelay;
        float m_nextUiScan;
        MainMenuPanel m_hookedMainPanel;
        Button m_mainModsBtn;
        GenericSelectionPanel m_hookedPausePanel;
        Button m_pauseModsBtn;

        bool m_fallbackOpen;
        Rect m_fallbackRect = new Rect(120, 90, 520, 360);
        Vector2 m_fallbackScroll;

        public void ToggleFallbackOverlay(bool open)
        {
            m_fallbackOpen = open;
        }

        public void CloseFallbackOverlay()
        {
            m_fallbackOpen = false;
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

            if (m_fallbackOpen)
            {
                if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
                if (!Cursor.visible) Cursor.visible = true;
                if (Input.GetKeyDown(KeyCode.Escape)) m_fallbackOpen = false;
            }

            float now = Time.unscaledTime;
            if (now >= m_nextUiScan)
            {
                m_nextUiScan = now + 0.35f;
                TryInjectNativeMenuButtons();
            }
        }

        static void EnsureReflection()
        {
            if (s_reflReady) return;
            s_reflReady = true;
            try
            {
                s_fiInGameCtrl = typeof(GameState_Main).GetField("m_inGameMenuController", BindingFlags.Instance | BindingFlags.NonPublic);
                s_fiInGamePanel = typeof(InGameMenuPanelController).GetField("m_inGameMenuPanel", BindingFlags.Instance | BindingFlags.NonPublic);
                s_fiSelectionIdx = typeof(GenericSelectionPanel).GetField("m_selectionItemAllocationIndex", BindingFlags.Instance | BindingFlags.NonPublic);
            }
            catch { }
        }

        static void DisableLocalizeComponents(GameObject root)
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
                else if (ct.Name == "ShellUIButton")
                {
                    try
                    {
                        MethodInfo mi = ct.GetMethod("SetDescriptionLocalizationKey", BindingFlags.Instance | BindingFlags.Public);
                        if (mi != null) mi.Invoke(c, new object[] { "" });
                    }
                    catch { }
                }
            }
        }

        static void SetButtonText(GameObject root, string caption)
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

        void TryInjectNativeMenuButtons()
        {
            EnsureReflection();

            // 1. Menu Principal (MainMenuPanel)
            if (m_hookedMainPanel == null || m_mainModsBtn == null)
            {
                MainMenuPanel mainPanel = UnityEngine.Object.FindObjectOfType<MainMenuPanel>();
                if (mainPanel != null && mainPanel.OptionsButton != null)
                    InjectIntoMainMenu(mainPanel);
            }
            else if (m_mainModsBtn != null)
            {
                SetButtonText(m_mainModsBtn.gameObject, "MODS / FAREWELL");
            }

            // 2. Menu de Pausa ESC em Partida (GameState_Main -> InGameMenuPanelController -> GenericSelectionPanel)
            ApplicationManager app = ApplicationManager.Instance;
            GameState_Main gsMain = app != null ? app.State as GameState_Main : null;
            if (gsMain != null && s_fiInGameCtrl != null && s_fiInGamePanel != null)
            {
                object ctrl = s_fiInGameCtrl.GetValue(gsMain);
                if (ctrl != null)
                {
                    GenericSelectionPanel pausePanel = s_fiInGamePanel.GetValue(ctrl) as GenericSelectionPanel;
                    if (pausePanel != null && (m_hookedPausePanel != pausePanel || m_pauseModsBtn == null))
                        InjectIntoPauseMenu(pausePanel, ctrl);
                    else if (m_pauseModsBtn != null && pausePanel != null && pausePanel.gameObject.activeInHierarchy)
                        SetButtonText(m_pauseModsBtn.gameObject, "MODS / FAREWELL");
                }
            }
        }

        void InjectIntoMainMenu(MainMenuPanel mainPanel)
        {
            try
            {
                Transform existing = mainPanel.OptionsButton.transform.parent != null
                    ? mainPanel.OptionsButton.transform.parent.Find("Farewell_MainMenuModsBtn")
                    : null;
                if (existing != null)
                {
                    m_hookedMainPanel = mainPanel;
                    m_mainModsBtn = existing.GetComponentInChildren<Button>(true);
                    return;
                }

                Button template = mainPanel.OptionsButton;
                GameObject clone = (GameObject)UnityEngine.Object.Instantiate(template.gameObject);
                clone.name = "Farewell_MainMenuModsBtn";
                clone.transform.SetParent(template.transform.parent, false);
                clone.transform.localScale = template.transform.localScale;
                clone.SetActive(true);

                // Posiciona logo abaixo de Options (ou imediatamente acima de ExitButton)
                if (mainPanel.ExitButton != null && mainPanel.ExitButton.transform.parent == template.transform.parent)
                {
                    int exitIdx = mainPanel.ExitButton.transform.GetSiblingIndex();
                    clone.transform.SetSiblingIndex(Mathf.Max(0, exitIdx));
                }
                else
                {
                    clone.transform.SetSiblingIndex(template.transform.GetSiblingIndex() + 1);
                }

                // Se nao houver LayoutGroup automatico no pai, desloca suavemente no eixo Y
                LayoutGroup lg = template.transform.parent != null ? template.transform.parent.GetComponent<LayoutGroup>() : null;
                if (lg == null)
                {
                    RectTransform rtOpt = template.GetComponent<RectTransform>();
                    RectTransform rtClone = clone.GetComponent<RectTransform>();
                    if (rtOpt != null && rtClone != null)
                    {
                        float stepY = rtOpt.sizeDelta.y > 4f ? (rtOpt.sizeDelta.y + 8f) : 46f;
                        if (mainPanel.CreditsButton != null && mainPanel.CreditsButton.gameObject.activeSelf)
                        {
                            RectTransform rtCred = mainPanel.CreditsButton.GetComponent<RectTransform>();
                            if (rtCred != null)
                                stepY = Mathf.Abs(rtOpt.anchoredPosition.y - rtCred.anchoredPosition.y);
                        }
                        if (stepY < 24f) stepY = 44f;
                        rtClone.anchoredPosition = new Vector2(rtOpt.anchoredPosition.x, rtOpt.anchoredPosition.y - stepY);
                    }
                }

                SetButtonText(clone, "MODS / FAREWELL");

                Button btn = clone.GetComponent<Button>();
                if (btn != null)
                {
                    btn.onClick = new Button.ButtonClickedEvent();
                    btn.onClick.AddListener(delegate { OpenModsUI(-1); });
                }

                m_hookedMainPanel = mainPanel;
                m_mainModsBtn = btn;
                Debug.Log("[FarewellLoader] Botao nativo 'MODS / FAREWELL' integrado ao Menu Principal.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[FarewellLoader] Falha ao injetar botao no MainMenuPanel: " + ex.Message);
            }
        }

        void InjectIntoPauseMenu(GenericSelectionPanel pausePanel, object inGameController)
        {
            try
            {
                if (pausePanel.SelectionItems == null || pausePanel.SelectionItems.Length == 0)
                    return;

                GenericSelectionItem targetItem = null;

                // 1) Tenta usar um slot nativo livre no pool de SelectionItems do GenericSelectionPanel!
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
                else
                {
                    // 2) Se todos os slots do array estiverem ocupados, clona o primeiro item no mesmo container!
                    GenericSelectionItem tpl = pausePanel.SelectionItems[0];
                    if (tpl != null && tpl.transform.parent != null)
                    {
                        Transform found = tpl.transform.parent.Find("Farewell_PauseModsItem");
                        if (found != null)
                        {
                            targetItem = found.GetComponent<GenericSelectionItem>();
                        }
                        else
                        {
                            GameObject cloneGo = (GameObject)UnityEngine.Object.Instantiate(tpl.gameObject);
                            cloneGo.name = "Farewell_PauseModsItem";
                            cloneGo.transform.SetParent(tpl.transform.parent, false);
                            cloneGo.transform.localScale = tpl.transform.localScale;
                            cloneGo.SetActive(true);
                            targetItem = cloneGo.GetComponent<GenericSelectionItem>();
                        }
                    }
                }

                if (targetItem == null || targetItem.Button == null) return;

                // Posiciona antes do botao Sair (ultimo item ativo) para ficar ergonomico no menu ESC
                Transform parent = targetItem.transform.parent;
                if (parent != null && parent.childCount >= 2)
                {
                    int lastActiveIdx = -1;
                    for (int i = 0; i < parent.childCount; i++)
                    {
                        Transform ch = parent.GetChild(i);
                        if (ch != targetItem.transform && ch.gameObject.activeSelf)
                            lastActiveIdx = i;
                    }
                    if (lastActiveIdx > 0)
                        targetItem.transform.SetSiblingIndex(lastActiveIdx);
                }

                if (targetItem.Checkbox != null)
                    targetItem.Checkbox.SetActive(false);

                SetButtonText(targetItem.gameObject, "MODS / FAREWELL");
                if (targetItem.Label != null)
                    targetItem.Label.text = "MODS / FAREWELL";

                MethodInfo closePause = inGameController != null
                    ? inGameController.GetType().GetMethod("CloseInGameMenuPanel", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                    : null;

                targetItem.Button.onClick = new Button.ButtonClickedEvent();
                targetItem.Button.onClick.AddListener(delegate
                {
                    if (closePause != null)
                    {
                        try { closePause.Invoke(inGameController, null); } catch { }
                    }
                    OpenModsUI(-1);
                });

                m_hookedPausePanel = pausePanel;
                m_pauseModsBtn = targetItem.Button;
                Debug.Log("[FarewellLoader] Botao nativo 'MODS / FAREWELL' integrado ao Menu de Pausa (ESC).");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[FarewellLoader] Falha ao injetar botao no InGameMenuPanel: " + ex.Message);
            }
        }

        // Painel fallback enxuto caso o usuario tenha desligado farewell.dll na lista de mods e queira religa-lo!
        void OnGUI()
        {
            if (!m_fallbackOpen) return;
            GUI.depth = -1200;
            m_fallbackRect.x = Mathf.Clamp(m_fallbackRect.x, 12f, Mathf.Max(12f, Screen.width - m_fallbackRect.width - 12f));
            m_fallbackRect.y = Mathf.Clamp(m_fallbackRect.y, 12f, Mathf.Max(12f, Screen.height - m_fallbackRect.height - 12f));
            m_fallbackRect = GUI.Window(984512, m_fallbackRect, DrawFallbackWindow, "FAREWELL MOD LOADER (Base Limpa)");

            Event e = Event.current;
            if (e != null && (e.isMouse || e.type == EventType.ScrollWheel) && m_fallbackRect.Contains(e.mousePosition))
                e.Use();
        }

        void DrawFallbackWindow(int id)
        {
            GUILayout.BeginVertical();
            GUILayout.Label("Gerencie os mods descobertos em Plugins/ e Farewell/Mods/:");
            GUILayout.Space(6f);

            m_fallbackScroll = GUILayout.BeginScrollView(m_fallbackScroll, GUILayout.Height(245f));
            for (int i = 0; i < s_mods.Count; i++)
            {
                ModRecord m = s_mods[i];
                GUILayout.BeginVertical("box");
                GUILayout.BeginHorizontal();
                GUILayout.Label(m.Name + (m.Active ? "  [ATIVO]" : "  [PARADO]"));
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(m.Enabled ? "Desativar" : "Ativar", GUILayout.Width(95f)))
                {
                    SetModEnabled(m.Id, !m.Enabled);
                    if (s_openMainUi != null && m.Active && string.Equals(m.Id, "farewell", StringComparison.OrdinalIgnoreCase))
                    {
                        m_fallbackOpen = false;
                        OpenModsUI(-1);
                    }
                }
                GUILayout.EndHorizontal();
                if (!string.IsNullOrEmpty(m.Description))
                    GUILayout.Label(m.Description);
                if (!string.IsNullOrEmpty(m.LastError))
                    GUILayout.Label("Aviso: " + m.LastError);
                GUILayout.EndVertical();
            }
            GUILayout.EndScrollView();

            GUILayout.Space(6f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Recarregar Lista", GUILayout.Height(28f)))
                RefreshCatalog();
            if (GUILayout.Button("Fechar", GUILayout.Width(110f), GUILayout.Height(28f)))
                m_fallbackOpen = false;
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            GUI.DragWindow(new Rect(0f, 0f, 520f, 24f));
        }
    }
}
