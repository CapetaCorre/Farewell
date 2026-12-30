using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using HarmonyLib;
using InControl;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Debug = UnityEngine.Debug;

// Dois jogadores no mesmo PC, um em cada monitor: abre uma segunda copia do jogo no outro monitor
// e junta as duas numa sala privada do coop. Cada copia so escuta o dispositivo do seu jogador.
public static class DuplaLocal
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    const string ArgPrefix = "-farewell-p2=";
    const string ButtonName = "Farewell_DuplaBtn";
    public const string Keyboard = "teclado";
    public const string AnyPad = "controle";

    // Copia 2
    static bool s_parsed, s_second;
    static string s_room = "", s_myDevice = "", s_otherDevice = "";
    static int s_parentPid;
    static IntPtr s_parentWindow;
    static Rect s_screen;
    static bool s_light, s_mute, s_focusGiven, s_joined;
    static int s_prefW, s_prefH, s_prefFull;
    static float s_nextWindow, s_nextJoin, s_joinDeadline, s_aloneSince = -1f, s_outSince = -1f;

    // Copia 1
    static Process s_child;
    static bool s_hosting, s_roomSeen, s_partnerSeen;
    static bool s_wasFullscreen;
    static int s_oldW, s_oldH;
    static IntPtr s_window;
    static float s_hostStart, s_nextHostCheck, s_nextButtonCheck;

    // Escolhas da tela
    public static string Device1 = Keyboard, Device2 = AnyPad;
    public static bool Light2 = true, Mute2 = true;

    static readonly FieldInfo s_fiActive = typeof(InputManager).GetField("activeDevice", Any);
    static bool s_applied, s_filterOk, s_saveGuardOk;

    public static bool IsSecond { get { Parse(); return s_second; } }
    public static bool IsHosting { get { return s_hosting; } }
    public static bool Active { get { return IsSecond || s_hosting; } }
    public static bool LightGraphics { get { return IsSecond && s_light; } }
    public static bool PartnerInRoom { get { return Active && PhotonNetwork.inRoom && !PhotonNetwork.offlineMode && PhotonNetwork.room != null && PhotonNetwork.room.playerCount == 2; } }

    static InputDevice s_cachedPad;
    static float s_nextPadSearch;
    static int s_pid;
    static int Pid { get { if (s_pid == 0) using (Process p = Process.GetCurrentProcess()) s_pid = p.Id; return s_pid; } }
    static int s_cachedPadDeviceCount = -1;
    static string s_cachedPadKey, s_cachedPadOtherKey;

    static void Parse()
    {
        if (s_parsed) return;
        s_parsed = true;
        try
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            foreach (string a in Environment.GetCommandLineArgs())
            {
                if (!a.StartsWith(ArgPrefix, StringComparison.Ordinal)) continue;
                string[] p = Encoding.UTF8.GetString(Convert.FromBase64String(a.Substring(ArgPrefix.Length))).Split('\n');
                if (p.Length < 14) continue;
                s_room = p[0];
                s_parentPid = int.Parse(p[1], inv);
                s_parentWindow = new IntPtr(long.Parse(p[2], inv));
                s_screen = new Rect(int.Parse(p[3], inv), int.Parse(p[4], inv), int.Parse(p[5], inv), int.Parse(p[6], inv));
                s_myDevice = p[7];
                s_otherDevice = p[8];
                s_light = p[9] == "1";
                s_mute = p[10] == "1";
                s_prefW = int.Parse(p[11], inv);
                s_prefH = int.Parse(p[12], inv);
                s_prefFull = int.Parse(p[13], inv);
                s_second = true;
            }
        }
        catch (Exception ex)
        {
            Debug.LogError("[Farewell/Dupla] Argumento da copia 2 invalido: " + ex.Message);
        }
    }

    public static void Apply(Harmony harmony)
    {
        if (s_applied || harmony == null) return;
        s_applied = true;
        s_filterOk = s_fiActive != null && Patch(harmony, typeof(InputManager), "UpdateActiveDevice", "PrefixActiveDevice", null);
        Patch(harmony, typeof(ConnectionManager), "GetDesiredRoomName", null, "PostfixRoomName");
        if (!IsSecond) return;

        // A copia 2 le o mesmo save e nunca grava nada nele.
        s_saveGuardOk = Patch(harmony, typeof(SteamInterface), "IOnlineService.CloudStorageWrite", "PrefixSkipTrue", null)
            & Patch(harmony, typeof(SteamInterface), "IOnlineService.UnlockAchievement", "PrefixSkipTrue", null)
            & Patch(harmony, typeof(SteamInterface), "IOnlineService.ResetAllStats", "PrefixSkipTrue", null);
        Patch(harmony, typeof(SteamInterface), "IOnlineService.GetLocalUserDisplayName", null, "PostfixName");
        if (!s_saveGuardOk) { Die("nao consegui proteger o save"); return; }

        // Os argumentos -screen-* ficam gravados como resolucao padrao do jogo: devolve os do jogador 1.
        PlayerPrefs.SetInt("Screenmanager Resolution Width", s_prefW);
        PlayerPrefs.SetInt("Screenmanager Resolution Height", s_prefH);
        PlayerPrefs.SetInt("Screenmanager Is Fullscreen mode", s_prefFull);
        PlayerPrefs.Save();
        s_joinDeadline = Time.realtimeSinceStartup + 150f;
        Debug.Log("[Farewell/Dupla] Copia 2, dispositivo: " + s_myDevice);
    }

    static bool Patch(Harmony harmony, Type type, string method, string prefix, string postfix)
    {
        try
        {
            MethodInfo target = type.GetMethod(method, Any | BindingFlags.DeclaredOnly);
            if (target == null) throw new MissingMethodException(type.Name, method);
            harmony.Patch(target,
                prefix != null ? new HarmonyMethod(typeof(DuplaLocal), prefix) : null,
                postfix != null ? new HarmonyMethod(typeof(DuplaLocal), postfix) : null, null, null, null);
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/Dupla] Falha em " + type.Name + "." + method + ": " + ex.Message);
            return false;
        }
    }

    static bool PrefixSkipTrue(ref bool __result) { __result = true; return false; }
    static void PostfixName(ref string __result) { __result = "Jogador 2"; }
    static void PostfixRoomName(ref string __result) { if (s_hosting) __result = s_room; }

    // ---- Quem usa qual controle ----

    static bool PrefixActiveDevice()
    {
        if (!Active || s_fiActive == null) return true;
        InputDevice mine = MyPad();
        if (!ReferenceEquals(InputManager.ActiveDevice, mine ?? InputDevice.Null)) s_fiActive.SetValue(null, mine);
        return false;
    }

    // Controle desta copia, ou null se for teclado ou se ele estiver desligado.
    public static InputDevice MyPad()
    {
        if (s_myDevice == Keyboard) return null;
        IList<InputDevice> devs = InputManager.Devices;
        int devCount = devs != null ? devs.Count : 0;
        if (s_cachedPad != null && s_cachedPadKey == s_myDevice && s_cachedPadOtherKey == s_otherDevice
            && devCount == s_cachedPadDeviceCount && devs != null && devs.Contains(s_cachedPad))
        {
            return s_cachedPad;
        }
        // Controle desligado: isto roda a cada quadro, entao so procura de novo se a lista mudar ou 2x por segundo.
        if (s_cachedPad == null && s_cachedPadKey == s_myDevice && s_cachedPadOtherKey == s_otherDevice
            && devCount == s_cachedPadDeviceCount && Time.realtimeSinceStartup < s_nextPadSearch)
            return null;
        s_nextPadSearch = Time.realtimeSinceStartup + 0.5f;
        InputDevice resolved = null;
        List<InputDevice> pads = Pads();
        for (int i = 0; i < pads.Count; i++)
            if (Key(pads, i) == s_myDevice) { resolved = pads[i]; break; }
        if (resolved == null && s_myDevice == AnyPad)
        {
            for (int i = 0; i < pads.Count; i++)
                if (Key(pads, i) != s_otherDevice) { resolved = pads[i]; break; }
        }
        s_cachedPad = resolved;
        s_cachedPadDeviceCount = devCount;
        s_cachedPadKey = s_myDevice;
        s_cachedPadOtherKey = s_otherDevice;
        return resolved;
    }

    // DualSense primeiro: com o Steam Input ligado, o mesmo controle aparece de novo como XInput.
    public static List<InputDevice> Pads()
    {
        List<InputDevice> list = new List<InputDevice>();
        if (InputManager.Devices == null) return list;
        foreach (InputDevice d in InputManager.Devices) if (d is DualSenseDevice) list.Add(d);
        foreach (InputDevice d in InputManager.Devices) if (d != null && !(d is DualSenseDevice)) list.Add(d);
        return list;
    }

    static string Key(List<InputDevice> pads, int index)
    {
        string id = pads[index].Name + "|" + pads[index].Meta;
        int same = 0;
        for (int i = 0; i < index; i++) if (pads[i].Name + "|" + pads[i].Meta == id) same++;
        return same == 0 ? id : id + "|" + same;
    }

    public static List<KeyValuePair<string, string>> Options()
    {
        List<KeyValuePair<string, string>> o = new List<KeyValuePair<string, string>>();
        o.Add(new KeyValuePair<string, string>(Keyboard, "TECLADO E MOUSE"));
        List<InputDevice> pads = Pads();
        for (int i = 0; i < pads.Count; i++)
        {
            string name = pads[i] is DualSenseDevice ? "DUALSENSE" : pads[i] is XInputDevice ? "XBOX" : pads[i].Name.ToUpper();
            o.Add(new KeyValuePair<string, string>(Key(pads, i), "CONTROLE " + (i + 1) + " (" + name + ")"));
        }
        if (pads.Count < 2) o.Add(new KeyValuePair<string, string>(AnyPad, "CONTROLE (LIGUE AGORA)"));
        return o;
    }

    public static void PickDefaults()
    {
        List<KeyValuePair<string, string>> o = Options();
        Device1 = o.Count > 2 && o[2].Key != AnyPad ? o[1].Key : Keyboard;
        Device2 = Device1 == Keyboard ? o[1].Key : o[2].Key;
    }

    public static string Label(string device)
    {
        foreach (KeyValuePair<string, string> o in Options()) if (o.Key == device) return o.Value;
        return "CONTROLE DESLIGADO";
    }

    public static string NextDevice(string device)
    {
        List<KeyValuePair<string, string>> o = Options();
        int i = o.FindIndex(delegate(KeyValuePair<string, string> k) { return k.Key == device; });
        return o[(i + 1) % o.Count].Key;
    }

    // ---- Jogador 1: abre a sala e a segunda copia ----

    public static void Open()
    {
        PickDefaults();
        HordaSolo.ChangeState(new GameState_Dupla());
    }

    public static bool StartMatch(out string error)
    {
        error = null;
        if (Device1 == Device2) { error = "Os dois jogadores estão no mesmo dispositivo. Troque um deles."; return false; }
        if (!s_filterOk) { error = "Não consegui separar os controles nesta versão do jogo."; return false; }
        List<Rect> others = new List<Rect>();
        Rect myScreen = new Rect();
        IntPtr me = FindWindow(Pid);
        IntPtr mine = MonitorFromWindow(me, 2);
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr m, IntPtr dc, ref RECT r, IntPtr l)
        {
            Rect area = new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
            if (m != mine) others.Add(area); else myScreen = area;
            return true;
        }, IntPtr.Zero);
        if (others.Count == 0) { error = "Não achei um segundo monitor ligado."; return false; }

        StopChild();
        Rect s = others[0];
        s_room = "farewell." + Guid.NewGuid().ToString("N");
        s_myDevice = Device1;
        s_otherDevice = Device2;
        string payload = string.Join("\n", new string[]
        {
            s_room, Pid.ToString(), me.ToInt64().ToString(),
            ((int)s.x).ToString(), ((int)s.y).ToString(), ((int)s.width).ToString(), ((int)s.height).ToString(),
            Device2, Device1, Light2 ? "1" : "0", Mute2 ? "1" : "0",
            PlayerPrefs.GetInt("Screenmanager Resolution Width", Screen.width).ToString(),
            PlayerPrefs.GetInt("Screenmanager Resolution Height", Screen.height).ToString(),
            PlayerPrefs.GetInt("Screenmanager Is Fullscreen mode", Screen.fullScreen ? 1 : 0).ToString()
        });
        try
        {
            string root = Path.GetDirectoryName(Application.dataPath.Replace('/', '\\'));
            ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(root, "rwby-ge.exe"));
            psi.WorkingDirectory = root;
            psi.UseShellExecute = false;
            psi.Arguments = "-popupwindow -screen-fullscreen 0 -screen-width " + (int)s.width + " -screen-height " + (int)s.height
                + " -logFile \"" + Path.Combine(Path.Combine(Application.dataPath, "Farewell"), "jogador2.log").Replace('/', '\\') + "\" "
                + ArgPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(payload));
            // Sem isto a Steam mandaria reabrir pelo cliente em vez de aceitar a segunda copia.
            psi.EnvironmentVariables["SteamAppId"] = "418340";
            psi.EnvironmentVariables["SteamGameId"] = "418340";
            List<string> doorstop = new List<string>();
            foreach (string k in psi.EnvironmentVariables.Keys)
                if (k.StartsWith("DOORSTOP", StringComparison.OrdinalIgnoreCase)) doorstop.Add(k);
            foreach (string k in doorstop) psi.EnvironmentVariables.Remove(k);
            s_child = Process.Start(psi);
        }
        catch (Exception ex)
        {
            Debug.LogError("[Farewell/Dupla] Nao abriu a copia 2: " + ex);
            error = "Não consegui abrir o jogo no segundo monitor.";
            return false;
        }
        // Em tela cheia o jogo minimiza quando o outro monitor ganha o foco: fica em janela sem borda.
        s_window = me;
        s_screen = myScreen;
        s_wasFullscreen = Screen.fullScreen;
        s_oldW = Screen.width;
        s_oldH = Screen.height;
        s_oldStyle = GetWindowLong(me, -16);
        GetWindowRect(me, out s_oldRect);
        if (s_wasFullscreen || s_oldW != (int)myScreen.width || s_oldH != (int)myScreen.height)
            Screen.SetResolution((int)myScreen.width, (int)myScreen.height, false);
        s_hosting = true;
        s_roomSeen = s_partnerSeen = false;
        s_hostStart = Time.realtimeSinceStartup;
        Debug.Log("[Farewell/Dupla] Copia 2 aberta (pid " + s_child.Id + ") em " + s);
        HordaSolo.ChangeState(new GameState_CreateMatch(true, ConnectionManager.RoomPrivacy.Private,
            CampaignDefinition.CampaignStyle.Campaign, delegate { EndHosting(null); HordaSolo.BackToMainMenu(); }));
        return true;
    }

    static int s_oldStyle;
    static RECT s_oldRect;

    static void StopChild()
    {
        try
        {
            if (s_child != null)
            {
                if (!s_child.HasExited) s_child.Kill();
                s_child.Dispose();
            }
        }
        catch { }
        s_child = null;
    }

    static void EndHosting(string notice)
    {
        if (!s_hosting) return;
        s_hosting = false;
        Missoes.Arm(-1);
        StopChild();
        if (s_wasFullscreen) Screen.SetResolution(s_oldW, s_oldH, true);
        else
        {
            if (Screen.width != s_oldW || Screen.height != s_oldH) Screen.SetResolution(s_oldW, s_oldH, false);
            if (s_window != IntPtr.Zero)
            {
                SetWindowLong(s_window, -16, s_oldStyle);
                SetWindowPos(s_window, IntPtr.Zero, s_oldRect.Left, s_oldRect.Top, s_oldRect.Right - s_oldRect.Left, s_oldRect.Bottom - s_oldRect.Top, 0x0034);
            }
        }
        Debug.Log("[Farewell/Dupla] Encerrada. " + notice);
        if (notice != null && Farewell.ActiveInstance != null) Farewell.ActiveInstance.NotifyPublic(notice);
    }

    public static void Shutdown() { EndHosting(null); }

    public static void Tick(bool enabled = true)
    {
        if (IsSecond) { TickSecond(); return; }
        TickButton(enabled);
        if (!s_hosting || Time.realtimeSinceStartup < s_nextHostCheck) return;
        s_nextHostCheck = Time.realtimeSinceStartup + 0.5f;
        if (!Screen.fullScreen) PlaceWindow(s_window, true);
        ApplicationManager app = ApplicationManager.Instance;
        if (PhotonNetwork.inRoom) s_roomSeen = true;
        if (PartnerInRoom && !s_partnerSeen)
        {
            s_partnerSeen = true;
            if (Farewell.ActiveInstance != null) Farewell.ActiveInstance.NotifyPublic("Jogador 2 entrou na sala");
        }
        bool gone = true;
        try { gone = s_child == null || s_child.HasExited; } catch { }
        if (gone) EndHosting("O jogo do Jogador 2 fechou");
        else if (app != null && app.State is GameState_MainMenu && (s_roomSeen || Time.realtimeSinceStartup - s_hostStart > 20f)) EndHosting(null);
        else if (!s_partnerSeen && Time.realtimeSinceStartup - s_hostStart > 180f)
            EndHosting("O Jogador 2 não conseguiu entrar. Confira a internet.");
    }

    static void TickButton(bool enabled)
    {
        if (Time.unscaledTime < s_nextButtonCheck) return;
        s_nextButtonCheck = Time.unscaledTime + 0.25f;
        ApplicationManager app = ApplicationManager.Instance;
        if (app == null || !(app.State is GameState_MainMenu)) return;
        MainMenuPanel panel = HordaSolo.GetMainMenuPanel();
        if (panel != null) HordaSolo.EnsureMenuButton(panel, ButtonName, "2 JOGADORES • 2 MONITORES", enabled, Open);
    }

    // ---- Copia 2 ----

    static void Die(string why)
    {
        // Kill em vez de Quit: ao sair normalmente o Unity regravaria as preferencias do jogo.
        Debug.Log("[Farewell/Dupla] Copia 2 encerrada: " + why);
        Process.GetCurrentProcess().Kill();
    }

    static void TickSecond()
    {
        float now = Time.realtimeSinceStartup;
        if (s_mute) AudioListener.volume = 0f;
        if (now >= s_nextWindow)
        {
            s_nextWindow = now + 1f;
            if (!ParentAlive()) { Die("o jogador 1 fechou o jogo"); return; }
            IntPtr w = FindWindow(Pid);
            PlaceWindow(w, false);
            // O teclado vai para a janela em foco: devolve ao jogador 1 quando este joga no controle.
            if (!s_focusGiven && s_myDevice != Keyboard && w != IntPtr.Zero && GetForegroundWindow() == w)
                s_focusGiven = SetForegroundWindow(s_parentWindow);
        }
        ApplicationManager app = ApplicationManager.Instance;
        if (app == null) return;
        if (PhotonNetwork.inRoom)
        {
            s_joined = true;
            s_outSince = -1f;
            if (PhotonNetwork.room != null && PhotonNetwork.room.playerCount > 1) s_aloneSince = -1f;
            else if (s_aloneSince < 0f) s_aloneSince = now;
            else if (now - s_aloneSince > 5f) Die("o jogador 1 saiu da sala");
            return;
        }
        if (s_joined)
        {
            if (s_outSince < 0f) { s_outSince = now; s_joinDeadline = now + 45f; }
            else if (now - s_outSince > 4f) s_joined = false;
            return;
        }
        if (now > s_joinDeadline) { Die("nao entrou na sala a tempo"); return; }
        if (now < s_nextJoin || app.Profile == null || !app.Profile.Initialized || !(app.State is GameState_MainMenu)) return;
        s_nextJoin = now + 4f;
        Debug.Log("[Farewell/Dupla] Entrando na sala");
        HordaSolo.ChangeState(new GameState_JoinTargetMatch(s_room, delegate
        {
            s_nextJoin = Time.realtimeSinceStartup + 3f;
            HordaSolo.BackToMainMenu();
        }));
    }

    static bool ParentAlive()
    {
        IntPtr h = OpenProcess(0x00100000, false, s_parentPid);
        if (h == IntPtr.Zero) return false;
        bool alive = WaitForSingleObject(h, 0) == 0x102;
        CloseHandle(h);
        return alive;
    }

    static void PlaceWindow(IntPtr w, bool stripBorder)
    {
        if (w == IntPtr.Zero || IsIconic(w)) return;
        const int borders = 0x00CF0000;
        int style = GetWindowLong(w, -16);
        bool redraw = stripBorder && (style & borders) != 0;
        if (redraw) SetWindowLong(w, -16, style & ~borders);
        RECT r;
        GetWindowRect(w, out r);
        if (redraw || r.Left != (int)s_screen.x || r.Top != (int)s_screen.y || r.Right - r.Left != (int)s_screen.width || r.Bottom - r.Top != (int)s_screen.height)
            SetWindowPos(w, IntPtr.Zero, (int)s_screen.x, (int)s_screen.y, (int)s_screen.width, (int)s_screen.height, 0x0034);
    }

    // ---- Windows ----

    static IntPtr FindWindow(int pid)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            uint p;
            GetWindowThreadProcessId(h, out p);
            if (p != pid || !IsWindowVisible(h)) return true;
            StringBuilder c = new StringBuilder(64);
            GetClassName(h, c, 64);
            if (c.ToString() != "UnityWndClass") return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }
    delegate bool MonitorProc(IntPtr monitor, IntPtr dc, ref RECT rect, IntPtr data);
    delegate bool WindowProc(IntPtr window, IntPtr data);

    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc proc, IntPtr data);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowProc proc, IntPtr data);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder text, int max);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out RECT rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
}

public sealed class GameState_Dupla : GameState_OfflineShellUI
{
    protected override PanelController CreatePanelController()
    {
        UIManager ui = UIManager.Instance;
        return new DuplaPanel(ui.CreatePanel<GenericSelectionPanel>(ui.PanelPrefabs.GenericSelectionPanel));
    }
}

public sealed class DuplaPanel : PanelController
{
    readonly GenericSelectionPanel panel;
    GenericSelectionItem p1, p2, gfx, sound, mission;

    public DuplaPanel(GenericSelectionPanel p) : base(p) { panel = p; }

    public override void Initialize()
    {
        base.Initialize();
        HordaSoloPanel.SetTitle(panel.TitlePrefaceLocalization, panel.TitlePrefaceLabel, "UM MONITOR PARA CADA");
        HordaSoloPanel.SetTitle(panel.TitleLocalization, panel.TitleLabel, "2 JOGADORES");
        Add("COMEÇAR", delegate
        {
            string error;
            if (!DuplaLocal.StartMatch(out error) && Farewell.ActiveInstance != null) Farewell.ActiveInstance.NotifyPublic(error);
        });
        p1 = Add("", delegate { DuplaLocal.Device1 = DuplaLocal.NextDevice(DuplaLocal.Device1); Refresh(); });
        p2 = Add("", delegate { DuplaLocal.Device2 = DuplaLocal.NextDevice(DuplaLocal.Device2); Refresh(); });
        gfx = Add("", delegate { DuplaLocal.Light2 = !DuplaLocal.Light2; Refresh(); });
        sound = Add("", delegate { DuplaLocal.Mute2 = !DuplaLocal.Mute2; Refresh(); });
        mission = Add("", delegate
        {
            Missoes.Arm(Missoes.Armed + 1 < Missoes.All.Length ? Missoes.Armed + 1 : -1);
            Refresh();
        });
        Missoes.Arm(-1);
        Refresh();
        panel.BackButton.onClick.AddListener(HordaSolo.BackToMainMenu);
    }

    protected override void UpdateController()
    {
        base.UpdateController();
        PlayerInput input = ApplicationManager.Instance.PlayerInput;
        if (input == null || !input.MenuClose.WasPressed) return;
        input.MenuClose.ClearInputState();
        HordaSolo.BackToMainMenu();
    }

    GenericSelectionItem Add(string text, UnityAction onClick)
    {
        GenericSelectionItem item = panel.AllocateGenericSelectionItem();
        if (item == null) return null;
        if (item.Checkbox != null) item.Checkbox.SetActive(false);
        HordaSolo.SetLabel(item.gameObject, text);
        item.Button.SetDescriptionLocalizationKey("");
        item.Button.onClick.AddListener(onClick);
        return item;
    }

    void Refresh()
    {
        Set(p1, "JOGADOR 1: " + DuplaLocal.Label(DuplaLocal.Device1));
        Set(p2, "JOGADOR 2: " + DuplaLocal.Label(DuplaLocal.Device2));
        Set(gfx, "GRÁFICOS DO JOGADOR 2: " + (DuplaLocal.Light2 ? "LEVES" : "IGUAIS AOS MEUS"));
        Set(mission, "MISSÃO: " + (Missoes.Armed < 0 ? "NENHUMA" : Missoes.All[Missoes.Armed].Name + " (ESCOLHA UM MAPA DE HORDA)"));
        Set(sound, "SOM DO JOGADOR 2: " + (DuplaLocal.Mute2 ? "DESLIGADO" : "LIGADO"));
    }

    static void Set(GenericSelectionItem item, string text)
    {
        if (item != null) HordaSolo.SetLabel(item.gameObject, text);
    }
}
