using System;
using System.Reflection;

// Ponte por reflexao leve entre farewell.dll (em Plugins/) e FarewellLoader.dll (em Managed/),
// permitindo que farewell.dll funcione tanto carregado pelo FarewellLoader quanto isoladamente sem dependencia rigida!
internal static class FarewellLoaderBridge
{
    delegate void OpenUiDelegate(int tabIndex);

    static bool s_resolved;
    static Type s_loaderType;
    static PropertyInfo s_piModCount;
    static PropertyInfo s_piIsNativeUiOpen;
    static MethodInfo s_miRegisterUi;
    static MethodInfo s_miGetModInfo;
    static MethodInfo s_miSetModEnabled;
    static MethodInfo s_miRefresh;
    static MethodInfo s_miGetSyncedModsHash;
    static MethodInfo s_miRequestRestart;
    static MethodInfo s_miIsModuleEnabled;
    static MethodInfo s_miRegisterModuleListener;
    static MethodInfo s_miRegisterModConfig;

    static void EnsureResolved()
    {
        if (s_resolved) return;
        s_resolved = true;
        try
        {
            Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < asms.Length; i++)
            {
                Type t = asms[i].GetType("FarewellLoader", false);
                if (t != null)
                {
                    s_loaderType = t;
                    break;
                }
            }
            if (s_loaderType == null) return;

            s_piModCount = s_loaderType.GetProperty("ModCount", BindingFlags.Public | BindingFlags.Static);
            s_piIsNativeUiOpen = s_loaderType.GetProperty("IsNativeUiOpen", BindingFlags.Public | BindingFlags.Static);
            s_miRegisterUi = s_loaderType.GetMethod("RegisterMainUI", BindingFlags.Public | BindingFlags.Static);
            s_miGetModInfo = s_loaderType.GetMethod("GetModInfo", BindingFlags.Public | BindingFlags.Static);
            s_miSetModEnabled = s_loaderType.GetMethod("SetModEnabled", BindingFlags.Public | BindingFlags.Static);
            s_miRefresh = s_loaderType.GetMethod("RefreshCatalog", BindingFlags.Public | BindingFlags.Static);
            s_miGetSyncedModsHash = s_loaderType.GetMethod("GetSyncedModsHash", BindingFlags.Public | BindingFlags.Static);
            s_miRequestRestart = s_loaderType.GetMethod("RequestRestartGame", BindingFlags.Public | BindingFlags.Static);
            s_miIsModuleEnabled = s_loaderType.GetMethod("IsModuleEnabled", BindingFlags.Public | BindingFlags.Static);
            s_miRegisterModuleListener = s_loaderType.GetMethod("RegisterModuleListener", BindingFlags.Public | BindingFlags.Static);
            s_miRegisterModConfig = s_loaderType.GetMethod("RegisterModConfigPanel", BindingFlags.Public | BindingFlags.Static);
        }
        catch { }
    }

    public static bool IsLoaderAvailable()
    {
        EnsureResolved();
        return s_loaderType != null;
    }

    public static bool IsNativeUiOpen()
    {
        EnsureResolved();
        if (s_piIsNativeUiOpen == null) return false;
        try { return (bool)s_piIsNativeUiOpen.GetValue(null, null); }
        catch { return false; }
    }

    public static bool IsModuleEnabled(string moduleId)
    {
        EnsureResolved();
        if (s_miIsModuleEnabled == null) return true;
        try { return (bool)s_miIsModuleEnabled.Invoke(null, new object[] { moduleId }); }
        catch { return true; }
    }

    public static void TryRegisterModuleListener(Action<string, bool> onModuleToggle)
    {
        EnsureResolved();
        if (s_miRegisterModuleListener == null || onModuleToggle == null) return;
        try
        {
            ParameterInfo[] ps = s_miRegisterModuleListener.GetParameters();
            if (ps.Length == 1)
            {
                Delegate del = Delegate.CreateDelegate(ps[0].ParameterType, onModuleToggle.Target, onModuleToggle.Method);
                s_miRegisterModuleListener.Invoke(null, new object[] { del });
            }
        }
        catch { }
    }

    public static void TryRegisterModConfigPanel(string modId, Func<UnityEngine.Events.UnityAction, PanelController> creator)
    {
        EnsureResolved();
        if (s_miRegisterModConfig == null || string.IsNullOrEmpty(modId) || creator == null) return;
        try
        {
            s_miRegisterModConfig.Invoke(null, new object[] { modId, creator });
        }
        catch { }
    }

    public static void TryRegisterOpenHandler(Action<int> onOpenTab)
    {
        EnsureResolved();
        if (s_miRegisterUi == null || onOpenTab == null) return;
        try
        {
            ParameterInfo[] ps = s_miRegisterUi.GetParameters();
            if (ps.Length == 1)
            {
                Delegate del = Delegate.CreateDelegate(ps[0].ParameterType, onOpenTab.Target, onOpenTab.Method);
                s_miRegisterUi.Invoke(null, new object[] { del });
            }
        }
        catch { }
    }

    public static int GetModCount()
    {
        EnsureResolved();
        if (s_piModCount == null) return 0;
        try { return (int)s_piModCount.GetValue(null, null); }
        catch { return 0; }
    }

    public static bool GetModInfo(int index, out string id, out string name, out string desc, out bool enabled, out bool active, out string error)
    {
        id = name = desc = error = "";
        enabled = active = false;
        EnsureResolved();
        if (s_miGetModInfo == null) return false;
        try
        {
            object[] args = new object[] { index, "", "", "", false, false, "" };
            bool ok = (bool)s_miGetModInfo.Invoke(null, args);
            if (ok)
            {
                id = (args[1] as string) ?? "";
                name = (args[2] as string) ?? "";
                desc = (args[3] as string) ?? "";
                enabled = (bool)args[4];
                active = (bool)args[5];
                error = (args[6] as string) ?? "";
            }
            return ok;
        }
        catch { return false; }
    }

    public static bool SetModEnabled(string modId, bool enable)
    {
        EnsureResolved();
        if (s_miSetModEnabled == null) return false;
        try { return (bool)s_miSetModEnabled.Invoke(null, new object[] { modId, enable }); }
        catch { return false; }
    }

    public static void RefreshCatalog()
    {
        EnsureResolved();
        if (s_miRefresh == null) return;
        try { s_miRefresh.Invoke(null, null); }
        catch { }
    }

    public static string GetSyncedModsHash()
    {
        EnsureResolved();
        if (s_miGetSyncedModsHash == null) return "";
        try { return (s_miGetSyncedModsHash.Invoke(null, null) as string) ?? ""; }
        catch { return ""; }
    }

    public static void RequestRestartGame()
    {
        EnsureResolved();
        if (s_miRequestRestart == null) return;
        try { s_miRequestRestart.Invoke(null, null); }
        catch { }
    }
}
