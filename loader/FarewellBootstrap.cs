using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace Doorstop
{
    public static class Entrypoint
    {
        static string s_coreDir;
        static string s_logPath;
        static bool s_hooked;
        static bool s_disabled;
        static bool s_bootInvoked;
        static object s_bootHarmony;

        public static void Start()
        {
            try
            {
                string asmLoc = null;
                try { asmLoc = typeof(Entrypoint).Assembly.Location; } catch { }
                if (string.IsNullOrEmpty(asmLoc))
                {
                    string invoke = Environment.GetEnvironmentVariable("DOORSTOP_INVOKE_DLL_PATH");
                    if (!string.IsNullOrEmpty(invoke)) asmLoc = Path.GetFullPath(invoke);
                }
                if (string.IsNullOrEmpty(asmLoc)) return;
                s_coreDir = Path.GetDirectoryName(asmLoc);
                string farewellDir = Path.GetDirectoryName(s_coreDir);
                s_logPath = Path.Combine(farewellDir, "farewell_bootstrap.log");
                try
                {
                    FileInfo fi = new FileInfo(s_logPath);
                    if (fi.Exists && fi.Length > 262144) File.Delete(s_logPath);
                }
                catch { }

                Log("=== FarewellBootstrap Start (" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") + ") ===");
                Log("CoreDir=" + s_coreDir + " PtrSize=" + IntPtr.Size);

                string[] args = Environment.GetCommandLineArgs();
                if (args != null)
                {
                    for (int i = 0; i < args.Length; i++)
                    {
                        if (string.Equals(args[i], "-nofarewell", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(args[i], "--safe-mode", StringComparison.OrdinalIgnoreCase))
                        {
                            s_disabled = true;
                            Log("Modo seguro detectado (" + args[i] + "); bootstrap encerrado.");
                            return;
                        }
                    }
                }

                string dataDir = Path.GetDirectoryName(farewellDir);
                string disabledFlag = Path.Combine(Path.Combine(dataDir, "Plugins"), "farewell.disabled");
                if (File.Exists(disabledFlag))
                {
                    s_disabled = true;
                    Log("farewell.disabled encontrado; iniciando jogo limpo.");
                    return;
                }

                AppDomain.CurrentDomain.AssemblyResolve += ResolveFromCore;
                AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoaded;

                Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < loaded.Length; i++)
                {
                    TryHookAssembly(loaded[i]);
                }
            }
            catch (Exception ex)
            {
                Log("EXCECAO em Start(): " + ex);
            }
        }

        static Assembly ResolveFromCore(object sender, ResolveEventArgs args)
        {
            try
            {
                if (string.IsNullOrEmpty(s_coreDir) || args == null || string.IsNullOrEmpty(args.Name))
                    return null;
                int comma = args.Name.IndexOf(',');
                string simpleName = comma > 0 ? args.Name.Substring(0, comma).Trim() : args.Name.Trim();
                Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < loaded.Length; i++)
                {
                    try
                    {
                        if (string.Equals(loaded[i].GetName().Name, simpleName, StringComparison.OrdinalIgnoreCase))
                            return loaded[i];
                    }
                    catch { }
                }
                string candidate = Path.Combine(s_coreDir, simpleName + ".dll");
                if (File.Exists(candidate))
                    return Assembly.LoadFrom(candidate);
            }
            catch (Exception ex)
            {
                Log("AssemblyResolve erro (" + (args != null ? args.Name : "?") + "): " + ex.Message);
            }
            return null;
        }

        static void OnAssemblyLoaded(object sender, AssemblyLoadEventArgs args)
        {
            if (s_disabled || s_hooked || args == null) return;
            TryHookAssembly(args.LoadedAssembly);
        }

        static void TryHookAssembly(Assembly asm)
        {
            if (s_disabled || s_hooked || asm == null) return;
            try
            {
                string fullName = asm.FullName;
                if (string.IsNullOrEmpty(fullName)) return;
                if (!fullName.StartsWith("Assembly-CSharp,", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(asm.GetName().Name, "Assembly-CSharp", StringComparison.OrdinalIgnoreCase))
                    return;

                s_hooked = true;
                AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoaded;
                HookApplicationManager(asm);
            }
            catch (Exception ex)
            {
                Log("TryHookAssembly erro: " + ex);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void HookApplicationManager(Assembly gameAsm)
        {
            try
            {
                Type appMgr = gameAsm.GetType("ApplicationManager", false);
                if (appMgr == null)
                {
                    Log("ERRO: tipo ApplicationManager nao encontrado em Assembly-CSharp.");
                    return;
                }

                MethodInfo awake = appMgr.GetMethod("Awake", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                if (awake == null)
                {
                    Log("ERRO: metodo ApplicationManager.Awake() nao encontrado.");
                    return;
                }

                Harmony h = new Harmony("farewell.core.boot");
                s_bootHarmony = h;
                MethodInfo postfix = typeof(Entrypoint).GetMethod("OnApplicationManagerAwakePostfix", BindingFlags.Static | BindingFlags.NonPublic);
                h.Patch(awake, null, new HarmonyMethod(postfix), null, null, null);
                Log("HarmonyX Postfix aplicado em ApplicationManager.Awake() (farewell.core.boot).");
            }
            catch (Exception ex)
            {
                Log("EXCECAO em HookApplicationManager(): " + ex);
            }
        }

        static void OnApplicationManagerAwakePostfix()
        {
            if (s_disabled || s_bootInvoked) return;
            try
            {
                string loaderPath = Path.Combine(s_coreDir, "FarewellLoader.dll");
                if (!File.Exists(loaderPath))
                {
                    Log("ERRO: FarewellLoader.dll nao encontrado em " + loaderPath);
                    return;
                }

                Assembly loaderAsm = null;
                Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < loaded.Length; i++)
                {
                    if (string.Equals(loaded[i].GetName().Name, "FarewellLoader", StringComparison.OrdinalIgnoreCase))
                    {
                        loaderAsm = loaded[i];
                        break;
                    }
                }
                if (loaderAsm != null)
                {
                    string loadedFrom = "";
                    try { loadedFrom = loaderAsm.Location; } catch { }
                    if (!string.IsNullOrEmpty(loadedFrom) &&
                        !string.Equals(Path.GetFullPath(loadedFrom), Path.GetFullPath(loaderPath), StringComparison.OrdinalIgnoreCase))
                        Log("AVISO: FarewellLoader ja estava carregado de " + loadedFrom + " (instalacao mista: install-loader.ps1 + install-m1.ps1). A copia em Core nao sera usada.");
                }
                if (loaderAsm == null)
                    loaderAsm = Assembly.LoadFrom(loaderPath);

                Type loaderType = loaderAsm.GetType("FarewellLoader", false);
                if (loaderType == null)
                {
                    Log("ERRO: classe FarewellLoader nao encontrada em FarewellLoader.dll.");
                    return;
                }

                MethodInfo bootMethod = loaderType.GetMethod("Boot", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                if (bootMethod == null)
                {
                    Log("ERRO: metodo FarewellLoader.Boot() nao encontrado.");
                    return;
                }

                s_bootInvoked = true;
                bootMethod.Invoke(null, null);
                try { UnpatchBoot(); }
                catch (Exception exUnpatch) { Log("UnpatchBoot falhou: " + exUnpatch.Message); }
                Log("FarewellLoader.Boot() invocado com sucesso via Postfix.");
            }
            catch (Exception ex)
            {
                Log("EXCECAO em OnApplicationManagerAwakePostfix(): " + ex);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void UnpatchBoot()
        {
            try
            {
                Harmony h = s_bootHarmony as Harmony;
                if (h != null) h.UnpatchSelf();
            }
            catch (Exception ex) { Log("UnpatchSelf falhou: " + ex.Message); }
        }

        static void Log(string msg)
        {
            try
            {
                if (string.IsNullOrEmpty(s_logPath)) return;
                string dir = Path.GetDirectoryName(s_logPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                File.AppendAllText(s_logPath, msg + Environment.NewLine);
            }
            catch { }
        }
    }
}
