using System;
using System.Collections.Generic;
using UnityEngine;

internal sealed class LuzMenu
{
    public delegate void VoidCallback();
    public delegate void BoolCallback(bool value);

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
    Texture2D texClear;
    Texture2D texWhite;
    Texture2D texFallbackGlass;
    Texture2D texRail;
    Texture2D texCard;
    Texture2D texPreviewFrame;
    Texture2D texNavActive;
    Texture2D texNavHover;
    Texture2D texAccentBar;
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
    GUIStyle railStyle;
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

    static readonly string[] Tabs =
    {
        "Oclusão & GI",
        "Luz & Sombras",
        "Reflexos",
        "Pós-FX",
        "Dupla & HUD",
        "Skins",
        "Config"
    };

    static readonly string[] LayoutNames = { "Sidebar", "Dock VisionOS", "Quick Bar" };
    static readonly string[] FontNames = { "Segoe UI", "Bahnschrift", "Cascadia", "Corbel", "Padrão" };
    static readonly string[] OsFontFamilies = { "Segoe UI Variable Display", "Bahnschrift", "Cascadia Code", "Corbel", "" };
    static readonly string[] FontSizeNames = { "Pequena", "Normal", "Grande" };
    static readonly string[] AccentNames = { "Cristal", "Ruby", "Weiss", "Blake", "Yang", "Esmeralda", "Ciano" };
    static readonly Color[] AccentColors =
    {
        new Color(0.96f, 0.98f, 1.00f, 0.92f), // Cristal
        new Color(0.93f, 0.27f, 0.27f, 0.92f), // Ruby
        new Color(0.49f, 0.83f, 0.99f, 0.92f), // Weiss
        new Color(0.66f, 0.33f, 0.97f, 0.92f), // Blake
        new Color(0.96f, 0.62f, 0.04f, 0.94f), // Yang
        new Color(0.06f, 0.73f, 0.51f, 0.92f), // Esmeralda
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
        if (texClear != null && winStyle != null && tabIcons != null && tabIcons.Length == Tabs.Length)
            return;

        texClear = MakeSolid(new Color(0f, 0f, 0f, 0f));
        texWhite = MakeSolid(Color.white);
        texDivider = MakeSolid(new Color(1f, 1f, 1f, 0.15f));

        texFallbackGlass = MakeRoundedTex(64, 64, 22f,
            new Color(0.10f, 0.13f, 0.18f, 0.80f),
            new Color(1.0f, 1.0f, 1.0f, 0.42f), 1.5f);

        // Trilho dedicado de vidro para Dock / Sidebar
        texRail = MakeRoundedTex(48, 48, 14f,
            new Color(0.05f, 0.07f, 0.11f, 0.34f),
            new Color(1.0f, 1.0f, 1.0f, 0.22f), 1.0f);

        // Card interno sutil
        texCard = MakeRoundedTex(48, 48, 12f,
            new Color(0.06f, 0.08f, 0.12f, 0.26f),
            new Color(1.0f, 1.0f, 1.0f, 0.18f), 1.0f);

        // Moldura escura arredondada 88x88 do preview de skin em destaque
        texPreviewFrame = MakeRoundedTex(64, 64, 12f,
            new Color(0.04f, 0.06f, 0.10f, 0.62f),
            new Color(1.0f, 1.0f, 1.0f, 0.32f), 1.2f);

        // Estados de navegacao
        texNavHover = MakeRoundedTex(36, 36, 10f,
            new Color(1.0f, 1.0f, 1.0f, 0.13f),
            new Color(1.0f, 1.0f, 1.0f, 0.26f), 1.0f);
        texNavActive = MakeRoundedTex(36, 36, 10f,
            new Color(1.0f, 1.0f, 1.0f, 0.22f),
            new Color(1.0f, 1.0f, 1.0f, 0.48f), 1.0f);
        texAccentBar = MakeRoundedTex(8, 24, 3f,
            Color.white, Color.white, 0.5f);

        // Botoes e segmentos
        texPill = MakeRoundedTex(36, 36, 9f,
            new Color(1.0f, 1.0f, 1.0f, 0.12f),
            new Color(1.0f, 1.0f, 1.0f, 0.30f), 1.0f);
        texPillHover = MakeRoundedTex(36, 36, 9f,
            new Color(1.0f, 1.0f, 1.0f, 0.24f),
            new Color(1.0f, 1.0f, 1.0f, 0.56f), 1.0f);
        texPillActive = MakeRoundedTex(36, 36, 9f,
            new Color(0.96f, 0.98f, 1.0f, 0.92f),
            new Color(1.0f, 1.0f, 1.0f, 1.0f), 1.0f);
        texPillGreen = MakeRoundedTex(36, 36, 9f,
            new Color(0.18f, 0.74f, 0.44f, 0.76f),
            new Color(0.72f, 1.0f, 0.84f, 0.88f), 1.0f);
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
        texSwitchOn = MakeRoundedTex(38, 20, 10f,
            new Color(0.22f, 0.78f, 0.46f, 0.85f),
            new Color(0.76f, 1.0f, 0.86f, 0.92f), 1.0f);
        texSwitchKnob = MakeCircleTex(16,
            new Color(1.0f, 1.0f, 1.0f, 0.98f),
            new Color(1.0f, 1.0f, 1.0f, 1.0f));

        // 7 icones vetoriais procedurais 20x20 gerados uma unica vez (coloridos via GUI.color)
        tabIcons = new Texture2D[Tabs.Length];
        for (int i = 0; i < Tabs.Length; i++)
            tabIcons[i] = MakeTabIcon(i, 20);

        winStyle = new GUIStyle();
        winStyle.normal.background = texClear;
        winStyle.onNormal.background = texClear;
        winStyle.padding = new RectOffset(16, 16, 14, 14);
        winStyle.margin = new RectOffset(0, 0, 0, 0);

        railStyle = new GUIStyle();
        railStyle.normal.background = texRail;
        railStyle.border = new RectOffset(14, 14, 14, 14);
        railStyle.padding = new RectOffset(6, 6, 8, 8);
        railStyle.margin = new RectOffset(0, 0, 0, 0);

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
            padding = new RectOffset(9, 9, 4, 4),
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
        trackStyle.border = new RectOffset(5, 5, 3, 3);
        trackStyle.fixedHeight = 7f;
        trackStyle.margin = new RectOffset(4, 4, 9, 9);

        thumbStyle = new GUIStyle();
        thumbStyle.normal.background = texThumb;
        thumbStyle.hover.background = texThumb;
        thumbStyle.active.background = texThumb;
        thumbStyle.fixedWidth = 15f;
        thumbStyle.fixedHeight = 15f;
        thumbStyle.margin = new RectOffset(0, 0, 5, 5);

        appliedFont = -1;
        appliedFontSize = -1;
        appliedAccent = -1;
    }

    void ApplyMenuTheme(LuzConfig cfg)
    {
        int fIdx = Mathf.Clamp(cfg.MenuFont, 0, OsFontFamilies.Length - 1);
        int sIdx = Mathf.Clamp(cfg.MenuFontSize, 0, 2);
        int aIdx = Mathf.Clamp(cfg.MenuAccent, 0, AccentColors.Length - 1);

        if (appliedFont != fIdx || appliedFontSize != sIdx)
        {
            appliedFont = fIdx;
            appliedFontSize = sIdx;
            int baseSize = sIdx == 0 ? 11 : (sIdx == 2 ? 14 : 12);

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

            titleStyle.fontSize = baseSize + 3;
            heroTitleStyle.fontSize = baseSize + 2;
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
            SafeDestroy(ref texNavActive);
            SafeDestroy(ref texPillActive);
            SafeDestroy(ref texSwitchOn);

            Color navFill = aIdx == 0
                ? new Color(1.0f, 1.0f, 1.0f, 0.22f)
                : new Color(ac.r, ac.g, ac.b, 0.28f);
            Color navBorder = aIdx == 0
                ? new Color(1.0f, 1.0f, 1.0f, 0.50f)
                : new Color(acBorder.r, acBorder.g, acBorder.b, 0.65f);

            texNavActive = MakeRoundedTex(36, 36, 10f, navFill, navBorder, 1.0f);
            texPillActive = MakeRoundedTex(36, 36, 9f, ac, acBorder, 1.0f);
            Color swCol = aIdx == 0 ? new Color(0.22f, 0.78f, 0.46f, 0.85f) : ac;
            texSwitchOn = MakeRoundedTex(38, 20, 10f, swCol, Color.Lerp(swCol, Color.white, 0.4f), 1.0f);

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

    public void Draw(LuzConfig cfg, string configPath, bool gpuGlassActive,
        BoolCallback onToggleVisual, BoolCallback onTogglePs5,
        VoidCallback onReloadShader, VoidCallback onTogglePreview, VoidCallback onToggleOnline,
        SkinManager skins = null, PlayerCharacter localPlayer = null, VoidCallback onExportSkin = null,
        VoidCallback onTogglePhotoMode = null, VoidCallback onToggleFittingRoom = null,
        SkinRandomizer randomizer = null, DuoSkinSync skinSync = null, SkinThemesManager themes = null)
    {
        if (!Open) return;
        EnsureResources();
        ApplyMenuTheme(cfg);

        if (!posInit)
        {
            posInit = true;
            float targetX = Mathf.Max(20f, Screen.width - winRect.width - 28f);
            float targetY = Mathf.Clamp(76f, 20f, Mathf.Max(20f, Screen.height - winRect.height - 20f));
            winRect.x = targetX;
            winRect.y = targetY;
        }

        if (cfg.MenuLayout == 2)
        {
            winRect.width = Mathf.Min(650f, Screen.width - 24f);
            winRect.height = 68f;
        }
        else if (cfg.MenuLayout == 1)
        {
            winRect.width = Mathf.Min(626f, Screen.width - 24f);
            winRect.height = Mathf.Min(524f, Screen.height - 24f);
        }
        else
        {
            winRect.width = Mathf.Min(710f, Screen.width - 24f);
            winRect.height = Mathf.Min(534f, Screen.height - 24f);
        }
        winRect.x = Mathf.Clamp(winRect.x, 8f, Mathf.Max(8f, Screen.width - winRect.width - 8f));
        winRect.y = Mathf.Clamp(winRect.y, 8f, Mathf.Max(8f, Screen.height - winRect.height - 8f));

        winStyle.normal.background = gpuGlassActive ? texClear : texFallbackGlass;
        winStyle.onNormal.background = winStyle.normal.background;
        winStyle.border = gpuGlassActive ? new RectOffset(0, 0, 0, 0) : new RectOffset(22, 22, 22, 22);

        Matrix4x4 oldMatrix = GUI.matrix;
        GUI.matrix = Matrix4x4.identity;
        GUI.color = Color.white;

        winRect = GUI.Window(94821, winRect, id => DrawWindow(cfg, configPath, onToggleVisual, onTogglePs5, onReloadShader, onTogglePreview, onToggleOnline, skins, localPlayer, onExportSkin, onTogglePhotoMode, onToggleFittingRoom, randomizer, skinSync, themes),
            "", winStyle);

        GUI.matrix = oldMatrix;
    }

    void DrawWindow(LuzConfig cfg, string configPath,
        BoolCallback onToggleVisual, BoolCallback onTogglePs5,
        VoidCallback onReloadShader, VoidCallback onTogglePreview, VoidCallback onToggleOnline,
        SkinManager skins, PlayerCharacter localPlayer, VoidCallback onExportSkin,
        VoidCallback onTogglePhotoMode, VoidCallback onToggleFittingRoom,
        SkinRandomizer randomizer, DuoSkinSync skinSync, SkinThemesManager themes)
    {
        tab = Mathf.Clamp(tab, 0, Tabs.Length - 1);

        // Modo Quick Bar (compacto)
        if (cfg.MenuLayout == 2)
        {
            GUILayout.BeginHorizontal(GUILayout.Height(36));
            ShadowLabel("Luz da Dupla", titleStyle, GUILayout.Width(108), GUILayout.Height(30));
            bool nv = GUILayout.Toggle(cfg.VisualEnabled, cfg.VisualEnabled ? "Visual ON" : "Visual OFF",
                cfg.VisualEnabled ? pillGreenStyle : pillBtnStyle, GUILayout.Width(84), GUILayout.Height(28));
            if (nv != cfg.VisualEnabled) { cfg.VisualEnabled = nv; if (onToggleVisual != null) onToggleVisual(nv); }
            if (GUILayout.Button("Foto (" + cfg.PhotoModeKey + ")", pillBtnStyle, GUILayout.Width(86), GUILayout.Height(28)))
                if (onTogglePhotoMode != null) onTogglePhotoMode();
            if (GUILayout.Button("Provador", pillBtnStyle, GUILayout.Width(76), GUILayout.Height(28)))
                if (onToggleFittingRoom != null) onToggleFittingRoom();
            if (GUILayout.Button("Dupla F11", cfg.DuoOnline ? pillActiveStyle : pillBtnStyle, GUILayout.Width(82), GUILayout.Height(28)))
                if (onToggleOnline != null) onToggleOnline();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Expandir ▾", pillActiveStyle, GUILayout.Width(88), GUILayout.Height(28)))
                cfg.MenuLayout = lastLayout == 0 ? 0 : 1;
            GUILayout.EndHorizontal();
            GUI.DragWindow(new Rect(0, 0, winRect.width, 68));
            return;
        }

        // Cabecalho limpo (arrastavel)
        GUILayout.BeginHorizontal(GUILayout.Height(28));
        ShadowLabel("Farewell", titleStyle, GUILayout.Width(86), GUILayout.Height(26));
        GUILayout.Label(LuzDaDupla.BuildId, badgeStyle, GUILayout.Height(21));
        GUILayout.Space(6);
        ShadowLabel("•  " + Tabs[tab], subTitleStyle, GUILayout.Height(24));
        GUILayout.FlexibleSpace();
        if (GUILayout.Button(cfg.MenuLayout == 1 ? "Sidebar" : "Dock", pillBtnStyle, GUILayout.Width(64), GUILayout.Height(22)))
        {
            cfg.MenuLayout = cfg.MenuLayout == 1 ? 0 : 1;
            lastLayout = cfg.MenuLayout;
        }
        if (GUILayout.Button("Mini ▴", pillBtnStyle, GUILayout.Width(54), GUILayout.Height(22)))
        {
            lastLayout = cfg.MenuLayout;
            cfg.MenuLayout = 2;
        }
        GUILayout.Label("Insert", badgeStyle, GUILayout.Height(21));
        GUILayout.EndHorizontal();

        GUILayout.Space(8);
        DrawDivider();
        GUILayout.Space(8);

        // Corpo principal: Trilho dedicado de vidro (Dock 54px OU Sidebar 148px) + Conteudo direito
        GUILayout.BeginHorizontal(GUILayout.ExpandHeight(true));

        int accentIdx = Mathf.Clamp(cfg.MenuAccent, 0, AccentBarColors.Length - 1);
        Color accentBarCol = AccentBarColors[accentIdx];

        if (cfg.MenuLayout == 1)
        {
            // Trilho Dock VisionOS (54px, centralizacao matematica exata dos icones 20x20 dentro de 42x40)
            GUILayout.BeginVertical(railStyle, GUILayout.Width(54), GUILayout.ExpandHeight(true));
            for (int i = 0; i < Tabs.Length; i++)
            {
                if (DrawDockIconItem(i, tab == i, accentBarCol))
                {
                    if (tab != i) { tab = i; scroll = Vector2.zero; }
                }
                if (i < Tabs.Length - 1) GUILayout.Space(4);
            }
            GUILayout.FlexibleSpace();
            DrawDivider();
            GUILayout.Space(5);
            if (GUILayout.Button(new GUIContent("P" + (profileIdx + 1), "Alternar Perfil: " + ProfileLabels[profileIdx]),
                pillBtnStyle, GUILayout.Width(42), GUILayout.Height(26)))
            {
                profileIdx = (profileIdx + 1) % ProfileLabels.Length;
                LoadSelectedProfile(cfg, configPath, skins);
            }
            GUILayout.EndVertical();
            GUILayout.Space(10);
        }
        else
        {
            // Trilho Sidebar Classica (148px, icone 18x18 + rotulo alinhado + barra lateral 3px na cor de destaque)
            GUILayout.BeginVertical(railStyle, GUILayout.Width(148), GUILayout.ExpandHeight(true));
            for (int i = 0; i < Tabs.Length; i++)
            {
                if (DrawSidebarNavItem(i, tab == i, accentBarCol))
                {
                    if (tab != i) { tab = i; scroll = Vector2.zero; }
                }
                if (i < Tabs.Length - 1) GUILayout.Space(3);
            }

            GUILayout.FlexibleSpace();
            DrawDivider();
            GUILayout.Space(6);

            // Atalho rapido do perfil atual no rodape da sidebar (gerenciamento completo fica na aba Config)
            GUILayout.BeginHorizontal();
            ShadowLabel("Perfil:", subTitleStyle, GUILayout.Width(40), GUILayout.Height(22));
            if (GUILayout.Button(ProfileLabels[profileIdx], pillBtnStyle, GUILayout.Height(22), GUILayout.ExpandWidth(true)))
            {
                profileIdx = (profileIdx + 1) % ProfileLabels.Length;
                LoadSelectedProfile(cfg, configPath, skins);
            }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            GUILayout.Space(12);
        }

        // Area de conteudo com scroll amplo
        GUILayout.BeginVertical(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
        scroll = GUILayout.BeginScrollView(scroll, GUILayout.ExpandHeight(true));
        switch (tab)
        {
            case 0: DrawAoTab(cfg); break;
            case 1: DrawLightTab(cfg); break;
            case 2: DrawShaderTab(cfg); break;
            case 3: DrawPostTab(cfg); break;
            case 4: DrawControlTab(cfg, onTogglePs5, onTogglePreview, onToggleOnline); break;
            case 5: DrawSkinsTab(cfg, skins, localPlayer, onExportSkin, onTogglePhotoMode, onToggleFittingRoom, randomizer, skinSync, themes); break;
            case 6: DrawConfigTab(cfg, configPath, skins); break;
        }
        GUILayout.EndScrollView();
        GUILayout.EndVertical();

        GUILayout.EndHorizontal();

        GUILayout.Space(8);
        DrawDivider();
        GUILayout.Space(8);

        // Rodape enxuto
        GUILayout.BeginHorizontal(GUILayout.Height(28));
        bool newVis = GUILayout.Toggle(cfg.VisualEnabled, cfg.VisualEnabled ? "Visual: ON" : "Visual: OFF",
            cfg.VisualEnabled ? pillGreenStyle : pillBtnStyle, GUILayout.Width(104), GUILayout.Height(28));
        if (newVis != cfg.VisualEnabled)
        {
            cfg.VisualEnabled = newVis;
            if (onToggleVisual != null) onToggleVisual(newVis);
        }
        if (!string.IsNullOrEmpty(GUI.tooltip))
        {
            GUILayout.Space(8);
            ShadowLabel(GUI.tooltip, subTitleStyle, GUILayout.Height(26));
        }
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("Reload HLSL (F9)", pillBtnStyle, GUILayout.Width(116), GUILayout.Height(28)))
        {
            if (onReloadShader != null) onReloadShader();
        }
        if (GUILayout.Button("Salvar", pillActiveStyle, GUILayout.Width(76), GUILayout.Height(28)))
        {
            cfg.Save(configPath);
        }
        if (GUILayout.Button("Resetar", pillBtnStyle, GUILayout.Width(76), GUILayout.Height(28)))
        {
            cfg.ResetDefaults();
        }
        GUILayout.EndHorizontal();

        GUI.DragWindow(new Rect(0, 0, winRect.width, 36));
    }

    bool DrawDockIconItem(int index, bool active, Color accentCol)
    {
        Rect r = GUILayoutUtility.GetRect(42f, 40f, GUILayout.Width(42f), GUILayout.Height(40f));
        Event ev = Event.current;
        bool hover = r.Contains(ev.mousePosition);

        if (ev.type == EventType.Repaint)
        {
            if (active && texNavActive != null)
                GUI.DrawTexture(r, texNavActive);
            else if (hover && texNavHover != null)
                GUI.DrawTexture(r, texNavHover);

            if (active && texAccentBar != null)
            {
                Color prev = GUI.color;
                GUI.color = accentCol;
                GUI.DrawTexture(new Rect(r.x + 1f, r.y + 9f, 3.5f, r.height - 18f), texAccentBar);
                GUI.color = prev;
            }

            Texture2D icon = (tabIcons != null && index < tabIcons.Length) ? tabIcons[index] : null;
            if (icon != null)
            {
                const float ISz = 20f;
                Rect ir = new Rect(
                    Mathf.Round(r.x + (r.width - ISz) * 0.5f),
                    Mathf.Round(r.y + (r.height - ISz) * 0.5f),
                    ISz, ISz);

                Color prev = GUI.color;
                GUI.color = active ? accentCol : (hover ? Color.white : new Color(0.88f, 0.92f, 1.0f, 0.76f));
                GUI.DrawTexture(ir, icon, ScaleMode.ScaleToFit, true);
                GUI.color = prev;
            }
        }

        // Registra tooltip limpo para o rodape sem deslocar o icone
        GUI.Label(r, new GUIContent("", Tabs[index]), GUIStyle.none);

        if (ev.type == EventType.MouseDown && ev.button == 0 && hover)
        {
            ev.Use();
            return true;
        }
        return false;
    }

    bool DrawSidebarNavItem(int index, bool active, Color accentCol)
    {
        Rect r = GUILayoutUtility.GetRect(136f, 32f, GUILayout.ExpandWidth(true), GUILayout.Height(32f));
        Event ev = Event.current;
        bool hover = r.Contains(ev.mousePosition);

        if (ev.type == EventType.Repaint)
        {
            if (active && texNavActive != null)
                GUI.DrawTexture(r, texNavActive);
            else if (hover && texNavHover != null)
                GUI.DrawTexture(r, texNavHover);

            if (active && texAccentBar != null)
            {
                Color prev = GUI.color;
                GUI.color = accentCol;
                GUI.DrawTexture(new Rect(r.x + 2f, r.y + 7f, 3.5f, r.height - 14f), texAccentBar);
                GUI.color = prev;
            }

            Texture2D icon = (tabIcons != null && index < tabIcons.Length) ? tabIcons[index] : null;
            if (icon != null)
            {
                const float ISz = 18f;
                Rect ir = new Rect(r.x + 11f, Mathf.Round(r.y + (r.height - ISz) * 0.5f), ISz, ISz);
                Color prev = GUI.color;
                GUI.color = active ? accentCol : (hover ? Color.white : new Color(0.86f, 0.91f, 1.0f, 0.76f));
                GUI.DrawTexture(ir, icon, ScaleMode.ScaleToFit, true);
                GUI.color = prev;
            }

            Rect tr = new Rect(r.x + 36f, r.y, r.width - 40f, r.height);
            navLabelStyle.fontStyle = active ? FontStyle.Bold : FontStyle.Normal;
            // Sombra leve
            navLabelStyle.normal.textColor = new Color(0f, 0f, 0f, 0.52f);
            GUI.Label(new Rect(tr.x + 1f, tr.y + 1f, tr.width, tr.height), Tabs[index], navLabelStyle);
            navLabelStyle.normal.textColor = active ? Color.white : (hover ? Color.white : new Color(0.90f, 0.94f, 1.0f, 0.84f));
            GUI.Label(tr, Tabs[index], navLabelStyle);
        }

        if (ev.type == EventType.MouseDown && ev.button == 0 && hover)
        {
            ev.Use();
            return true;
        }
        return false;
    }

    void LoadSelectedProfile(LuzConfig cfg, string configPath, SkinManager skins)
    {
        string profilesDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(configPath), "LuzDaDupla_Perfis");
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

    // ---- Abas 0..4 (Graficos & Dupla) ----

    void DrawAoTab(LuzConfig cfg)
    {
        BeginCard("OCLUSÃO & ILUMINAÇÃO INDIRETA");
        cfg.AoMode = PillSegmented(cfg.AoMode, AoNames);
        GUILayout.Space(8);
        cfg.AoIntensity = Slider("Intensidade Oclusão", cfg.AoIntensity, 0f, 2.5f);
        cfg.AoRadius = Slider("Raio Oclusão", cfg.AoRadius, 0.1f, 1.5f);
        cfg.GiBounce = Slider("Força SSGI / Bounce", cfg.GiBounce, 0f, 1.2f);
        cfg.RayMarchSteps = Mathf.RoundToInt(Slider("Passos RayMarch (SSGI/SSR)", cfg.RayMarchSteps, 4f, 20f, "F0"));
        EndCard();
    }

    void DrawLightTab(LuzConfig cfg)
    {
        BeginCard("TEMPO & DESEMPENHO");
        cfg.DisableVSync = SwitchRow(cfg.DisableVSync, "Desativar VSync (Destravar 60 FPS)");
        cfg.DayNightCycle = SwitchRow(cfg.DayNightCycle, "Ciclo Dia/Noite Acelerado");

        int hh = Mathf.FloorToInt(cfg.TimeOfDay);
        int mm = Mathf.FloorToInt((cfg.TimeOfDay - hh) * 60f);
        GUILayout.BeginHorizontal(GUILayout.Height(26));
        ShadowLabel("Hora: " + hh.ToString("00") + ":" + mm.ToString("00"), lblStyle, GUILayout.Width(92));
        cfg.TimeOfDay = GUILayout.HorizontalSlider(cfg.TimeOfDay, 0f, 23.99f, trackStyle, thumbStyle, GUILayout.ExpandWidth(true));
        if (GUILayout.Button("6h", pillBtnStyle, GUILayout.Width(34), GUILayout.Height(22))) cfg.TimeOfDay = 6f;
        if (GUILayout.Button("12h", pillBtnStyle, GUILayout.Width(38), GUILayout.Height(22))) cfg.TimeOfDay = 12f;
        if (GUILayout.Button("18h", pillBtnStyle, GUILayout.Width(38), GUILayout.Height(22))) cfg.TimeOfDay = 18f;
        if (GUILayout.Button("23h", pillBtnStyle, GUILayout.Width(38), GUILayout.Height(22))) cfg.TimeOfDay = 23f;
        GUILayout.EndHorizontal();

        if (cfg.DayNightCycle)
            cfg.DayDurationMinutes = Slider("Duração 1 Dia (min)", cfg.DayDurationMinutes, 1f, 30f, "F1");
        EndCard();

        BeginCard("SOL & ATMOSFERA");
        cfg.SunIntensity = Slider("Intensidade do Sol", cfg.SunIntensity, 0.2f, 2.0f);
        cfg.SunTempKelvin = Slider("Temperatura (K)", cfg.SunTempKelvin, 3000f, 9000f, "F0");
        if (!cfg.DayNightCycle)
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
        ShadowLabel("CSM Cascades", lblStyle, GUILayout.Width(140));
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
        cfg.Sharpen = Slider("CAS Sharpening", cfg.Sharpen, 0f, 1.0f);
        EndCard();
    }

    void DrawControlTab(LuzConfig cfg, BoolCallback onTogglePs5, VoidCallback onTogglePreview, VoidCallback onToggleOnline)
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
        EndCard();

        BeginCard("MARCAÇÃO RÁPIDA (PING)");
        cfg.PingMuted = SwitchRow(cfg.PingMuted, "Silenciar Pulsos de Ping (DualSense)");
        GUILayout.BeginHorizontal(GUILayout.Height(24));
        ShadowLabel("Tecla Ping:", lblStyle, GUILayout.Width(96));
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
        ShadowLabel("Confirmar marca do parceiro: " + cfg.PingConfirmKey + " ou D-Pad Baixo  |  Cancelar: Backspace", subTitleStyle, GUILayout.Height(18));
        EndCard();
    }

    // ---- Aba 5: Skins (Card de Preview em Destaque 88x88 + Grade/Lista Limpa) ----

    void DrawSkinsTab(LuzConfig cfg, SkinManager skins, PlayerCharacter localPlayer,
        VoidCallback onExportSkin, VoidCallback onTogglePhotoMode, VoidCallback onToggleFittingRoom,
        SkinRandomizer randomizer, DuoSkinSync skinSync, SkinThemesManager themes)
    {
        if (skins == null)
        {
            ShadowLabel("Gerenciador de skins indisponível.", lblStyle, GUILayout.Height(24));
            return;
        }

        string currentChar = skins.CurrentCharacterKey;
        string selectedId = (cfg.SkinPerCharacter && !string.IsNullOrEmpty(currentChar))
            ? skins.GetSkinForCharacter(currentChar)
            : cfg.ActiveSkin;

        List<SkinCatalogEntry> catalog = skins.GetFilteredCatalog(cfg.SkinFilter, localPlayer);
        SkinCatalogEntry heroEntry = (cfg.SkinEnabled && !string.IsNullOrEmpty(selectedId)) ? skins.GetEntry(selectedId) : null;

        // 1) CARD DE PREVIEW EM DESTAQUE (88x88 px + Detalhes + Provador 360 & Modo Foto)
        BeginCard("SKIN EM DESTAQUE");
        GUILayout.BeginHorizontal(GUILayout.Height(92));

        // Moldura 88x88 com preview centralizado
        Rect previewBox = GUILayoutUtility.GetRect(88f, 88f, GUILayout.Width(88f), GUILayout.Height(88f));
        if (Event.current.type == EventType.Repaint)
        {
            if (texPreviewFrame != null)
                GUI.DrawTexture(previewBox, texPreviewFrame);

            if (heroEntry != null && heroEntry.Thumbnail != null)
            {
                Rect imgRect = new Rect(previewBox.x + 4f, previewBox.y + 4f, previewBox.width - 8f, previewBox.height - 8f);
                GUI.DrawTexture(imgRect, heroEntry.Thumbnail, ScaleMode.ScaleToFit, true);
            }
            else if (tabIcons != null && tabIcons.Length > 5 && tabIcons[5] != null)
            {
                Rect phRect = new Rect(previewBox.x + 28f, previewBox.y + 28f, 32f, 32f);
                Color prev = GUI.color;
                GUI.color = new Color(0.82f, 0.88f, 1.0f, 0.42f);
                GUI.DrawTexture(phRect, tabIcons[5], ScaleMode.ScaleToFit, true);
                GUI.color = prev;
            }
        }

        GUILayout.Space(10);

        // Coluna central: Nome, badges e compatibilidade
        GUILayout.BeginVertical(GUILayout.ExpandWidth(true));
        string heroName = heroEntry != null ? heroEntry.DisplayName : "Visual Original do Jogo";
        ShadowLabel(heroName, heroTitleStyle, GUILayout.Height(22));

        GUILayout.BeginHorizontal();
        string kindBadge = heroEntry == null
            ? "Padrão RWBY"
            : (heroEntry.Kind == SkinKind.SkinnedModel ? "Modelo 3D Rigged" : (heroEntry.Kind == SkinKind.StaticModel ? "Modelo Estático" : "Textura"));
        GUILayout.Label(kindBadge, badgeStyle, GUILayout.Height(19));
        if (!string.IsNullOrEmpty(currentChar))
        {
            GUILayout.Space(4);
            GUILayout.Label("Em uso: " + currentChar, badgeStyle, GUILayout.Height(19));
        }
        GUILayout.FlexibleSpace();
        GUILayout.EndHorizontal();

        GUILayout.Space(3);
        string compatLine = heroEntry != null
            ? (!string.IsNullOrEmpty(heroEntry.LastCompatNote) ? heroEntry.LastCompatNote : ("Alvo: " + heroEntry.TargetCharacter))
            : "Selecione uma skin abaixo ou capture uma capa pelo Modo Foto.";
        ShadowLabel(compatLine, subTitleStyle, GUILayout.Height(36));
        GUILayout.EndVertical();

        GUILayout.Space(8);

        // Coluna direita: Acoes rapidas empilhadas (Provador 360 + Modo Foto + Atalho)
        GUILayout.BeginVertical(GUILayout.Width(122));
        if (GUILayout.Button("Provador 360°", pillActiveStyle, GUILayout.Width(120), GUILayout.Height(28)))
        {
            if (onToggleFittingRoom != null) onToggleFittingRoom();
        }
        GUILayout.Space(4);
        if (GUILayout.Button("Modo Foto (" + cfg.PhotoModeKey + ")", pillGreenStyle, GUILayout.Width(120), GUILayout.Height(28)))
        {
            if (onTogglePhotoMode != null) onTogglePhotoMode();
        }
        GUILayout.Space(3);
        if (GUILayout.Button("Atalho: " + cfg.PhotoModeKey, pillBtnStyle, GUILayout.Width(120), GUILayout.Height(20)))
        {
            int curKeyIdx = Array.IndexOf(PhotoKeyChoices, cfg.PhotoModeKey);
            cfg.PhotoModeKey = PhotoKeyChoices[(curKeyIdx + 1) % PhotoKeyChoices.Length];
        }
        GUILayout.EndVertical();

        GUILayout.EndHorizontal();
        EndCard();

        // 2) OPCOES & GRADE DE SKINS
        BeginCard("BIBLIOTECA DE SKINS (" + catalog.Count + ")");
        bool enabled = SwitchRow(cfg.SkinEnabled, "Ativar Skin Customizada");
        if (enabled != cfg.SkinEnabled)
        {
            cfg.SkinEnabled = enabled;
            if (!enabled) skins.Restore();
            else skins.ForceReload();
        }

        bool hideWep = SwitchRow(cfg.SkinHideWeapon, "Ocultar Arma Original");
        if (hideWep != cfg.SkinHideWeapon)
        {
            cfg.SkinHideWeapon = hideWep;
            skins.HideOriginalWeapon = hideWep;
        }

        GUILayout.BeginHorizontal(GUILayout.Height(24));
        ShadowLabel("Arma da Skin Mod", lblStyle, GUILayout.Width(138));
        bool hasVar = heroEntry != null && heroEntry.HasModWeaponVariant;
        if (GUILayout.Button("Com Arma", !cfg.SkinHideModWeapon ? pillActiveStyle : pillBtnStyle, GUILayout.Height(22)))
        {
            if (cfg.SkinHideModWeapon)
            {
                cfg.SkinHideModWeapon = false;
                skins.HideModWeapon = false;
                skins.ForceReload();
            }
        }
        if (GUILayout.Button(hasVar ? "Sem Arma" : "Sem Arma (N/D)", cfg.SkinHideModWeapon ? pillActiveStyle : pillBtnStyle, GUILayout.Height(22)))
        {
            if (!cfg.SkinHideModWeapon)
            {
                cfg.SkinHideModWeapon = true;
                skins.HideModWeapon = true;
                skins.ForceReload();
            }
        }
        GUILayout.EndHorizontal();

        bool perChar = SwitchRow(cfg.SkinPerCharacter, "Salvar Skin por Personagem" +
            (string.IsNullOrEmpty(currentChar) ? "" : " (" + currentChar + ")"));
        if (perChar != cfg.SkinPerCharacter)
        {
            cfg.SkinPerCharacter = perChar;
            skins.UsePerCharacterSelection = perChar;
            skins.ForceReload();
        }

        cfg.SkinRandomPerMatch = SwitchRow(cfg.SkinRandomPerMatch, "Sorteio de Skin Compatível por Partida");

        GUILayout.Space(4);
        // Filtro por personagem em 2 linhas enxutas
        GUILayout.BeginHorizontal();
        for (int i = 0; i < 5; i++)
        {
            bool active = string.Equals(cfg.SkinFilter, SkinFilterKeys[i], StringComparison.OrdinalIgnoreCase);
            if (GUILayout.Button(SkinFilterLabels[i], active ? pillActiveStyle : pillBtnStyle, GUILayout.Height(22), GUILayout.ExpandWidth(true)))
            {
                cfg.SkinFilter = SkinFilterKeys[i];
                skins.FilterCharacter = cfg.SkinFilter;
            }
        }
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        for (int i = 5; i < SkinFilterKeys.Length; i++)
        {
            bool active = string.Equals(cfg.SkinFilter, SkinFilterKeys[i], StringComparison.OrdinalIgnoreCase);
            if (GUILayout.Button(SkinFilterLabels[i], active ? pillActiveStyle : pillBtnStyle, GUILayout.Height(22), GUILayout.ExpandWidth(true)))
            {
                cfg.SkinFilter = SkinFilterKeys[i];
                skins.FilterCharacter = cfg.SkinFilter;
            }
        }
        GUILayout.EndHorizontal();

        GUILayout.Space(6);

        // Grade de cards 2 colunas (Original + Skins filtradas)
        int totalCards = 1 + catalog.Count;
        for (int idx = 0; idx < totalCards; idx += 2)
        {
            GUILayout.BeginHorizontal();
            DrawSkinGridTile(idx, catalog, cfg, skins, currentChar, selectedId);
            GUILayout.Space(6);
            if (idx + 1 < totalCards)
                DrawSkinGridTile(idx + 1, catalog, cfg, skins, currentChar, selectedId);
            else
                GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.Space(4);
        }

        GUILayout.Space(4);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Recarregar Lista", pillBtnStyle, GUILayout.Height(24)))
        {
            SkinManager.ClearGlobalPrewarmCache();
            skins.RefreshList();
            skins.ForceReload();
            if (themes != null) themes.RefreshWeapons();
        }
        if (GUILayout.Button("Exportar Template", pillBtnStyle, GUILayout.Height(24))) { if (onExportSkin != null) onExportSkin(); }
        if (GUILayout.Button("Abrir Pasta Skins", pillBtnStyle, GUILayout.Height(24)))
        {
            try { if (!string.IsNullOrEmpty(skins.SkinsDir)) System.Diagnostics.Process.Start("explorer.exe", skins.SkinsDir); }
            catch { }
        }
        GUILayout.EndHorizontal();

        GUILayout.Space(4);
        ShadowLabel("Status: " + skins.LastStatus, subTitleStyle, GUILayout.Height(18));
        if (!string.IsNullOrEmpty(skins.LastMeshStats))
            ShadowLabel("Malha: " + skins.LastMeshStats, subTitleStyle, GUILayout.Height(18));
        if (!string.IsNullOrEmpty(skins.LastDiagnostics))
            ShadowLabel("Diagnóstico: " + skins.LastDiagnostics, subTitleStyle, GUILayout.Height(20));
        EndCard();

        // 2B) RANDOMIZER (RANDO / CHAOS - ATE 4 JOGADORES)
        BeginCard("RANDOMIZER (RANDO / CHAOS)");
        cfg.RandomizerEnabled = SwitchRow(cfg.RandomizerEnabled, "Ativar Randomizer Automático");
        if (cfg.RandomizerEnabled)
        {
            GUILayout.Space(2);
            cfg.RandomizerMode = PillSegmented(cfg.RandomizerMode, RandomizerModeNames);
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
                ShadowLabel("Sync: " + skinSync.StatusNote, subTitleStyle, GUILayout.Height(24));
            GUILayout.EndHorizontal();
            if (randomizer != null && randomizer.IsActive)
                ShadowLabel("Pool: " + randomizer.PoolCount + " skins  |  Chaos ativos: " + randomizer.ActiveChaosCount, subTitleStyle, GUILayout.Height(18));
        }
        EndCard();

        // 3) PROVADOR DE ANIMACOES, ARMEIRO & FESTIVAL DAS DUPLAS
        if (themes != null)
        {
            string activeId = (cfg.SkinEnabled && !string.IsNullOrEmpty(selectedId)) ? selectedId : "";
            SkinAnimPreset preset = themes.GetPreset(activeId);

            BeginCard("PROVADOR DE ANIMAÇÕES (" + preset.ThemeName + ")");
            themes.ThemeMasterEnabled = SwitchRow(themes.ThemeMasterEnabled, "Ativar Tema de Movimento da Skin");
            if (themes.ThemeMasterEnabled && !string.IsNullOrEmpty(activeId))
            {
                GUILayout.BeginHorizontal(GUILayout.Height(24));
                if (GUILayout.Button("Tematizada", !themes.CompareOriginalMode ? pillActiveStyle : pillBtnStyle, GUILayout.Height(22)))
                    themes.CompareOriginalMode = false;
                if (GUILayout.Button("Original (Comparar)", themes.CompareOriginalMode ? pillActiveStyle : pillBtnStyle, GUILayout.Height(22)))
                    themes.CompareOriginalMode = true;
                GUILayout.EndHorizontal();

                preset.Intensity = Slider("Intensidade", preset.Intensity, 0f, 1.8f);
                preset.ArmSwing = Slider("Balanço Braços", preset.ArmSwing, 0f, 2.0f);
                preset.TorsoTilt = Slider("Inclinação Tronco", preset.TorsoTilt, 0f, 2.0f);
                preset.HeadBob = Slider("Ritmo Cabeça", preset.HeadBob, 0f, 2.0f);
                if (!string.IsNullOrEmpty(preset.StyleNote))
                    ShadowLabel(preset.StyleNote, subTitleStyle, GUILayout.Height(18));

                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Salvar só p/ " + activeId, pillActiveStyle, GUILayout.Height(24)))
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

            BeginCard("ARMEIRO (ARMAS SEPARADAS POR SKIN)");
            ArmoryWeaponBinding wb = themes.GetArmoryBinding(activeId);
            var weps = themes.AvailableWeapons;
            GUILayout.BeginHorizontal();
            for (int w = 0; w < weps.Count; w++)
            {
                string wid = weps[w];
                string wlbl = string.IsNullOrEmpty(wid) ? "Original" : wid.Replace("_", " ");
                bool isSel = string.Equals(wb.WeaponId, wid, StringComparison.OrdinalIgnoreCase);
                if (GUILayout.Button(wlbl, isSel ? pillActiveStyle : pillBtnStyle, GUILayout.Height(22)))
                {
                    wb.WeaponId = wid;
                    themes.SaveArmory();
                }
            }
            GUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(wb.WeaponId))
            {
                wb.Scale = Slider("Escala Arma", wb.Scale, 0.3f, 2.5f);
                wb.LocalEuler.x = Slider("Rotação X", wb.LocalEuler.x, -180f, 180f);
                wb.LocalEuler.y = Slider("Rotação Y", wb.LocalEuler.y, -180f, 180f);
                wb.LocalEuler.z = Slider("Rotação Z", wb.LocalEuler.z, -180f, 180f);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Salvar Encaixe", pillActiveStyle, GUILayout.Height(24))) themes.SaveArmory();
                if (GUILayout.Button("Voltar p/ Arma Original", pillBtnStyle, GUILayout.Height(24)))
                {
                    wb.WeaponId = "";
                    themes.SaveArmory();
                }
                GUILayout.EndHorizontal();
            }
            EndCard();

            BeginCard("FESTIVAL DAS DUPLAS (MIKU × TETO / RIVEN × TUNG)");
            themes.FestivalEnabled = SwitchRow(themes.FestivalEnabled, "Ativar Efeitos de Equipe");
            if (themes.FestivalEnabled)
            {
                themes.FestivalIntensity = Slider("Intensidade Palco", themes.FestivalIntensity, 0.2f, 1.5f);
                themes.FestivalLocalPreview = SwitchRow(themes.FestivalLocalPreview, "Prévia Local (Testar Sozinho)");
            }
            EndCard();
        }

        // 4) RASTRO DE ESQUIVA (AURA)
        BeginCard("RASTRO DE ESQUIVA (AURA)");
        cfg.DodgeTrailEnabled = SwitchRow(cfg.DodgeTrailEnabled, "Ativar Rastro na Esquiva");
        if (cfg.DodgeTrailEnabled)
        {
            GUILayout.BeginHorizontal(GUILayout.Height(24));
            ShadowLabel("Silhuetas", lblStyle, GUILayout.Width(100));
            if (GUILayout.Button("2 Silhuetas", cfg.DodgeTrailGhosts == 2 ? pillActiveStyle : pillBtnStyle, GUILayout.Height(22))) cfg.DodgeTrailGhosts = 2;
            if (GUILayout.Button("3 Silhuetas", cfg.DodgeTrailGhosts == 3 ? pillActiveStyle : pillBtnStyle, GUILayout.Height(22))) cfg.DodgeTrailGhosts = 3;
            GUILayout.EndHorizontal();
            cfg.DodgeTrailIntensity = Slider("Intensidade", cfg.DodgeTrailIntensity, 0.1f, 1.0f);
            cfg.DodgeTrailDuration = Slider("Duração (s)", cfg.DodgeTrailDuration, 0.15f, 0.80f);
        }
        EndCard();
    }

    void DrawSkinGridTile(int tileIndex, List<SkinCatalogEntry> catalog, LuzConfig cfg, SkinManager skins, string currentChar, string selectedId)
    {
        bool isOriginalTile = (tileIndex == 0);
        SkinCatalogEntry entry = isOriginalTile ? null : catalog[tileIndex - 1];
        bool selected = isOriginalTile
            ? (!cfg.SkinEnabled || string.IsNullOrEmpty(selectedId))
            : (cfg.SkinEnabled && string.Equals(selectedId, entry.Id, StringComparison.OrdinalIgnoreCase));

        Rect tile = GUILayoutUtility.GetRect(220f, 52f, GUILayout.ExpandWidth(true), GUILayout.Height(52f));
        Event ev = Event.current;
        bool hover = tile.Contains(ev.mousePosition);
        int aIdx = Mathf.Clamp(cfg.MenuAccent, 0, AccentBarColors.Length - 1);
        Color accentCol = AccentBarColors[aIdx];

        if (ev.type == EventType.Repaint)
        {
            if (selected && texNavActive != null)
                GUI.DrawTexture(tile, texNavActive);
            else if (hover && texNavHover != null)
                GUI.DrawTexture(tile, texNavHover);
            else if (texPill != null)
                GUI.DrawTexture(tile, texPill);

            if (selected && texAccentBar != null)
            {
                Color prev = GUI.color;
                GUI.color = accentCol;
                GUI.DrawTexture(new Rect(tile.x + 2f, tile.y + 8f, 3.5f, tile.height - 16f), texAccentBar);
                GUI.color = prev;
            }

            // Miniatura 40x40
            Rect thumbBox = new Rect(tile.x + 8f, tile.y + 6f, 40f, 40f);
            if (texPreviewFrame != null)
                GUI.DrawTexture(thumbBox, texPreviewFrame);

            if (!isOriginalTile && entry.Thumbnail != null)
            {
                GUI.DrawTexture(new Rect(thumbBox.x + 2f, thumbBox.y + 2f, 36f, 36f), entry.Thumbnail, ScaleMode.ScaleToFit, true);
            }
            else if (tabIcons != null && tabIcons.Length > 5 && tabIcons[5] != null)
            {
                Color prev = GUI.color;
                GUI.color = isOriginalTile ? new Color(0.85f, 0.92f, 1.0f, 0.72f) : new Color(0.85f, 0.92f, 1.0f, 0.40f);
                GUI.DrawTexture(new Rect(thumbBox.x + 11f, thumbBox.y + 11f, 18f, 18f), tabIcons[5], ScaleMode.ScaleToFit, true);
                GUI.color = prev;
            }

            string title = isOriginalTile ? "Original do Jogo" : entry.DisplayName;
            string meta = isOriginalTile
                ? "Visual padrão RWBY"
                : GetShortCompatLabel(entry);

            Rect titleRect = new Rect(tile.x + 54f, tile.y + 7f, tile.width - 60f, 20f);
            Rect metaRect = new Rect(tile.x + 54f, tile.y + 26f, tile.width - 60f, 18f);

            navLabelStyle.fontStyle = selected ? FontStyle.Bold : FontStyle.Normal;
            navLabelStyle.normal.textColor = new Color(0f, 0f, 0f, 0.52f);
            GUI.Label(new Rect(titleRect.x + 1f, titleRect.y + 1f, titleRect.width, titleRect.height), title, navLabelStyle);
            navLabelStyle.normal.textColor = Color.white;
            GUI.Label(titleRect, title, navLabelStyle);

            Color prevSub = subTitleStyle.normal.textColor;
            subTitleStyle.normal.textColor = (!isOriginalTile && entry.LastCompat == SkinCompatStatus.Incompatible)
                ? new Color(1.0f, 0.48f, 0.48f, 0.95f)
                : new Color(0.82f, 0.90f, 1.0f, 0.76f);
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
            case SkinCompatStatus.CrossCharacterCompatible: return kind + " • Retarget (" + entry.TargetCharacter + ")";
            case SkinCompatStatus.StaticMode: return "Estático • Rígido";
            case SkinCompatStatus.Incompatible: return kind + " • Incompatível";
            default: return kind + " • " + entry.TargetCharacter;
        }
    }

    // ---- Aba 6: Config Dedicada (Liquid Glass A/B + Aparencia + Perfis & Combos) ----

    void DrawConfigTab(LuzConfig cfg, string configPath, SkinManager skins)
    {
        BeginCard("LIQUID GLASS DO MENU (A/B AO VIVO)");
        cfg.GlassStyle = PillSegmented(cfg.GlassStyle, GlassStyleNames);
        GUILayout.Space(4);
        cfg.GlassRefraction = Slider("Intensidade da Lente", cfg.GlassRefraction, 0.2f, 2.0f);
        EndCard();

        BeginCard("APARÊNCIA DO MENU (LAYOUT, FONTE & COR)");
        ShadowLabel("Layout da Janela:", subTitleStyle, GUILayout.Height(18));
        int nextLayout = PillSegmented(cfg.MenuLayout, LayoutNames);
        if (nextLayout != cfg.MenuLayout)
        {
            if (nextLayout != 2) lastLayout = nextLayout;
            cfg.MenuLayout = nextLayout;
        }

        GUILayout.Space(5);
        ShadowLabel("Família de Fonte:", subTitleStyle, GUILayout.Height(18));
        cfg.MenuFont = PillSegmented(cfg.MenuFont, FontNames);

        GUILayout.Space(5);
        ShadowLabel("Tamanho da Fonte:", subTitleStyle, GUILayout.Height(18));
        cfg.MenuFontSize = PillSegmented(cfg.MenuFontSize, FontSizeNames);

        GUILayout.Space(5);
        ShadowLabel("Cor de Destaque:", subTitleStyle, GUILayout.Height(18));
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

        BeginCard("PERFIS GRÁFICOS & COMBOS VISUAIS");
        ShadowLabel("Perfis Principais:", subTitleStyle, GUILayout.Height(18));
        GUILayout.BeginHorizontal();
        for (int i = 0; i < ProfileLabels.Length; i++)
        {
            bool active = (profileIdx == i);
            if (GUILayout.Button(ProfileLabels[i], active ? pillActiveStyle : pillBtnStyle, GUILayout.Height(25), GUILayout.ExpandWidth(true)))
                profileIdx = i;
        }
        GUILayout.EndHorizontal();
        GUILayout.Space(4);
        string profilesDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(configPath), "LuzDaDupla_Perfis");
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

        ShadowLabel("Combos Rápidos (Gráfico + Skin + HUD em 1 clique):", subTitleStyle, GUILayout.Height(18));
        GUILayout.BeginHorizontal();
        for (int i = 0; i < ComboLabels.Length; i++)
        {
            bool act = (comboIdx == i);
            if (GUILayout.Button(ComboLabels[i], act ? pillActiveStyle : pillBtnStyle, GUILayout.Height(24), GUILayout.ExpandWidth(true)))
                comboIdx = i;
        }
        string combosDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(configPath), "LuzDaDupla_Combos");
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
        ShadowLabel(title, sectionStyle, GUILayout.Height(18));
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

        Color prev = lblStyle.normal.textColor;
        lblStyle.normal.textColor = new Color(0f, 0f, 0f, 0.50f);
        GUI.Label(new Rect(lblRect.x + 1f, lblRect.y + 1f, lblRect.width, lblRect.height), label, lblStyle);
        lblStyle.normal.textColor = prev;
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

    float Slider(string label, float value, float min, float max, string fmt = "F2")
    {
        GUILayout.BeginHorizontal(GUILayout.Height(26));
        ShadowLabel(label, lblStyle, GUILayout.Width(178), GUILayout.Height(24));
        float next = GUILayout.HorizontalSlider(value, min, max, trackStyle, thumbStyle, GUILayout.ExpandWidth(true));
        ShadowLabel(next.ToString(fmt), valStyle, GUILayout.Width(50), GUILayout.Height(24));
        GUILayout.EndHorizontal();
        return next;
    }

    void DrawDivider()
    {
        Rect r = GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true));
        GUI.DrawTexture(r, texDivider);
    }

    void ShadowLabel(string text, GUIStyle style, params GUILayoutOption[] options)
    {
        Rect r = GUILayoutUtility.GetRect(new GUIContent(text), style, options);
        Color prev = style.normal.textColor;
        style.normal.textColor = new Color(0f, 0f, 0f, 0.52f);
        GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), text, style);
        style.normal.textColor = prev;
        GUI.Label(r, text, style);
    }

    static Texture2D MakeSolid(Color col)
    {
        var t = new Texture2D(1, 1, TextureFormat.ARGB32, false);
        t.SetPixel(0, 0, col);
        t.Apply();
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
                c.a *= alpha;
                t.SetPixel(x, y, c);
            }
        }
        t.Apply();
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
        t.Apply();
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
        t.Apply();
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
