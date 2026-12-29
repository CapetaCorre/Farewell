using System;
using System.Reflection;

// Ponte por reflexao leve entre farewell.dll (em Plugins/) e FarewellLoader.dll (em Managed/),
// permitindo que farewell.dll funcione tanto carregado pelo FarewellLoader quanto isoladamente sem dependencia rigida!
internal static class FarewellLoaderBridge
{
    delegate void OpenUiDelegate(int tabIndex);

    const int ExpectedLoaderApi = 2;

    static bool s_resolved;
    static Type s_loaderType;
    static int s_loaderApi;   // 0 = sem loader, 1 = loader sem ApiVersion
    static bool s_warnedNoRegisterModConfig;
    static Func<bool> s_getNativeUiOpen;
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

    public static int LoaderApiVersion { get { EnsureResolved(); return s_loaderApi; } }

    static void EnsureResolved()
    {
        if (s_resolved) return;
        s_resolved = true;
        try
        {
            s_loaderType = PickLoaderType();
            if (s_loaderType == null)
            {
                UnityEngine.Debug.Log("[Farewell/Bridge] FarewellLoader ausente: modo isolado.");
                return;
            }

            s_piModCount = FindProperty("ModCount");
            s_piIsNativeUiOpen = FindProperty("IsNativeUiOpen");
            s_miRegisterUi = FindMethod("RegisterMainUI");
            s_miGetModInfo = FindMethod("GetModInfo");
            s_miSetModEnabled = FindMethod("SetModEnabled");
            s_miRefresh = FindMethod("RefreshCatalog");
            s_miGetSyncedModsHash = FindMethod("GetSyncedModsHash");
            s_miRequestRestart = FindMethod("RequestRestartGame");
            s_miIsModuleEnabled = FindMethod("IsModuleEnabled");
            s_miRegisterModuleListener = FindMethod("RegisterModuleListener");
            s_miRegisterModConfig = FindMethod("RegisterModConfigPanel");

            if (s_piIsNativeUiOpen != null)
            {
                try
                {
                    MethodInfo getter = s_piIsNativeUiOpen.GetGetMethod();
                    if (getter != null)
                        s_getNativeUiOpen = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), getter);
                }
                catch { s_getNativeUiOpen = null; }
            }

            s_loaderApi = ReadLoaderApiVersion();
            string apiMsg = "[Farewell/Bridge] Loader API v" + s_loaderApi + " (esperado v" + ExpectedLoaderApi + ")";
            if (s_loaderApi != ExpectedLoaderApi) UnityEngine.Debug.LogWarning(apiMsg);
            else UnityEngine.Debug.Log(apiMsg);
        }
        catch (Exception ex)
        {
            UnityEngine.Debug.LogWarning("[Farewell/Bridge] Falha ao resolver o FarewellLoader: " + ex);
        }
    }

    // Varre todos os assemblies; prefere o FarewellLoader ja inicializado, senao o primeiro encontrado.
    static Type PickLoaderType()
    {
        Type first = null;
        Type initialized = null;
        int count = 0;
        string locations = "";

        Assembly[] asms = AppDomain.CurrentDomain.GetAssemblies();
        for (int i = 0; i < asms.Length; i++)
        {
            Type t = null;
            try { t = asms[i].GetType("FarewellLoader", false); }
            catch { t = null; }
            if (t == null) continue;

            count++;
            if (first == null) first = t;

            string loc = "?";
            try { loc = asms[i].Location; }
            catch { loc = "?"; }
            locations += "\n  " + loc;

            if (initialized == null)
            {
                try
                {
                    PropertyInfo pi = t.GetProperty("IsInitialized", BindingFlags.Public | BindingFlags.Static);
                    if (pi != null && (bool)pi.GetValue(null, null)) initialized = t;
                }
                catch { }
            }
        }

        if (count > 1)
            UnityEngine.Debug.LogWarning("[Farewell/Bridge] Mais de um assembly expoe FarewellLoader (" + count + "):" + locations);

        return initialized != null ? initialized : first;
    }

    static MethodInfo FindMethod(string name)
    {
        try
        {
            MethodInfo mi = s_loaderType.GetMethod(name, BindingFlags.Public | BindingFlags.Static);
            if (mi == null) UnityEngine.Debug.LogWarning("[Farewell/Bridge] Loader sem o metodo " + name + ".");
            return mi;
        }
        catch (Exception ex)
        {
            UnityEngine.Debug.LogWarning("[Farewell/Bridge] Falha ao localizar o metodo " + name + ": " + ex.Message);
            return null;
        }
    }

    static PropertyInfo FindProperty(string name)
    {
        try
        {
            PropertyInfo pi = s_loaderType.GetProperty(name, BindingFlags.Public | BindingFlags.Static);
            if (pi == null) UnityEngine.Debug.LogWarning("[Farewell/Bridge] Loader sem a propriedade " + name + ".");
            return pi;
        }
        catch (Exception ex)
        {
            UnityEngine.Debug.LogWarning("[Farewell/Bridge] Falha ao localizar a propriedade " + name + ": " + ex.Message);
            return null;
        }
    }

    // Campo (const ou static), depois propriedade; ausente ou com erro = v1.
    static int ReadLoaderApiVersion()
    {
        try
        {
            FieldInfo fi = s_loaderType.GetField("ApiVersion", BindingFlags.Public | BindingFlags.Static);
            if (fi != null)
            {
                object v = fi.IsLiteral ? fi.GetRawConstantValue() : fi.GetValue(null);
                return Convert.ToInt32(v);
            }
            PropertyInfo pi = s_loaderType.GetProperty("ApiVersion", BindingFlags.Public | BindingFlags.Static);
            if (pi != null) return Convert.ToInt32(pi.GetValue(null, null));
        }
        catch { }
        return 1;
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
        try
        {
            if (s_getNativeUiOpen != null) return s_getNativeUiOpen();
            return (bool)s_piIsNativeUiOpen.GetValue(null, null);
        }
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
        catch (Exception ex)
        {
            UnityEngine.Debug.LogWarning("[Farewell/Bridge] Falha em RegisterModuleListener: " + DescribeError(ex));
        }
    }

    static string DescribeError(Exception ex)
    {
        TargetInvocationException tie = ex as TargetInvocationException;
        if (tie != null && tie.InnerException != null) ex = tie.InnerException;
        return ex.GetType().Name + ": " + ex.Message;
    }

    public static bool TryRegisterModConfigPanel(string modId, Func<UnityEngine.Events.UnityAction, PanelController> creator)
    {
        EnsureResolved();
        if (s_miRegisterModConfig == null)
        {
            if (s_loaderType != null && !s_warnedNoRegisterModConfig)
            {
                s_warnedNoRegisterModConfig = true;
                UnityEngine.Debug.LogWarning("[Farewell/Bridge] Loader sem RegisterModConfigPanel (build antigo?)");
            }
            return false;
        }
        if (string.IsNullOrEmpty(modId) || creator == null) return false;
        try
        {
            s_miRegisterModConfig.Invoke(null, new object[] { modId, creator });
            return true;
        }
        catch (Exception ex)
        {
            UnityEngine.Debug.LogWarning("[Farewell/Bridge] Falha em RegisterModConfigPanel(" + modId + "): " + DescribeError(ex));
            return false;
        }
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
        catch (Exception ex)
        {
            UnityEngine.Debug.LogWarning("[Farewell/Bridge] Falha em RegisterMainUI: " + DescribeError(ex));
        }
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
