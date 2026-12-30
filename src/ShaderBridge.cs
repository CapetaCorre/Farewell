using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;

[StructLayout(LayoutKind.Sequential)]
internal struct ShaderParams
{
    public Vector4 ScreenSize;      // w, h, 1/w, 1/h
    public Vector4 CameraParams;    // near, far, time, nightFactor
    public Vector4 SunDirIntensity; // sunDirWorld.xyz, sunIntensity
    public Vector4 SunColorTemp;    // sunColor.rgb, sunScreenVisible
    public Vector4 SunScreenPos;    // sunUv.xy, sunDotCam, isOutdoor
    public Vector4 FogColorDensity; // fogColor.rgb, atmosScatter
    public Vector4 AoParams;        // aoMode, aoIntensity, aoRadius, giBounce
    public Vector4 ShaderParams2;   // ssrIntensity, fresnelStrength, sssStrength, triplanarStrength
    public Vector4 GradingParams;   // exposure, contrast, saturation, tonemapMode
    public Vector4 EffectParams;    // bloomThreshold, bloomIntensity, shaftIntensity, sharpenStrength
    public Vector4 CameraPos;       // camPosWorld.xyz, contactShadowStrength
    public Vector4 CamRight;        // camRight.xyz, tanHalfFovX
    public Vector4 CamUp;           // camUp.xyz, tanHalfFovY
    public Vector4 CamForward;      // camForward.xyz, 0
    public Vector4 PostParams;      // dofIntensity, dofFocusDist, chromaticAb, 0
    public Vector4 Reserved1;
    public Vector4 GlassRect;       // x, y, width, height (pixels, top-left origin)
    public Vector4 GlassParams;     // enabled (0/1), cornerRadiusPx, whiteTint, refractionStrength
    public Vector4 WeatherParams;   // emissiveBoost, volumetricFogDensity, rainIntensity, wetness
    public Vector4 NeuralParams;
    public Vector4 PrevVP0, PrevVP1, PrevVP2, PrevVP3;
}

internal sealed partial class ShaderBridge : IDisposable
{
    static Guid IID_ID3D11Texture2D = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    static Guid IID_ID3D11ShaderResourceView = new Guid("b0e06fe0-8192-4e1a-b1ca-36d7414710b2");

    const uint DXGI_FORMAT_R16G16B16A16_FLOAT = 10;
    const uint D3D11_BIND_SHADER_RESOURCE = 0x8;
    const uint D3D11_BIND_RENDER_TARGET = 0x20;
    const uint D3D11_BIND_CONSTANT_BUFFER = 0x4;
    const uint D3D11_USAGE_DEFAULT = 0;
    const uint D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST = 4;

    // A Unity guarda o ponteiro do callback na fila do thread de desenho. Se cada ponte tivesse o seu
    // delegate, desligar o visual com um evento ainda na fila faria a Unity chamar memoria ja liberada.
    // O callback e um so, fixo, e o numero do evento diz qual ponte atender (nenhuma, se ja saiu).
    static readonly RenderEventDelegate sharedCallback = DispatchRenderEvent;
    static readonly IntPtr sharedCallbackPtr = Marshal.GetFunctionPointerForDelegate(sharedCallback);
    static readonly System.Collections.Generic.Dictionary<int, ShaderBridge> liveBridges = new System.Collections.Generic.Dictionary<int, ShaderBridge>();
    static int nextEventId = 0x4657;

    readonly string hlslPath;
    readonly int eventId;
    readonly bool unsupported;
    // Dispose roda no thread principal e o evento no de desenho: um nao pode soltar o que o outro esta usando.
    readonly object renderLock = new object();
    readonly object paramLock = new object();
    ShaderParams pendingParams;
    volatile bool reloadRequested;
    volatile bool initialized;
    volatile bool failed;
    volatile bool disposed;

    IntPtr srcPtr, dstPtr, depthNormalsPtr;
    int width, height;

    // COM objects (render thread only)
    IntPtr device, ctx;
    IntPtr vs, psWorld, psPrefilter, psBlurH, psBlurV, psComposite;
    IntPtr cbuffer, samplerLinear, blendOpaque, depthDisabled, rasterCullNone;
    IntPtr[] cnn;
    Matrix4x4 pendingVP, prevViewProj;
    float previousFar;
    int lastMode = -1;
    static readonly string[] modeNames = { "CAS", "Direcional", "Temporal 3D", "Temporal 3D + x2" };
    IntPtr texWorld, srvWorld, rtvWorld;
    IntPtr texBloomA, srvBloomA, rtvBloomA;
    IntPtr texBloomB, srvBloomB, rtvBloomB;
    IntPtr cachedSrcTex, cachedSrcSrv;
    IntPtr cachedDstTex, cachedDstRtv;
    IntPtr cachedDnTex, cachedDnSrv;
    // t2 = mascara de personagens, t3 = rastro da neve (zero fora da missao de neve)
    readonly IntPtr[] extraPtrs = new IntPtr[2], frameExtras = new IntPtr[2], lastExtras = new IntPtr[2];
    readonly IntPtr[] extraTex = new IntPtr[2], extraSrv = new IntPtr[2];
    readonly IntPtr[] worldSrvs = new IntPtr[4];
    IntPtr lastSrcPtr, lastDstPtr, lastDnPtr;
    bool temporalUnavailable;
    int lastW, lastH;
    IntPtr cbufHost;
    readonly float[] paramFloats = new float[96];

    // Delegates e arrays cacheados (zero alocacao por frame)
    SetPtrArray_Fn fnPSSetSRVs, fnPSSetSamplers, fnPSSetCBs;
    GetPtrArray_Fn fnPSGetSRVs, fnPSGetSamplers, fnPSGetCBs;
    SetShader_Fn fnPSSetShader, fnVSSetShader;
    GetShader_Fn fnPSGetShader, fnVSGetShader;
    Draw_Fn fnDraw;
    SetIL_Fn fnIASetIL; GetIL_Fn fnIAGetIL;
    SetTopo_Fn fnIASetTopo; GetTopo_Fn fnIAGetTopo;
    OMSetRT_Fn fnOMSetRT; OMGetRT_Fn fnOMGetRT;
    OMSetBlend_Fn fnOMSetBlend; OMGetBlend_Fn fnOMGetBlend;
    OMSetDS_Fn fnOMSetDS; OMGetDS_Fn fnOMGetDS;
    RSSetState_Fn fnRSSetState; RSGetState_Fn fnRSGetState;
    RSSetVP_Fn fnRSSetVP; RSGetVP_Fn fnRSGetVP;
    UpdateSub_Fn fnUpdateSub;

    readonly IntPtr[] tmp1 = new IntPtr[1];
    readonly IntPtr[] compositeSrvs = new IntPtr[3];
    readonly IntPtr[] tmp2 = new IntPtr[2];
    readonly IntPtr[] nullSrvs = new IntPtr[4];
    readonly IntPtr[] oldRtvs = new IntPtr[1];
    readonly IntPtr[] oldSrvs = new IntPtr[4];
    readonly IntPtr[] oldSamps = new IntPtr[1];
    readonly IntPtr[] oldCbs = new IntPtr[1];
    readonly float[] oldBlendFactor = new float[4];
    readonly float[] zeroBlendFactor = new float[4];
    readonly D3D11_VIEWPORT[] oldVps = new D3D11_VIEWPORT[1];
    readonly D3D11_VIEWPORT[] vpFull = new D3D11_VIEWPORT[1];
    readonly D3D11_VIEWPORT[] vpQuarter = new D3D11_VIEWPORT[1];

    public bool IsReady { get { return initialized && !failed && !disposed; } }
    public volatile int TextureGeneration;
    public volatile bool LastReloadOk = true;

    public ShaderBridge(string hlslPath)
    {
        this.hlslPath = hlslPath;
        cbufHost = Marshal.AllocHGlobal(384);
        if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Direct3D11)
        {
            // Em OpenGL/D3D9 os ponteiros da Unity nao sao objetos D3D11: usa-los derrubaria o jogo.
            unsupported = failed = true;
            Debug.LogWarning("[Luz] Os shaders do Farewell precisam de Direct3D 11 (em uso: " + SystemInfo.graphicsDeviceType + "). Visual original mantido.");
        }
        lock (liveBridges)
        {
            eventId = nextEventId++;
            liveBridges[eventId] = this;
        }
    }

    static void DispatchRenderEvent(int id)
    {
        ShaderBridge bridge;
        lock (liveBridges) { if (!liveBridges.TryGetValue(id, out bridge)) return; }
        lock (bridge.renderLock) bridge.OnRenderEvent();
    }

    public void IssueRenderEvent()
    {
        if (disposed || failed) return;
        GL.IssuePluginEvent(sharedCallbackPtr, eventId);
    }

    // GetNativeTexturePtr faz o thread principal esperar o de desenho esvaziar a fila. Pedir o ponteiro de
    // cada textura em todo quadro desfazia o ganho do desenho em paralelo, entao ele fica guardado.
    // A Unity pode refazer a textura por baixo do mesmo objeto (tela cheia, resolucao, antisserrilhado, troca de
    // mapa, voltar do Alt+Tab): nesses casos volta a pedir por um tempo. A referencia COM guardada garante que
    // um ponteiro velho nunca aponte para memoria liberada; se escapar algum caso, a conferencia periodica corrige.
    sealed class NativeRef { public IntPtr Ptr; public int LastUse, NextCheck; public bool Unstable; }
    const int NativeRecheckFrames = 120, NativeSettleFrames = 90, NativeIdleFrames = 240;
    readonly System.Collections.Generic.Dictionary<int, NativeRef> nativeRefs = new System.Collections.Generic.Dictionary<int, NativeRef>();
    readonly System.Collections.Generic.List<int> nativeDrop = new System.Collections.Generic.List<int>();
    static int nativeEpoch;
    int seenEpoch, screenState, settleUntil, nextNativePrune;

    // O jogo ganhou ou perdeu o foco: em tela cheia a Unity pode ter refeito as texturas.
    public static void InvalidateNativePointers() { nativeEpoch++; }

    void CheckNativeState()
    {
        int frame = Time.frameCount;
        int state = Screen.width * 31 + Screen.height;
        state = state * 31 + (Screen.fullScreen ? 1 : 0);
        state = state * 31 + QualitySettings.antiAliasing;
        state = state * 31 + QualitySettings.GetQualityLevel();
        state = state * 31 + UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetHashCode();
        if (state != screenState || seenEpoch != nativeEpoch)
        {
            screenState = state;
            seenEpoch = nativeEpoch;
            settleUntil = frame + NativeSettleFrames;
            ReleaseNativeRefs();
        }
        else if (frame >= nextNativePrune)
        {
            // Nao segura a memoria de video de texturas que sairam de uso.
            nextNativePrune = frame + NativeIdleFrames;
            nativeDrop.Clear();
            foreach (var kv in nativeRefs) if (frame - kv.Value.LastUse > NativeIdleFrames) nativeDrop.Add(kv.Key);
            for (int i = 0; i < nativeDrop.Count; i++) { Release(nativeRefs[nativeDrop[i]].Ptr); nativeRefs.Remove(nativeDrop[i]); }
        }
    }

    void ReleaseNativeRefs()
    {
        foreach (NativeRef r in nativeRefs.Values) Release(r.Ptr);
        nativeRefs.Clear();
    }

    IntPtr NativePtr(Texture t)
    {
        int id = t.GetInstanceID(), frame = Time.frameCount;
        if (frame < settleUntil) return t.GetNativeTexturePtr();
        NativeRef r;
        if (!nativeRefs.TryGetValue(id, out r))
        {
            if (nativeRefs.Count >= 16) ReleaseNativeRefs();
            nativeRefs[id] = r = new NativeRef();
        }
        r.LastUse = frame;
        if (r.Ptr != IntPtr.Zero && !r.Unstable && frame < r.NextCheck) return r.Ptr;
        IntPtr p = t.GetNativeTexturePtr();
        if (p != r.Ptr)
        {
            if (r.Ptr != IntPtr.Zero) r.Unstable = true;
            if (p != IntPtr.Zero) Marshal.AddRef(p);
            Release(r.Ptr);
            r.Ptr = p;
        }
        r.NextCheck = frame + NativeRecheckFrames;
        return p;
    }

    public void PrepareFrame(RenderTexture src, RenderTexture dst, RenderTexture depthNormals, ref ShaderParams p, Matrix4x4 viewProj)
    {
        if (disposed || failed || !src || !dst || !depthNormals) return;
        CheckNativeState();
        IntPtr sp = NativePtr(src);
        IntPtr dp = NativePtr(dst);
        IntPtr dnp = NativePtr(depthNormals);
        if (sp == IntPtr.Zero || dp == IntPtr.Zero || dnp == IntPtr.Zero) return;

        lock (paramLock)
        {
            pendingVP = viewProj;
            pendingParams = p;
            srcPtr = sp;
            dstPtr = dp;
            depthNormalsPtr = dnp;
            width = src.width;
            height = src.height;
        }
    }

    // Chamar antes de PrepareFrame.
    public void SetSnowTextures(Texture characters, Texture trail)
    {
        if (disposed || failed) return;
        CheckNativeState();
        IntPtr a = characters ? NativePtr(characters) : IntPtr.Zero;
        IntPtr b = trail ? NativePtr(trail) : IntPtr.Zero;
        lock (paramLock) { extraPtrs[0] = a; extraPtrs[1] = b; }
    }

    public bool RequestReload()
    {
        if (disposed || unsupported) return false;
        reloadRequested = true;
        failed = false;
        return true;
    }

    void OnRenderEvent()
    {
        if (disposed || failed) return;

        IntPtr sp, dp, dnp;
        int w, h;
        Matrix4x4 currentVP;
        ShaderParams p;
        lock (paramLock)
        {
            sp = srcPtr;
            dp = dstPtr;
            dnp = depthNormalsPtr;
            w = width;
            h = height;
            currentVP = pendingVP;
            p = pendingParams;
            frameExtras[0] = extraPtrs[0];
            frameExtras[1] = extraPtrs[1];
        }

        if (sp == IntPtr.Zero || dp == IntPtr.Zero || dnp == IntPtr.Zero || w <= 0 || h <= 0)
            return;

        try
        {
            if (!initialized)
            {
                if (!InitDeviceAndResources(sp, w, h))
                {
                    failed = true;
                    return;
                }
                initialized = true;
            }
            else if (reloadRequested)
            {
                reloadRequested = false;
                CompileAndSwapShaders();
            }

            if (w != lastW || h != lastH)
            {
                ReleaseInternalRTs();
                if (!CreateInternalRTs(w, h))
                {
                    failed = true;
                    return;
                }
                lastW = w;
                lastH = h;
            }

            UpdateUnityViews(sp, dp, dnp);
            UpdateExtraViews();
            if (cachedSrcSrv == IntPtr.Zero || cachedDstRtv == IntPtr.Zero || cachedDnSrv == IntPtr.Zero)
                return;

            if (!HasCNN && p.NeuralParams.x >= 2f) p.NeuralParams.x = 0;
            EnsureTemporal(ref p, w, h);
            p.NeuralParams.w = lastMode == (int)p.NeuralParams.x ? previousFar : 0f;
            p.PrevVP0 = prevViewProj.GetRow(0); p.PrevVP1 = prevViewProj.GetRow(1);
            p.PrevVP2 = prevViewProj.GetRow(2); p.PrevVP3 = prevViewProj.GetRow(3);
            ExecutePasses(ref p, w, h);
            prevViewProj = currentVP;
            previousFar = p.NeuralParams.x >= 2f ? p.CameraParams.y : 0f;
            int mode = Mathf.Clamp((int)p.NeuralParams.x, 0, 3);
            if (lastMode != mode)
            {
                lastMode = mode;
                Debug.Log("[Luz] Reconstrucao " + mode + " - " + modeNames[mode]
                    + " strength=" + p.NeuralParams.y + " history=" + p.NeuralParams.z);
            }
        }
        catch (Exception ex)
        {
            Debug.LogError("[Luz] D3D11 ShaderBridge erro: " + ex.Message);
            failed = true;
        }
    }

    bool InitDeviceAndResources(IntPtr sampleUnityPtr, int w, int h)
    {
        ReleaseDeviceObjects(); // sobra de uma tentativa anterior que falhou no meio
        IntPtr tex = ResolveTexture2D(sampleUnityPtr);
        if (tex == IntPtr.Zero)
        {
            Debug.LogError("[Luz] Nao foi possivel resolver ID3D11Texture2D a partir de Unity RenderTexture.");
            return false;
        }

        GetDevice(tex, out device);
        Release(tex);
        if (device == IntPtr.Zero)
        {
            Debug.LogError("[Luz] GetDevice retornou nulo.");
            return false;
        }

        GetImmediateContext(device, out ctx);
        if (ctx == IntPtr.Zero)
        {
            Debug.LogError("[Luz] GetImmediateContext retornou nulo.");
            return false;
        }
        CacheCompute();
        CacheContextDelegates();

        if (!CompileAllShaders(out vs, out psWorld, out cnn, out psPrefilter, out psBlurH, out psBlurV, out psComposite))
            return false;

        // Constant buffer 384 bytes (24 x float4)
        var bd = new D3D11_BUFFER_DESC
        {
            ByteWidth = 384,
            Usage = D3D11_USAGE_DEFAULT,
            BindFlags = D3D11_BIND_CONSTANT_BUFFER
        };
        if (CreateBuffer(device, ref bd, IntPtr.Zero, out cbuffer) < 0) return false;

        // Sampler linear clamp
        var sd = new D3D11_SAMPLER_DESC
        {
            Filter = 0x15, // MIN_MAG_MIP_LINEAR
            AddressU = 3,  // CLAMP
            AddressV = 3,
            AddressW = 3,
            ComparisonFunc = 1, // NEVER
            MinLOD = 0,
            MaxLOD = float.MaxValue
        };
        if (CreateSamplerState(device, ref sd, out samplerLinear) < 0) return false;

        // Blend state opaque
        var bld = new D3D11_BLEND_DESC();
        bld.RenderTarget = new D3D11_RENDER_TARGET_BLEND_DESC[8];
        bld.RenderTarget[0].RenderTargetWriteMask = 0x0F;
        if (CreateBlendState(device, ref bld, out blendOpaque) < 0) return false;

        // DepthStencil disabled
        var dsd = new D3D11_DEPTH_STENCIL_DESC
        {
            DepthEnable = 0,
            DepthWriteMask = 0,
            DepthFunc = 8, // ALWAYS
            StencilEnable = 0
        };
        if (CreateDepthStencilState(device, ref dsd, out depthDisabled) < 0) return false;

        // Rasterizer cull none
        var rd = new D3D11_RASTERIZER_DESC
        {
            FillMode = 3, // SOLID
            CullMode = 1, // NONE
            DepthClipEnable = 1
        };
        if (CreateRasterizerState(device, ref rd, out rasterCullNone) < 0) return false;

        if (!CreateInternalRTs(w, h)) return false;
        lastW = w;
        lastH = h;

        Debug.Log("[Luz] D3D11 ShaderBridge pronto (" + w + "x" + h + ")");
        return true;
    }

    bool CompileAllShaders(out IntPtr oVs, out IntPtr oWorld, out IntPtr[] kernels, out IntPtr oPre, out IntPtr oBH, out IntPtr oBV, out IntPtr oComp)
    {
        if (TryCompileAll(out oVs, out oWorld, out kernels, out oPre, out oBH, out oBV, out oComp)) return true;
        // Se algum shader veio do cache em disco, descarta tudo e tenta uma vez compilando do zero.
        return DropDiskShaders() && TryCompileAll(out oVs, out oWorld, out kernels, out oPre, out oBH, out oBV, out oComp);
    }

    bool TryCompileAll(out IntPtr oVs, out IntPtr oWorld, out IntPtr[] kernels, out IntPtr oPre, out IntPtr oBH, out IntPtr oBV, out IntPtr oComp)
    {
        oVs = oWorld = oPre = oBH = oBV = oComp = IntPtr.Zero;
        kernels = new IntPtr[8];
        if (!File.Exists(hlslPath))
        {
            Debug.LogError("[Luz] HLSL nao encontrado: " + hlslPath);
            return false;
        }

        byte[] src = File.ReadAllBytes(hlslPath);
        lock (blobCache) { if (diskFolder == null) diskFolder = ShaderCache.FolderFor(hlslPath) ?? ""; }
        if (CompileVS(src, "VSMain", out oVs)
            && CompilePS(src, "PSWorldLighting", out oWorld)
            && CompilePS(src, "PSBloomPrefilter", out oPre)
            && CompilePS(src, "PSBloomBlurH", out oBH)
            && CompilePS(src, "PSBloomBlurV", out oBV)
            && CompilePS(src, "PSComposite", out oComp)
            && CompileCNN(src, kernels)) return true;

        ReleaseCNN(kernels);

        Release(oVs); Release(oWorld);
        Release(oPre); Release(oBH); Release(oBV); Release(oComp);
        oVs = oWorld = oPre = oBH = oBV = oComp = IntPtr.Zero;
        return false;
    }

    static void ReleaseCNN(IntPtr[] kernels)
    {
        if (kernels == null) return;
        for (int j = 0; j < kernels.Length; j++)
        {
            Release(kernels[j]);
            kernels[j] = IntPtr.Zero;
        }
    }

    void CompileAndSwapShaders()
    {
        IntPtr[] nextCNN;
        IntPtr nVs, nWorld, nPre, nBH, nBV, nComp;
        if (CompileAllShaders(out nVs, out nWorld, out nextCNN, out nPre, out nBH, out nBV, out nComp))
        {
            Release(vs); Release(psWorld); ReleaseCNN(cnn); Release(psPrefilter); Release(psBlurH); Release(psBlurV); Release(psComposite);
            vs = nVs; psWorld = nWorld; cnn = nextCNN; psPrefilter = nPre; psBlurH = nBH; psBlurV = nBV; psComposite = nComp;
            ReleaseTemporal();
            temporalUnavailable = temporalX2Unavailable = false;
            TextureGeneration++;
            LastReloadOk = true;
            Debug.Log("[Luz] Shader HLSL recarregado com sucesso (F9)!");
        }
        else
        {
            LastReloadOk = false;
            Debug.LogWarning("[Luz] Falha no hot-reload HLSL; mantendo shader anterior.");
        }
    }

    bool CompileVS(byte[] src, string entry, out IntPtr shader)
    {
        shader = IntPtr.Zero;
        IntPtr blob = CompileBlob(src, entry, "vs_5_0");
        if (blob == IntPtr.Zero) return false;
        IntPtr ptr = BlobPtr(blob);
        IntPtr sz = BlobSize(blob);
        int hr = CreateVertexShader(device, ptr, sz, IntPtr.Zero, out shader);
        Release(blob);
        return hr >= 0 && shader != IntPtr.Zero;
    }

    bool CompilePS(byte[] src, string entry, out IntPtr shader)
    {
        shader = IntPtr.Zero;
        IntPtr blob = CompileBlob(src, entry, "ps_5_0");
        if (blob == IntPtr.Zero) return false;
        IntPtr ptr = BlobPtr(blob);
        IntPtr sz = BlobSize(blob);
        int hr = CreatePixelShader(device, ptr, sz, IntPtr.Zero, out shader);
        Release(blob);
        return hr >= 0 && shader != IntPtr.Zero;
    }

    // Compilar leva segundos e acontecia de novo a cada F4, modo foto e troca de mapa. O bytecode
    // fica guardado enquanto o arquivo .hlsl for o mesmo; o cache segura uma referencia de cada blob.
    static readonly System.Collections.Generic.Dictionary<string, IntPtr> blobCache = new System.Collections.Generic.Dictionary<string, IntPtr>();
    static byte[] blobCacheSource;
    static string diskFolder, diskKey;
    static bool diskUsed, diskOff;
    static volatile bool prewarmStop;
    static bool prewarmStarted;
    const uint CompileFlags = 0x00008000; // OPTIMIZATION_LEVEL3

    // Compila num thread de fundo enquanto o jogador esta no menu, para a entrada no mapa nao travar.
    public static void Prewarm(string hlslPath)
    {
        if (prewarmStarted || SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Direct3D11) return;
        prewarmStarted = true;
        var worker = new System.Threading.Thread(delegate() { PrewarmWorker(hlslPath); });
        worker.IsBackground = true;
        worker.Priority = System.Threading.ThreadPriority.BelowNormal;
        worker.Name = "Farewell shaders";
        worker.Start();
    }

    public static void StopPrewarm() { prewarmStop = true; }

    static void PrewarmWorker(string hlslPath)
    {
        try
        {
            if (!File.Exists(hlslPath)) return;
            byte[] src = File.ReadAllBytes(hlslPath);
            lock (blobCache) { if (diskFolder == null) diskFolder = ShaderCache.FolderFor(hlslPath) ?? ""; }
            string[] entries = {
                "VSMain", "PSWorldLighting", "PSComposite", "PSBloomPrefilter", "PSBloomBlurH", "PSBloomBlurV",
                "CSResolve", "PSTexture2x", "CSA0", "CSA1", "CSA2", "CSA3" };
            bool neural = File.Exists(Path.Combine(Path.GetDirectoryName(hlslPath), "FarewellNeural.bin"));
            for (int i = 0; i < entries.Length && !prewarmStop; i++)
            {
                if (i >= 6 && !neural) break;
                string target = i == 0 ? "vs_5_0" : entries[i].StartsWith("CS", StringComparison.Ordinal) ? "cs_5_0" : "ps_5_0";
                IntPtr blob = CompileBlob(src, entries[i], target);
                if (blob == IntPtr.Zero) return; // o thread de desenho repete e mostra o erro
                Release(blob);
            }
        }
        catch (Exception ex) { Debug.LogWarning("[Luz] Preparo dos shaders: " + ex.Message); }
    }

    static bool DropDiskShaders()
    {
        lock (blobCache)
        {
            if (!diskUsed || diskOff) return false;
            diskOff = true;
            foreach (IntPtr old in blobCache.Values) Release(old);
            blobCache.Clear();
            ShaderCache.Purge(diskFolder, null);
        }
        Debug.LogWarning("[Luz] Cache de shaders descartado; compilando de novo.");
        return true;
    }

    static IntPtr LoadDiskBlob(string entry)
    {
        if (diskOff) return IntPtr.Zero;
        byte[] code = ShaderCache.Load(diskFolder, diskKey, entry);
        if (code == null) return IntPtr.Zero;
        IntPtr blob;
        if (D3DCreateBlob((IntPtr)code.Length, out blob) < 0 || blob == IntPtr.Zero) return IntPtr.Zero;
        Marshal.Copy(code, 0, BlobPtr(blob), code.Length);
        diskUsed = true;
        return blob;
    }

    static void SaveDiskBlob(string entry, IntPtr blob)
    {
        if (diskOff) return;
        byte[] code = new byte[(int)BlobSize(blob).ToInt64()];
        Marshal.Copy(BlobPtr(blob), code, 0, code.Length);
        ShaderCache.Save(diskFolder, diskKey, entry, code);
    }

    static bool SameSource(byte[] a, byte[] b)
    {
        if (a == null || b == null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    static IntPtr CompileBlob(byte[] src, string entry, string target)
    {
        lock (blobCache)
        {
            if (!ReferenceEquals(blobCacheSource, src))
            {
                if (!SameSource(blobCacheSource, src))
                {
                    foreach (IntPtr old in blobCache.Values) Release(old);
                    blobCache.Clear();
                    diskKey = ShaderCache.KeyOf(src, CompileFlags);
                    ShaderCache.Purge(diskFolder, diskKey);
                }
                blobCacheSource = src;
            }
            IntPtr blob;
            if (!blobCache.TryGetValue(entry, out blob))
            {
                blob = LoadDiskBlob(entry);
                if (blob == IntPtr.Zero)
                {
                    blob = CompileBlobUncached(src, entry, target);
                    if (blob == IntPtr.Zero) return IntPtr.Zero;
                    SaveDiskBlob(entry, blob);
                }
                blobCache[entry] = blob;
            }
            Marshal.AddRef(blob);
            return blob;
        }
    }

    static IntPtr CompileBlobUncached(byte[] src, string entry, string target)
    {
        IntPtr code, err;
        int hr = D3DCompile(src, (IntPtr)src.Length, "Farewell.hlsl", IntPtr.Zero, IntPtr.Zero, entry, target, CompileFlags, 0, out code, out err);
        if (err != IntPtr.Zero)
        {
            IntPtr p = BlobPtr(err);
            int sz = (int)BlobSize(err).ToInt64();
            string msg = sz > 0 ? Marshal.PtrToStringAnsi(p, sz) : "";
            if (!string.IsNullOrEmpty(msg))
            {
                if (hr < 0) Debug.LogError("[Luz] HLSL " + entry + ": " + msg.Trim());
                else Debug.LogWarning("[Luz] HLSL " + entry + ": " + msg.Trim());
            }
            Release(err);
        }
        if (hr < 0)
        {
            Release(code);
            return IntPtr.Zero;
        }
        return code;
    }

    bool CreateInternalRTs(int w, int h)
    {
        int qw = Math.Max(1, w / 4);
        int qh = Math.Max(1, h / 4);
        if (!CreateRT(w, h, DXGI_FORMAT_R16G16B16A16_FLOAT, out texWorld, out srvWorld, out rtvWorld)) return false;
        if (!CreateRT(qw, qh, DXGI_FORMAT_R16G16B16A16_FLOAT, out texBloomA, out srvBloomA, out rtvBloomA)) return false;
        if (!CreateRT(qw, qh, DXGI_FORMAT_R16G16B16A16_FLOAT, out texBloomB, out srvBloomB, out rtvBloomB)) return false;
        return true;
    }

    bool CreateRT(int w, int h, uint fmt, out IntPtr tex, out IntPtr srv, out IntPtr rtv)
    {
        tex = srv = rtv = IntPtr.Zero;
        var td = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = fmt,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE_DEFAULT,
            BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET
        };
        if (CreateTexture2D(device, ref td, IntPtr.Zero, out tex) < 0) return false;
        if (CreateShaderResourceView(device, tex, IntPtr.Zero, out srv) < 0) return false;
        if (CreateRenderTargetView(device, tex, IntPtr.Zero, out rtv) < 0) return false;
        return true;
    }

    void UpdateUnityViews(IntPtr sp, IntPtr dp, IntPtr dnp)
    {
        if (sp != lastSrcPtr)
        {
            Release(cachedSrcSrv); Release(cachedSrcTex);
            cachedSrcSrv = cachedSrcTex = IntPtr.Zero;
            lastSrcPtr = sp;
            cachedSrcSrv = ResolveOrCreateSRV(sp, out cachedSrcTex);
        }
        if (dp != lastDstPtr)
        {
            Release(cachedDstRtv); Release(cachedDstTex);
            cachedDstRtv = cachedDstTex = IntPtr.Zero;
            lastDstPtr = dp;
            cachedDstTex = ResolveTexture2D(dp);
            if (cachedDstTex != IntPtr.Zero)
            {
                D3D11_TEXTURE2D_DESC td;
                TexGetDesc(cachedDstTex, out td);
                var rtvDesc = new D3D11_RENDER_TARGET_VIEW_DESC
                {
                    Format = ResolveFormat(td.Format),
                    ViewDimension = 4, // D3D11_RTV_DIMENSION_TEXTURE2D
                    MipSlice = 0
                };
                IntPtr pDesc = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(D3D11_RENDER_TARGET_VIEW_DESC)));
                try
                {
                    Marshal.StructureToPtr(rtvDesc, pDesc, false);
                    int hr = CreateRenderTargetView(device, cachedDstTex, pDesc, out cachedDstRtv);
                    if (hr < 0 || cachedDstRtv == IntPtr.Zero)
                    {
                        Debug.LogError("[Luz] CreateRenderTargetView falhou HR=0x" + hr.ToString("X8") + " fmt=" + td.Format);
                        failed = true;
                    }
                }
                finally { Marshal.FreeHGlobal(pDesc); }
            }
        }
        if (dnp != lastDnPtr)
        {
            Release(cachedDnSrv); Release(cachedDnTex);
            cachedDnSrv = cachedDnTex = IntPtr.Zero;
            lastDnPtr = dnp;
            cachedDnSrv = ResolveOrCreateSRV(dnp, out cachedDnTex);
        }
    }

    void UpdateExtraViews()
    {
        for (int i = 0; i < 2; i++)
        {
            if (frameExtras[i] == lastExtras[i]) continue;
            Release(extraSrv[i]); Release(extraTex[i]);
            extraSrv[i] = extraTex[i] = IntPtr.Zero;
            lastExtras[i] = frameExtras[i];
            extraSrv[i] = ResolveOrCreateSRV(frameExtras[i], out extraTex[i]);
        }
    }

    IntPtr ResolveOrCreateSRV(IntPtr unk, out IntPtr texOut)
    {
        texOut = IntPtr.Zero;
        if (unk == IntPtr.Zero) return IntPtr.Zero;

        // Unity 5.4 D3D11 entrega ID3D11Texture2D*; testa Texture2D antes de SRV para evitar warnings de QI no DXVK.
        IntPtr srv;
        if (QueryInterface(unk, ref IID_ID3D11Texture2D, out texOut) < 0 || texOut == IntPtr.Zero)
        {
            texOut = IntPtr.Zero;
            if (QueryInterface(unk, ref IID_ID3D11ShaderResourceView, out srv) >= 0 && srv != IntPtr.Zero)
                return srv;
            return IntPtr.Zero;
        }

        D3D11_TEXTURE2D_DESC td;
        TexGetDesc(texOut, out td);
        var srvDesc = new D3D11_SHADER_RESOURCE_VIEW_DESC
        {
            Format = ResolveFormat(td.Format),
            ViewDimension = 4, // D3D11_SRV_DIMENSION_TEXTURE2D
            MostDetailedMip = 0,
            MipLevels = 1
        };
        IntPtr pDesc = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(D3D11_SHADER_RESOURCE_VIEW_DESC)));
        try
        {
            Marshal.StructureToPtr(srvDesc, pDesc, false);
            int hr = CreateShaderResourceView(device, texOut, pDesc, out srv);
            if (hr < 0 || srv == IntPtr.Zero)
            {
                Debug.LogError("[Luz] CreateShaderResourceView falhou HR=0x" + hr.ToString("X8") + " fmt=" + td.Format);
                failed = true;
                return IntPtr.Zero;
            }
            return srv;
        }
        finally { Marshal.FreeHGlobal(pDesc); }
    }

    static uint ResolveFormat(uint texFmt)
    {
        if (texFmt == 9) return 10;  // R16G16B16A16_TYPELESS -> R16G16B16A16_FLOAT
        if (texFmt == 27) return 28; // R8G8B8A8_TYPELESS -> R8G8B8A8_UNORM
        if (texFmt == 90) return 87; // B8G8R8A8_TYPELESS -> B8G8R8A8_UNORM
        return texFmt;
    }

    IntPtr ResolveTexture2D(IntPtr unk)
    {
        if (unk == IntPtr.Zero) return IntPtr.Zero;
        IntPtr tex;
        if (QueryInterface(unk, ref IID_ID3D11Texture2D, out tex) >= 0 && tex != IntPtr.Zero)
            return tex;

        IntPtr srv;
        if (QueryInterface(unk, ref IID_ID3D11ShaderResourceView, out srv) >= 0 && srv != IntPtr.Zero)
        {
            IntPtr res;
            ViewGetResource(srv, out res);
            Release(srv);
            if (res != IntPtr.Zero)
            {
                int hr = QueryInterface(res, ref IID_ID3D11Texture2D, out tex);
                Release(res);
                if (hr >= 0 && tex != IntPtr.Zero) return tex;
            }
        }
        return IntPtr.Zero;
    }

    void CacheContextDelegates()
    {
        fnPSSetSRVs = Vtbl<SetPtrArray_Fn>(ctx, 8);
        fnPSSetShader = Vtbl<SetShader_Fn>(ctx, 9);
        fnPSSetSamplers = Vtbl<SetPtrArray_Fn>(ctx, 10);
        fnVSSetShader = Vtbl<SetShader_Fn>(ctx, 11);
        fnDraw = Vtbl<Draw_Fn>(ctx, 13);
        fnPSSetCBs = Vtbl<SetPtrArray_Fn>(ctx, 16);
        fnIASetIL = Vtbl<SetIL_Fn>(ctx, 17);
        fnIASetTopo = Vtbl<SetTopo_Fn>(ctx, 24);
        fnOMSetRT = Vtbl<OMSetRT_Fn>(ctx, 33);
        fnOMSetBlend = Vtbl<OMSetBlend_Fn>(ctx, 35);
        fnOMSetDS = Vtbl<OMSetDS_Fn>(ctx, 36);
        fnRSSetState = Vtbl<RSSetState_Fn>(ctx, 43);
        fnRSSetVP = Vtbl<RSSetVP_Fn>(ctx, 44);
        fnUpdateSub = Vtbl<UpdateSub_Fn>(ctx, 48);

        fnPSGetSRVs = Vtbl<GetPtrArray_Fn>(ctx, 73);
        fnPSGetShader = Vtbl<GetShader_Fn>(ctx, 74);
        fnPSGetSamplers = Vtbl<GetPtrArray_Fn>(ctx, 75);
        fnVSGetShader = Vtbl<GetShader_Fn>(ctx, 76);
        fnPSGetCBs = Vtbl<GetPtrArray_Fn>(ctx, 77);
        fnIAGetIL = Vtbl<GetIL_Fn>(ctx, 78);
        fnIAGetTopo = Vtbl<GetTopo_Fn>(ctx, 83);
        fnOMGetRT = Vtbl<OMGetRT_Fn>(ctx, 89);
        fnOMGetBlend = Vtbl<OMGetBlend_Fn>(ctx, 91);
        fnOMGetDS = Vtbl<OMGetDS_Fn>(ctx, 92);
        fnRSGetState = Vtbl<RSGetState_Fn>(ctx, 94);
        fnRSGetVP = Vtbl<RSGetVP_Fn>(ctx, 95);
    }

    void PackParams(ref ShaderParams p)
    {
        int o = 0;
        WriteVec(ref p.ScreenSize, ref o); WriteVec(ref p.CameraParams, ref o);
        WriteVec(ref p.SunDirIntensity, ref o); WriteVec(ref p.SunColorTemp, ref o);
        WriteVec(ref p.SunScreenPos, ref o); WriteVec(ref p.FogColorDensity, ref o);
        WriteVec(ref p.AoParams, ref o); WriteVec(ref p.ShaderParams2, ref o);
        WriteVec(ref p.GradingParams, ref o); WriteVec(ref p.EffectParams, ref o);
        WriteVec(ref p.CameraPos, ref o); WriteVec(ref p.CamRight, ref o);
        WriteVec(ref p.CamUp, ref o); WriteVec(ref p.CamForward, ref o);
        WriteVec(ref p.PostParams, ref o); WriteVec(ref p.Reserved1, ref o);
        WriteVec(ref p.GlassRect, ref o); WriteVec(ref p.GlassParams, ref o);
        WriteVec(ref p.WeatherParams, ref o);
        WriteVec(ref p.NeuralParams, ref o);
        WriteVec(ref p.PrevVP0, ref o); WriteVec(ref p.PrevVP1, ref o);
        WriteVec(ref p.PrevVP2, ref o); WriteVec(ref p.PrevVP3, ref o);
        Marshal.Copy(paramFloats, 0, cbufHost, 96);
    }

    void WriteVec(ref Vector4 v, ref int o)
    {
        paramFloats[o++] = v.x;
        paramFloats[o++] = v.y;
        paramFloats[o++] = v.z;
        paramFloats[o++] = v.w;
    }

    void ExecutePasses(ref ShaderParams p, int w, int h)
    {
        int qw = Math.Max(1, w / 4);
        int qh = Math.Max(1, h / 4);

        IntPtr oldDsv;
        fnOMGetRT(ctx, 1, oldRtvs, out oldDsv);

        uint numVp = 1;
        fnRSGetVP(ctx, ref numVp, oldVps);

        IntPtr oldVs, oldPs, oldIl, oldBs, oldDs, oldRs;
        uint oldStencilRef, oldSampleMask, oldTopo;

        fnVSGetShader(ctx, out oldVs, IntPtr.Zero, IntPtr.Zero);
        fnPSGetShader(ctx, out oldPs, IntPtr.Zero, IntPtr.Zero);
        fnPSGetSRVs(ctx, 0, 4, oldSrvs);
        fnPSGetSamplers(ctx, 0, 1, oldSamps);
        fnPSGetCBs(ctx, 0, 1, oldCbs);
        fnIAGetIL(ctx, out oldIl);
        fnIAGetTopo(ctx, out oldTopo);
        fnOMGetBlend(ctx, out oldBs, oldBlendFactor, out oldSampleMask);
        fnOMGetDS(ctx, out oldDs, out oldStencilRef);
        fnRSGetState(ctx, out oldRs);

        try
        {
            PackParams(ref p);
            fnUpdateSub(ctx, cbuffer, 0, IntPtr.Zero, cbufHost, 0, 0);

            fnIASetIL(ctx, IntPtr.Zero);
            fnIASetTopo(ctx, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            fnVSSetShader(ctx, vs, IntPtr.Zero, 0);
            tmp1[0] = samplerLinear; fnPSSetSamplers(ctx, 0, 1, tmp1);
            tmp1[0] = cbuffer; fnPSSetCBs(ctx, 0, 1, tmp1);
            fnOMSetBlend(ctx, blendOpaque, zeroBlendFactor, 0xFFFFFFFF);
            fnOMSetDS(ctx, depthDisabled, 0);
            fnRSSetState(ctx, rasterCullNone);

            vpFull[0] = new D3D11_VIEWPORT { Width = w, Height = h, MinDepth = 0, MaxDepth = 1 };
            vpQuarter[0] = new D3D11_VIEWPORT { Width = qw, Height = qh, MinDepth = 0, MaxDepth = 1 };

            ProcessTexture(ref p);
            // PASS 1: World Lighting -> rtWorldFull
            fnPSSetSRVs(ctx, 0, 4, nullSrvs);
            tmp1[0] = rtvWorld; fnOMSetRT(ctx, 1, tmp1, IntPtr.Zero);
            fnRSSetVP(ctx, 1, vpFull);
            fnPSSetShader(ctx, psWorld, IntPtr.Zero, 0);
            worldSrvs[0] = cachedSrcSrv; worldSrvs[1] = cachedDnSrv;
            worldSrvs[2] = extraSrv[0]; worldSrvs[3] = extraSrv[1];
            fnPSSetSRVs(ctx, 0, 4, worldSrvs);
            fnDraw(ctx, 3, 0);

            IntPtr scene = p.NeuralParams.x >= 2f ? ComputeTemporal(p.NeuralParams.x >= 3f, w, h) : srvWorld;

            bool doBloom = p.EffectParams.y > 0.001f;
            if (doBloom)
            {
                // PASS 2: Bloom Prefilter -> rtBloomA (quarter-res)
                fnPSSetSRVs(ctx, 0, 4, nullSrvs);
                tmp1[0] = rtvBloomA; fnOMSetRT(ctx, 1, tmp1, IntPtr.Zero);
                fnRSSetVP(ctx, 1, vpQuarter);
                fnPSSetShader(ctx, psPrefilter, IntPtr.Zero, 0);
                tmp2[0] = scene; tmp2[1] = IntPtr.Zero; fnPSSetSRVs(ctx, 0, 2, tmp2);
                fnDraw(ctx, 3, 0);

                // PASS 3A: Bloom Blur H -> rtBloomB
                fnPSSetSRVs(ctx, 0, 4, nullSrvs);
                tmp1[0] = rtvBloomB; fnOMSetRT(ctx, 1, tmp1, IntPtr.Zero);
                fnPSSetShader(ctx, psBlurH, IntPtr.Zero, 0);
                tmp2[0] = srvBloomA; tmp2[1] = IntPtr.Zero; fnPSSetSRVs(ctx, 0, 2, tmp2);
                fnDraw(ctx, 3, 0);

                // PASS 3B: Bloom Blur V -> rtBloomA
                fnPSSetSRVs(ctx, 0, 4, nullSrvs);
                tmp1[0] = rtvBloomA; fnOMSetRT(ctx, 1, tmp1, IntPtr.Zero);
                fnPSSetShader(ctx, psBlurV, IntPtr.Zero, 0);
                tmp2[0] = srvBloomB; tmp2[1] = IntPtr.Zero; fnPSSetSRVs(ctx, 0, 2, tmp2);
                fnDraw(ctx, 3, 0);
            }

            // PASS 4: Composite -> cachedDstRtv (full-res)
            fnPSSetSRVs(ctx, 0, 4, nullSrvs);
            tmp1[0] = cachedDstRtv; fnOMSetRT(ctx, 1, tmp1, IntPtr.Zero);
            fnRSSetVP(ctx, 1, vpFull);
            fnPSSetShader(ctx, psComposite, IntPtr.Zero, 0);
            compositeSrvs[0] = scene;
            compositeSrvs[1] = doBloom ? srvBloomA : IntPtr.Zero;
            compositeSrvs[2] = cachedDnSrv;
            fnPSSetSRVs(ctx, 0, 3, compositeSrvs);
            fnDraw(ctx, 3, 0);

        }
        finally
        {
            fnPSSetSRVs(ctx, 0, 4, nullSrvs);
            fnOMSetRT(ctx, 1, oldRtvs, oldDsv);
            if (numVp > 0) fnRSSetVP(ctx, numVp, oldVps);
            fnVSSetShader(ctx, oldVs, IntPtr.Zero, 0);
            fnPSSetShader(ctx, oldPs, IntPtr.Zero, 0);
            fnPSSetSRVs(ctx, 0, 4, oldSrvs);
            fnPSSetSamplers(ctx, 0, 1, oldSamps);
            fnPSSetCBs(ctx, 0, 1, oldCbs);
            fnIASetIL(ctx, oldIl);
            fnIASetTopo(ctx, oldTopo);
            fnOMSetBlend(ctx, oldBs, oldBlendFactor, oldSampleMask);
            fnOMSetDS(ctx, oldDs, oldStencilRef);
            fnRSSetState(ctx, oldRs);

            Release(oldRtvs[0]); Release(oldDsv);
            Release(oldVs); Release(oldPs);
            Release(oldSrvs[0]); Release(oldSrvs[1]); Release(oldSrvs[2]); Release(oldSrvs[3]);
            Release(oldSamps[0]); Release(oldCbs[0]);
            Release(oldIl); Release(oldBs); Release(oldDs); Release(oldRs);
        }
    }

    void ReleaseInternalRTs()
    {
        temporalUnavailable = temporalX2Unavailable = false;
        ReleaseTemporal();
        ReleaseTextureScratch();
        Release(rtvWorld); Release(srvWorld); Release(texWorld);
        Release(rtvBloomA); Release(srvBloomA); Release(texBloomA);
        Release(rtvBloomB); Release(srvBloomB); Release(texBloomB);
        rtvWorld = srvWorld = texWorld = IntPtr.Zero;
        rtvBloomA = srvBloomA = texBloomA = IntPtr.Zero;
        rtvBloomB = srvBloomB = texBloomB = IntPtr.Zero;
    }

    void ReleaseDeviceObjects()
    {
        if (device == IntPtr.Zero && ctx == IntPtr.Zero) return;
        ReleaseInternalRTs();
        lastW = lastH = 0;
        Drop(ref cachedSrcSrv); Drop(ref cachedSrcTex);
        Drop(ref cachedDstRtv); Drop(ref cachedDstTex);
        Drop(ref cachedDnSrv); Drop(ref cachedDnTex);
        lastSrcPtr = lastDstPtr = lastDnPtr = IntPtr.Zero;
        for (int i = 0; i < 2; i++)
        {
            Drop(ref extraSrv[i]); Drop(ref extraTex[i]);
            lastExtras[i] = IntPtr.Zero;
        }
        Drop(ref vs); Drop(ref psWorld); Drop(ref psPrefilter); Drop(ref psBlurH); Drop(ref psBlurV); Drop(ref psComposite);
        ReleaseCNN(cnn);
        Drop(ref cbuffer); Drop(ref samplerLinear); Drop(ref blendOpaque); Drop(ref depthDisabled); Drop(ref rasterCullNone);
        Drop(ref ctx); Drop(ref device);
    }

    static void Drop(ref IntPtr obj)
    {
        IntPtr old = obj;
        obj = IntPtr.Zero;
        Release(old);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true; // um evento que ainda vai comecar ja desiste aqui
        lock (liveBridges) liveBridges.Remove(eventId);
        CancelTexture();
        ReleaseNativeRefs();
        lock (renderLock) // espera o quadro que o thread de desenho esta terminando
        {
            initialized = false;
            ReleaseDeviceObjects();
            if (cbufHost != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(cbufHost);
                cbufHost = IntPtr.Zero;
            }
        }
    }

    // ============================================================
    // Interop D3DCompiler_47 + COM vtables D3D11
    // ============================================================
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate void RenderEventDelegate(int eventId);

    [DllImport("D3DCompiler_47.dll", CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    static extern int D3DCompile(byte[] src, IntPtr srcSize, string sourceName, IntPtr defines, IntPtr include,
        string entryPoint, string target, uint flags1, uint flags2, out IntPtr code, out IntPtr errMsgs);

    [DllImport("D3DCompiler_47.dll", CallingConvention = CallingConvention.StdCall)]
    static extern int D3DCreateBlob(IntPtr size, out IntPtr blob);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int QI_Fn(IntPtr self, ref Guid iid, out IntPtr ppv);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void GetDevice_Fn(IntPtr self, out IntPtr dev);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void GetResource_Fn(IntPtr self, out IntPtr res);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void TexGetDesc_Fn(IntPtr self, out D3D11_TEXTURE2D_DESC desc);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr BlobPtr_Fn(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr BlobSize_Fn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateBuffer_Fn(IntPtr dev, ref D3D11_BUFFER_DESC desc, IntPtr init, out IntPtr buf);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateTex2D_Fn(IntPtr dev, ref D3D11_TEXTURE2D_DESC desc, IntPtr init, out IntPtr tex);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateSRV_Fn(IntPtr dev, IntPtr res, IntPtr desc, out IntPtr srv);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateRTV_Fn(IntPtr dev, IntPtr res, IntPtr desc, out IntPtr rtv);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateShader_Fn(IntPtr dev, IntPtr bytecode, IntPtr len, IntPtr linkage, out IntPtr shader);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateBlend_Fn(IntPtr dev, ref D3D11_BLEND_DESC desc, out IntPtr state);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateDS_Fn(IntPtr dev, ref D3D11_DEPTH_STENCIL_DESC desc, out IntPtr state);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateRS_Fn(IntPtr dev, ref D3D11_RASTERIZER_DESC desc, out IntPtr state);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateSamp_Fn(IntPtr dev, ref D3D11_SAMPLER_DESC desc, out IntPtr state);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void GetCtx_Fn(IntPtr dev, out IntPtr ctx);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void SetPtrArray_Fn(IntPtr ctx, uint slot, uint num, IntPtr[] arr);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void GetPtrArray_Fn(IntPtr ctx, uint slot, uint num, [Out] IntPtr[] arr);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void SetShader_Fn(IntPtr ctx, IntPtr shader, IntPtr classInst, uint numInst);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void GetShader_Fn(IntPtr ctx, out IntPtr shader, IntPtr classInst, IntPtr numInst);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void Draw_Fn(IntPtr ctx, uint vertCount, uint startVert);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void SetIL_Fn(IntPtr ctx, IntPtr il);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void GetIL_Fn(IntPtr ctx, out IntPtr il);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void SetTopo_Fn(IntPtr ctx, uint topo);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void GetTopo_Fn(IntPtr ctx, out uint topo);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void OMSetRT_Fn(IntPtr ctx, uint num, IntPtr[] rtvs, IntPtr dsv);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void OMGetRT_Fn(IntPtr ctx, uint num, [Out] IntPtr[] rtvs, out IntPtr dsv);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void OMSetBlend_Fn(IntPtr ctx, IntPtr state, float[] factor, uint mask);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void OMGetBlend_Fn(IntPtr ctx, out IntPtr state, [Out] float[] factor, out uint mask);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void OMSetDS_Fn(IntPtr ctx, IntPtr state, uint sref);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void OMGetDS_Fn(IntPtr ctx, out IntPtr state, out uint sref);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void RSSetState_Fn(IntPtr ctx, IntPtr state);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void RSGetState_Fn(IntPtr ctx, out IntPtr state);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void RSSetVP_Fn(IntPtr ctx, uint num, D3D11_VIEWPORT[] vps);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void RSGetVP_Fn(IntPtr ctx, ref uint num, [Out] D3D11_VIEWPORT[] vps);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void UpdateSub_Fn(IntPtr ctx, IntPtr res, uint sub, IntPtr box, IntPtr data, uint rowPitch, uint depthPitch);

    static T Vtbl<T>(IntPtr obj, int index) where T : class
    {
        IntPtr vtbl = Marshal.ReadIntPtr(obj);
        IntPtr fp = Marshal.ReadIntPtr(vtbl, index * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer(fp, typeof(T)) as T;
    }

    static int QueryInterface(IntPtr obj, ref Guid iid, out IntPtr ppv) { return Vtbl<QI_Fn>(obj, 0)(obj, ref iid, out ppv); }
    // Marshal.Release em vez de um delegate por chamada: sao dezenas por quadro e cada delegate era lixo para o GC.
    static void Release(IntPtr obj) { if (obj != IntPtr.Zero) Marshal.Release(obj); }
    static void GetDevice(IntPtr obj, out IntPtr dev) { Vtbl<GetDevice_Fn>(obj, 3)(obj, out dev); }
    static void ViewGetResource(IntPtr srv, out IntPtr res) { Vtbl<GetResource_Fn>(srv, 7)(srv, out res); }
    static void TexGetDesc(IntPtr tex, out D3D11_TEXTURE2D_DESC desc) { Vtbl<TexGetDesc_Fn>(tex, 10)(tex, out desc); }
    static IntPtr BlobPtr(IntPtr blob) { return Vtbl<BlobPtr_Fn>(blob, 3)(blob); }
    static IntPtr BlobSize(IntPtr blob) { return Vtbl<BlobSize_Fn>(blob, 4)(blob); }

    static int CreateBuffer(IntPtr dev, ref D3D11_BUFFER_DESC d, IntPtr init, out IntPtr b) { return Vtbl<CreateBuffer_Fn>(dev, 3)(dev, ref d, init, out b); }
    static int CreateTexture2D(IntPtr dev, ref D3D11_TEXTURE2D_DESC d, IntPtr init, out IntPtr t) { return Vtbl<CreateTex2D_Fn>(dev, 5)(dev, ref d, init, out t); }
    static int CreateShaderResourceView(IntPtr dev, IntPtr res, IntPtr desc, out IntPtr srv) { return Vtbl<CreateSRV_Fn>(dev, 7)(dev, res, desc, out srv); }
    static int CreateRenderTargetView(IntPtr dev, IntPtr res, IntPtr desc, out IntPtr rtv) { return Vtbl<CreateRTV_Fn>(dev, 9)(dev, res, desc, out rtv); }
    static int CreateVertexShader(IntPtr dev, IntPtr code, IntPtr len, IntPtr link, out IntPtr s) { return Vtbl<CreateShader_Fn>(dev, 12)(dev, code, len, link, out s); }
    static int CreatePixelShader(IntPtr dev, IntPtr code, IntPtr len, IntPtr link, out IntPtr s) { return Vtbl<CreateShader_Fn>(dev, 15)(dev, code, len, link, out s); }
    static int CreateBlendState(IntPtr dev, ref D3D11_BLEND_DESC d, out IntPtr s) { return Vtbl<CreateBlend_Fn>(dev, 20)(dev, ref d, out s); }
    static int CreateDepthStencilState(IntPtr dev, ref D3D11_DEPTH_STENCIL_DESC d, out IntPtr s) { return Vtbl<CreateDS_Fn>(dev, 21)(dev, ref d, out s); }
    static int CreateRasterizerState(IntPtr dev, ref D3D11_RASTERIZER_DESC d, out IntPtr s) { return Vtbl<CreateRS_Fn>(dev, 22)(dev, ref d, out s); }
    static int CreateSamplerState(IntPtr dev, ref D3D11_SAMPLER_DESC d, out IntPtr s) { return Vtbl<CreateSamp_Fn>(dev, 23)(dev, ref d, out s); }
    static void GetImmediateContext(IntPtr dev, out IntPtr c) { Vtbl<GetCtx_Fn>(dev, 40)(dev, out c); }

    static void PSSetShaderResources(IntPtr c, uint slot, uint n, IntPtr[] a) { Vtbl<SetPtrArray_Fn>(c, 8)(c, slot, n, a); }
    static void PSSetShader(IntPtr c, IntPtr s, IntPtr ci, uint ni) { Vtbl<SetShader_Fn>(c, 9)(c, s, ci, ni); }
    static void PSSetSamplers(IntPtr c, uint slot, uint n, IntPtr[] a) { Vtbl<SetPtrArray_Fn>(c, 10)(c, slot, n, a); }
    static void VSSetShader(IntPtr c, IntPtr s, IntPtr ci, uint ni) { Vtbl<SetShader_Fn>(c, 11)(c, s, ci, ni); }
    static void Draw(IntPtr c, uint vc, uint sv) { Vtbl<Draw_Fn>(c, 13)(c, vc, sv); }
    static void PSSetConstantBuffers(IntPtr c, uint slot, uint n, IntPtr[] a) { Vtbl<SetPtrArray_Fn>(c, 16)(c, slot, n, a); }
    static void IASetInputLayout(IntPtr c, IntPtr il) { Vtbl<SetIL_Fn>(c, 17)(c, il); }
    static void IASetPrimitiveTopology(IntPtr c, uint t) { Vtbl<SetTopo_Fn>(c, 24)(c, t); }
    static void OMSetRenderTargets(IntPtr c, uint n, IntPtr[] r, IntPtr d) { Vtbl<OMSetRT_Fn>(c, 33)(c, n, r, d); }
    static void OMSetBlendState(IntPtr c, IntPtr s, float[] f, uint m) { Vtbl<OMSetBlend_Fn>(c, 35)(c, s, f, m); }
    static void OMSetDepthStencilState(IntPtr c, IntPtr s, uint sr) { Vtbl<OMSetDS_Fn>(c, 36)(c, s, sr); }
    static void RSSetState(IntPtr c, IntPtr s) { Vtbl<RSSetState_Fn>(c, 43)(c, s); }
    static void RSSetViewports(IntPtr c, uint n, D3D11_VIEWPORT[] v) { Vtbl<RSSetVP_Fn>(c, 44)(c, n, v); }
    static void UpdateSubresource(IntPtr c, IntPtr res, uint sub, IntPtr box, IntPtr data, uint rp, uint dp) { Vtbl<UpdateSub_Fn>(c, 48)(c, res, sub, box, data, rp, dp); }

    static void PSGetShaderResources(IntPtr c, uint slot, uint n, IntPtr[] a) { Vtbl<GetPtrArray_Fn>(c, 73)(c, slot, n, a); }
    static void PSGetShader(IntPtr c, out IntPtr s, IntPtr ci, IntPtr ni) { Vtbl<GetShader_Fn>(c, 74)(c, out s, ci, ni); }
    static void PSGetSamplers(IntPtr c, uint slot, uint n, IntPtr[] a) { Vtbl<GetPtrArray_Fn>(c, 75)(c, slot, n, a); }
    static void VSGetShader(IntPtr c, out IntPtr s, IntPtr ci, IntPtr ni) { Vtbl<GetShader_Fn>(c, 76)(c, out s, ci, ni); }
    static void PSGetConstantBuffers(IntPtr c, uint slot, uint n, IntPtr[] a) { Vtbl<GetPtrArray_Fn>(c, 77)(c, slot, n, a); }
    static void IAGetInputLayout(IntPtr c, out IntPtr il) { Vtbl<GetIL_Fn>(c, 78)(c, out il); }
    static void IAGetPrimitiveTopology(IntPtr c, out uint t) { Vtbl<GetTopo_Fn>(c, 83)(c, out t); }
    static void OMGetRenderTargets(IntPtr c, uint n, IntPtr[] r, out IntPtr d) { Vtbl<OMGetRT_Fn>(c, 89)(c, n, r, out d); }
    static void OMGetBlendState(IntPtr c, out IntPtr s, float[] f, out uint m) { Vtbl<OMGetBlend_Fn>(c, 91)(c, out s, f, out m); }
    static void OMGetDepthStencilState(IntPtr c, out IntPtr s, out uint sr) { Vtbl<OMGetDS_Fn>(c, 92)(c, out s, out sr); }
    static void RSGetState(IntPtr c, out IntPtr s) { Vtbl<RSGetState_Fn>(c, 94)(c, out s); }
    static void RSGetViewports(IntPtr c, ref uint n, D3D11_VIEWPORT[] v) { Vtbl<RSGetVP_Fn>(c, 95)(c, ref n, v); }

    [StructLayout(LayoutKind.Sequential)]
    struct DXGI_SAMPLE_DESC { public uint Count, Quality; }

    [StructLayout(LayoutKind.Sequential)]
    struct D3D11_BUFFER_DESC
    {
        public uint ByteWidth, Usage, BindFlags, CPUAccessFlags, MiscFlags, StructureByteStride;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct D3D11_TEXTURE2D_DESC
    {
        public uint Width, Height, MipLevels, ArraySize, Format;
        public DXGI_SAMPLE_DESC SampleDesc;
        public uint Usage, BindFlags, CPUAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct D3D11_SHADER_RESOURCE_VIEW_DESC
    {
        public uint Format, ViewDimension, MostDetailedMip, MipLevels, FirstArraySlice, ArraySize;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct D3D11_RENDER_TARGET_VIEW_DESC
    {
        public uint Format, ViewDimension, MipSlice, FirstArraySlice, ArraySize;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct D3D11_SAMPLER_DESC
    {
        public int Filter, AddressU, AddressV, AddressW;
        public float MipLODBias;
        public uint MaxAnisotropy;
        public int ComparisonFunc;
        public float BorderColor0, BorderColor1, BorderColor2, BorderColor3;
        public float MinLOD, MaxLOD;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct D3D11_RENDER_TARGET_BLEND_DESC
    {
        public int BlendEnable, SrcBlend, DestBlend, BlendOp, SrcBlendAlpha, DestBlendAlpha, BlendOpAlpha;
        public byte RenderTargetWriteMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct D3D11_BLEND_DESC
    {
        public int AlphaToCoverageEnable, IndependentBlendEnable;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public D3D11_RENDER_TARGET_BLEND_DESC[] RenderTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct D3D11_DEPTH_STENCILOP_DESC
    {
        public int StencilFailOp, StencilDepthFailOp, StencilPassOp, StencilFunc;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct D3D11_DEPTH_STENCIL_DESC
    {
        public int DepthEnable, DepthWriteMask, DepthFunc, StencilEnable;
        public byte StencilReadMask, StencilWriteMask;
        public D3D11_DEPTH_STENCILOP_DESC FrontFace, BackFace;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct D3D11_RASTERIZER_DESC
    {
        public int FillMode, CullMode, FrontCounterClockwise, DepthBias;
        public float DepthBiasClamp, SlopeScaledDepthBias;
        public int DepthClipEnable, ScissorEnable, MultisampleEnable, AntialiasedLineEnable;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct D3D11_VIEWPORT
    {
        public float TopLeftX, TopLeftY, Width, Height, MinDepth, MaxDepth;
    }
}
