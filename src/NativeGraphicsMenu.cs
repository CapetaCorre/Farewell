using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// Integra as opcoes graficas do Farewell diretamente no menu nativo de Opcoes/Video do jogo (SettingsPanel),
// clonando o proprio SettingsPanel em estilo OptiFine (grade 2 colunas, Toggles, Scrollbars, Cyclers e Description nativa).
internal static class NativeGraphicsMenu
{
    static readonly FieldInfo s_fiSettingsPanel = typeof(SettingsController).GetField("m_settingsPanel", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo s_fiDescLoc = typeof(ShellUIButton).GetField("m_descriptionLocalization", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo s_fiOnSelected = typeof(ShellUIButton).GetField("event_OnButtonSelected", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo s_fiOnDeselected = typeof(ShellUIButton).GetField("event_OnButtonDeselected", BindingFlags.Instance | BindingFlags.NonPublic);
    static bool s_applied;
    static int s_openCount;
    static GameObject s_openWitness;

    public static bool IsPanelOpen
    {
        get
        {
            if (s_openCount <= 0) return false;
            if (s_openWitness == null || !s_openWitness.activeInHierarchy)
            {
                s_openCount = 0;
                s_openWitness = null;
                return false;
            }
            return true;
        }
    }

    internal static void NotifyPanelOpened(GameObject witness) { s_openCount++; s_openWitness = witness; }
    internal static void NotifyPanelClosed()
    {
        if (s_openCount > 0) s_openCount--;
        if (s_openCount == 0) s_openWitness = null;
    }

    public static void Apply(Harmony harmony)
    {
        if (s_applied || harmony == null) return;
        s_applied = true;

        try
        {
            MethodInfo target = AccessTools.Method(typeof(SettingsController), "Initialize");
            if (target == null)
            {
                Debug.LogWarning("[Farewell/NativeGfx] SettingsController.Initialize nao encontrado.");
                return;
            }
            harmony.Patch(target, null, new HarmonyMethod(typeof(NativeGraphicsMenu), "PostfixSettingsInitialize"), null, null, null);
            Debug.Log("[Farewell/NativeGfx] Patch aplicado em SettingsController.Initialize.");
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/NativeGfx] Falha ao aplicar patch: " + ex.Message);
        }
    }

    static void PostfixSettingsInitialize(SettingsController __instance)
    {
        if (__instance == null || !Farewell.IsGraphicsModuleActive) return;
        if (s_fiSettingsPanel == null) return;

        SettingsPanel panel = s_fiSettingsPanel.GetValue(__instance) as SettingsPanel;
        if (panel == null || panel.ApplyGraphicsButton == null) return;

        Transform buttonPanel = panel.ApplyGraphicsButton.transform.parent;
        if (buttonPanel == null) return;
        if (buttonPanel.Find("Farewell_VideoAdvancedBtn") != null) return;

        try
        {
            // Garante que a 2a coluna do GridLayoutGroup acomode o 14o item sem vazar para uma 3a coluna
            GridLayoutGroup grid = buttonPanel.GetComponent<GridLayoutGroup>();
            RectTransform bpRt = buttonPanel.GetComponent<RectTransform>();
            if (grid != null && bpRt != null)
            {
                float neededH = 14f * grid.cellSize.y + 13f * grid.spacing.y + grid.padding.top + grid.padding.bottom;
                if (bpRt.sizeDelta.y < neededH)
                    bpRt.sizeDelta = new Vector2(bpRt.sizeDelta.x, neededH + 4f);
            }

            GameObject tplGo = panel.QualityButton != null
                ? panel.QualityButton.gameObject
                : panel.ApplyGraphicsButton.gameObject;

            GameObject clone = (GameObject)UnityEngine.Object.Instantiate(tplGo);
            clone.name = "Farewell_VideoAdvancedBtn";
            clone.transform.SetParent(buttonPanel, false);
            clone.transform.localScale = tplGo.transform.localScale;
            clone.transform.SetAsLastSibling();
            clone.SetActive(true);

            StripLocalizeAndDesc(clone);

            Text[] texts = clone.GetComponentsInChildren<Text>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                if (texts[i] != null)
                    texts[i].text = (i == 0) ? "SHADERS & GRÁFICOS..." : "";
            }

            ShellUIButton shellBtn = clone.GetComponent<ShellUIButton>();
            if (shellBtn != null)
            {
                ClearButtonDelegates(shellBtn);
                shellBtn.interactable = true;
                shellBtn.onClick = new Button.ButtonClickedEvent();
                __instance.AddShellUIWidget(new SubPanelWidgetController<string>(
                    shellBtn, panel, null, CreateSubPanel));
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/NativeGfx] Erro ao injetar botao em SettingsPanel: " + ex.Message);
        }
    }

    static PanelController CreateSubPanel(UnityAction onBack, UnityAction<string> onChoice)
    {
        return CreatePanel(onBack);
    }

    public static PanelController CreatePanel(UnityAction onBack)
    {
        UIManager ui = UIManager.Instance;
        SettingsPanel panel = ui.CreatePanel<SettingsPanel>(ui.PanelPrefabs.SettingsPanel);
        return new FarewellGraphicsPanelController(panel, onBack);
    }

    internal static void ClearButtonDelegates(ShellUIButton btn)
    {
        if (btn == null) return;
        btn.SetDescriptionLocalizationKey("");
        if (s_fiDescLoc != null)
        {
            try { s_fiDescLoc.SetValue(btn, null); } catch { }
        }
        if (s_fiOnSelected != null)
        {
            try { s_fiOnSelected.SetValue(btn, null); } catch { }
        }
        if (s_fiOnDeselected != null)
        {
            try { s_fiOnDeselected.SetValue(btn, null); } catch { }
        }
    }

    internal static void StripLocalizeAndDesc(GameObject root)
    {
        if (!root) return;
        Component[] comps = root.GetComponentsInChildren<Component>(true);
        for (int i = 0; i < comps.Length; i++)
        {
            Component c = comps[i];
            if (!c) continue;
            Type ct = c.GetType();
            if (ct.Name == "Localize")
            {
                Behaviour b = c as Behaviour;
                if (b != null) b.enabled = false;
                UnityEngine.Object.Destroy(c);
            }
            else if (ct == typeof(ShellUIButton))
            {
                ClearButtonDelegates((ShellUIButton)c);
            }
        }
    }
}

internal sealed class FarewellGraphicsPanelController : PanelController
{
    enum RowKind
    {
        Toggle,
        Slider,
        Cycler,
        Action
    }

    sealed class RowSpec
    {
        public RowKind Kind;
        public string Label;
        public string Tooltip;
        public Func<bool> GetBool;
        public Action<bool> SetBool;
        public Func<float> GetNormalized;
        public Action<float> SetNormalized;
        public float StepNormalized;
        public Func<string> GetValueText;
        public Action OnActivate;
        public Action<int> OnStep;
    }

    sealed class RowBinding
    {
        public RowSpec Spec;
        public GameObject Root;
        public ShellUIButton Button;
        public Toggle ToggleComp;
        public Scrollbar ScrollbarComp;
        public Text PrimaryText;
        public Text ValueText;
    }

    static readonly string[] CategoryNames = { "GERAL & LUZ", "IA & TEXTURAS", "CLIMA & CÂMERA", "PERFIS & SHADER" };
    static readonly string[] EnginePresetNames = { "Original", "Ultra+ Engine", "FPS Boost", "Max FPS" };
    static readonly string[] AoNames = { "Off", "SSAO", "GTAO", "HBAO+", "SSGI" };
    static readonly string[] ShadowResNames = { "Baixa", "Média", "Alta", "Muito Alta" };
    static readonly string[] NeuralNames = { "CAS Clássico", "Direcional", "Temporal 3D", "Anime4K 2x" };
    static readonly string[] TexModeNames = { "Aniso 16x", "Heróis 2x", "Cena 2x", "DDS + 2x" };
    static readonly string[] ToneNames = { "Natural", "ACES", "Uncharted 2", "Neutral" };
    static readonly string[] WeatherNames = { "Limpo", "Chuva Fraca", "Chuva Forte", "Tempestade" };

    static readonly Color ActiveTabTextColor = new Color(1.0f, 0.90f, 0.48f, 1.0f);
    static readonly Color InactiveTabTextColor = new Color(0.84f, 0.88f, 0.94f, 0.92f);

    readonly SettingsPanel m_settingsPanel;
    readonly UnityAction m_onBack;
    readonly List<RowBinding> m_bindings = new List<RowBinding>(10);
    readonly ShellUIButton[] m_tabButtons = new ShellUIButton[4];
    readonly Text[] m_tabLabels = new Text[4];

    Transform m_buttonPanel;
    GameObject m_templatesHost;
    GameObject m_toggleTpl;
    GameObject m_sliderTpl;
    GameObject m_cyclerTpl;
    int m_cyclerLabelTextIndex;
    int m_cyclerValueTextIndex = -1;

    GameObject m_descRoot;
    Text m_descText;
    int m_category;
    bool m_suppressEvents;
    bool m_configDirty;
    float m_nextSaveTime;
    float m_nextAxisRepeat;
    bool m_countedOpen;

    public FarewellGraphicsPanelController(SettingsPanel panel, UnityAction onBack)
        : base(panel)
    {
        m_settingsPanel = panel;
        m_onBack = onBack;
    }

    public override void Initialize()
    {
        base.Initialize();
        if (!m_countedOpen)
        {
            m_countedOpen = true;
            NativeGraphicsMenu.NotifyPanelOpened(m_settingsPanel != null ? m_settingsPanel.gameObject : null);
        }
        if (m_settingsPanel == null) return;

        m_buttonPanel = FindButtonPanel();
        SetupHeaderAndDescription();
        SetupBackButton();

        if (m_buttonPanel != null)
        {
            CaptureTemplatesAndClearButtonPanel();
            ConfigureTwoColumnGrid();
            CreateCategoryTabBar();
        }

        SwitchCategory(0, true);
    }

    public override void CleanUp()
    {
        FlushPendingSave();
        if (m_countedOpen)
        {
            m_countedOpen = false;
            NativeGraphicsMenu.NotifyPanelClosed();
        }
        base.CleanUp();
    }

    void HandleBack()
    {
        FlushPendingSave();
        if (m_onBack != null) m_onBack.Invoke();
    }

    void MarkConfigDirty(bool saveImmediately)
    {
        if (saveImmediately)
        {
            m_configDirty = false;
            SaveConfigNow();
        }
        else
        {
            m_configDirty = true;
            m_nextSaveTime = Time.unscaledTime + 0.35f;
        }
    }

    void FlushPendingSave()
    {
        if (m_configDirty)
        {
            m_configDirty = false;
            SaveConfigNow();
        }
        else
        {
            SaveConfigNow();
        }
    }

    static void SaveConfigNow()
    {
        Farewell fw = Farewell.ActiveInstance;
        if (fw != null) fw.SaveConfigSafe();
    }

    Transform FindButtonPanel()
    {
        if (m_settingsPanel.ApplyGraphicsButton != null) return m_settingsPanel.ApplyGraphicsButton.transform.parent;
        if (m_settingsPanel.QualityButton != null) return m_settingsPanel.QualityButton.transform.parent;
        if (m_settingsPanel.FullscreenButton != null) return m_settingsPanel.FullscreenButton.transform.parent;
        return FindChildRecursive(m_settingsPanel.transform, "ButtonPanel");
    }

    void SetupHeaderAndDescription()
    {
        Transform descTr = FindChildRecursive(m_settingsPanel.transform, "Description");
        if (descTr == null) descTr = FindChildRecursive(m_settingsPanel.transform, "DescriptionBar");
        if (descTr != null)
        {
            m_descRoot = descTr.gameObject;
            m_descRoot.SetActive(true);
            NativeGraphicsMenu.StripLocalizeAndDesc(m_descRoot);
            m_descText = m_descRoot.GetComponentInChildren<Text>(true);
            if (m_descText != null)
            {
                m_descText.gameObject.SetActive(true);
                m_descText.text = "Use Q / E para trocar categoria  •  Clique ou ◄ A / D ► para ajustar  •  ESC: Voltar";
            }
        }

        Transform titleTr = FindChildRecursive(m_settingsPanel.transform, "Title");
        if (titleTr != null && (m_buttonPanel == null || !titleTr.IsChildOf(m_buttonPanel)))
        {
            NativeGraphicsMenu.StripLocalizeAndDesc(titleTr.gameObject);
            Text titleTxt = titleTr.GetComponentInChildren<Text>(true);
            if (titleTxt != null) titleTxt.text = "OPÇÕES DE VÍDEO — FAREWELL";
        }
    }

    void SetupBackButton()
    {
        if (m_settingsPanel.BackButton == null) return;
        GameObject backGo = m_settingsPanel.BackButton.gameObject;
        backGo.SetActive(true);
        NativeGraphicsMenu.StripLocalizeAndDesc(backGo);
        m_settingsPanel.BackButton.event_OnButtonSelected += delegate
        {
            SetTooltip("Voltar para as Opções do jogo  •  Todas as alterações gráficas são salvas automaticamente.");
        };
        m_settingsPanel.BackButton.onClick = new Button.ButtonClickedEvent();
        m_settingsPanel.BackButton.onClick.AddListener(HandleBack);
    }

    void CaptureTemplatesAndClearButtonPanel()
    {
        m_templatesHost = new GameObject("_FarewellTemplates");
        m_templatesHost.SetActive(false);
        m_templatesHost.transform.SetParent(m_settingsPanel.transform, false);

        Transform toggleSrc = GetDirectChildOf(m_buttonPanel,
            m_settingsPanel.FullscreenButton != null ? m_settingsPanel.FullscreenButton.transform :
            (m_settingsPanel.SSAOButton != null ? m_settingsPanel.SSAOButton.transform :
            (m_settingsPanel.BloomButton != null ? m_settingsPanel.BloomButton.transform : null)));

        Transform sliderSrc = GetDirectChildOf(m_buttonPanel,
            m_settingsPanel.MouseSensitivityButton != null ? m_settingsPanel.MouseSensitivityButton.transform :
            (m_settingsPanel.MusicVolumeButton != null ? m_settingsPanel.MusicVolumeButton.transform :
            (m_settingsPanel.AnalogSensitivityButton != null ? m_settingsPanel.AnalogSensitivityButton.transform : null)));

        Transform cyclerSrc = GetDirectChildOf(m_buttonPanel,
            m_settingsPanel.QualityButton != null ? m_settingsPanel.QualityButton.transform :
            (m_settingsPanel.ResolutionButton != null ? m_settingsPanel.ResolutionButton.transform :
            (m_settingsPanel.ApplyGraphicsButton != null ? m_settingsPanel.ApplyGraphicsButton.transform : null)));

        if (cyclerSrc != null)
        {
            Text[] srcTexts = cyclerSrc.GetComponentsInChildren<Text>(true);
            m_cyclerLabelTextIndex = 0;
            m_cyclerValueTextIndex = -1;
            if (srcTexts.Length >= 2)
            {
                if (m_settingsPanel.QualityLabel != null)
                {
                    for (int i = 0; i < srcTexts.Length; i++)
                    {
                        if (srcTexts[i] == m_settingsPanel.QualityLabel)
                        {
                            m_cyclerValueTextIndex = i;
                            break;
                        }
                    }
                }
                if (m_cyclerValueTextIndex < 0) m_cyclerValueTextIndex = 1;
                m_cyclerLabelTextIndex = (m_cyclerValueTextIndex == 0) ? 1 : 0;
            }
        }

        m_toggleTpl = CloneCleanTemplate(toggleSrc != null ? toggleSrc.gameObject : (cyclerSrc != null ? cyclerSrc.gameObject : null), "Tpl_Toggle");
        m_sliderTpl = CloneCleanTemplate(sliderSrc != null ? sliderSrc.gameObject : (cyclerSrc != null ? cyclerSrc.gameObject : null), "Tpl_Slider");
        m_cyclerTpl = CloneCleanTemplate(cyclerSrc != null ? cyclerSrc.gameObject : (toggleSrc != null ? toggleSrc.gameObject : null), "Tpl_Cycler");

        int childCount = m_buttonPanel.childCount;
        List<GameObject> toDestroy = new List<GameObject>(childCount);
        for (int i = 0; i < childCount; i++)
        {
            Transform ch = m_buttonPanel.GetChild(i);
            if (ch != null) toDestroy.Add(ch.gameObject);
        }
        for (int i = 0; i < toDestroy.Count; i++)
        {
            toDestroy[i].SetActive(false);
            toDestroy[i].transform.SetParent(m_templatesHost.transform, false);
            UnityEngine.Object.Destroy(toDestroy[i]);
        }
    }

    GameObject CloneCleanTemplate(GameObject src, string name)
    {
        if (src == null) return null;
        GameObject tpl = (GameObject)UnityEngine.Object.Instantiate(src);
        tpl.name = name;
        tpl.transform.SetParent(m_templatesHost.transform, false);
        tpl.transform.localScale = src.transform.localScale;
        NativeGraphicsMenu.StripLocalizeAndDesc(tpl);

        ShellUIButton[] btns = tpl.GetComponentsInChildren<ShellUIButton>(true);
        for (int i = 0; i < btns.Length; i++)
        {
            NativeGraphicsMenu.ClearButtonDelegates(btns[i]);
            btns[i].onClick = new Button.ButtonClickedEvent();
        }
        Toggle[] toggles = tpl.GetComponentsInChildren<Toggle>(true);
        for (int i = 0; i < toggles.Length; i++)
        {
            toggles[i].onValueChanged = new Toggle.ToggleEvent();
        }
        Scrollbar[] scrolls = tpl.GetComponentsInChildren<Scrollbar>(true);
        for (int i = 0; i < scrolls.Length; i++)
        {
            scrolls[i].onValueChanged = new Scrollbar.ScrollEvent();
        }
        return tpl;
    }

    void ConfigureTwoColumnGrid()
    {
        GridLayoutGroup grid = m_buttonPanel.GetComponent<GridLayoutGroup>();
        if (grid == null) return;
        grid.startAxis = GridLayoutGroup.Axis.Horizontal;
        grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        grid.constraintCount = 2;
        if (grid.cellSize.x < 100f || grid.cellSize.y < 30f)
            grid.cellSize = new Vector2(550f, 60f);
    }

    void CreateCategoryTabBar()
    {
        if (m_buttonPanel == null || m_buttonPanel.parent == null || m_cyclerTpl == null) return;

        RectTransform bpRt = m_buttonPanel.GetComponent<RectTransform>();
        GridLayoutGroup grid = m_buttonPanel.GetComponent<GridLayoutGroup>();

        GameObject tabBarGo = new GameObject("Farewell_TabBar", typeof(RectTransform));
        tabBarGo.transform.SetParent(m_buttonPanel.parent, false);
        tabBarGo.transform.SetSiblingIndex(m_buttonPanel.GetSiblingIndex());
        RectTransform tabRt = tabBarGo.GetComponent<RectTransform>();

        const float tabH = 52f;
        const float gap = 14f;
        if (bpRt != null)
        {
            if (Mathf.Abs(bpRt.anchorMax.y - bpRt.anchorMin.y) > 0.001f)
            {
                tabRt.anchorMin = new Vector2(bpRt.anchorMin.x, bpRt.anchorMax.y);
                tabRt.anchorMax = new Vector2(bpRt.anchorMax.x, bpRt.anchorMax.y);
                tabRt.pivot = new Vector2(0.5f, 1f);
                tabRt.offsetMin = new Vector2(bpRt.offsetMin.x, bpRt.offsetMax.y - tabH);
                tabRt.offsetMax = new Vector2(bpRt.offsetMax.x, bpRt.offsetMax.y);
                bpRt.offsetMax = new Vector2(bpRt.offsetMax.x, bpRt.offsetMax.y - (tabH + gap));
            }
            else
            {
                float origTop = bpRt.anchoredPosition.y + bpRt.sizeDelta.y * (1f - bpRt.pivot.y);
                float tabW = bpRt.sizeDelta.x;
                if (grid != null)
                {
                    float minW = grid.cellSize.x * 2f + grid.spacing.x + grid.padding.left + grid.padding.right;
                    if (tabW < minW) tabW = minW;
                }
                tabRt.anchorMin = bpRt.anchorMin;
                tabRt.anchorMax = bpRt.anchorMax;
                tabRt.pivot = new Vector2(bpRt.pivot.x, 1f);
                tabRt.sizeDelta = new Vector2(tabW, tabH);
                tabRt.anchoredPosition = new Vector2(bpRt.anchoredPosition.x, origTop);

                float shift = tabH + gap;
                bpRt.sizeDelta = new Vector2(bpRt.sizeDelta.x, Mathf.Max(300f, bpRt.sizeDelta.y - shift));
                bpRt.anchoredPosition = new Vector2(bpRt.anchoredPosition.x, bpRt.anchoredPosition.y - shift * bpRt.pivot.y);
            }
        }

        HorizontalLayoutGroup hlg = tabBarGo.AddComponent<HorizontalLayoutGroup>();
        hlg.spacing = 12f;
        hlg.childAlignment = TextAnchor.MiddleCenter;
        hlg.childForceExpandWidth = true;
        hlg.childForceExpandHeight = true;

        for (int i = 0; i < CategoryNames.Length; i++)
        {
            GameObject tabGo = (GameObject)UnityEngine.Object.Instantiate(m_cyclerTpl);
            tabGo.name = "Farewell_Tab_" + i;
            tabGo.transform.SetParent(tabBarGo.transform, false);
            tabGo.transform.localScale = Vector3.one;
            tabGo.SetActive(true);
            NativeGraphicsMenu.StripLocalizeAndDesc(tabGo);

            LayoutElement le = tabGo.GetComponent<LayoutElement>();
            if (le == null) le = tabGo.AddComponent<LayoutElement>();
            le.preferredHeight = tabH;
            le.minHeight = tabH;
            le.flexibleWidth = 1f;

            Text[] texts = tabGo.GetComponentsInChildren<Text>(true);
            Text label = null;
            for (int t = 0; t < texts.Length; t++)
            {
                if (texts[t] == null) continue;
                if (label == null)
                {
                    label = texts[t];
                    label.alignment = TextAnchor.MiddleCenter;
                }
                else
                {
                    texts[t].text = "";
                    texts[t].gameObject.SetActive(false);
                }
            }
            m_tabLabels[i] = label;

            ShellUIButton btn = tabGo.GetComponentInChildren<ShellUIButton>(true);
            m_tabButtons[i] = btn;
            if (btn != null)
            {
                int capturedCat = i;
                NativeGraphicsMenu.ClearButtonDelegates(btn);
                btn.interactable = true;
                btn.event_OnButtonSelected += delegate
                {
                    SetTooltip("Categoria " + (capturedCat + 1) + "/4: " + CategoryNames[capturedCat] + "  •  Clique ou pressione Q / E para alternar abas.");
                };
                btn.onClick = new Button.ButtonClickedEvent();
                btn.onClick.AddListener(delegate
                {
                    SwitchCategory(capturedCat, false);
                });
            }
        }
        UpdateTabVisuals();
    }

    void UpdateTabVisuals()
    {
        for (int i = 0; i < CategoryNames.Length; i++)
        {
            Text lbl = m_tabLabels[i];
            if (lbl == null) continue;
            bool active = (i == m_category);
            lbl.text = active ? ("▸ " + CategoryNames[i] + " ◂") : CategoryNames[i];
            lbl.color = active ? ActiveTabTextColor : InactiveTabTextColor;
        }
    }

    void SwitchCategory(int newCategory, bool focusFirstRow)
    {
        if (m_configDirty)
        {
            m_configDirty = false;
            SaveConfigNow();
        }
        m_category = ((newCategory % CategoryNames.Length) + CategoryNames.Length) % CategoryNames.Length;
        UpdateTabVisuals();
        RebuildCategoryRows(focusFirstRow);
    }

    void RebuildCategoryRows(bool focusFirstRow)
    {
        if (m_buttonPanel == null) return;

        for (int i = 0; i < m_bindings.Count; i++)
        {
            if (m_bindings[i] != null && m_bindings[i].Root != null)
            {
                m_bindings[i].Root.SetActive(false);
                m_bindings[i].Root.transform.SetParent(m_templatesHost != null ? m_templatesHost.transform : null, false);
                UnityEngine.Object.Destroy(m_bindings[i].Root);
            }
        }
        m_bindings.Clear();

        List<RowSpec> specs = BuildSpecsForCategory(m_category);
        for (int i = 0; i < specs.Count; i++)
        {
            RowBinding b = CreateRowFromSpec(specs[i], i);
            if (b != null) m_bindings.Add(b);
        }

        RefreshAllRowsInPlace(null);

        if (m_bindings.Count > 0 && m_bindings[0].Button != null)
        {
            m_settingsPanel.FirstSelected = m_bindings[0].Button;
            if (focusFirstRow)
            {
                ForceSelection(m_bindings[0].Button.gameObject);
                SetTooltip(m_bindings[0].Spec.Tooltip);
            }
            else if (m_tabButtons[m_category] != null)
            {
                ForceSelection(m_tabButtons[m_category].gameObject);
            }
        }
    }

    RowBinding CreateRowFromSpec(RowSpec spec, int index)
    {
        GameObject tpl = m_cyclerTpl;
        if (spec.Kind == RowKind.Toggle && m_toggleTpl != null) tpl = m_toggleTpl;
        else if (spec.Kind == RowKind.Slider && m_sliderTpl != null) tpl = m_sliderTpl;
        if (tpl == null) return null;

        GameObject go = (GameObject)UnityEngine.Object.Instantiate(tpl);
        go.name = "Farewell_GfxRow_" + m_category + "_" + index;
        go.transform.SetParent(m_buttonPanel, false);
        go.transform.localScale = Vector3.one;
        go.SetActive(true);
        NativeGraphicsMenu.StripLocalizeAndDesc(go);

        RowBinding b = new RowBinding();
        b.Spec = spec;
        b.Root = go;
        b.Button = go.GetComponentInChildren<ShellUIButton>(true);
        b.ToggleComp = go.GetComponentInChildren<Toggle>(true);
        b.ScrollbarComp = go.GetComponentInChildren<Scrollbar>(true);

        Text[] texts = go.GetComponentsInChildren<Text>(true);
        if ((spec.Kind == RowKind.Cycler || spec.Kind == RowKind.Action) &&
            m_cyclerValueTextIndex >= 0 && texts.Length >= 2 &&
            m_cyclerLabelTextIndex < texts.Length && m_cyclerValueTextIndex < texts.Length)
        {
            b.PrimaryText = texts[m_cyclerLabelTextIndex];
            b.ValueText = texts[m_cyclerValueTextIndex];
            if (spec.Kind == RowKind.Action && b.ValueText != null)
                b.ValueText.text = "";
        }
        else if (texts.Length >= 2 && spec.Kind == RowKind.Slider)
        {
            b.PrimaryText = texts[0];
            b.ValueText = texts[1];
        }
        else if (texts.Length > 0)
        {
            b.PrimaryText = texts[0];
            for (int t = 1; t < texts.Length; t++)
            {
                if (texts[t] != null) texts[t].text = "";
            }
        }

        if (b.ToggleComp != null)
        {
            Navigation nav = b.ToggleComp.navigation;
            nav.mode = Navigation.Mode.None;
            b.ToggleComp.navigation = nav;
            b.ToggleComp.interactable = true;
            b.ToggleComp.onValueChanged = new Toggle.ToggleEvent();

            RowBinding captured = b;
            b.ToggleComp.onValueChanged.AddListener(delegate(bool isOn)
            {
                if (m_suppressEvents) return;
                if (captured.Spec.SetBool != null) captured.Spec.SetBool(isOn);
                MarkConfigDirty(true);
                RefreshAllRowsInPlace(null);
                SetTooltip(captured.Spec.Tooltip);
            });
        }

        if (b.ScrollbarComp != null)
        {
            Navigation nav = b.ScrollbarComp.navigation;
            nav.mode = Navigation.Mode.None;
            b.ScrollbarComp.navigation = nav;
            b.ScrollbarComp.interactable = true;
            b.ScrollbarComp.onValueChanged = new Scrollbar.ScrollEvent();

            RowBinding captured = b;
            b.ScrollbarComp.onValueChanged.AddListener(delegate(float normVal)
            {
                if (m_suppressEvents) return;
                if (captured.Spec.SetNormalized != null) captured.Spec.SetNormalized(Mathf.Clamp01(normVal));
                MarkConfigDirty(false);
                RefreshAllRowsInPlace(captured);
                SetTooltip(captured.Spec.Tooltip);
            });
        }

        if (b.Button != null)
        {
            NativeGraphicsMenu.ClearButtonDelegates(b.Button);
            b.Button.interactable = true;
            RowBinding captured = b;
            b.Button.event_OnButtonSelected += delegate
            {
                SetTooltip(captured.Spec.Tooltip);
            };
            b.Button.onClick = new Button.ButtonClickedEvent();
            b.Button.onClick.AddListener(delegate
            {
                if (captured.Spec.Kind == RowKind.Toggle)
                {
                    if (captured.Spec.GetBool != null && captured.Spec.SetBool != null)
                        captured.Spec.SetBool(!captured.Spec.GetBool());
                    MarkConfigDirty(true);
                    RefreshAllRowsInPlace(null);
                }
                else if (captured.Spec.Kind == RowKind.Cycler)
                {
                    if (captured.Spec.OnStep != null) captured.Spec.OnStep(1);
                    else if (captured.Spec.OnActivate != null) captured.Spec.OnActivate();
                    MarkConfigDirty(true);
                    RefreshAllRowsInPlace(null);
                }
                else if (captured.Spec.Kind == RowKind.Action)
                {
                    if (captured.Spec.OnActivate != null) captured.Spec.OnActivate();
                    MarkConfigDirty(true);
                    RefreshAllRowsInPlace(null);
                }
                SetTooltip(captured.Spec.Tooltip);
            });
        }

        return b;
    }

    void RefreshAllRowsInPlace(RowBinding draggingSlider)
    {
        m_suppressEvents = true;
        try
        {
            for (int i = 0; i < m_bindings.Count; i++)
            {
                RowBinding b = m_bindings[i];
                if (b == null || b.Spec == null) continue;

                if (b.Spec.Kind == RowKind.Toggle)
                {
                    bool on = b.Spec.GetBool != null && b.Spec.GetBool();
                    if (b.ToggleComp != null)
                        b.ToggleComp.isOn = on;
                    if (b.PrimaryText != null)
                        b.PrimaryText.text = b.ToggleComp != null ? b.Spec.Label : (b.Spec.Label + ":  " + (on ? "ON" : "OFF"));
                }
                else if (b.Spec.Kind == RowKind.Slider)
                {
                    string valText = b.Spec.GetValueText != null ? b.Spec.GetValueText() : "";
                    if (b.ScrollbarComp != null && b != draggingSlider && b.Spec.GetNormalized != null)
                        b.ScrollbarComp.value = Mathf.Clamp01(b.Spec.GetNormalized());
                    if (b.ValueText != null)
                    {
                        if (b.PrimaryText != null) b.PrimaryText.text = b.Spec.Label;
                        b.ValueText.text = valText;
                    }
                    else if (b.PrimaryText != null)
                    {
                        b.PrimaryText.text = string.IsNullOrEmpty(valText) ? b.Spec.Label : (b.Spec.Label + ": " + valText);
                    }
                }
                else if (b.Spec.Kind == RowKind.Cycler)
                {
                    string valText = b.Spec.GetValueText != null ? b.Spec.GetValueText() : "";
                    if (b.ValueText != null)
                    {
                        if (b.PrimaryText != null) b.PrimaryText.text = b.Spec.Label;
                        b.ValueText.text = valText;
                    }
                    else if (b.PrimaryText != null)
                    {
                        b.PrimaryText.text = string.IsNullOrEmpty(valText) ? b.Spec.Label : (b.Spec.Label + ":  " + valText);
                    }
                }
                else
                {
                    if (b.PrimaryText != null) b.PrimaryText.text = b.Spec.Label;
                    if (b.ValueText != null) b.ValueText.text = b.Spec.GetValueText != null ? b.Spec.GetValueText() : "";
                }
            }
        }
        finally
        {
            m_suppressEvents = false;
        }
    }

    void SetTooltip(string text)
    {
        if (m_descText == null) return;
        if (m_descRoot != null && !m_descRoot.activeSelf) m_descRoot.SetActive(true);
        if (!m_descText.gameObject.activeSelf) m_descText.gameObject.SetActive(true);
        m_descText.text = text ?? "";
    }

    List<RowSpec> BuildSpecsForCategory(int cat)
    {
        List<RowSpec> list = new List<RowSpec>(8);
        Farewell fw = Farewell.ActiveInstance;
        if (fw == null)
        {
            list.Add(new RowSpec
            {
                Kind = RowKind.Action,
                Label = "MÓDULO GRÁFICO INATIVO",
                Tooltip = "[Aviso]  •  Ative 'Farewell: Shaders & Gráficos D3D11' no menu MODS."
            });
            return list;
        }

        LuzConfig cfg = fw.Config;

        if (cat == 0) // GERAL & LUZ
        {
            list.Add(new RowSpec
            {
                Kind = RowKind.Toggle,
                Label = "Shaders D3D11",
                Tooltip = "[Impacto GPU: Médio-Alto]  •  Ajuste instantâneo  •  Ativa ou desativa todo o pipeline visual Farewell D3D11.",
                GetBool = delegate { return cfg.VisualEnabled; },
                SetBool = delegate(bool v) { fw.SetVisualEnabledFromNative(v); }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Cycler,
                Label = "Preset da Engine",
                Tooltip = "[Impacto GPU: Variável]  •  Ajuste instantâneo  •  Aplica perfil rápido de LOD, distância de visão e vegetação Unity.",
                GetValueText = delegate { return EnginePresetNames[Mathf.Clamp(cfg.EnginePreset, 0, EnginePresetNames.Length - 1)]; },
                OnStep = delegate(int dir) { fw.StepEnginePreset(dir); }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Toggle,
                Label = "FPS Livre (Sem VSync)",
                Tooltip = "[Impacto GPU: Baixo]  •  Ajuste instantâneo  •  Remove a trava de VSync para maior fluidez em monitores acima de 60Hz.",
                GetBool = delegate { return cfg.DisableVSync; },
                SetBool = delegate(bool v) { cfg.DisableVSync = v; }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Toggle,
                Label = "Otimizações Lithium",
                Tooltip = "[Impacto CPU: Positivo]  •  Ajuste instantâneo  •  Reduz alocações de GC e melhora estabilidade de frame time em combate.",
                GetBool = delegate { return cfg.EnableLithiumPatches; },
                SetBool = delegate(bool v) { cfg.EnableLithiumPatches = v; }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Cycler,
                Label = "Oclusão & GI",
                Tooltip = "[Impacto GPU: Alto]  •  Ajuste instantâneo  •  Seleciona o método de oclusão de ambiente e luz indireta (SSAO, GTAO, HBAO+ ou SSGI).",
                GetValueText = delegate { return AoNames[Mathf.Clamp(cfg.AoMode, 0, AoNames.Length - 1)]; },
                OnStep = delegate(int dir)
                {
                    cfg.AoMode = (cfg.AoMode + AoNames.Length + dir) % AoNames.Length;
                    cfg.EnableAo = cfg.AoMode > 0;
                }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Cycler,
                Label = "Qualidade Sombras",
                Tooltip = "[Impacto GPU: Médio-Alto]  •  Ajuste instantâneo  •  Define a resolução do mapa de sombras CSM em tempo real.",
                GetValueText = delegate { return ShadowResNames[Mathf.Clamp(cfg.ShadowRes, 0, ShadowResNames.Length - 1)]; },
                OnStep = delegate(int dir) { cfg.ShadowRes = (cfg.ShadowRes + ShadowResNames.Length + dir) % ShadowResNames.Length; }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Cycler,
                Label = "Cascades",
                Tooltip = "[Impacto GPU: Médio]  •  Ajuste instantâneo  •  Alterna entre 2 cascades (mais leve) e 4 cascades (maior alcance e nitidez).",
                GetValueText = delegate { return cfg.ShadowCascades == 2 ? "2 Cascades" : "4 Cascades"; },
                OnStep = delegate(int dir) { cfg.ShadowCascades = cfg.ShadowCascades == 2 ? 4 : 2; }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Slider,
                Label = "Força AO / Luz",
                Tooltip = "[Impacto GPU: Nenhum]  •  Ajuste instantâneo  •  Controla a intensidade da oclusão de ambiente e contraste das sombras (0–200%).",
                StepNormalized = 0.05f,
                GetNormalized = delegate { return Mathf.Clamp01(cfg.AoIntensity / 2.0f); },
                SetNormalized = delegate(float t)
                {
                    cfg.AoIntensity = Mathf.Round(Mathf.Clamp01(t) * 20f) * 0.1f;
                },
                GetValueText = delegate { return Mathf.RoundToInt(cfg.AoIntensity * 100f) + "%"; }
            });
        }
        else if (cat == 1) // IA & TEXTURAS
        {
            list.Add(new RowSpec
            {
                Kind = RowKind.Cycler,
                Label = "Resolução Interna",
                Tooltip = "[Impacto GPU: Alto]  •  Ajuste instantâneo  •  Desenha a cena e os reflexos acima da sua tela e reduz no fim. Precisa dos shaders ligados.",
                GetValueText = delegate { return RenderScale.Names[Mathf.Clamp(cfg.RenderResolution, 0, RenderScale.Names.Length - 1)]; },
                OnStep = delegate(int dir) { cfg.RenderResolution = (cfg.RenderResolution + RenderScale.Names.Length + dir) % RenderScale.Names.Length; }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Cycler,
                Label = "Reconstrução 3D / IA",
                Tooltip = "[Impacto GPU: Médio]  •  Ajuste instantâneo  •  Seleciona o filtro de nitidez e reconstrução neural (incluindo Anime4K 2x).",
                GetValueText = delegate { return NeuralNames[Mathf.Clamp(cfg.NeuralRenderMode, 0, NeuralNames.Length - 1)]; },
                OnStep = delegate(int dir) { cfg.NeuralRenderMode = (cfg.NeuralRenderMode + NeuralNames.Length + dir) % NeuralNames.Length; }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Slider,
                Label = "Força Nitidez / IA",
                Tooltip = "[Impacto GPU: Nenhum]  •  Ajuste instantâneo  •  Controla a intensidade da reconstrução neural ou do filtro CAS (0–125%).",
                StepNormalized = 0.04f,
                GetNormalized = delegate
                {
                    float cur = cfg.NeuralRenderMode == 0 ? cfg.Sharpen : cfg.NeuralStrength;
                    return Mathf.Clamp01(cur / 1.25f);
                },
                SetNormalized = delegate(float t)
                {
                    float v = Mathf.Round(Mathf.Clamp01(t) * 25f) * 0.05f;
                    if (cfg.NeuralRenderMode == 0) cfg.Sharpen = v;
                    else cfg.NeuralStrength = v;
                },
                GetValueText = delegate
                {
                    float cur = cfg.NeuralRenderMode == 0 ? cfg.Sharpen : cfg.NeuralStrength;
                    return Mathf.RoundToInt(Mathf.Clamp(cur, 0f, 1.25f) * 100f) + "%";
                }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Cycler,
                Label = "Texturas 3D",
                Tooltip = "[Impacto VRAM: Médio-Alto]  •  Ajuste instantâneo  •  Configura filtragem anisotrópica 16x e upscale 2x de texturas em tempo real.",
                GetValueText = delegate { return TexModeNames[Mathf.Clamp(cfg.TextureUpscaleMode, 0, TexModeNames.Length - 1)]; },
                OnStep = delegate(int dir) { cfg.TextureUpscaleMode = (cfg.TextureUpscaleMode + TexModeNames.Length + dir) % TexModeNames.Length; }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Slider,
                Label = "Orçamento VRAM",
                Tooltip = "[Impacto VRAM: Controlado]  •  Ajuste instantâneo  •  Limita a memória de texturas upscale (128–512 MB) para segurança 32-bit.",
                StepNormalized = 1f / 12f,
                GetNormalized = delegate { return Mathf.Clamp01((cfg.TextureVramBudgetMB - 128f) / 384f); },
                SetNormalized = delegate(float t)
                {
                    int steps = Mathf.RoundToInt(Mathf.Clamp01(t) * 12f);
                    cfg.TextureVramBudgetMB = 128 + steps * 32;
                },
                GetValueText = delegate { return cfg.TextureVramBudgetMB + " MB"; }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Cycler,
                Label = "Tonemapping",
                Tooltip = "[Impacto GPU: Baixo]  •  Ajuste instantâneo  •  Escolhe a curva de mapeamento de cores e contraste da imagem.",
                GetValueText = delegate { return ToneNames[Mathf.Clamp(cfg.TonemapMode, 0, ToneNames.Length - 1)]; },
                OnStep = delegate(int dir) { cfg.TonemapMode = (cfg.TonemapMode + ToneNames.Length + dir) % ToneNames.Length; }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Toggle,
                Label = "Reflexos SSR / SSS",
                Tooltip = "[Impacto GPU: Alto]  •  Ajuste instantâneo  •  Ativa reflexos em superfície (SSR) e espalhamento de pele (SSS).",
                GetBool = delegate { return cfg.EnableSsr; },
                SetBool = delegate(bool v) { cfg.EnableSsr = v; cfg.EnableSss = v; }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Toggle,
                Label = "Bloom & God Rays",
                Tooltip = "[Impacto GPU: Médio]  •  Ajuste instantâneo  •  Ativa brilho suave (Bloom) e feixes de luz atmosférica (God Rays).",
                GetBool = delegate { return cfg.EnableBloom; },
                SetBool = delegate(bool v) { cfg.EnableBloom = v; cfg.EnableGodRays = v; }
            });
        }
        else if (cat == 2) // CLIMA & CAMERA
        {
            list.Add(new RowSpec
            {
                Kind = RowKind.Toggle,
                Label = "Ciclo Dia / Noite",
                Tooltip = "[Impacto GPU: Baixo]  •  Ajuste instantâneo  •  Avança o horário do sol durante a partida. Desligado, o horário fica parado.",
                GetBool = delegate { return cfg.DayNightCycle; },
                SetBool = delegate(bool v) { cfg.SetDayNightCycle(v); }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Slider,
                Label = "Horário",
                Tooltip = "[Impacto GPU: Nenhum]  •  Ajuste instantâneo  •  Define o horário do sol no mapa de 00:00 até 23:00.",
                StepNormalized = 1f / 23f,
                GetNormalized = delegate { return Mathf.Clamp01(cfg.TimeOfDay / 23f); },
                SetNormalized = delegate(float t) { cfg.SetTimeOfDay(Mathf.Round(Mathf.Clamp01(t) * 23f)); },
                GetValueText = delegate { return Mathf.Clamp(Mathf.RoundToInt(cfg.TimeOfDay), 0, 23).ToString("00") + ":00"; }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Toggle,
                Label = "Clima Auto",
                Tooltip = "[Impacto GPU: Baixo]  •  Ajuste instantâneo  •  Alterna automaticamente entre tempo limpo, chuvas e tempestade.",
                GetBool = delegate { return cfg.WeatherAuto; },
                SetBool = delegate(bool v) { cfg.WeatherAuto = v; }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Cycler,
                Label = "Clima Atual",
                Tooltip = "[Impacto GPU: Médio]  •  Ajuste instantâneo  •  Seleciona o clima manualmente (desativa o modo automático ao escolher).",
                GetValueText = delegate { return WeatherNames[Mathf.Clamp(cfg.WeatherMode, 0, WeatherNames.Length - 1)]; },
                OnStep = delegate(int dir)
                {
                    cfg.WeatherAuto = false;
                    cfg.WeatherMode = (cfg.WeatherMode + WeatherNames.Length + dir) % WeatherNames.Length;
                }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Toggle,
                Label = "Controles Engine",
                Tooltip = "[Impacto GPU: Baixo]  •  Ajuste instantâneo  •  Habilita ajustes diretos de FOV, distância de visão, LOD e vegetação.",
                GetBool = delegate { return cfg.EngineCustomEnabled; },
                SetBool = delegate(bool v) { cfg.EngineCustomEnabled = v; }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Slider,
                Label = "FOV",
                Tooltip = "[Impacto GPU: Baixo]  •  Ajuste instantâneo  •  Ajusta a abertura da câmera em jogo de 45° a 80° (padrão: 50°).",
                StepNormalized = 1f / 35f,
                GetNormalized = delegate { return Mathf.Clamp01((cfg.EngineFov - 45f) / 35f); },
                SetNormalized = delegate(float t)
                {
                    cfg.EngineCustomEnabled = true;
                    cfg.EngineFov = Mathf.Round(45f + Mathf.Clamp01(t) * 35f);
                },
                GetValueText = delegate { return Mathf.RoundToInt(Mathf.Clamp(cfg.EngineFov, 45f, 80f)) + "°"; }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Toggle,
                Label = "Camera Shake",
                Tooltip = "[Impacto GPU: Nenhum]  •  Ajuste instantâneo  •  Permite ou desativa o tremor de câmera em impactos pesados.",
                GetBool = delegate { return cfg.EngineCameraShake; },
                SetBool = delegate(bool v) { cfg.EngineCustomEnabled = true; cfg.EngineCameraShake = v; }
            });
        }
        else // PERFIS & SHADER
        {
            list.Add(new RowSpec
            {
                Kind = RowKind.Action,
                Label = "Natural Vivo",
                Tooltip = "[Impacto GPU: Médio]  •  Ajuste instantâneo  •  Carrega o perfil equilibrado com cores vivas e ótima performance.",
                OnActivate = delegate { LoadNamedProfile("Natural_Vivo.ini", "Natural Vivo"); }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Action,
                Label = "Noite & Contraste",
                Tooltip = "[Impacto GPU: Médio]  •  Ajuste instantâneo  •  Carrega o perfil noturno com iluminação dramática e contraste acentuado.",
                OnActivate = delegate { LoadNamedProfile("Noite_Contraste.ini", "Noite & Contraste"); }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Action,
                Label = "RayTracing Ultra",
                Tooltip = "[Impacto GPU: Muito Alto]  •  Ajuste instantâneo  •  Carrega o perfil máximo com SSGI, reflexos SSR e sombras no talo.",
                OnActivate = delegate { LoadNamedProfile("RayTracing_Ultra.ini", "RayTracing Ultra"); }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Action,
                Label = "Salvar Meu Perfil",
                Tooltip = "[Impacto: Nenhum]  •  Grava em disco  •  Salva a configuração atual em Farewell_Perfis/Meu_Perfil.ini.",
                OnActivate = delegate { SaveNamedProfile("Meu_Perfil.ini", "Meu Perfil"); }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Action,
                Label = "Carregar Meu Perfil",
                Tooltip = "[Impacto: Variável]  •  Ajuste instantâneo  •  Restaura seus ajustes gráficos pessoais salvos anteriormente.",
                OnActivate = delegate { LoadNamedProfile("Meu_Perfil.ini", "Meu Perfil"); }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Action,
                Label = "Recarregar Shader HLSL",
                Tooltip = "[Impacto: Breve pausa]  •  Recompila D3D11  •  Recompila Farewell.hlsl em tempo real sem reiniciar o jogo (F9).",
                OnActivate = delegate { fw.ReloadShaderFromNative(); }
            });
            list.Add(new RowSpec
            {
                Kind = RowKind.Action,
                Label = "Restaurar Gráficos Originais",
                Tooltip = "[Impacto GPU: Reduz uso]  •  Ajuste instantâneo  •  Volta todas as configurações da Engine e do Farewell ao padrão.",
                OnActivate = delegate { fw.RestoreOriginalGraphicsFromNative(); }
            });
        }

        return list;
    }

    static void LoadNamedProfile(string fileName, string label)
    {
        Farewell fw = Farewell.ActiveInstance;
        if (fw == null || string.IsNullOrEmpty(fw.ConfigPath)) return;
        string dir = Path.Combine(Path.GetDirectoryName(fw.ConfigPath), "Farewell_Perfis");
        string full = Path.Combine(dir, fileName);
        if (File.Exists(full))
        {
            fw.Config.Load(full);
            fw.ApplySkinConfig();
            fw.SaveConfigSafe();
            fw.NotifyPublic("Perfil carregado: " + label);
        }
        else
        {
            fw.NotifyPublic("Perfil não encontrado: " + label);
        }
    }

    static void SaveNamedProfile(string fileName, string label)
    {
        Farewell fw = Farewell.ActiveInstance;
        if (fw == null || string.IsNullOrEmpty(fw.ConfigPath)) return;
        string dir = Path.Combine(Path.GetDirectoryName(fw.ConfigPath), "Farewell_Perfis");
        Directory.CreateDirectory(dir);
        fw.Config.Save(Path.Combine(dir, fileName));
        fw.SaveConfigSafe();
        fw.NotifyPublic("Perfil salvo: " + label);
    }

    static Transform GetDirectChildOf(Transform parent, Transform descendant)
    {
        if (parent == null || descendant == null) return null;
        Transform cur = descendant;
        while (cur != null && cur.parent != parent)
            cur = cur.parent;
        return cur;
    }

    static Transform FindChildRecursive(Transform root, string name)
    {
        if (root == null) return null;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform ch = root.GetChild(i);
            if (string.Equals(ch.name, name, StringComparison.OrdinalIgnoreCase))
                return ch;
            Transform nested = FindChildRecursive(ch, name);
            if (nested != null) return nested;
        }
        return null;
    }

    protected override void UpdateController()
    {
        base.UpdateController();

        if (m_configDirty && Time.unscaledTime >= m_nextSaveTime)
        {
            m_configDirty = false;
            SaveConfigNow();
        }

        ApplicationManager app = ApplicationManager.Instance;
        PlayerInput pi = app != null ? app.PlayerInput : null;
        bool closePressed = (pi != null && pi.MenuClose != null && pi.MenuClose.WasPressed) || Input.GetKeyDown(KeyCode.Escape);
        if (closePressed)
        {
            if (pi != null && pi.MenuClose != null) pi.MenuClose.ClearInputState();
            HandleBack();
            return;
        }

        if (Input.GetKeyDown(KeyCode.Q))
        {
            SwitchCategory(m_category - 1, true);
            return;
        }
        if (Input.GetKeyDown(KeyCode.E))
        {
            SwitchCategory(m_category + 1, true);
            return;
        }

        int stepDir = 0;
        if (Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.A)) stepDir = -1;
        else if (Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.D)) stepDir = 1;
        else if (pi != null && Time.unscaledTime >= m_nextAxisRepeat)
        {
            if (pi.AnalogCameraLeft != null && pi.AnalogCameraLeft.IsPressed) { stepDir = -1; m_nextAxisRepeat = Time.unscaledTime + 0.18f; }
            else if (pi.AnalogCameraRight != null && pi.AnalogCameraRight.IsPressed) { stepDir = 1; m_nextAxisRepeat = Time.unscaledTime + 0.18f; }
        }

        if (stepDir != 0 && EventSystem.current != null && EventSystem.current.currentSelectedGameObject != null)
        {
            GameObject sel = EventSystem.current.currentSelectedGameObject;
            for (int i = 0; i < m_bindings.Count; i++)
            {
                RowBinding b = m_bindings[i];
                if (b == null || b.Button == null) continue;
                if (b.Button.gameObject != sel && b.Root != sel) continue;

                if (b.Spec.Kind == RowKind.Cycler && b.Spec.OnStep != null)
                {
                    b.Spec.OnStep(stepDir);
                    MarkConfigDirty(true);
                    RefreshAllRowsInPlace(null);
                    SetTooltip(b.Spec.Tooltip);
                }
                else if (b.Spec.Kind == RowKind.Slider && b.Spec.GetNormalized != null && b.Spec.SetNormalized != null)
                {
                    float step = b.Spec.StepNormalized > 0.001f ? b.Spec.StepNormalized : 0.05f;
                    float nextVal = Mathf.Clamp01(b.Spec.GetNormalized() + stepDir * step);
                    b.Spec.SetNormalized(nextVal);
                    MarkConfigDirty(false);
                    RefreshAllRowsInPlace(null);
                    SetTooltip(b.Spec.Tooltip);
                }
                else if (b.Spec.Kind == RowKind.Toggle && b.Spec.GetBool != null && b.Spec.SetBool != null)
                {
                    b.Spec.SetBool(!b.Spec.GetBool());
                    MarkConfigDirty(true);
                    RefreshAllRowsInPlace(null);
                    SetTooltip(b.Spec.Tooltip);
                }
                break;
            }
        }
    }
}
