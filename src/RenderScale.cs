using System;
using UnityEngine;

/// <summary>
/// Desenha a cena acima da resolucao da tela e reduz no fim. A camera so aponta para a textura grande entre
/// o ultimo LateUpdate e o proprio desenho: WorldToScreenPoint, HUD e menus continuam na resolucao da tela.
/// </summary>
internal sealed class RenderScale : MonoBehaviour
{
    public static readonly string[] Names = { "Nativa", "2K (1440p)", "3K (1620p)", "4K (2160p)" };
    static readonly int[] Heights = { 0, 1440, 1620, 2160 };

    Camera main;
    LuzConfig cfg;
    Camera presenter;
    RenderTexture target;
    bool redirected;
    bool failed;
    int failedMode = -1;
    int loggedHeight;

    public static RenderScale Attach(Camera camera, LuzConfig config)
    {
        // Objeto proprio: um componente Camera a mais na camera do jogo seria achado pelos scripts dele.
        var go = new GameObject("Farewell_Presenter");
        var rs = go.AddComponent<RenderScale>();
        rs.main = camera;
        rs.cfg = config;
        rs.presenter = go.AddComponent<Camera>();
        rs.presenter.enabled = false;
        rs.presenter.clearFlags = CameraClearFlags.Nothing;
        rs.presenter.cullingMask = 0;
        rs.presenter.hdr = false;
        rs.presenter.useOcclusionCulling = false;
        rs.presenter.renderingPath = RenderingPath.Forward;
        Canvas.willRenderCanvases += rs.BeforeRender;
        return rs;
    }

    public void UpdateConfig(LuzConfig config) { cfg = config; }

    // Tamanho interno para o modo pedido. Falso quando a tela ja tem essa altura ou mais.
    static bool TargetSize(int mode, out int w, out int h)
    {
        w = Screen.width; h = Screen.height;
        int want = Heights[Mathf.Clamp(mode, 0, Heights.Length - 1)];
        if (want <= h || h < 1) return false;
        w = Mathf.RoundToInt(want * (w / (float)h));
        w += w & 1;
        h = want;
        return w <= SystemInfo.maxTextureSize && h <= SystemInfo.maxTextureSize;
    }

    void BeforeRender()
    {
        if (redirected) Release();
        if (!presenter) return;
        presenter.enabled = false;
        if (cfg == null || !main || !main.isActiveAndEnabled || main.targetTexture) return;
        if (main.rect != new Rect(0f, 0f, 1f, 1f)) return;

        int mode = cfg.RenderResolution, w, h;
        if (mode != failedMode) failed = false;
        if (failed || !TargetSize(mode, out w, out h))
        {
            FreeTarget();
            return;
        }
        if (!target || target.width != w || target.height != h || !target.IsCreated())
        {
            FreeTarget();
            target = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            target.name = "Farewell_RenderScale";
            target.filterMode = FilterMode.Bilinear;
            target.wrapMode = TextureWrapMode.Clamp;
            if (!target.Create())
            {
                Debug.LogWarning("[Farewell/Resolucao] Sem memoria para " + w + "x" + h + ". Mantida a nativa.");
                FreeTarget();
                failed = true;
                failedMode = mode;
                return;
            }
        }
        presenter.depth = main.depth;
        presenter.targetDisplay = main.targetDisplay;
        presenter.enabled = true;
        main.targetTexture = target;
        redirected = true;
        if (loggedHeight != h)
        {
            loggedHeight = h;
            Debug.Log("[Farewell/Resolucao] Interna " + w + "x" + h + " -> tela " + Screen.width + "x" + Screen.height);
        }
    }

    // A camera principal, agora fora da tela, ja foi desenhada quando a apresentadora roda.
    void OnPostRender()
    {
        if (!redirected) return;
        if (target) Graphics.Blit(target, (RenderTexture)null);
        Release();
    }

    // Se a apresentadora nao rodou neste quadro, a camera nao pode continuar presa na textura.
    void Update()
    {
        if (redirected) Release();
    }

    void Release()
    {
        redirected = false;
        if (main && main.targetTexture == target) main.targetTexture = null;
    }

    void FreeTarget()
    {
        if (!target) return;
        target.Release();
        Destroy(target);
        target = null;
        loggedHeight = 0;
    }

    public void Detach()
    {
        Canvas.willRenderCanvases -= BeforeRender;
        if (redirected) Release();
        FreeTarget();
        if (presenter) presenter.enabled = false;
        if (this) Destroy(gameObject);
    }

    void OnDestroy()
    {
        Canvas.willRenderCanvases -= BeforeRender;
        if (redirected) Release();
        FreeTarget();
    }
}
