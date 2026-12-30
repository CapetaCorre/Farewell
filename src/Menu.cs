using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

internal sealed class LuzMenu
{
    public delegate void VoidCallback();
    public delegate void BoolCallback(bool value);

    Texture2D brand,shine;
    readonly Texture2D[] logos = new Texture2D[5];
    readonly bool[] triedLogo = new bool[5];
    int hero;
    public void ReleaseLogos()
    {
        for(int i=1;i<=4;i++) { SafeDestroy(ref logos[i]); triedLogo[i]=false; }
        brand=null;
    }
    Texture2D Logo(int idx)
    {
        if (!triedLogo[idx])
        {
            triedLogo[idx]=true;
            string file=idx==1 ? "Farewell.png" : "Farewell-"+AccentNames[idx]+".png";
            string path=System.IO.Path.Combine(Application.dataPath,"Plugins/"+file);
            try
            {
                if (System.IO.File.Exists(path))
                {
                    var data=System.IO.File.ReadAllBytes(path);
                    logos[idx]=new Texture2D(2,2,TextureFormat.ARGB32,true);
                    if (logos[idx].LoadImage(data,true)) logos[idx].filterMode=FilterMode.Trilinear;
                    else SafeDestroy(ref logos[idx]);
                }
            }
            catch(Exception ex) { SafeDestroy(ref logos[idx]); Debug.LogWarning("[Farewell] "+ex.Message); }
        }
        return logos[idx] || idx==1 ? logos[idx] : Logo(1);
    }
    Camera mirrorCamera;
    RenderTexture mirror;
    CommandBuffer capture;
    float retryAt;
    public void ReleaseMirror()
    {
        if (mirrorCamera && capture != null) mirrorCamera.RemoveCommandBuffer(CameraEvent.AfterEverything,capture);
        if (capture != null) capture.Release();
        if (mirror) { mirror.Release(); UnityEngine.Object.Destroy(mirror); }
        capture = null; mirror = null; mirrorCamera = null;
    }
    public void SyncMirror(bool gpu)
    {
        if (!Open || gpu) { if (capture != null) ReleaseMirror(); return; }
        if (mirrorCamera && mirrorCamera.isActiveAndEnabled && mirror && mirror.IsCreated()) return;
        ReleaseMirror();
        Camera cam = Camera.main;
        if (!cam || cam.targetTexture || cam.orthographic)
            foreach (Camera c in Camera.allCameras)
                if (!c.targetTexture && !c.orthographic) { cam=c; break; }
        if (!cam || cam.targetTexture) return;
        mirrorCamera = cam;
        mirror = new RenderTexture(Mathf.Max(64,Screen.width/8),Mathf.Max(48,Screen.height/8),0,RenderTextureFormat.ARGB32);
        mirror.filterMode = FilterMode.Bilinear;
        mirror.wrapMode = TextureWrapMode.Clamp;
        if (!mirror.Create()) { ReleaseMirror(); retryAt=Time.realtimeSinceStartup+10f; return; }
        capture = new CommandBuffer();
        capture.name = "Farewell | reflexo";
        capture.Blit(BuiltinRenderTextureType.CameraTarget,new RenderTargetIdentifier(mirror));
        cam.AddCommandBuffer(CameraEvent.AfterEverything,capture);
        Debug.Log("[Farewell] Reflexo em "+cam.name);
    }
    void Reflection(float strength)
    {
        if (Event.current.type != EventType.Repaint) return;
        Color prev=GUI.color;
        float w=winRect.width,h=winRect.height;
        float u=1-winRect.center.x/Screen.width,v=1-winRect.center.y/Screen.height;
        float du=w/Screen.width*(1.08f+.08f*strength),dv=h/Screen.height;
        GUI.color=new Color(.88f,.95f,1,.54f);
        if (mirror) for(int i=0;i<24;i++)
        {
            float t=(i+.5f)/24f,y=Mathf.Round(i*h/24),end=Mathf.Round((i+1)*h/24);
            float dy=Mathf.Max(0,22-Mathf.Min(y,h-end));
            float inset=22-Mathf.Sqrt(484-dy*dy);
            float shift=.005f*strength*Mathf.Sin(4*t+Time.unscaledTime*.26f);
            GUI.DrawTextureWithTexCoords(new Rect(inset,y,w-2*inset,end-y),mirror,
                new Rect(u+du*.5f+shift,v+dv*(.5f-end/h),-du,dv*(end-y)/h));
        }
        GUI.color=prev;
        GUI.DrawTexture(new Rect(5,5,w-10,h-10),shine);
    }
    public bool Open;
    public Rect WinRect { get { return winRect; } }

    int tab;
    int profileIdx;
    int comboIdx;
    int lastLayout = 1;
    int appliedFont = -1;
    int appliedFontSize = -1;
    int appliedAccent = -1;
    Font customFont;
    bool posInit;
    Rect winRect = new Rect(36, 84, 700, 530);
    Vector2 scroll;

    // Texturas procedurais cacheadas (sem vazamento ao trocar tema/fonte)
    Texture2D texClear; GUIStyle railStyle, frostStyle, heroTint;
    Texture2D texWhite;
    Texture2D texFallbackGlass;
    Texture2D texCard;
    Texture2D texPill;
    Texture2D texPillHover;
    Texture2D texPillActive;
    Texture2D texPillGreen;
    Texture2D texTrack;
    Texture2D texThumb;
    Texture2D texSwitchOff;
    Texture2D texSwitchOn;
    Texture2D texSwitchKnob;
    Texture2D texBadge;
    Texture2D texDivider;
    Texture2D[] tabIcons;

    GUIStyle winStyle;
    GUIStyle cardStyle;
    GUIStyle titleStyle;
    GUIStyle heroTitleStyle;
    GUIStyle subTitleStyle;
    GUIStyle badgeStyle;
    GUIStyle lblStyle;
    GUIStyle valStyle;
    GUIStyle sectionStyle;
    GUIStyle navLabelStyle;
    GUIStyle pillBtnStyle;
    GUIStyle pillActiveStyle;
    GUIStyle pillGreenStyle;
    GUIStyle trackStyle;
    GUIStyle thumbStyle;

    static readonly string[] Tabs = { "Skins", "Parceiras & Solo", "Coop & Controle", "Painel" };
    static readonly int[] Symbols = { 5, 3, 4, 6 };
    static readonly string[] InputPages = { "DualSense", "Dupla e HUD", "Ping" };
    static readonly string[] LayoutNames = { "Lateral", "Faixa", "Barra rápida" };
    int inputPage;
    float savedUntil, resetUntil;
    int layout;
    readonly Vector2[] positions = new Vector2[4];
    static readonly Color[] Squad = { new Color(1,.18f,.31f), new Color(.79f,.92f,1), new Color(.62f,.45f,.95f), new Color(1,.70f,.19f) };
    static readonly string[] FontNames = { "Segoe UI", "Bahnschrift", "Cascadia", "Corbel", "Padrão" };
    static readonly string[] OsFontFamilies = { "Segoe UI Variable Display", "Bahnschrift", "Cascadia Code", "Corbel", "" };
    static readonly string[] FontSizeNames = { "Pequena", "Normal", "Grande" };
    static readonly string[] AccentNames = { "Cristal", "Ruby", "Weiss", "Blake", "Yang", "Esmeralda", "Ciano" };
    static readonly Color[] AccentColors =
    {
        new Color(0.96f, 0.98f, 1.00f, 0.92f), // Cristal
        new Color(0.77f, 0.11f, 0.22f, 0.92f), // Ruby
        new Color(0.49f, 0.83f, 0.99f, 0.92f), // Weiss
        new Color(0.51f, 0.22f, 0.82f, 0.92f), // Blake
        new Color(0.96f, 0.62f, 0.04f, 0.94f), // Yang
        new Color(0.03f, 0.48f, 0.34f, 0.92f), // Esmeralda
        new Color(0.02f, 0.71f, 0.83f, 0.92f)  // Ciano
    };
    static readonly Color[] AccentBarColors =
    {
        new Color(1.00f, 1.00f, 1.00f, 0.98f), // Cristal
        new Color(1.00f, 0.36f, 0.38f, 1.00f), // Ruby
        new Color(0.56f, 0.88f, 1.00f, 1.00f), // Weiss
        new Color(0.76f, 0.44f, 1.00f, 1.00f), // Blake
        new Color(1.00f, 0.72f, 0.14f, 1.00f), // Yang
        new Color(0.20f, 0.90f, 0.64f, 1.00f), // Esmeralda
        new Color(0.18f, 0.86f, 0.98f, 1.00f)  // Ciano
    };
    static readonly Color[] AccentTextColors =
    {
        new Color(0.09f, 0.12f, 0.17f, 1f),
        Color.white,
        new Color(0.06f, 0.12f, 0.18f, 1f),
        Color.white,
        new Color(0.12f, 0.08f, 0.02f, 1f),
        Color.white,
        new Color(0.03f, 0.12f, 0.16f, 1f)
    };

    static readonly string[] AoNames = { "Off", "SSAO", "GTAO", "HBAO+", "SSGI" };
    static readonly string[] TextureNames = { "Aniso 16x", "Heróis 2x", "Cena 2x", "DDS + 2x" };
    static readonly string[] NeuralNames = { "CAS clássico", "Direcional", "Temporal 3D", "3D + 2x" };
    static readonly string[] ToneNames = { "Natural", "ACES", "Uncharted 2", "Neutral" };
    static readonly string[] ResNames = { "Low", "Medium", "High", "VeryHigh" };
    static readonly string[] ProfileLabels = { "Meu Perfil", "Natural Vivo", "Noite", "RT Ultra" };
    static readonly string[] ProfileFiles = { "Meu_Perfil.ini", "Natural_Vivo.ini", "Noite_Contraste.ini", "RayTracing_Ultra.ini" };
    static readonly string[] GlassStyleNames = { "Clássico (Bordas)", "Forte (Janela Inteira)" };
    static readonly string[] PingBtnNames = { "Touchpad", "D-Pad Cima", "R3", "L3" };
    static readonly KeyCode[] PhotoKeyChoices = { KeyCode.F12, KeyCode.P, KeyCode.Home, KeyCode.PageUp };
    static readonly KeyCode[] PingKeyChoices = { KeyCode.G, KeyCode.T, KeyCode.V, KeyCode.Mouse2 };
    static readonly string[] ComboLabels = { "Combo 1", "Combo 2", "Combo 3" };
    static readonly string[] ComboFiles = { "Combo_1.ini", "Combo_2.ini", "Combo_3.ini" };
    static readonly string[] SkinFilterKeys = { "All", "Current", "Ruby", "Weiss", "Blake", "Yang", "Jaune", "Nora", "Pyrrha", "Ren" };
    static readonly string[] SkinFilterLabels = { "Todas", "Atual", "Ruby", "Weiss", "Blake", "Yang", "Jaune", "Nora", "Pyrrha", "Ren" };

    static void SafeDestroy(ref Texture2D tex)
    {
        if (tex != null)
        {
            UnityEngine.Object.Destroy(tex);
            tex = null;
        }
    }

    static void SafeDestroyFont(ref Font f)
    {
        if (f != null)
        {
            UnityEngine.Object.Destroy(f);
            f = null;
        }
    }

    void EnsureResources()
    {
        if (texWhite != null && winStyle != null && tabIcons != null && tabIcons.Length == Tabs.Length)
            return;

        shine = new Texture2D(128,128,TextureFormat.ARGB32,false);
        shine.wrapMode=TextureWrapMode.Clamp;
        for(int y=0;y<128;y++) for(int x=0;x<128;x++)
        {
            float q=(x-.48f*y-19)/128f;
            float a=.23f*Mathf.Exp(-q*q*24)+.09f*Mathf.Exp(-(q-.45f)*(q-.45f)*58);
            shine.SetPixel(x,y,new Color(.84f,.94f,1,a));
        }
        shine.Apply(false,true);
        texClear = MakeSolid(new Color(0f, 0f, 0f, 0f));
        texWhite = MakeSolid(Color.white);
        texDivider = MakeSolid(new Color(1f, 1f, 1f, 0.15f));

        texFallbackGlass = MakeRoundedTex(64, 64, 22f,
            new Color(0.44f, 0.57f, 0.71f, 0.76f),
            new Color(1.0f, 1.0f, 1.0f, 0.42f), 1.5f);

        // Trilho dedicado de vidro para Dock / Sidebar
        var texRail = MakeRoundedTex(48, 48, 14f,
            new Color(0.05f, 0.07f, 0.11f, 0.34f),
            new Color(1.0f, 1.0f, 1.0f, 0.22f), 1.0f);

        // Card interno sutil
        texCard = MakeRoundedTex(48, 48, 12f,
            new Color(0.09f, 0.16f, 0.26f, 0.34f),
            new Color(1.0f, 1.0f, 1.0f, 0.18f), 1.0f);

        railStyle = new GUIStyle();
        railStyle.normal.background = texRail;
        railStyle.border = new RectOffset(14,14,14,14);
        frostStyle = new GUIStyle();
        frostStyle.normal.background = MakeRoundedTex(48,48,14,new Color(.76f,.88f,1,.18f),new Color(.92f,.98f,1,.56f),1.3f);
        frostStyle.border = railStyle.border;

        // Botoes e segmentos
        texPill = MakeRoundedTex(36, 36, 10f,
            new Color(1.0f, 1.0f, 1.0f, 0.12f),
            new Color(1.0f, 1.0f, 1.0f, 0.30f), 1.0f);
        texPillHover = MakeRoundedTex(36, 36, 10f,
            new Color(1.0f, 1.0f, 1.0f, 0.24f),
            new Color(1.0f, 1.0f, 1.0f, 0.56f), 1.0f);
        texPillGreen = MakeRoundedTex(36, 36, 10f,
            new Color(0.04f, 0.44f, 0.34f, 0.98f),
            new Color(0.32f, 0.91f, 0.73f, 0.45f), 1.0f);
        texBadge = MakeRoundedTex(32, 32, 8f,
            new Color(1.0f, 1.0f, 1.0f, 0.14f),
            new Color(1.0f, 1.0f, 1.0f, 0.34f), 1.0f);

        // Sliders
        texTrack = MakeRoundedTex(24, 8, 3.5f,
            new Color(0.06f, 0.09f, 0.14f, 0.48f),
            new Color(1.0f, 1.0f, 1.0f, 0.28f), 1.0f);
        texThumb = MakeCircleTex(18,
            new Color(0.98f, 0.99f, 1.0f, 0.98f),
            new Color(1.0f, 1.0f, 1.0f, 1.0f));

        // Switches
        texSwitchOff = MakeRoundedTex(38, 20, 10f,
            new Color(0.08f, 0.10f, 0.15f, 0.45f),
            new Color(1.0f, 1.0f, 1.0f, 0.32f), 1.0f);
        texSwitchKnob = MakeCircleTex(16,
            new Color(1.0f, 1.0f, 1.0f, 0.98f),
            new Color(1.0f, 1.0f, 1.0f, 1.0f));

        // 7 icones vetoriais procedurais 20x20 gerados uma unica vez (coloridos via GUI.color)
        tabIcons = new Texture2D[Tabs.Length];
        for (int i = 0; i < Tabs.Length; i++)
            tabIcons[i] = MakeTabIcon(Symbols[i], 20);

        heroTint = new GUIStyle();
        heroTint.border=new RectOffset(22,22,22,22);
        heroTint.normal.background=MakeRoundedTex(64,64,21,Color.white,Color.white,1);
        winStyle = new GUIStyle();
        winStyle.border = new RectOffset(22,22,22,22);
        winStyle.normal.background = texFallbackGlass;
        winStyle.onNormal.background = texFallbackGlass;
        winStyle.padding = new RectOffset(16, 16, 14, 14);
        winStyle.margin = new RectOffset(0, 0, 0, 0);

        cardStyle = new GUIStyle();
        cardStyle.normal.background = texCard;
        cardStyle.border = new RectOffset(12, 12, 12, 12);
        cardStyle.padding = new RectOffset(12, 12, 10, 10);
        cardStyle.margin = new RectOffset(0, 0, 0, 8);

        titleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 15,
            fontStyle = FontStyle.Bold,
            wordWrap = false,
            alignment = TextAnchor.MiddleLeft
        };
        titleStyle.normal.textColor = Color.white;

        heroTitleStyle = new GUIStyle(titleStyle)
        {
            fontSize = 14,
            wordWrap = false
        };

        subTitleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            wordWrap = true,
            alignment = TextAnchor.MiddleLeft
        };
        subTitleStyle.normal.textColor = new Color(0.86f, 0.91f, 1.0f, 0.78f);

        badgeStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            fontStyle = FontStyle.Bold,
            wordWrap = false,
            alignment = TextAnchor.MiddleCenter,
            border = new RectOffset(8, 8, 8, 8),
            padding = new RectOffset(9, 9, 3, 3)
        };
        badgeStyle.normal.background = texBadge;
        badgeStyle.normal.textColor = new Color(1f, 1f, 1f, 0.92f);

        lblStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            wordWrap = false,
            alignment = TextAnchor.MiddleLeft,
            padding = new RectOffset(0, 0, 2, 2)
        };
        lblStyle.normal.textColor = new Color(1f, 1f, 1f, 0.94f);

        valStyle = new GUIStyle(lblStyle)
        {
            alignment = TextAnchor.MiddleRight,
            fontStyle = FontStyle.Bold
        };
        valStyle.normal.textColor = new Color(0.92f, 0.96f, 1f, 0.96f);

        sectionStyle = new GUIStyle(lblStyle)
        {
            fontSize = 11,
            fontStyle = FontStyle.Bold
        };
        sectionStyle.normal.textColor = new Color(0.82f, 0.90f, 1.0f, 0.88f);

        navLabelStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            fontStyle = FontStyle.Normal,
            wordWrap = false,
            alignment = TextAnchor.MiddleLeft,
            padding = new RectOffset(0, 0, 0, 0),
            margin = new RectOffset(0, 0, 0, 0)
        };
        navLabelStyle.normal.textColor = Color.white;

        pillBtnStyle = new GUIStyle(GUI.skin.button)
        {
            fontSize = 11,
            fontStyle = FontStyle.Normal,
            wordWrap = false,
            alignment = TextAnchor.MiddleCenter,
            border = new RectOffset(9, 9, 9, 9),
            padding = new RectOffset(5, 5, 2, 2),
            margin = new RectOffset(2, 2, 2, 2)
        };
        pillBtnStyle.normal.background = texPill;
        pillBtnStyle.normal.textColor = Color.white;
        pillBtnStyle.hover.background = texPillHover;
        pillBtnStyle.hover.textColor = Color.white;
        pillBtnStyle.active.background = texPillActive;
        pillBtnStyle.active.textColor = new Color(0.09f, 0.12f, 0.17f, 1f);

        pillActiveStyle = new GUIStyle(pillBtnStyle) { fontStyle = FontStyle.Bold };
        pillActiveStyle.normal.background = texPillActive;
        pillActiveStyle.normal.textColor = new Color(0.09f, 0.12f, 0.17f, 1f);
        pillActiveStyle.hover.background = texPillActive;
        pillActiveStyle.hover.textColor = new Color(0.09f, 0.12f, 0.17f, 1f);

        pillGreenStyle = new GUIStyle(pillBtnStyle) { fontStyle = FontStyle.Bold };
        pillGreenStyle.normal.background = texPillGreen;
        pillGreenStyle.normal.textColor = Color.white;
        pillGreenStyle.hover.background = texPillGreen;
        pillGreenStyle.hover.textColor = Color.white;

        trackStyle = new GUIStyle();
        trackStyle.normal.background = texTrack;
        trackStyle.border = new RectOffset(5,5,3,3);
        thumbStyle = new GUIStyle();
        thumbStyle.normal.background = MakeRoundedTex(16,6,3,Color.white,Color.white,1);
        thumbStyle.border = new RectOffset(3,3,3,3);

        appliedFont = -1;
        appliedFontSize = -1;
        appliedAccent = -1;
    }

    void ApplyMenuTheme(LuzConfig cfg)
    {
        int fIdx = Mathf.Clamp(cfg.MenuFont, 0, OsFontFamilies.Length - 1);
        int sIdx = Mathf.Clamp(cfg.MenuFontSize, 0, 2);
        int aIdx = hero>0 ? hero : Mathf.Clamp(cfg.MenuAccent, 0, AccentColors.Length - 1);

        if (appliedFont != fIdx || appliedFontSize != sIdx)
        {
            appliedFont = fIdx;
            appliedFontSize = sIdx;
            int baseSize = sIdx == 0 ? 12 : (sIdx == 2 ? 15 : 14);

            SafeDestroyFont(ref customFont);
            Font loaded = null;
            string fam = OsFontFamilies[fIdx];
            if (!string.IsNullOrEmpty(fam))
            {
                try { loaded = Font.CreateDynamicFontFromOSFont(fam, baseSize); }
                catch { loaded = null; }
                if (loaded == null && fIdx == 0)
                {
                    try { loaded = Font.CreateDynamicFontFromOSFont("Segoe UI", baseSize); }
                    catch { loaded = null; }
                }
            }
            if (loaded != null) loaded.hideFlags = HideFlags.HideAndDontSave;
            customFont = loaded;

            GUIStyle[] allStyles =
            {
                titleStyle, heroTitleStyle, subTitleStyle, badgeStyle, lblStyle, valStyle,
                sectionStyle, navLabelStyle, pillBtnStyle, pillActiveStyle, pillGreenStyle
            };
            for (int i = 0; i < allStyles.Length; i++)
                if (allStyles[i] != null) allStyles[i].font = customFont;

            titleStyle.fontSize = baseSize + 6;
            heroTitleStyle.fontSize = baseSize + 3;
            lblStyle.fontSize = baseSize;
            valStyle.fontSize = baseSize;
            navLabelStyle.fontSize = baseSize;
            pillBtnStyle.fontSize = Mathf.Max(10, baseSize - 1);
            pillActiveStyle.fontSize = Mathf.Max(10, baseSize - 1);
            pillGreenStyle.fontSize = Mathf.Max(10, baseSize - 1);
            sectionStyle.fontSize = Mathf.Max(10, baseSize - 1);
            subTitleStyle.fontSize = Mathf.Max(10, baseSize - 1);
        }

        if (appliedAccent != aIdx)
        {
            appliedAccent = aIdx;
            Color ac = AccentColors[aIdx];
            Color acText = AccentTextColors[aIdx];
            Color acBorder = Color.Lerp(ac, Color.white, 0.38f);
            acBorder.a = 0.96f;

            // Destroi texturas dinamicas anteriores antes de recriar (zero vazamento de VRAM/RAM!)
            SafeDestroy(ref texPillActive);
            SafeDestroy(ref texSwitchOn);

            texPillActive = MakeRoundedTex(36, 36, 10f, ac, acBorder, 1.0f);
            Color swCol = aIdx == 0 ? new Color(0.22f, 0.78f, 0.46f, 0.85f) : ac;
            texSwitchOn = MakeRoundedTex(38, 20, 10f, swCol, Color.Lerp(swCol, Color.white, 0.4f), 1.0f);

            pillBtnStyle.active.background = pillActiveStyle.active.background = pillGreenStyle.active.background = texPillActive;
            pillBtnStyle.active.textColor = pillActiveStyle.active.textColor = pillGreenStyle.active.textColor = acText;
            pillActiveStyle.normal.background = texPillActive;
            pillActiveStyle.hover.background = texPillActive;
            pillActiveStyle.normal.textColor = acText;
            pillActiveStyle.hover.textColor = acText;

            sectionStyle.normal.textColor = aIdx == 0
                ? new Color(0.84f, 0.91f, 1.0f, 0.92f)
                : Color.Lerp(ac, Color.white, 0.32f);
        }
    }

    static readonly string[] RandomizerModeNames = { "Rando (Jogáveis)", "Chaos (Todos)" };
    static readonly KeyCode[] MenuKeyChoices = { KeyCode.Insert, KeyCode.Home, KeyCode.Delete, KeyCode.F1, KeyCode.RightControl };

    readonly int[] selectedBotSlotCharIdx = new int[3];
    int allySpawnIdx;
    int selectedGrimmSpawnIdx;
    string lastGameplayNotice = "";

    public void SelectTab(int index)
    {
        tab = Mathf.Clamp(index, 0, Tabs.Length - 1);
        scroll = positions[tab];
    }

    public void Draw(LuzConfig cfg, string configPath, bool gpuGlassActive,
        BoolCallback onToggleVisual, BoolCallback onTogglePs5,
        VoidCallback onReloadShader, VoidCallback onTogglePreview, VoidCallback onToggleOnline,
        SkinManager skins = null, PlayerCharacter localPlayer = null, VoidCallback onExportSkin = null,
        VoidCallback onTogglePhotoMode = null, VoidCallback onToggleFittingRoom = null,
        SkinRandomizer randomizer = null, DuoSkinSync skinSync = null, SkinThemesManager themes = null,
        Duo duo = null, EngineGraphics engineGfx = null, FarewellExtras extras = null,
        BoneAccessoriesManager accessories = null)
    {
        if (!Open) return;
        EnsureResources();
        if (Event.current.type == EventType.Layout || !brand)
        {
            string key = localPlayer ? SkinManager.DetectCharacterKey(localPlayer) : "";
            hero = key=="Ruby" ? 1 : key=="Weiss" ? 2 : key=="Blake" ? 3 : key=="Yang" ? 4 : 0;
            brand = Logo(hero==0 ? 1 : hero);
        }
        ApplyMenuTheme(cfg);

        if (!posInit || Event.current.type == EventType.Layout)
        {
            layout = cfg.MenuLayout;
            if (layout == 0 && Screen.width < 780) layout = 1;
            winRect.width = Mathf.Min(layout == 2 ? 620 : layout == 0 ? 756 : 632, Screen.width - 16);
            winRect.height = layout == 2 ? 62 : Mathf.Min(656, Screen.height - 16);
            if (!posInit)
            {
                posInit = true;
                winRect.x = Screen.width - winRect.width - 28;
                winRect.y = 60;
            }
            winRect.x = Mathf.Clamp(winRect.x, 8, Screen.width - winRect.width - 8);
            winRect.y = Mathf.Clamp(winRect.y, 8, Screen.height - winRect.height - 8);
        }
        Color oldColor = GUI.color;
        winStyle.normal.background = winStyle.onNormal.background = gpuGlassActive ? texClear : texFallbackGlass;
        Matrix4x4 oldMatrix = GUI.matrix;
        GUI.matrix = Matrix4x4.identity;
        GUI.color = Color.white;

        // Draw synchronously before Luz consumes the remaining mouse event.
        GUI.BeginGroup(winRect, GUIContent.none, winStyle);
        try
        {
            if (!gpuGlassActive) Reflection(cfg.GlassRefraction);
            if (hero>0 && Event.current.type==EventType.Repaint)
            {
                Color tint=AccentBarColors[hero];
                tint.a=.105f;
                GUI.color=tint;
                GUI.Box(new Rect(1,1,winRect.width-2,winRect.height-2),GUIContent.none,heroTint);
                GUI.color=Color.white;
            }
            DrawWindow(cfg, configPath, onToggleVisual, onTogglePs5, onReloadShader, onTogglePreview, onToggleOnline, skins, localPlayer, onExportSkin, onTogglePhotoMode, onToggleFittingRoom, randomizer, skinSync, themes, duo, engineGfx, extras, accessories);
        }
        finally
        {
            GUI.EndGroup();
            GUI.matrix = oldMatrix;
            GUI.color = oldColor;
        }
    }

    void DragHeader(Rect zone)
    {
        Event e = Event.current;
        int id = GUIUtility.GetControlID(94821, FocusType.Passive);
        if (e.type == EventType.MouseDown && e.button == 0 && zone.Contains(e.mousePosition))
        {
            GUIUtility.hotControl = id;
            e.Use();
        }
        else if (GUIUtility.hotControl == id)
        {
            if (e.type == EventType.MouseDrag)
            {
                winRect.x += e.delta.x;
                winRect.y += e.delta.y;
                e.Use();
            }
            else if (e.type == EventType.MouseUp)
            {
                GUIUtility.hotControl = 0;
                e.Use();
            }
        }
    }

    void DrawWindow(LuzConfig cfg, string configPath,
        BoolCallback onToggleVisual, BoolCallback onTogglePs5,
        VoidCallback onReloadShader, VoidCallback onTogglePreview, VoidCallback onToggleOnline,
        SkinManager skins, PlayerCharacter localPlayer, VoidCallback onExportSkin,
        VoidCallback onTogglePhotoMode, VoidCallback onToggleFittingRoom,
        SkinRandomizer randomizer, DuoSkinSync skinSync, SkinThemesManager themes,
        Duo duo, EngineGraphics engineGfx, FarewellExtras extras, BoneAccessoriesManager accessories)
    {
        float w = winRect.width, h = winRect.height;
        Color accent = AccentBarColors[appliedAccent];
        if (brand) GUI.DrawTexture(new Rect(16,8,172,43),brand);
        else GUI.Label(new Rect(20,10,158,40),"FAREWELL",titleStyle);
        if (layout == 2)
        {
            if (GUI.Button(new Rect(193,15,104,32), "Foto  " + cfg.PhotoModeKey, pillBtnStyle) && onTogglePhotoMode != null) onTogglePhotoMode();
            if (GUI.Button(new Rect(302,15,99,32), "Provador", pillBtnStyle) && onToggleFittingRoom != null) onToggleFittingRoom();
            if (GUI.Button(new Rect(406,15,110,32), "Salvar", pillBtnStyle)) { cfg.Save(configPath); savedUntil = Time.realtimeSinceStartup + 1.6f; }
            if (GUI.Button(new Rect(w-93,15,78,32), "Abrir", pillActiveStyle)) cfg.MenuLayout = lastLayout;
            DragHeader(new Rect(0,0,190,62));
            return;
        }
        GUI.Label(new Rect(198,13,100,34), Farewell.BuildId, subTitleStyle);
        if (GUI.Button(new Rect(w-224,14,112,31), "Barra rápida", pillBtnStyle))
        { lastLayout = layout; cfg.MenuLayout = 2; }
        if (GUI.Button(new Rect(w-106,14,90,31), "Fechar", pillBtnStyle)) Open = false;
        Paint(new Rect(16,59,w-32,1),new Color(1,1,1,.15f));
        bool side = layout == 0;
        GUI.Box(side ? new Rect(12,70,147,344) : new Rect(12,64,w-24,48),GUIContent.none,railStyle);
        for (int i=0;i<Tabs.Length;i++)
        {
            float step = (w-32)/Tabs.Length;
            Rect r = side ? new Rect(16,76+i*47,139,42) : new Rect(16+i*step,68,step-2,40);
            bool active = tab == i;
            if (GUI.Button(r, GUIContent.none, GUIStyle.none) && !active)
            {
                positions[tab] = scroll;
                tab = i;
                scroll = positions[i];
                resetUntil = 0;
            }
            if (active || r.Contains(Event.current.mousePosition))
                GUI.Box(r,GUIContent.none,active ? frostStyle : railStyle);
            if (active) Paint(side ? new Rect(r.x,r.y+6,3,r.height-12) : new Rect(r.center.x-18,r.yMax-4,36,3), hero>0 ? accent : Squad[i%4]);
            GUI.color = active ? accent : new Color(.76f,.81f,.91f);
            if (side)
            {
                GUI.DrawTexture(new Rect(r.x+10,r.center.y-9,18,18),tabIcons[i]);
                GUI.Label(new Rect(r.x+34,r.y,r.width-35,r.height),Tabs[i],navLabelStyle);
            }
            else
            {
                GUI.DrawTexture(new Rect(r.x+6,r.center.y-8,16,16),tabIcons[i]);
                GUI.Label(new Rect(r.x+25,r.y,r.width-26,r.height),Tabs[i],navLabelStyle);
            }
            GUI.color = Color.white;
        }
        float left = side ? 168 : 16, top = side ? 76 : 120;
        GUILayout.BeginArea(new Rect(left,top,w-left-16,h-top-70));
        scroll = GUILayout.BeginScrollView(scroll,false,false, GUILayout.ExpandHeight(true));
        switch (tab)
        {
            case 0:
                DrawSkinsTab(cfg, skins, localPlayer, onExportSkin, onTogglePhotoMode, onToggleFittingRoom, randomizer, skinSync, themes, accessories);
                break;
            case 1:
                DrawGameplaySandboxTab(cfg, localPlayer, extras, accessories);
                break;
            case 2:
                inputPage = Sections(inputPage, InputPages);
                DrawControlTab(cfg, onTogglePs5, onTogglePreview, onToggleOnline, duo);
                break;
            case 3:
                DrawConfigTab(cfg, configPath, skins);
                break;
        }
        GUILayout.EndScrollView();
        GUILayout.EndArea();
        Paint(new Rect(16,h-58,w-32,1),new Color(1,1,1,.15f));
        if (GUI.Button(new Rect(16,h-45,126,32),"Foto · " + cfg.PhotoModeKey,pillBtnStyle) && onTogglePhotoMode != null) onTogglePhotoMode();
        if (GUI.Button(new Rect(148,h-45,122,32),"Provador 360°",pillBtnStyle) && onToggleFittingRoom != null) onToggleFittingRoom();
        if (extras != null && extras.HasActiveBot && GUI.Button(new Rect(276,h-45,112,32),"Limpar IAs",pillBtnStyle))
            extras.ClearAllBotPartners();
        if (GUI.Button(new Rect(w-160,h-45,144,32),Time.realtimeSinceStartup < savedUntil ? "Salvo" : "Salvar ajustes",pillActiveStyle))
        { cfg.Save(configPath); savedUntil = Time.realtimeSinceStartup + 1.6f; }
        DragHeader(new Rect(0,0,w-230,56));
    }

    void VisualButton(float x,float y,LuzConfig cfg,BoolCallback callback)
    {
        if (!GUI.Button(new Rect(x,y,110,32),cfg.VisualEnabled ? "Visual ligado" : "Visual off",cfg.VisualEnabled ? pillGreenStyle : pillBtnStyle)) return;
        cfg.VisualEnabled = !cfg.VisualEnabled;
        if (callback != null) callback(cfg.VisualEnabled);
    }

    void Paint(Rect r,Color c)
    {
        if (Event.current.type != EventType.Repaint) return;
        Color old = GUI.color;
        GUI.color = c;
        GUI.DrawTexture(r,texWhite);
        GUI.color = old;
    }

    int Sections(int current,string[] names)
    {
        int next = PillSegmented(current,names);
        if (next != current) scroll = Vector2.zero;
        GUILayout.Space(9);
        return next;
    }

    void LoadSelectedProfile(LuzConfig cfg, string configPath, SkinManager skins)
    {
        string profilesDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(configPath), "Farewell_Perfis");
        string pFile = System.IO.Path.Combine(profilesDir, ProfileFiles[profileIdx]);
        if (System.IO.File.Exists(pFile))
        {
            cfg.Load(pFile);
            cfg.Save(configPath);
            if (skins != null)
            {
                skins.LoadPerCharacterBindings(cfg.SkinBindings);
                skins.HideOriginalWeapon = cfg.SkinHideWeapon;
                skins.UsePerCharacterSelection = cfg.SkinPerCharacter;
                if (!cfg.SkinEnabled) skins.Restore();
                else skins.ForceReload();
            }
        }
    }

    // ---- Abas (Graficos & Dupla) ----

    void DrawAoTab(LuzConfig cfg)
    {
        BeginCard("OCLUSÃO & ILUMINAÇÃO INDIRETA");
        cfg.AoMode = PillSegmented(cfg.AoMode, AoNames);
        if (cfg.AoMode == 0)
        {
            LabelRow("Ative um método para ajustar a sombra de contato.", subTitleStyle);
            EndCard();
            return;
        }
        GUILayout.Space(8);
        cfg.AoIntensity = Slider("Intensidade Oclusão", cfg.AoIntensity, 0f, 2.5f);
        cfg.AoRadius = Slider("Raio Oclusão", cfg.AoRadius, 0.1f, 1.5f);
        if (cfg.AoMode == 4) cfg.GiBounce = Slider("Luz indireta", cfg.GiBounce, 0f, 1.2f);
        cfg.RayMarchSteps = Mathf.RoundToInt(Slider("Passos de SSGI e SSR", cfg.RayMarchSteps, 4f, 20f, "F0"));
        EndCard();
    }

    void DrawLightTab(LuzConfig cfg)
    {
        BeginCard("TEMPO & DESEMPENHO");
        cfg.DisableVSync = SwitchRow(cfg.DisableVSync, "Desativar sincronização vertical");
        cfg.SetDayNightCycle(SwitchRow(cfg.DayNightCycle, "Ciclo Dia/Noite Acelerado"));
        if (!cfg.DayNightCycle)
            cfg.HoldTimeOfDay = SwitchRow(cfg.HoldTimeOfDay, "Manter horário parado (OFF = luz do mapa)");

        int hh = Mathf.FloorToInt(cfg.TimeOfDay);
        int mm = Mathf.FloorToInt((cfg.TimeOfDay - hh) * 60f);
        GUILayout.BeginHorizontal(GUILayout.Height(26));
        LabelRow("Hora: " + hh.ToString("00") + ":" + mm.ToString("00"), lblStyle, GUILayout.Width(92));
        float pickedHour = GlassSlider(cfg.TimeOfDay,0f,23.99f);
        if (Mathf.Abs(pickedHour - cfg.TimeOfDay) > 0.001f) cfg.SetTimeOfDay(pickedHour);
        if (GUILayout.Button("6h", pillBtnStyle, GUILayout.Width(34), GUILayout.Height(22))) cfg.SetTimeOfDay(6f);
        if (GUILayout.Button("12h", pillBtnStyle, GUILayout.Width(38), GUILayout.Height(22))) cfg.SetTimeOfDay(12f);
        if (GUILayout.Button("18h", pillBtnStyle, GUILayout.Width(38), GUILayout.Height(22))) cfg.SetTimeOfDay(18f);
        if (GUILayout.Button("23h", pillBtnStyle, GUILayout.Width(38), GUILayout.Height(22))) cfg.SetTimeOfDay(23f);
        GUILayout.EndHorizontal();

        if (cfg.DayNightCycle)
            cfg.DayDurationMinutes = Slider("Duração 1 Dia (min)", cfg.DayDurationMinutes, 1f, 30f, "F1");
        EndCard();

        BeginCard("SOL & ATMOSFERA");
        cfg.SunIntensity = Slider("Intensidade do Sol", cfg.SunIntensity, 0.2f, 2.0f);
        cfg.SunTempKelvin = Slider("Temperatura (K)", cfg.SunTempKelvin, 3000f, 9000f, "F0");
        if (!cfg.UsesTimeOfDay)
        {
            cfg.DynamicSun = SwitchRow(cfg.DynamicSun, "Sol Dinâmico (girar apenas)");
            if (cfg.DynamicSun)
            {
                cfg.SunSpeed = Slider("Velocidade do Sol (°/s)", cfg.SunSpeed, 0.2f, 8.0f);
                cfg.SunPitch = Slider("Altura do Sol (Pitch)", cfg.SunPitch, 18f, 78f, "F0");
            }
        }
        cfg.GodRays = Slider("Volumetric / God Rays", cfg.GodRays, 0f, 0.8f);
        cfg.AtmosScatter = Slider("Atmosfera (Distância)", cfg.AtmosScatter, 0f, 1.0f);
        EndCard();

        BeginCard("SOMBRAS");
        cfg.ContactShadows = Slider("Contact Shadows", cfg.ContactShadows, 0f, 1.5f);
        cfg.ShadowStrength = Slider("Força da Sombra", cfg.ShadowStrength, 0.2f, 1.0f);
        cfg.ShadowDistance = Slider("CSM Shadow Distance", cfg.ShadowDistance, 50f, 500f, "F0");
        GUILayout.BeginHorizontal(GUILayout.Height(26));
        LabelRow("CSM Cascades", lblStyle, GUILayout.Width(140));
        if (GUILayout.Button("2 Cascades", cfg.ShadowCascades == 2 ? pillActiveStyle : pillBtnStyle, GUILayout.Height(24))) cfg.ShadowCascades = 2;
        if (GUILayout.Button("4 Cascades", cfg.ShadowCascades == 4 ? pillActiveStyle : pillBtnStyle, GUILayout.Height(24))) cfg.ShadowCascades = 4;
        GUILayout.EndHorizontal();
        GUILayout.Space(4);
        cfg.ShadowRes = PillSegmented(cfg.ShadowRes, ResNames);
        EndCard();
    }

    void DrawShaderTab(LuzConfig cfg)
    {
        BeginCard("MATERIAIS & REFLEXOS");
        cfg.SsrIntensity = Slider("SSR (Reflexos em Tela)", cfg.SsrIntensity, 0f, 0.8f);
        cfg.FresnelStrength = Slider("Curva de Fresnel", cfg.FresnelStrength, 0f, 1.0f);
        cfg.SssStrength = Slider("Subsurface Scattering", cfg.SssStrength, 0f, 1.0f);
        cfg.TriplanarStrength = Slider("Microvariação Triplanar", cfg.TriplanarStrength, 0f, 1.2f);
        EndCard();
    }

    void DrawPostTab(LuzConfig cfg)
    {
        BeginCard("COR & TONEMAPPING");
        cfg.TonemapMode = PillSegmented(cfg.TonemapMode, ToneNames);
        GUILayout.Space(6);
        cfg.Exposure = Slider("Exposição", cfg.Exposure, 0.5f, 1.8f);
        cfg.Contrast = Slider("Contraste", cfg.Contrast, 0.8f, 1.6f);
        cfg.Saturation = Slider("Saturação", cfg.Saturation, 0.6f, 1.8f);
        EndCard();

        BeginCard("ÓTICA & NITIDEZ");
        cfg.BloomIntensity = Slider("Bloom Intensidade", cfg.BloomIntensity, 0f, 0.8f);
        cfg.BloomThreshold = Slider("Bloom Limite", cfg.BloomThreshold, 0.4f, 1.8f);
        cfg.DofIntensity = Slider("DoF (Desfoque Fundo)", cfg.DofIntensity, 0f, 1.0f);
        cfg.DofFocusDist = Slider("DoF Distância Foco", cfg.DofFocusDist, 2f, 40f, "F1");
        cfg.ChromaticAb = Slider("Aberração Cromática", cfg.ChromaticAb, 0f, 1.0f);
        EndCard();
        BeginCard("RESOLUÇÃO INTERNA");
        cfg.RenderResolution = PillSegmented(cfg.RenderResolution, RenderScale.Names);
        EndCard();
        BeginCard("RECONSTRUÇÃO 3D");
        cfg.NeuralRenderMode = PillSegmented(cfg.NeuralRenderMode, NeuralNames);
        if (cfg.NeuralRenderMode == 0)
            cfg.Sharpen = Slider("CAS clássico", cfg.Sharpen, 0f, 1f);
        else
            cfg.NeuralStrength = Slider(cfg.NeuralRenderMode == 1 ? "Nitidez" : "Reconstrução", cfg.NeuralStrength, 0f, 1.5f);
        if (cfg.NeuralRenderMode >= 2)
            cfg.NeuralAntiAlias = Slider("Confiança temporal", cfg.NeuralAntiAlias, 0f, 1f);
        EndCard();
        BeginCard("TEXTURAS 3D");
        cfg.TextureUpscaleMode = PillSegmented(cfg.TextureUpscaleMode, TextureNames);
        cfg.TextureVramBudgetMB = Mathf.RoundToInt(Slider("VRAM (MB)",cfg.TextureVramBudgetMB,32f,512f,"F0"));
        if (GUILayout.Button("Exportar texturas da cena (PNG)", pillBtnStyle, GUILayout.Height(26)))
            cfg.DumpSceneTextures = true;
        EndCard();
    }

    void DrawControlTab(LuzConfig cfg, BoolCallback onTogglePs5, VoidCallback onTogglePreview, VoidCallback onToggleOnline, Duo duo)
    {
        if (inputPage == 0)
        {
            BeginCard("DUALSENSE & ÍCONES");
            bool ps5 = SwitchRow(cfg.Ps5Icons, "Ícones PlayStation 5 (F5)");
            if (ps5 != cfg.Ps5Icons)
            {
                cfg.Ps5Icons = ps5;
                if (onTogglePs5 != null) onTogglePs5(ps5);
            }
            cfg.DualSenseTriggers = SwitchRow(cfg.DualSenseTriggers, "Gatilhos Adaptativos (L2/R2)");
            cfg.DualSenseLed = SwitchRow(cfg.DualSenseLed, "Barra de LED (Cor da Personagem)");
            cfg.DualSenseRumble = Slider("Força da Vibração", cfg.DualSenseRumble, 0f, 1.5f);
            EndCard();
        }

        if (inputPage == 1)
        {
            BeginCard("HUD DA DUPLA & ONLINE (F11)");
            cfg.DuoDirection = SwitchRow(cfg.DuoDirection, "Seta de Direção fora da tela (F1)");
            cfg.DuoAura = SwitchRow(cfg.DuoAura, "Aviso de Aura Baixa (F2)");
            cfg.DuoSpecial = SwitchRow(cfg.DuoSpecial, "Aviso de Especial Pronto (F3)");
            cfg.DuoSynergyAlert = SwitchRow(cfg.DuoSynergyAlert, "Alerta de Sinergia: DUPLA PRONTA");
            cfg.DuoShareSkin = SwitchRow(cfg.DuoShareSkin, "Sincronizar Skin Independente (F11)");
            cfg.HudShowDistance = SwitchRow(cfg.HudShowDistance, "Mostrar Distância no Marcador");
            cfg.HudCompactMode = SwitchRow(cfg.HudCompactMode, "Modo Discreto (HUD Compacto)");
            cfg.HudReduceMotion = SwitchRow(cfg.HudReduceMotion, "Reduzir Animação do HUD");
            cfg.HudScale = Slider("Escala do HUD", cfg.HudScale, 0.6f, 1.8f);
            cfg.HudOpacity = Slider("Opacidade do HUD", cfg.HudOpacity, 0.2f, 1.0f);
            cfg.LowAuraThreshold = Mathf.RoundToInt(Slider("Limiar Aura Baixa (%)", cfg.LowAuraThreshold, 10f, 50f, "F0"));
            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Prévia HUD (F6)", pillBtnStyle, GUILayout.Height(26)))
            {
                if (onTogglePreview != null) onTogglePreview();
            }
            if (GUILayout.Button("Dupla Online: " + (cfg.DuoOnline ? "ON" : "OFF") + " (F11)", cfg.DuoOnline ? pillGreenStyle : pillBtnStyle, GUILayout.Height(26)))
            {
                if (onToggleOnline != null) onToggleOnline();
            }
            GUILayout.EndHorizontal();
            if (duo != null)
            {
                GUILayout.Space(4);
                if (GUILayout.Button("Parceiro Fixado: " + duo.PinnedAllyName, duo.PinnedActorId > 0 ? pillActiveStyle : pillBtnStyle, GUILayout.Height(24)))
                    duo.CyclePinnedAlly();
            }
            EndCard();
        }

        if (inputPage == 2)
        {
            BeginCard("MARCAÇÃO RÁPIDA (PING)");
            cfg.PingMuted = SwitchRow(cfg.PingMuted, "Silenciar Pulsos de Ping (DualSense)");
            GUILayout.BeginHorizontal(GUILayout.Height(24));
            LabelRow("Tecla Ping:", lblStyle, GUILayout.Width(96));
            for (int i = 0; i < PingKeyChoices.Length; i++)
            {
                bool act = cfg.PingKey == PingKeyChoices[i];
                if (GUILayout.Button(PingKeyChoices[i].ToString(), act ? pillActiveStyle : pillBtnStyle, GUILayout.Height(22)))
                    cfg.PingKey = PingKeyChoices[i];
            }
            GUILayout.EndHorizontal();
            GUILayout.Space(4);
            cfg.PingControllerButton = PillSegmented(cfg.PingControllerButton, PingBtnNames);
            GUILayout.Space(4);
            LabelRow("Confirmar marca do parceiro: " + cfg.PingConfirmKey + " ou D-Pad Baixo  |  Cancelar: Backspace", subTitleStyle, GUILayout.Height(18));
            EndCard();
        }
    }

    // ---- Skins ----
    static readonly string[] SkinSections = { "Acervo", "Armas", "Acessórios", "Movimento", "Sorteio", "Ajustes" };
    int skinSection;
    bool showSkinDiagnostics;

    void DrawSkinsTab(LuzConfig cfg, SkinManager skins, PlayerCharacter localPlayer,
        VoidCallback onExportSkin, VoidCallback onTogglePhotoMode, VoidCallback onToggleFittingRoom,
        SkinRandomizer randomizer, DuoSkinSync skinSync, SkinThemesManager themes,
        BoneAccessoriesManager accessories = null)
    {
        if (skins == null)
        {
            LabelRow("Gerenciador de skins indisponível.", lblStyle, GUILayout.Height(24));
            return;
        }

        string currentChar = skins.CurrentCharacterKey;
        string selectedId = (cfg.SkinPerCharacter && !string.IsNullOrEmpty(currentChar))
            ? skins.GetSkinForCharacter(currentChar)
            : cfg.ActiveSkin;

        string activeId = cfg.SkinEnabled && !string.IsNullOrEmpty(selectedId) ? selectedId : "";
        SkinCatalogEntry heroEntry = skins.GetEntry(activeId);
        string heroName = heroEntry != null ? heroEntry.DisplayName : "Original";
        string actor = string.IsNullOrEmpty(currentChar) ? "Geral" : currentChar;

        skinSection = Sections(skinSection, SkinSections);
        switch (skinSection)
        {
            case 0:
                DrawSkinCollection(cfg, skins, localPlayer, currentChar, selectedId, heroName, actor, onTogglePhotoMode, onToggleFittingRoom);
                break;
            case 1:
                DrawSkinArmory(cfg, skins, themes, heroEntry, activeId, currentChar, heroName, actor);
                break;
            case 2:
                DrawBoneAccessoriesSection(cfg, accessories);
                break;
            case 3:
                DrawSkinMotion(cfg, themes, activeId);
                break;
            case 4:
                DrawSkinRoll(cfg, randomizer, skinSync);
                break;
            case 5:
                DrawSkinSettings(cfg, skins, themes, currentChar, heroEntry, onExportSkin);
                break;
        }
    }

    void DrawSkinCollection(LuzConfig cfg, SkinManager skins, PlayerCharacter localPlayer, string currentChar,
        string selectedId, string heroName, string actor, VoidCallback onTogglePhotoMode, VoidCallback onToggleFittingRoom)
    {
        List<SkinCatalogEntry> catalog = skins.GetFilteredCatalog(cfg.SkinFilter, localPlayer);
        GUILayout.BeginHorizontal(GUILayout.Height(30));
        GUILayout.Label(actor, badgeStyle, GUILayout.Width(78), GUILayout.Height(26));
        GUILayout.Space(6);
        Rect nameRect = GUILayoutUtility.GetRect(1f, 26f, GUILayout.ExpandWidth(true));
        GUI.Label(nameRect, heroName, heroTitleStyle);
        if (GUILayout.Button("Provador 360°", pillBtnStyle, GUILayout.Width(108), GUILayout.Height(26)) && onToggleFittingRoom != null)
            onToggleFittingRoom();
        if (GUILayout.Button("Foto · " + cfg.PhotoModeKey, pillActiveStyle, GUILayout.Width(104), GUILayout.Height(26)) && onTogglePhotoMode != null)
            onTogglePhotoMode();
        GUILayout.EndHorizontal();
        GUILayout.Space(5);

        int filter = Array.IndexOf(SkinFilterKeys, cfg.SkinFilter);
        if (filter < 0) filter = 0;
        GUILayout.BeginHorizontal();
        LabelRow("Filtrar por personagem", subTitleStyle, GUILayout.Height(24));
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("<", pillBtnStyle, GUILayout.Width(32), GUILayout.Height(24)))
            filter = (filter + SkinFilterKeys.Length - 1) % SkinFilterKeys.Length;
        if (GUILayout.Button(SkinFilterLabels[filter], pillBtnStyle, GUILayout.Width(96), GUILayout.Height(24)))
            filter = 0;
        if (GUILayout.Button(">", pillBtnStyle, GUILayout.Width(32), GUILayout.Height(24)))
            filter = (filter + 1) % SkinFilterKeys.Length;
        GUILayout.EndHorizontal();
        if (cfg.SkinFilter != SkinFilterKeys[filter])
            cfg.SkinFilter = skins.FilterCharacter = SkinFilterKeys[filter];
        GUILayout.Space(6);

        // Uma única reserva por linha mantém as duas colunas iguais com uma última peça avulsa.
        for (int i = 0; i <= catalog.Count; i += 2)
        {
            Rect row = GUILayoutUtility.GetRect(1f, 74f, GUILayout.ExpandWidth(true), GUILayout.Height(74f));
            float width = Mathf.Floor((row.width - 6f) * 0.5f);
            DrawSkinGridTile(new Rect(row.x, row.y, width, row.height), i, catalog, cfg, skins, currentChar, selectedId);
            if (i < catalog.Count)
                DrawSkinGridTile(new Rect(row.x + width + 6f, row.y, width, row.height), i + 1, catalog, cfg, skins, currentChar, selectedId);
            GUILayout.Space(4);
        }
        if (catalog.Count == 0)
            LabelRow("Nenhuma skin com este filtro. Clique no nome do filtro para ver todas.", subTitleStyle);
    }

    void DrawSkinSettings(LuzConfig cfg, SkinManager skins, SkinThemesManager themes, string currentChar,
        SkinCatalogEntry heroEntry, VoidCallback onExportSkin)
    {
        BeginCard("SELEÇÃO");
        bool enabled = SwitchRow(cfg.SkinEnabled, "Usar skins");
        if (enabled != cfg.SkinEnabled)
        {
            cfg.SkinEnabled = enabled;
            if (!enabled) skins.Restore();
            else skins.ForceReload();
        }

        bool perChar = SwitchRow(cfg.SkinPerCharacter, "Lembrar escolha por personagem" +
            (string.IsNullOrEmpty(currentChar) ? "" : " (" + currentChar + ")"));
        if (perChar != cfg.SkinPerCharacter)
        {
            cfg.SkinPerCharacter = perChar;
            skins.UsePerCharacterSelection = perChar;
            skins.ForceReload();
        }

        GUILayout.BeginHorizontal();
        LabelRow("Atalho do modo foto", lblStyle, GUILayout.Height(24));
        GUILayout.FlexibleSpace();
        if (GUILayout.Button(cfg.PhotoModeKey.ToString(), pillBtnStyle, GUILayout.Width(96), GUILayout.Height(24)))
        {
            int curKeyIdx = Array.IndexOf(PhotoKeyChoices, cfg.PhotoModeKey);
            cfg.PhotoModeKey = PhotoKeyChoices[(curKeyIdx + 1) % PhotoKeyChoices.Length];
        }
        GUILayout.EndHorizontal();
        EndCard();

        BeginCard("ARQUIVOS");
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Recarregar", pillBtnStyle, GUILayout.Height(24)))
        {
            SkinManager.ClearGlobalPrewarmCache();
            skins.RefreshList();
            skins.ForceReload();
            if (themes != null) themes.RefreshWeapons();
        }
        if (GUILayout.Button("Exportar modelo", pillBtnStyle, GUILayout.Height(24))) { if (onExportSkin != null) onExportSkin(); }
        if (GUILayout.Button("Abrir pasta", pillBtnStyle, GUILayout.Height(24)))
        {
            try { if (!string.IsNullOrEmpty(skins.SkinsDir)) System.Diagnostics.Process.Start("explorer.exe", skins.SkinsDir); }
            catch { }
        }
        GUILayout.EndHorizontal();

        GUILayout.Space(6);
        GUILayout.Label(skins.LastStatus ?? "", subTitleStyle);
        if (GUILayout.Button(showSkinDiagnostics ? "Ocultar detalhes" : "Detalhes do modelo", pillBtnStyle, GUILayout.Height(24)))
            showSkinDiagnostics = !showSkinDiagnostics;
        if (showSkinDiagnostics)
        {
            if (heroEntry != null) GUILayout.Label(heroEntry.LastCompatNote ?? "", subTitleStyle);
            GUILayout.Label(skins.LastMeshStats ?? "", subTitleStyle);
            GUILayout.Label(skins.LastDiagnostics ?? "", subTitleStyle);
        }
        EndCard();
    }

    void DrawSkinRoll(LuzConfig cfg, SkinRandomizer randomizer, DuoSkinSync skinSync)
    {
        BeginCard("SORTEIO");
        cfg.SkinRandomPerMatch = SwitchRow(cfg.SkinRandomPerMatch, "Escolher uma skin compatível ao iniciar a partida");
        cfg.RandomizerEnabled = SwitchRow(cfg.RandomizerEnabled, "Trocar durante a partida");
        if (cfg.RandomizerEnabled)
        {
            GUILayout.Space(2);
            cfg.RandomizerMode = PillSegmented(cfg.RandomizerMode, RandomizerModeNames);
            GUILayout.Space(4);
            LabelRow("Tema", subTitleStyle, GUILayout.Height(18));
            cfg.RandomizerThemeFilter = PillSegmented(cfg.RandomizerThemeFilter, SkinRandomizer.ThemeFilterLabels);
            GUILayout.Space(4);
            cfg.RandomizerUseChallengeSeed = SwitchRow(cfg.RandomizerUseChallengeSeed, "Usar código de desafio");
            if (cfg.RandomizerUseChallengeSeed && randomizer != null)
            {
                string code = string.IsNullOrEmpty(randomizer.ChallengeCode) ? cfg.RandomizerChallengeCode : randomizer.ChallengeCode;
                GUILayout.BeginHorizontal(GUILayout.Height(24));
                LabelRow("Código: " + (string.IsNullOrEmpty(code) ? "---" : code), lblStyle, GUILayout.Width(175));
                if (GUILayout.Button("Gerar", pillActiveStyle, GUILayout.Height(22)))
                {
                    cfg.RandomizerChallengeCode = randomizer.GenerateNewChallengeCode(cfg.RandomizerThemeFilter, cfg.RandomizerMode == 1);
                }
                if (GUILayout.Button("Copiar", pillBtnStyle, GUILayout.Height(22)))
                {
                    randomizer.CopyChallengeCodeToClipboard();
                }
                if (GUILayout.Button("Colar", pillBtnStyle, GUILayout.Height(22)))
                {
                    if (randomizer.PasteChallengeCodeFromClipboard())
                    {
                        cfg.RandomizerChallengeCode = randomizer.ChallengeCode;
                        cfg.RandomizerThemeFilter = randomizer.ThemeFilter;
                    }
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.Space(4);
            cfg.RandomizerMinSec = Slider("Intervalo Mín. (s)", cfg.RandomizerMinSec, 5f, 90f);
            if (cfg.RandomizerMaxSec < cfg.RandomizerMinSec + 5f)
                cfg.RandomizerMaxSec = cfg.RandomizerMinSec + 5f;
            cfg.RandomizerMaxSec = Slider("Intervalo Máx. (s)", cfg.RandomizerMaxSec, 10f, 120f);
            cfg.RandomizerFadeSec = Slider("Crossfade Aura (s)", cfg.RandomizerFadeSec, 0.0f, 1.2f);
            cfg.RandomizerIncludeOriginal = SwitchRow(cfg.RandomizerIncludeOriginal, "Incluir Visual Original");
            cfg.RandomizerIncludePlayableChars = SwitchRow(cfg.RandomizerIncludePlayableChars, "Incluir Personagens Jogáveis (RWBY/JNPR)");
            cfg.RandomizerNoRepeat = SwitchRow(cfg.RandomizerNoRepeat, "Evitar repetir a última skin");
            cfg.RandomizerShowTimer = SwitchRow(cfg.RandomizerShowTimer, "Mostrar contagem no HUD");
            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Forçar Troca Agora", pillActiveStyle, GUILayout.Height(26)))
            {
                if (randomizer != null) randomizer.ForceRollNow();
            }
            if (skinSync != null)
                LabelRow("Sync: " + skinSync.StatusNote, subTitleStyle, GUILayout.Height(24));
            GUILayout.EndHorizontal();
            if (randomizer != null && randomizer.IsActive)
                LabelRow("Pool: " + randomizer.PoolCount + " skins  |  Chaos ativos: " + randomizer.ActiveChaosCount, subTitleStyle, GUILayout.Height(18));
        }
        EndCard();

    }

    void DrawSkinMotion(LuzConfig cfg, SkinThemesManager themes, string activeId)
    {
        if (themes != null)
        {
            SkinAnimPreset preset = themes.GetPreset(activeId);

            BeginCard("MOVIMENTO (" + preset.ThemeName + ")");
            themes.ThemeMasterEnabled = SwitchRow(themes.ThemeMasterEnabled, "Usar movimento da skin");
            cfg.AuraTransformEnabled = SwitchRow(cfg.AuraTransformEnabled, "Brilho conforme o escudo");
            if (cfg.AuraTransformEnabled)
                cfg.AuraTransformIntensity = Slider("Intensidade Brilho Aura", cfg.AuraTransformIntensity, 0f, 2.0f);
            if (themes.ThemeMasterEnabled && !string.IsNullOrEmpty(activeId))
            {
                GUILayout.BeginHorizontal(GUILayout.Height(24));
                if (GUILayout.Button("Tematizada", !themes.CompareOriginalMode ? pillActiveStyle : pillBtnStyle, GUILayout.Height(22)))
                    themes.CompareOriginalMode = false;
                if (GUILayout.Button("Original", themes.CompareOriginalMode ? pillActiveStyle : pillBtnStyle, GUILayout.Height(22)))
                    themes.CompareOriginalMode = true;
                GUILayout.EndHorizontal();

                preset.Intensity = Slider("Intensidade", preset.Intensity, 0f, 1.8f);
                preset.ArmSwing = Slider("Balanço Braços", preset.ArmSwing, 0f, 2.0f);
                preset.TorsoTilt = Slider("Inclinação Tronco", preset.TorsoTilt, 0f, 2.0f);
                preset.HeadBob = Slider("Ritmo Cabeça", preset.HeadBob, 0f, 2.0f);
                preset.AuraTransformEnabled = SwitchRow(preset.AuraTransformEnabled, "Aura Reativa nesta Skin");
                if (preset.AuraTransformEnabled)
                    preset.AuraGlowStrength = Slider("Força Aura da Skin", preset.AuraGlowStrength, 0.1f, 1.5f);
                if (!string.IsNullOrEmpty(preset.StyleNote))
                    LabelRow(preset.StyleNote, subTitleStyle, GUILayout.Height(18));

                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Salvar movimento", pillActiveStyle, GUILayout.Height(24)))
                    themes.SavePresets();
                if (GUILayout.Button("Restaurar Padrão", pillBtnStyle, GUILayout.Height(24)))
                    themes.ResetPresetToDefault(activeId);
                if (GUILayout.Button("Aplicar e Jogar", pillGreenStyle, GUILayout.Height(24)))
                {
                    themes.SavePresets();
                    Open = false;
                }
                GUILayout.EndHorizontal();
            }
            EndCard();

            BeginCard("DUPLAS  /  Miku × Teto e Riven × Tung");
            themes.FestivalEnabled = SwitchRow(themes.FestivalEnabled, "Ativar Efeitos de Equipe");
            if (themes.FestivalEnabled)
            {
                themes.FestivalIntensity = Slider("Intensidade Palco", themes.FestivalIntensity, 0.2f, 1.5f);
                themes.FestivalLocalPreview = SwitchRow(themes.FestivalLocalPreview, "Prévia Local (Testar Sozinho)");
            }
            EndCard();
        }

        // 4) RASTRO DE ESQUIVA (AURA) E REPLAY
        BeginCard("RASTRO DE ESQUIVA (AURA) & REPLAY");
        cfg.PhotoReplayBufferEnabled = SwitchRow(cfg.PhotoReplayBufferEnabled, "Gravar replay 5s (Modo Foto solo)");
        cfg.DodgeTrailEnabled = SwitchRow(cfg.DodgeTrailEnabled, "Fitas de aura na esquiva");
        if (cfg.DodgeTrailEnabled)
        {
            cfg.DodgeTrailIntensity = Slider("Intensidade", cfg.DodgeTrailIntensity, 0.1f, 1.0f);
            cfg.DodgeTrailDuration = Slider("Duração (s)", cfg.DodgeTrailDuration, 0.15f, 0.80f);
        }
        EndCard();
    }

    void DrawSkinArmory(LuzConfig cfg, SkinManager skins, SkinThemesManager themes, SkinCatalogEntry heroEntry,
        string activeId, string currentChar, string heroName, string actor)
    {
        if (heroEntry == null)
        {
            LabelRow("Escolha uma skin no acervo para ajustar a arma.",lblStyle);
            return;
        }
        if (themes != null)
        {
            BeginCard(actor + "  /  " + heroName);
            ArmoryWeaponBinding wb = themes.GetArmoryBinding(activeId,currentChar);
            var weps = themes.AvailableWeapons;
            for (int w = 0; w < weps.Count; w++)
            {
                if (w % 2 == 0) GUILayout.BeginHorizontal();
                string wid = weps[w];
                string wlbl = string.IsNullOrEmpty(wid) ? "Original" : wid.Replace("_", " ");
                bool isSel = string.Equals(wb.WeaponId, wid, StringComparison.OrdinalIgnoreCase);
                if (GUILayout.Button(wlbl, isSel ? pillActiveStyle : pillBtnStyle, GUILayout.Height(22)))
                {
                    wb.WeaponId = wid;
                    if (wid=="") cfg.SkinHideWeapon=skins.HideOriginalWeapon=false;
                    themes.SaveArmory();
                }
                if (w % 2 == 1 || w == weps.Count - 1) GUILayout.EndHorizontal();
            }
            if (!string.IsNullOrEmpty(wb.WeaponId))
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(wb.AttachBone=="R Hand"?"Mão direita":"Mão esquerda",pillBtnStyle,GUILayout.Height(24)))
                {
                    wb.AttachBone=wb.AttachBone=="R Hand"?"L Hand":"R Hand";
                    wb.LocalPos.x=-wb.LocalPos.x;
                }
                if (GUILayout.Button(wb.Grip=="Single"?"Uma mão":wb.Grip=="Two"?"Duas mãos":"Dinâmica",pillBtnStyle,GUILayout.Height(24)))
                    wb.Grip=wb.Grip=="Single"?"Two":wb.Grip=="Two"?"Dynamic":"Single";
                GUILayout.EndHorizontal();
                wb.LocalPos.x=Slider("Posição X",wb.LocalPos.x,-.5f,.5f,"F3");
                wb.LocalPos.y=Slider("Posição Y",wb.LocalPos.y,-.5f,.5f,"F3");
                wb.LocalPos.z=Slider("Posição Z",wb.LocalPos.z,-.5f,.5f,"F3");
                wb.Scale = Slider("Escala Arma", wb.Scale, 0.3f, 2.5f);
                wb.LocalEuler.x = Slider("Rotação X", wb.LocalEuler.x, -180f, 180f);
                wb.LocalEuler.y = Slider("Rotação Y", wb.LocalEuler.y, -180f, 180f);
                wb.LocalEuler.z = Slider("Rotação Z", wb.LocalEuler.z, -180f, 180f);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Salvar encaixe", pillActiveStyle, GUILayout.Height(24))) themes.SaveArmory();
                if (GUILayout.Button("Restaurar original", pillBtnStyle, GUILayout.Height(24)))
                {
                    wb.WeaponId = "";
                    cfg.SkinHideWeapon=skins.HideOriginalWeapon=false;
                    themes.SaveArmory();
                }
                GUILayout.EndHorizontal();
            }
            EndCard();

        }

        BeginCard("VISIBILIDADE");
        bool hideWep = SwitchRow(cfg.SkinHideWeapon, "Ocultar arma do jogo");
        if (hideWep != cfg.SkinHideWeapon)
        {
            cfg.SkinHideWeapon = hideWep;
            skins.HideOriginalWeapon = hideWep;
        }

        if (heroEntry != null && heroEntry.HasModWeaponVariant)
        {
            bool hideMod = SwitchRow(cfg.SkinHideModWeapon, "Ocultar arma incluída na skin");
            if (hideMod != cfg.SkinHideModWeapon)
            {
                cfg.SkinHideModWeapon = skins.HideModWeapon = hideMod;
                skins.ForceReload();
            }
        }
        GUILayout.Label(skins.MotionStatus ?? "", subTitleStyle);
        EndCard();
    }

    void DrawSkinGridTile(Rect tile, int tileIndex, List<SkinCatalogEntry> catalog, LuzConfig cfg, SkinManager skins, string currentChar, string selectedId)
    {
        bool isOriginalTile = (tileIndex == 0);
        SkinCatalogEntry entry = isOriginalTile ? null : catalog[tileIndex - 1];
        bool selected = isOriginalTile
            ? (!cfg.SkinEnabled || string.IsNullOrEmpty(selectedId))
            : (cfg.SkinEnabled && string.Equals(selectedId, entry.Id, StringComparison.OrdinalIgnoreCase));

        Event ev = Event.current;
        bool hover = tile.Contains(ev.mousePosition);
        if (ev.type == EventType.Repaint)
        {
            Color prev = GUI.color;
            Color accent = AccentBarColors[appliedAccent];
            GUI.Box(tile,GUIContent.none,selected || hover ? frostStyle : railStyle);
            Color aura = entry != null && entry.HasAuraColor ? entry.AuraColor : accent;
            Paint(new Rect(tile.x+4,tile.y+19,selected ? 4 : 2,36),selected ? accent : aura);
            GUI.color = prev;
            if (entry != null && entry.Thumbnail != null)
                GUI.DrawTexture(new Rect(tile.x + 8f, tile.y + 6f, 62f, 62f), entry.Thumbnail, ScaleMode.ScaleAndCrop, true);
            else if (tabIcons != null && tabIcons.Length > 0 && tabIcons[0] != null)
                GUI.DrawTexture(new Rect(tile.x + 27f, tile.y + 26f, 22f, 22f), tabIcons[0]);

            string title = isOriginalTile ? "Original" : entry.DisplayName;
            string meta = isOriginalTile ? "Visual do jogo" : GetShortCompatLabel(entry);
            Rect titleRect = new Rect(tile.x + 78f, tile.y + 14f, tile.width - 81f, 22f);
            Rect metaRect = new Rect(titleRect.x, tile.y + 37f, titleRect.width, 20f);
            GUIStyle face=selected ? sectionStyle : lblStyle;
            if (face.CalcSize(new GUIContent(title)).x > titleRect.width)
                title = title.Replace("Tung Tung Tung Sahur Angelical","Tung Sahur Angelical");
            GUI.Label(titleRect, title, face);
            Color prevSub = subTitleStyle.normal.textColor;
            if (entry != null && entry.LastCompat == SkinCompatStatus.Incompatible)
                subTitleStyle.normal.textColor = new Color(1f, 0.56f, 0.55f, 1f);
            GUI.Label(metaRect, meta, subTitleStyle);
            subTitleStyle.normal.textColor = prevSub;
        }

        if (ev.type == EventType.MouseDown && ev.button == 0 && hover)
        {
            ev.Use();
            if (isOriginalTile)
            {
                if (cfg.SkinPerCharacter && !string.IsNullOrEmpty(currentChar))
                {
                    skins.SetSkinForCharacter(currentChar, "");
                    cfg.SkinBindings = skins.SavePerCharacterBindings();
                }
                else
                {
                    cfg.SkinEnabled = false;
                    cfg.ActiveSkin = "";
                }
                skins.Restore();
            }
            else
            {
                cfg.SkinEnabled = true;
                if (cfg.SkinPerCharacter && !string.IsNullOrEmpty(currentChar))
                {
                    skins.SetSkinForCharacter(currentChar, entry.Id);
                    cfg.SkinBindings = skins.SavePerCharacterBindings();
                }
                else
                {
                    cfg.ActiveSkin = entry.Id;
                }
                skins.ForceReload();
            }
        }
    }

    static string GetShortCompatLabel(SkinCatalogEntry entry)
    {
        if (entry == null) return "";
        string kind = entry.Kind == SkinKind.SkinnedModel ? "3D" : (entry.Kind == SkinKind.StaticModel ? "Estático" : "Tex");
        switch (entry.LastCompat)
        {
            case SkinCompatStatus.Compatible: return kind + " • Compatível";
            case SkinCompatStatus.CrossCharacterCompatible: return kind + " · Adaptada (" + entry.TargetCharacter + ")";
            case SkinCompatStatus.StaticMode: return "Estático • Rígido";
            case SkinCompatStatus.Incompatible: return kind + " • Incompatível";
            default: return kind + " • " + entry.TargetCharacter;
        }
    }

    // ---- Aba Painel: Atalho, Vidro, Aparencia & Combos ----

    void DrawConfigTab(LuzConfig cfg, string configPath, SkinManager skins)
    {
        BeginCard("ATALHO DO PAINEL");
        cfg.AllowInsertShortcut = SwitchRow(cfg.AllowInsertShortcut, "Abrir/fechar este painel pelo teclado");
        GUILayout.BeginHorizontal(GUILayout.Height(24));
        LabelRow("Tecla do Painel:", lblStyle, GUILayout.Width(118));
        for (int i = 0; i < MenuKeyChoices.Length; i++)
        {
            bool act = cfg.MenuToggleKey == MenuKeyChoices[i];
            if (GUILayout.Button(MenuKeyChoices[i].ToString(), act ? pillActiveStyle : pillBtnStyle, GUILayout.Height(22)))
                cfg.MenuToggleKey = MenuKeyChoices[i];
        }
        GUILayout.EndHorizontal();
        LabelRow("Gráficos ficam em Opções -> Gráficos Avançados, e Mods no botão MODS do menu.", subTitleStyle);
        EndCard();

        BeginCard("VIDRO DO PAINEL");
        cfg.GlassStyle = PillSegmented(cfg.GlassStyle, GlassStyleNames);
        GUILayout.Space(4);
        cfg.GlassRefraction = Slider("Intensidade da Lente", cfg.GlassRefraction, 0.2f, 2.0f);
        EndCard();

        BeginCard("APARÊNCIA");
        LabelRow("Layout da Janela:", subTitleStyle, GUILayout.Height(18));
        int nextLayout = PillSegmented(cfg.MenuLayout, LayoutNames);
        if (nextLayout != cfg.MenuLayout)
        {
            if (nextLayout != 2) lastLayout = nextLayout;
            cfg.MenuLayout = nextLayout;
        }

        GUILayout.Space(5);
        LabelRow("Família de Fonte:", subTitleStyle, GUILayout.Height(18));
        cfg.MenuFont = PillSegmented(cfg.MenuFont, FontNames);

        GUILayout.Space(5);
        LabelRow("Tamanho da Fonte:", subTitleStyle, GUILayout.Height(18));
        cfg.MenuFontSize = PillSegmented(cfg.MenuFontSize, FontSizeNames);

        GUILayout.Space(5);
        LabelRow(hero>0 ? "Tema automático · "+AccentNames[hero]+"   /   Cor fora da equipe RWBY" : "Cor padrão · Tema automático em partida com RWBY", subTitleStyle, GUILayout.Height(18));
        GUILayout.BeginHorizontal();
        for (int i = 0; i < 4; i++)
        {
            bool act = (cfg.MenuAccent == i);
            if (GUILayout.Button(AccentNames[i], act ? pillActiveStyle : pillBtnStyle, GUILayout.Height(24), GUILayout.ExpandWidth(true)))
                cfg.MenuAccent = i;
        }
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        for (int i = 4; i < AccentNames.Length; i++)
        {
            bool act = (cfg.MenuAccent == i);
            if (GUILayout.Button(AccentNames[i], act ? pillActiveStyle : pillBtnStyle, GUILayout.Height(24), GUILayout.ExpandWidth(true)))
                cfg.MenuAccent = i;
        }
        GUILayout.EndHorizontal();
        EndCard();

        BeginCard("COMBOS RÁPIDOS (SKINS + HUD)");
        GUILayout.BeginHorizontal();
        for (int i = 0; i < ComboLabels.Length; i++)
        {
            bool act = (comboIdx == i);
            if (GUILayout.Button(ComboLabels[i], act ? pillActiveStyle : pillBtnStyle, GUILayout.Height(24), GUILayout.ExpandWidth(true)))
                comboIdx = i;
        }
        string combosDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(configPath), "Farewell_Combos");
        string cFile = System.IO.Path.Combine(combosDir, ComboFiles[comboIdx]);
        if (GUILayout.Button("Aplicar", pillGreenStyle, GUILayout.Width(68), GUILayout.Height(24)))
        {
            if (System.IO.File.Exists(cFile))
            {
                cfg.Load(cFile);
                cfg.Save(configPath);
                if (skins != null)
                {
                    skins.LoadPerCharacterBindings(cfg.SkinBindings);
                    skins.HideOriginalWeapon = cfg.SkinHideWeapon;
                    skins.UsePerCharacterSelection = cfg.SkinPerCharacter;
                    if (!cfg.SkinEnabled) skins.Restore();
                    else skins.ForceReload();
                }
            }
        }
        if (GUILayout.Button("Gravar", pillBtnStyle, GUILayout.Width(64), GUILayout.Height(24)))
        {
            System.IO.Directory.CreateDirectory(combosDir);
            cfg.Save(cFile);
            cfg.Save(configPath);
        }
        GUILayout.EndHorizontal();
        EndCard();

        bool confirm = Time.realtimeSinceStartup < resetUntil;
        if (GUILayout.Button(confirm ? "Confirmar restauração de todos os ajustes" : "Restaurar padrões do mod",pillBtnStyle,GUILayout.Height(30)))
        {
            if (confirm) { cfg.ResetDefaults(); resetUntil=0; }
            else resetUntil = Time.realtimeSinceStartup+4;
        }
    }



    // ---- Seção Skins > Acessórios por Osso ----

    void DrawBoneAccessoriesSection(LuzConfig cfg, BoneAccessoriesManager accessories)
    {
        BeginCard("ACESSÓRIOS POR OSSO (HEAD / SPINE / HAND / WEAPON)");
        if (accessories == null)
        {
            LabelRow("Gerenciador de acessórios indisponível.", subTitleStyle);
            EndCard();
            return;
        }
        LabelRow("Lê arquivos .ini / .json / .obj / AssetBundles em rwby-ge_Data/Farewell/Accessories/.", subTitleStyle);
        GUILayout.Space(4);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Recarregar Acessórios", pillBtnStyle, GUILayout.Height(25)))
            accessories.RefreshCatalog(cfg.ActiveAccessories);
        if (GUILayout.Button("Remover Todos", pillBtnStyle, GUILayout.Width(130), GUILayout.Height(25)))
        {
            accessories.ClearAllActive();
            cfg.ActiveAccessories = "";
        }
        GUILayout.EndHorizontal();
        EndCard();

        if (accessories.Catalog.Count == 0)
        {
            BeginCard("NENHUM ACESSÓRIO ENCONTRADO");
            LabelRow("Adicione arquivos .ini ou .json na pasta Farewell/Accessories.", subTitleStyle);
            EndCard();
            return;
        }

        BeginCard("CATÁLOGO DE ACESSÓRIOS (" + accessories.Catalog.Count + ")");
        for (int i = 0; i < accessories.Catalog.Count; i++)
        {
            BoneAccessoriesManager.AccessorySpec spec = accessories.Catalog[i];
            string label = spec.DisplayName + "   [" + spec.BoneName + " • " + spec.TargetCharacter + "]";
            bool nextOn = SwitchRow(spec.Enabled, label);
            if (nextOn != spec.Enabled)
            {
                accessories.SetAccessoryEnabled(spec.Id, nextOn);
                cfg.ActiveAccessories = accessories.ExportActiveCsv();
            }
        }
        EndCard();
    }

    // ---- Aba 3: Gameplay, Combate & Sandbox Solo ----

    void DrawGameplaySandboxTab(LuzConfig cfg, PlayerCharacter localPlayer, FarewellExtras extras, BoneAccessoriesManager accessories)
    {
        bool isSolo = GameBridge.IsSoloMatchFast();

        BeginCard("QUALIDADE DE VIDA & COMBATE");
        cfg.AutoRealPauseSolo = SwitchRow(cfg.AutoRealPauseSolo, "Pause Real no Singleplayer ao abrir o menu ESC");
        cfg.ShowGrimmHpNumbers = SwitchRow(cfg.ShowGrimmHpNumbers, "Exibir números de HP atual / máximo nos Grimm");
        cfg.ShowFloatingDamage = SwitchRow(cfg.ShowFloatingDamage, "Exibir números de dano flutuantes ao acertar");
        EndCard();

        if (!string.IsNullOrEmpty(lastGameplayNotice))
        {
            BeginCard("STATUS");
            LabelRow(lastGameplayNotice, lblStyle);
            EndCard();
        }

        if (!isSolo)
        {
            BeginCard("SANDBOX, TROCA DE PERSONAGEM & BOT IA");
            LabelRow("Bloqueado fora de partida solo (proteção automática para salas multiplayer justas).", subTitleStyle);
            EndCard();
            if (GrimmLab.CanUse) DrawGrimmLab();
            return;
        }

        if (extras == null) return;

        DrawGrimmLab();

        // Troca de Personagem Mid-Game Solo
        BeginCard("TROCAR PERSONAGEM MID-GAME (SOLO)");
        List<string> heroes = extras.GetLicensedCharacterNames();
        if (heroes.Count == 0)
        {
            LabelRow("Aguardando banco de personagens carregar...", subTitleStyle);
        }
        else
        {
            for (int i = 0; i < heroes.Count; i++)
            {
                if (i % 4 == 0) GUILayout.BeginHorizontal();
                bool isCurrent = localPlayer != null && string.Equals(SkinManager.DetectCharacterKey(localPlayer), heroes[i], StringComparison.OrdinalIgnoreCase);
                if (GUILayout.Button(heroes[i], isCurrent ? pillActiveStyle : pillBtnStyle, GUILayout.Height(26)))
                {
                    string msg;
                    extras.SwitchCharacterMidGameSolo(i, out msg);
                    lastGameplayNotice = msg;
                }
                if (i % 4 == 3 || i == heroes.Count - 1) GUILayout.EndHorizontal();
            }
        }
        EndCard();

        // Esquadrao de Parceiras IA Solo (ate 3 aliadas opt-in)
        BeginCard("ESQUADRÃO DE PARCEIRAS IA (SOLO · " + extras.ActiveBotCount + "/3)");
        LabelRow("Invocação 100% manual: escolha até 3 aliadas para lutar ao seu lado no Solo.", subTitleStyle);
        GUILayout.Space(4);
        if (heroes.Count > 0)
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Invocar Equipe Completa (3 IAs)", pillGreenStyle, GUILayout.Height(25)))
            {
                string msg;
                extras.SpawnFullTeamSquadSolo(localPlayer, out msg);
                lastGameplayNotice = msg;
            }
            if (extras.HasActiveBot && GUILayout.Button("Remover Todas", pillBtnStyle, GUILayout.Width(118), GUILayout.Height(25)))
            {
                extras.ClearAllBotPartners();
                lastGameplayNotice = "Todas as parceiras IA foram removidas.";
            }
            GUILayout.EndHorizontal();
            GUILayout.Space(5);

            for (int slotIdx = 0; slotIdx < FarewellExtras.MaxBotPartners; slotIdx++)
            {
                selectedBotSlotCharIdx[slotIdx] = Mathf.Clamp(selectedBotSlotCharIdx[slotIdx], 0, heroes.Count - 1);
                string activeName = extras.GetBotSlotName(slotIdx);
                bool hasSlot = !string.IsNullOrEmpty(activeName);

                GUILayout.BeginHorizontal();
                LabelRow("Slot " + (slotIdx + 1) + (hasSlot ? (" [" + activeName + "]") : ""), lblStyle, GUILayout.Width(116));
                if (GUILayout.Button("<", pillBtnStyle, GUILayout.Width(28), GUILayout.Height(24)))
                    selectedBotSlotCharIdx[slotIdx] = (selectedBotSlotCharIdx[slotIdx] + heroes.Count - 1) % heroes.Count;
                GUILayout.Label(heroes[selectedBotSlotCharIdx[slotIdx]], badgeStyle, GUILayout.Height(24), GUILayout.ExpandWidth(true));
                if (GUILayout.Button(">", pillBtnStyle, GUILayout.Width(28), GUILayout.Height(24)))
                    selectedBotSlotCharIdx[slotIdx] = (selectedBotSlotCharIdx[slotIdx] + 1) % heroes.Count;
                if (GUILayout.Button(hasSlot ? "Trocar" : "Invocar", hasSlot ? pillActiveStyle : pillGreenStyle, GUILayout.Width(82), GUILayout.Height(24)))
                {
                    string msg;
                    extras.SpawnOrReplaceBotInSlotSolo(slotIdx, selectedBotSlotCharIdx[slotIdx], localPlayer, out msg);
                    lastGameplayNotice = msg;
                }
                if (hasSlot && GUILayout.Button("X", pillBtnStyle, GUILayout.Width(28), GUILayout.Height(24)))
                {
                    extras.RemoveBotSlot(slotIdx);
                    lastGameplayNotice = "Parceira #" + (slotIdx + 1) + " removida.";
                }
                GUILayout.EndHorizontal();
                GUILayout.Space(2);
            }
        }
        EndCard();

        // Sandbox Solo
        BeginCard("SANDBOX SOLO & FÍSICA");
        cfg.SoloGodMode = SwitchRow(cfg.SoloGodMode, "Modo Imortal (Aura & Vida cheias)");
        cfg.SoloInfiniteSpecial = SwitchRow(cfg.SoloInfiniteSpecial, "Especial Infinito");
        cfg.SoloLowGravity = SwitchRow(cfg.SoloLowGravity, "Gravidade Lunar (Low Gravity)");
        cfg.SoloAirJump = SwitchRow(cfg.SoloAirJump, "Pulo Aéreo Livre (Air Jump no Espaço)");
        GUILayout.BeginHorizontal();
        cfg.SoloGameSpeed = Slider("Velocidade do Jogo", cfg.SoloGameSpeed, 0.25f, 2.00f, "F2");
        if (GUILayout.Button("1.0x", pillBtnStyle, GUILayout.Width(48), GUILayout.Height(24)))
            cfg.SoloGameSpeed = 1.0f;
        GUILayout.EndHorizontal();

        GUILayout.Space(4);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Invocar Grimm Teste", pillBtnStyle, GUILayout.Height(26)))
        {
            string msg;
            extras.SpawnTestGrimmSolo(selectedGrimmSpawnIdx++, out msg);
            lastGameplayNotice = msg;
        }
        if (GUILayout.Button("Eliminar Todos os Grimm", pillBtnStyle, GUILayout.Height(26)))
        {
            string msg;
            extras.KillAllGrimmSolo(out msg);
            lastGameplayNotice = msg;
        }
        GUILayout.EndHorizontal();
        EndCard();

        // Survival / Horde Waves & Turrets
        BeginCard("HORDA  •  ONDAS E DEFESAS");
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Onda 10", pillBtnStyle, GUILayout.Height(25)))
        { string m; extras.JumpToSurvivalWaveSolo(10, out m); lastGameplayNotice = m; }
        if (GUILayout.Button("Onda 25", pillBtnStyle, GUILayout.Height(25)))
        { string m; extras.JumpToSurvivalWaveSolo(25, out m); lastGameplayNotice = m; }
        if (GUILayout.Button("Onda 50", pillBtnStyle, GUILayout.Height(25)))
        { string m; extras.JumpToSurvivalWaveSolo(50, out m); lastGameplayNotice = m; }
        GUILayout.EndHorizontal();
        GUILayout.Space(4);
        if (GUILayout.Button("Ativar / Reparar Estações e Canhões", pillActiveStyle, GUILayout.Height(26)))
        {
            string m;
            extras.ActivateAllDefenseAndTurretsSolo(out m);
            lastGameplayNotice = m;
        }
        EndCard();
    }

    // Vale sozinho e na dupla local (jogador 1).
    void DrawGrimmLab()
    {
        BeginCard("GRIMM ALIADO & MONTARIA  •  " + GrimmLab.AllyCount + "/" + GrimmLab.MaxAllies);
        LabelRow("J vira aliado o Grimm na mira  •  K monta e desce  •  No controle: segure L3 e use o direcional (esquerda / cima)", subTitleStyle);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("<", pillBtnStyle, GUILayout.Width(28), GUILayout.Height(25))) allySpawnIdx--;
        GUILayout.Label(GrimmLab.DefinitionName(allySpawnIdx), badgeStyle, GUILayout.Height(25), GUILayout.ExpandWidth(true));
        if (GUILayout.Button(">", pillBtnStyle, GUILayout.Width(28), GUILayout.Height(25))) allySpawnIdx++;
        if (GUILayout.Button("Invocar aliado", pillGreenStyle, GUILayout.Width(112), GUILayout.Height(25)))
        { string m; GrimmLab.SpawnAlly(allySpawnIdx, out m); lastGameplayNotice = m; }
        if (GrimmLab.AllyCount > 0 && GUILayout.Button("Dispensar", pillBtnStyle, GUILayout.Width(88), GUILayout.Height(25)))
        { GrimmLab.ClearAllies(); lastGameplayNotice = "Aliados dispensados."; }
        GUILayout.EndHorizontal();
        GrimmLab.AllyDamage = Slider("Dano dos aliados", GrimmLab.AllyDamage, 0.25f, 5f, "F2");
        GrimmLab.AllyHealth = Slider("Vida dos aliados (próximos)", GrimmLab.AllyHealth, 1f, 15f, "F0");
        EndCard();

        BeginCard("AJUSTES DOS GRIMM (QUEM NASCER A PARTIR DE AGORA)");
        GrimmLab.EnemyCount = Slider("Quantidade", GrimmLab.EnemyCount, 1f, 5f, "F1");
        GrimmLab.EnemyHealth = Slider("Vida", GrimmLab.EnemyHealth, 0.25f, 5f, "F2");
        GrimmLab.EnemyDamage = Slider("Dano", GrimmLab.EnemyDamage, 0.25f, 5f, "F2");
        GrimmLab.EnemySpeed = Slider("Velocidade", GrimmLab.EnemySpeed, 0.5f, 2.5f, "F2");
        GrimmLab.EnemySize = Slider("Tamanho", GrimmLab.EnemySize, 0.5f, 2.5f, "F2");
        if (GrimmLab.IsTuned && GUILayout.Button("Voltar tudo ao normal", pillBtnStyle, GUILayout.Height(25))) GrimmLab.ResetTuning();
        EndCard();

        BeginCard("DESAFIO & CÂMERA");
        GrimmLab.NoAura = SwitchRow(GrimmLab.NoAura, "Sem aura: todo golpe tira vida e nada regenera");
        GrimmLab.RespawnSeconds = Mathf.Round(Slider("Tempo para renascer (0 = do jogo)", GrimmLab.RespawnSeconds, 0f, 60f, "F0"));
        FirstPerson.Enabled = SwitchRow(FirstPerson.Enabled, "Primeira pessoa (N, ou L3 + direita)");
        GrimmLab.SlowMotion = SwitchRow(GrimmLab.SlowMotion, "Câmera lenta (L, ou L3 + baixo)");
        EndCard();
    }

    void DrawProfiles(LuzConfig cfg,string configPath,SkinManager skins)
    {
        BeginCard("PERFIS GRÁFICOS");
        LabelRow("Perfis Principais:", subTitleStyle, GUILayout.Height(18));
        GUILayout.BeginHorizontal();
        for (int i = 0; i < ProfileLabels.Length; i++)
        {
            bool active = (profileIdx == i);
            if (GUILayout.Button(ProfileLabels[i], active ? pillActiveStyle : pillBtnStyle, GUILayout.Height(25), GUILayout.ExpandWidth(true)))
                profileIdx = i;
        }
        GUILayout.EndHorizontal();
        GUILayout.Space(4);
        string profilesDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(configPath), "Farewell_Perfis");
        string pFile = System.IO.Path.Combine(profilesDir, ProfileFiles[profileIdx]);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Carregar Perfil '" + ProfileLabels[profileIdx] + "'", pillGreenStyle, GUILayout.Height(26)))
        {
            LoadSelectedProfile(cfg, configPath, skins);
        }
        if (GUILayout.Button("Salvar no Perfil", pillBtnStyle, GUILayout.Width(132), GUILayout.Height(26)))
        {
            System.IO.Directory.CreateDirectory(profilesDir);
            cfg.Save(pFile);
            cfg.Save(configPath);
        }
        GUILayout.EndHorizontal();

        GUILayout.Space(8);
        DrawDivider();
        GUILayout.Space(6);

        LabelRow("Combos Rápidos (Gráfico + Skin + HUD em 1 clique):", subTitleStyle, GUILayout.Height(18));
        GUILayout.BeginHorizontal();
        for (int i = 0; i < ComboLabels.Length; i++)
        {
            bool act = (comboIdx == i);
            if (GUILayout.Button(ComboLabels[i], act ? pillActiveStyle : pillBtnStyle, GUILayout.Height(24), GUILayout.ExpandWidth(true)))
                comboIdx = i;
        }
        string combosDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(configPath), "Farewell_Combos");
        string cFile = System.IO.Path.Combine(combosDir, ComboFiles[comboIdx]);
        if (GUILayout.Button("Aplicar", pillGreenStyle, GUILayout.Width(68), GUILayout.Height(24)))
        {
            if (System.IO.File.Exists(cFile))
            {
                cfg.Load(cFile);
                cfg.Save(configPath);
                if (skins != null)
                {
                    skins.LoadPerCharacterBindings(cfg.SkinBindings);
                    skins.HideOriginalWeapon = cfg.SkinHideWeapon;
                    skins.UsePerCharacterSelection = cfg.SkinPerCharacter;
                    if (!cfg.SkinEnabled) skins.Restore();
                    else skins.ForceReload();
                }
            }
        }
        if (GUILayout.Button("Gravar", pillBtnStyle, GUILayout.Width(64), GUILayout.Height(24)))
        {
            System.IO.Directory.CreateDirectory(combosDir);
            cfg.Save(cFile);
            cfg.Save(configPath);
        }
        GUILayout.EndHorizontal();
        EndCard();
    }

    // ---- Componentes Base de Layout & Texturas SDF ----

    void BeginCard(string title)
    {
        GUILayout.BeginVertical(cardStyle);
        LabelRow(title, sectionStyle, GUILayout.Height(18));
        GUILayout.Space(5);
    }

    void EndCard()
    {
        GUILayout.EndVertical();
    }

    bool SwitchRow(bool value, string label)
    {
        Rect row = GUILayoutUtility.GetRect(1, 26, GUILayout.ExpandWidth(true));
        Rect lblRect = new Rect(row.x, row.y, row.width - 48f, row.height);
        Rect swRect = new Rect(row.xMax - 38f, row.y + 3f, 38f, 20f);

        GUI.Label(lblRect, label, lblStyle);

        GUI.DrawTexture(swRect, value ? texSwitchOn : texSwitchOff);
        float knobX = value ? (swRect.xMax - 18f) : (swRect.x + 2f);
        GUI.DrawTexture(new Rect(knobX, swRect.y + 2f, 16f, 16f), texSwitchKnob);

        if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && row.Contains(Event.current.mousePosition))
        {
            Event.current.Use();
            return !value;
        }
        return value;
    }

    int PillSegmented(int selected, string[] names)
    {
        GUILayout.BeginHorizontal();
        for (int i = 0; i < names.Length; i++)
        {
            bool active = (selected == i);
            if (GUILayout.Button(names[i], active ? pillActiveStyle : pillBtnStyle, GUILayout.Height(25), GUILayout.ExpandWidth(true)))
                selected = i;
        }
        GUILayout.EndHorizontal();
        return selected;
    }

    float GlassSlider(float value,float min,float max,string label=null,string fmt=null)
    {
        Rect row = GUILayoutUtility.GetRect(40,label == null ? 24 : 30,GUILayout.ExpandWidth(true));
        Rect r = row;
        if (label != null)
        {
            GUI.Label(new Rect(row.x,row.y-1,212,row.height),label,lblStyle);
            r.xMin += 212;
            r.xMax -= 56;
        }
        int id = GUIUtility.GetControlID(48192,FocusType.Passive,r);
        Event e = Event.current;
        float left = r.x+12, right = r.xMax-12, cy = Mathf.Round(r.center.y);
        bool hover = r.Contains(e.mousePosition);
        EventType type = e.GetTypeForControl(id);
        if (GUI.enabled && type == EventType.MouseDown && hover && e.button == 0)
            GUIUtility.hotControl = id;
        if (GUIUtility.hotControl == id && (type == EventType.MouseDown || type == EventType.MouseDrag || type == EventType.MouseUp))
        {
            float next = Mathf.Lerp(min,max,Mathf.InverseLerp(left,right,e.mousePosition.x));
            if (next != value) GUI.changed = true;
            value = next;
            if (type == EventType.MouseUp) GUIUtility.hotControl = 0;
            e.Use();
        }
        if (type == EventType.Repaint)
        {
            if (label != null) GUI.Label(new Rect(row.xMax-56,row.y-1,56,row.height),value.ToString(fmt),valStyle);
            float x = Mathf.Round(Mathf.Lerp(left,right,Mathf.InverseLerp(min,max,value)));
            GUI.Box(new Rect(left-3,cy-3,right-left+6,6),GUIContent.none,trackStyle);
            Color prev = GUI.color;
            GUI.color = appliedAccent == 0 ? Squad[1] : AccentBarColors[appliedAccent];
            GUI.Box(new Rect(left-3,cy-3,x-left+6,6),GUIContent.none,thumbStyle);
            GUI.color = new Color(.04f,.08f,.14f,.78f);
            GUI.DrawTexture(new Rect(x-10,cy-10,20,20),texThumb);
            GUI.color = prev;
            float radius = hover || GUIUtility.hotControl == id ? 9 : 8;
            GUI.DrawTexture(new Rect(x-radius,cy-radius,2*radius,2*radius),texThumb);
        }
        return value;
    }

    float Slider(string label, float value, float min, float max, string fmt = "F2")
    {
        float next = GlassSlider(value,min,max,label,fmt);
        return next;
    }

    void DrawDivider()
    {
        Rect r = GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true));
        GUI.DrawTexture(r, texDivider);
    }

    void LabelRow(string text, GUIStyle style, params GUILayoutOption[] options)
    {
        GUILayout.Label(text, style, options);
    }

    static Texture2D MakeSolid(Color col)
    {
        var t = new Texture2D(1, 1, TextureFormat.ARGB32, false);
        t.SetPixel(0, 0, col);
        t.Apply(false,true);
        t.hideFlags = HideFlags.HideAndDontSave;
        return t;
    }

    static Texture2D MakeRoundedTex(int w, int h, float radius, Color fill, Color border, float borderWidth)
    {
        var t = new Texture2D(w, h, TextureFormat.ARGB32, false);
        t.wrapMode = TextureWrapMode.Clamp;
        t.filterMode = FilterMode.Bilinear;
        float hx = w * 0.5f;
        float hy = h * 0.5f;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float px = (x + 0.5f) - hx;
                float py = (y + 0.5f) - hy;
                float qx = Mathf.Abs(px) - (hx - radius);
                float qy = Mathf.Abs(py) - (hy - radius);
                float dist = Mathf.Sqrt(Mathf.Max(qx, 0f) * Mathf.Max(qx, 0f) + Mathf.Max(qy, 0f) * Mathf.Max(qy, 0f))
                           + Mathf.Min(Mathf.Max(qx, qy), 0f) - radius;

                float alpha = Mathf.Clamp01(0.5f - dist);
                float edge = Mathf.Clamp01(1f - Mathf.Abs(dist + borderWidth * 0.5f) / Mathf.Max(0.75f, borderWidth));
                Color c = Color.Lerp(fill, border, edge * 0.85f);
                if (w == 64 && radius == 22f)
                {
                    float sky = Mathf.Clamp01(py / hy);
                    float rim = Mathf.Exp(-Mathf.Abs(dist)*.32f);
                    c = Color.Lerp(c,new Color(.73f,.88f,1,.72f),.22f*sky*sky + rim*(.18f+.38f*sky));
                }
                c.a *= alpha;
                t.SetPixel(x, y, c);
            }
        }
        t.Apply(false,true);
        t.hideFlags = HideFlags.HideAndDontSave;
        return t;
    }

    static Texture2D MakeCircleTex(int size, Color fill, Color border)
    {
        var t = new Texture2D(size, size, TextureFormat.ARGB32, false);
        t.wrapMode = TextureWrapMode.Clamp;
        t.filterMode = FilterMode.Bilinear;
        float r = size * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f) - r;
                float dy = (y + 0.5f) - r;
                float d = Mathf.Sqrt(dx * dx + dy * dy) - (r - 1.0f);
                float alpha = Mathf.Clamp01(0.5f - d);
                float edge = Mathf.Clamp01(1f - Mathf.Abs(d + 0.8f));
                Color c = Color.Lerp(fill, border, edge);
                c.a *= alpha;
                t.SetPixel(x, y, c);
            }
        }
        t.Apply(false,true);
        t.hideFlags = HideFlags.HideAndDontSave;
        return t;
    }

    // Icones vetoriais SDF monocromaticos 20x20 anti-aliased (perfeitamente centralizados em [0..size])
    static Texture2D MakeTabIcon(int kind, int size)
    {
        var t = new Texture2D(size, size, TextureFormat.ARGB32, false);
        t.wrapMode = TextureWrapMode.Clamp;
        t.filterMode = FilterMode.Bilinear;
        float half = size * 0.5f;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                // Coordenadas normalizadas simetricas u, v em [-1..+1], centro exato = (0, 0)
                float u = ((x + 0.5f) - half) / (half - 1.5f);
                float v = ((y + 0.5f) - half) / (half - 1.5f);
                float d = EvalTabIconSdf(kind, u, v);
                // Converte SDF normalizado em pixels para suavizacao subpixel limpa
                float pxDist = d * (half - 1.5f);
                float alpha = Mathf.Clamp01(0.65f - pxDist);
                t.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
            }
        }
        t.Apply(false,true);
        t.hideFlags = HideFlags.HideAndDontSave;
        return t;
    }

    static float SdfSegment(float px, float py, float ax, float ay, float bx, float by)
    {
        float pax = px - ax, pay = py - ay;
        float bax = bx - ax, bay = by - ay;
        float h = Mathf.Clamp01((pax * bax + pay * bay) / Mathf.Max(1e-5f, bax * bax + bay * bay));
        float dx = pax - bax * h;
        float dy = pay - bay * h;
        return Mathf.Sqrt(dx * dx + dy * dy);
    }

    static float EvalTabIconSdf(int kind, float u, float v)
    {
        float r = Mathf.Sqrt(u * u + v * v);
        switch (kind)
        {
            case 0: // Oclusao & GI: Anel duplo / Iris simetrica
            {
                float outerRing = Mathf.Abs(r - 0.72f) - 0.11f;
                float innerDot = r - 0.25f;
                return Mathf.Min(outerRing, innerDot);
            }
            case 1: // Luz & Sombras: Sol com nucleo + 8 raios simetricos
            {
                float core = r - 0.36f;
                float best = core;
                for (int i = 0; i < 8; i++)
                {
                    float ang = i * (Mathf.PI * 0.25f);
                    float cx = Mathf.Cos(ang), cy = Mathf.Sin(ang);
                    float ray = SdfSegment(u, v, cx * 0.56f, cy * 0.56f, cx * 0.86f, cy * 0.86f) - 0.085f;
                    if (ray < best) best = ray;
                }
                return best;
            }
            case 2: // Reflexos: Losango / Prisma especular com brilho lateral
            {
                float diamond = Mathf.Abs(u) + Mathf.Abs(v) - 0.78f;
                float hollow = -(Mathf.Abs(u) + Mathf.Abs(v) - 0.46f);
                float frame = Mathf.Max(diamond, hollow);
                float glint = r - 0.16f;
                return Mathf.Min(frame, glint);
            }
            case 3: // Pos-FX: Estrela / Sparkle optico de 4 pontas + satelite
            {
                float ax = Mathf.Abs(u), ay = Mathf.Abs(v);
                float star = (Mathf.Pow(ax, 0.65f) + Mathf.Pow(ay, 0.65f)) - 0.74f;
                float dot1 = Mathf.Sqrt((u - 0.56f) * (u - 0.56f) + (v - 0.56f) * (v - 0.56f)) - 0.12f;
                float dot2 = Mathf.Sqrt((u + 0.56f) * (u + 0.56f) + (v + 0.56f) * (v + 0.56f)) - 0.10f;
                return Mathf.Min(star, Mathf.Min(dot1, dot2));
            }
            case 4: // Dupla & HUD: Dois elos/aneis entrelaçados simetricos
            {
                float rL = Mathf.Sqrt((u + 0.28f) * (u + 0.28f) + v * v);
                float rR = Mathf.Sqrt((u - 0.28f) * (u - 0.28f) + v * v);
                float ringL = Mathf.Abs(rL - 0.44f) - 0.105f;
                float ringR = Mathf.Abs(rR - 0.44f) - 0.105f;
                return Mathf.Min(ringL, ringR);
            }
            case 5: // Skins: Busto / Silhueta de personagem (cabeca + ombros arredondados)
            {
                float head = Mathf.Sqrt(u * u + (v - 0.34f) * (v - 0.34f)) - 0.28f;
                float shX = Mathf.Max(0f, Mathf.Abs(u) - 0.26f);
                float shY = v + 0.44f;
                float shoulders = Mathf.Sqrt(shX * shX + shY * shY) - 0.34f;
                shoulders = Mathf.Max(shoulders, -(v + 0.78f));
                return Mathf.Min(head, shoulders);
            }
            default: // Config: Engrenagem limpa de 6 dentes com furo central
            {
                float ang = Mathf.Atan2(v, u);
                float teeth = 0.64f + 0.13f * Mathf.Cos(ang * 6f);
                float outer = r - teeth;
                float hole = -(r - 0.26f);
                return Mathf.Max(outer, hole);
            }
        }
    }
}


