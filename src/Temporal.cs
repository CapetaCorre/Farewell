using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;

internal sealed partial class ShaderBridge
{
    // 0/1: packed x2 features. 2/3: HDR history. 4/5: world normal + depth.
    readonly IntPtr[] textures = new IntPtr[6], views = new IntPtr[6], outputs = new IntPtr[6];
    readonly IntPtr[] inputs = new IntPtr[6], zeroInputs = new IntPtr[6], originalInputs = new IntPtr[6];
    readonly IntPtr[] targets = new IntPtr[2], zeroTargets = new IntPtr[2], originalTargets = new IntPtr[2];
    readonly IntPtr[] originalCB = new IntPtr[1], originalSampler = new IntPtr[1];
    int historyIndex;
    bool temporalX2Unavailable;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate void SetUAV(IntPtr context, uint start, uint count, IntPtr[] resources, IntPtr counters);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate void Dispatch(IntPtr context, uint x, uint y, uint z);
    SetUAV bindOutputs;
    Dispatch dispatch;
    SetPtrArray_Fn bindInputs, bindSampler, bindCB;
    GetPtrArray_Fn getInputs, getOutputs, getSampler, getCB;
    GetShader_Fn getCS;
    SetShader_Fn bindCS;

    void CacheCompute()
    {
        dispatch = Vtbl<Dispatch>(ctx, 41);
        bindInputs = Vtbl<SetPtrArray_Fn>(ctx, 67);
        bindOutputs = Vtbl<SetUAV>(ctx, 68);
        bindCS = Vtbl<SetShader_Fn>(ctx, 69);
        bindSampler = Vtbl<SetPtrArray_Fn>(ctx, 70);
        bindCB = Vtbl<SetPtrArray_Fn>(ctx, 71);
        getInputs = Vtbl<GetPtrArray_Fn>(ctx, 105);
        getOutputs = Vtbl<GetPtrArray_Fn>(ctx, 106);
        getCS = Vtbl<GetShader_Fn>(ctx, 107);
        getSampler = Vtbl<GetPtrArray_Fn>(ctx, 108);
        getCB = Vtbl<GetPtrArray_Fn>(ctx, 109);
    }

    bool CompileCNN(byte[] src, IntPtr[] kernels)
    {
        // The candidate set owns its own buffer and SRV until the atomic F9 swap.
        string path = Path.Combine(Path.GetDirectoryName(hlslPath), "FarewellNeural.bin");
        try
        {
            if (!File.Exists(path))
            {
                Debug.LogWarning("[Luz] FarewellNeural.bin ausente. Modos 2/3 e texturas CNN desativados.");
                return true;
            }
            if (!CompilePS(src, "PSTexture2x", out kernels[7])) return false;
            byte[] data = File.ReadAllBytes(path);
            if (data.Length != 2175 * 4) throw new InvalidDataException("Invalid CNN size");
            for (int i = 0; i < 5; i++)
            {
                IntPtr blob = CompileBlob(src, i == 4 ? "CSResolve" : "CSA" + i, "cs_5_0");
                if (blob == IntPtr.Zero) return false;
                try
                {
                    if (Vtbl<CreateShader_Fn>(device, 18)(device, BlobPtr(blob), BlobSize(blob),
                            IntPtr.Zero, out kernels[i]) < 0) return false;
                }
                finally { Release(blob); }
            }
            var bd = new D3D11_BUFFER_DESC {
                ByteWidth = (uint)data.Length, BindFlags = 8, MiscFlags = 0x40, StructureByteStride = 4
            };
            if (CreateBuffer(device, ref bd, IntPtr.Zero, out kernels[5]) < 0) return false;
            GCHandle handle = GCHandle.Alloc(data, GCHandleType.Pinned);
            try { fnUpdateSub(ctx, kernels[5], 0, IntPtr.Zero, handle.AddrOfPinnedObject(), 0, 0); }
            finally { handle.Free(); }
            return CreateShaderResourceView(device, kernels[5], IntPtr.Zero, out kernels[6]) >= 0;
        }
        catch (Exception ex)
        {
            Debug.LogError("[Luz] CNN: " + ex.Message);
            return false;
        }
    }

    // 0/1 so existem no modo x2: no modo padrao eram dezenas de MB de video reservados sem uso.
    void EnsureTemporal(ref ShaderParams p, int w, int h)
    {
        if (p.NeuralParams.x < 2f)
        {
            temporalUnavailable = temporalX2Unavailable = false;
            if (views[2] != IntPtr.Zero) ReleaseTemporal();
            return;
        }
        if (temporalUnavailable) { p.NeuralParams.x = 0f; return; }
        if (p.NeuralParams.x >= 3f && temporalX2Unavailable) p.NeuralParams.x = 2f;
        bool x2 = p.NeuralParams.x >= 3f;
        if (views[2] != IntPtr.Zero && x2 == (views[0] != IntPtr.Zero)) return;

        ReleaseTemporal();
        if (CreateTemporal(w, h, x2 ? 0 : 2)) return;
        ReleaseTemporal();
        if (x2)
        {
            temporalX2Unavailable = true;
            p.NeuralParams.x = 2f;
            Debug.LogWarning("[Luz] Sem memoria de video para o Temporal 3D + x2. Usando o Temporal 3D.");
            if (CreateTemporal(w, h, 2)) return;
            ReleaseTemporal();
        }
        temporalUnavailable = true;
        p.NeuralParams.x = 0f;
        Debug.LogError("[Luz] Temporal UAV allocation failed. Neural pass disabled.");
    }

    bool CreateTemporal(int w, int h, int first)
    {
        var desc = new D3D11_TEXTURE2D_DESC {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1,
            Format = DXGI_FORMAT_R16G16B16A16_FLOAT,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 }, BindFlags = 8 | 128
        };
        for (int j = first; j < views.Length; j++)
        {
            if (CreateTexture2D(device, ref desc, IntPtr.Zero, out textures[j]) < 0 ||
                CreateShaderResourceView(device, textures[j], IntPtr.Zero, out views[j]) < 0 ||
                Vtbl<CreateSRV_Fn>(device, 8)(device, textures[j], IntPtr.Zero, out outputs[j]) < 0)
                return false;
        }
        return true;
    }

    void ReleaseTemporal()
    {
        previousFar = 0;
        historyIndex = 0;
        for (int j = 0; j < views.Length; j++)
        {
            Release(outputs[j]); Release(views[j]); Release(textures[j]);
            outputs[j] = views[j] = textures[j] = IntPtr.Zero;
        }
    }

    void ClearCompute()
    {
        bindOutputs(ctx, 0, 2, zeroTargets, IntPtr.Zero);
        bindInputs(ctx, 0, 6, zeroInputs);
    }

    IntPtr ComputeTemporal(bool x2, int width, int height, IntPtr textureInput = default(IntPtr))
    {
        bool textureJob = textureInput != IntPtr.Zero;
        IntPtr[] featureViews = textureJob ? textureViews : views;
        IntPtr[] featureOutputs = textureJob ? textureOutputs : outputs;
        IntPtr old;
        getCS(ctx, out old, IntPtr.Zero, IntPtr.Zero);
        getInputs(ctx, 0, 6, originalInputs);
        getOutputs(ctx, 0, 2, originalTargets);
        getCB(ctx, 0, 1, originalCB);
        getSampler(ctx, 0, 1, originalSampler);
        try
        {
            fnPSSetSRVs(ctx, 0, 3, nullSrvs);
            fnOMSetRT(ctx, 0, tmp1, IntPtr.Zero);
            ClearCompute();
            tmp1[0] = cbuffer; bindCB(ctx, 0, 1, tmp1);
            tmp1[0] = samplerLinear; bindSampler(ctx, 0, 1, tmp1);
            Array.Clear(inputs, 0, inputs.Length);
            inputs[3] = cnn[6];
            int next = 1 - historyIndex;
            for (int layer = x2 ? 0 : 4; layer <= (textureJob ? 3 : 4); layer++)
            {
                bool resolve = layer == 4;
                inputs[0] = layer == 0 || resolve ? (textureJob ? textureInput : srvWorld) : featureViews[(layer - 1) & 1];
                if (resolve)
                {
                    inputs[1] = cachedDnSrv;
                    inputs[2] = x2 ? views[1] : IntPtr.Zero;
                    inputs[4] = views[2 + historyIndex];
                    inputs[5] = views[4 + historyIndex];
                }
                targets[0] = featureOutputs[resolve ? 2 + next : layer & 1];
                targets[1] = resolve ? outputs[4 + next] : IntPtr.Zero;
                bindInputs(ctx, 0, 6, inputs);
                bindOutputs(ctx, 0, 2, targets, IntPtr.Zero);
                bindCS(ctx, cnn[layer], IntPtr.Zero, 0);
                dispatch(ctx, (uint)(width + 15) / 16, (uint)(height + 15) / 16, 1);
                ClearCompute();
            }
            if (textureJob) return textureViews[1];
            historyIndex = next;
            return views[2 + next];
        }
        finally
        {
            ClearCompute();
            bindOutputs(ctx, 0, 2, originalTargets, IntPtr.Zero);
            bindInputs(ctx, 0, 6, originalInputs);
            bindCB(ctx, 0, 1, originalCB);
            bindSampler(ctx, 0, 1, originalSampler);
            bindCS(ctx, old, IntPtr.Zero, 0);
            Release(old); Release(originalCB[0]); Release(originalSampler[0]);
            foreach (IntPtr p in originalInputs) Release(p);
            foreach (IntPtr p in originalTargets) Release(p);
        }
    }
}
