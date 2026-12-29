using System;
using System.Runtime.InteropServices;
using UnityEngine;

internal sealed partial class ShaderBridge
{
    // A single job holds native pointers only while the owner keeps both RTs alive.
    readonly object textureLock = new object();
    readonly IntPtr[] textureViews = new IntPtr[2], textureOutputs = new IntPtr[2];
    uint scratchW, scratchH;
    IntPtr inputPtr, outputPtr;
    int jobWidth, jobHeight, jobState;
    public bool HasCNN { get { return cnn != null && cnn[6] != IntPtr.Zero; } }

    void ReleaseTextureScratch()
    {
        ReleaseCNN(textureViews);
        ReleaseCNN(textureOutputs);
        scratchW = 0;
        scratchH = 0;
    }

    bool EnsureTextureScratch(uint w, uint h)
    {
        if (scratchW == w && scratchH == h && textureViews[0] != IntPtr.Zero && textureViews[1] != IntPtr.Zero)
            return true;
        ReleaseTextureScratch();
        var td = new D3D11_TEXTURE2D_DESC
        {
            Width = w, Height = h, MipLevels = 1, ArraySize = 1,
            Format = DXGI_FORMAT_R16G16B16A16_FLOAT,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 }, BindFlags = 8 | 128
        };
        for (int i = 0; i < 2; i++)
        {
            IntPtr tex;
            if (CreateTexture2D(device, ref td, IntPtr.Zero, out tex) < 0)
            {
                ReleaseTextureScratch();
                return false;
            }
            try
            {
                if (CreateShaderResourceView(device, tex, IntPtr.Zero, out textureViews[i]) < 0 ||
                    Vtbl<CreateSRV_Fn>(device, 8)(device, tex, IntPtr.Zero, out textureOutputs[i]) < 0)
                {
                    ReleaseTextureScratch();
                    return false;
                }
            }
            finally { Release(tex); }
        }
        scratchW = w;
        scratchH = h;
        return true;
    }

    public void QueueTexture(IntPtr source, IntPtr target, int w, int h)
    {
        lock (textureLock)
        {
            inputPtr = source; outputPtr = target;
            jobWidth = w; jobHeight = h;
            jobState = source == IntPtr.Zero || target == IntPtr.Zero ? -1 : 1;
        }
    }

    public int TextureStatus { get { lock (textureLock) return jobState; } }

    public void CancelTexture()
    {
        lock (textureLock)
        {
            jobState = 0;
            inputPtr = outputPtr = IntPtr.Zero;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate void GenerateMipsFn(IntPtr context, IntPtr srv);

    void UploadParams(ref ShaderParams p)
    {
        PackParams(ref p);
        fnUpdateSub(ctx, cbuffer, 0, IntPtr.Zero, cbufHost, 0, 0);
    }

    void ProcessTexture(ref ShaderParams frame)
    {
        lock (textureLock)
        {
            if (jobState != 1) return;
            jobState = -1;
            if (!HasCNN) return;
            try
            {
                ShaderParams job = frame;
                job.ScreenSize = new Vector4(jobWidth, jobHeight, 1f/jobWidth, 1f/jobHeight);
                job.NeuralParams.x = -1;
                UploadParams(ref job);
                if (RenderTextureJob()) jobState = 2;
                else Debug.LogWarning("[Luz] Textura 2x: vista D3D11 indisponivel.");
            }
            catch (Exception e) { Debug.LogWarning("[Luz] Textura 2x: " + e.Message); }
            finally { UploadParams(ref frame); }
        }
    }

    bool RenderTextureJob()
    {
        IntPtr src = IntPtr.Zero, dst = IntPtr.Zero, srv = IntPtr.Zero;
        IntPtr rtv = IntPtr.Zero, mipView = IntPtr.Zero;
        IntPtr desc = Marshal.AllocHGlobal(24);
        try
        {
            src = ResolveTexture2D(inputPtr);
            dst = ResolveTexture2D(outputPtr);
            if (src == IntPtr.Zero || dst == IntPtr.Zero) return false;
            D3D11_TEXTURE2D_DESC a,b;
            TexGetDesc(src,out a); TexGetDesc(dst,out b);
            if (a.Width != jobWidth || a.Height != jobHeight || b.Width != 2*a.Width ||
                b.Height != 2*a.Height || b.MipLevels < 2 || (b.MiscFlags & 1)==0) return false;
            var sd = new D3D11_SHADER_RESOURCE_VIEW_DESC {
                Format=ResolveFormat(a.Format), ViewDimension=4, MipLevels=1 };
            Marshal.StructureToPtr(sd,desc,false);
            if (CreateShaderResourceView(device,src,desc,out srv)<0) return false;
            sd.Format=ResolveFormat(b.Format); sd.MipLevels=b.MipLevels;
            Marshal.StructureToPtr(sd,desc,false);
            if (CreateShaderResourceView(device,dst,desc,out mipView)<0) return false;
            var rd = new D3D11_RENDER_TARGET_VIEW_DESC { Format=sd.Format, ViewDimension=4 };
            Marshal.StructureToPtr(rd,desc,false);
            if (CreateRenderTargetView(device,dst,desc,out rtv)<0) return false;
            if (!EnsureTextureScratch(a.Width, a.Height)) return false;
            IntPtr phases=ComputeTemporal(true,jobWidth,jobHeight,srv);
            fnPSSetSRVs(ctx,0,3,nullSrvs);
            tmp1[0]=rtv;
            fnOMSetRT(ctx,1,tmp1,IntPtr.Zero);
            var viewport=new D3D11_VIEWPORT {Width=b.Width, Height=b.Height, MaxDepth=1};
            fnRSSetVP(ctx,1,new D3D11_VIEWPORT[]{viewport});
            compositeSrvs[0]=srv; compositeSrvs[1]=IntPtr.Zero; compositeSrvs[2]=phases;
            fnPSSetSRVs(ctx,0,3,compositeSrvs);
            fnPSSetShader(ctx,cnn[7],IntPtr.Zero,0);
            fnDraw(ctx,3,0);
            fnPSSetSRVs(ctx,0,3,nullSrvs);
            fnOMSetRT(ctx,0,tmp1,IntPtr.Zero);
            Vtbl<GenerateMipsFn>(ctx,54)(ctx,mipView);
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(desc);
            Release(srv); Release(rtv); Release(mipView); Release(src); Release(dst);
        }
    }
}
