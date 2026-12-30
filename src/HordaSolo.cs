using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

// Horda sem servidor: abre os mapas de Horda e Horda Infinita do proprio jogo pelo mesmo
// caminho do "Unico Jogador" (sala offline), com escolha de mapa e de onda inicial.
public static class HordaSolo
{
    const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const string ButtonName = "Farewell_HordaSoloBtn";

    public static readonly int[] StartWaves = { 1, 5, 10, 15, 20, 25, 30, 40, 50 };
    public static int StartWaveIndex;

    static readonly MethodInfo s_miChangeState = typeof(ApplicationManager).GetMethod("ChangeLocalState", Inst, null, new Type[] { typeof(GameState) }, null);
    static readonly MethodInfo s_miTitle = typeof(ApplicationManager).GetMethod("TitleScreen_OnAction", Inst, null, Type.EmptyTypes, null);
    static readonly FieldInfo s_fiDefStart = typeof(GameChallengeHordeWaveDefense).GetField("m_startingWave", Inst);
    static readonly FieldInfo s_fiDefCur = typeof(GameChallengeHordeWaveDefense).GetField("m_currentWave", Inst);
    static readonly FieldInfo s_fiDefAction = typeof(GameChallengeHordeWaveDefense).GetField("m_hordeWaveDefenseChallengeAction", Inst);
    static readonly FieldInfo s_fiEndStart = typeof(GameChallengeEndlessHorde).GetField("m_startingWave", Inst);
    static readonly FieldInfo s_fiEndCur = typeof(GameChallengeEndlessHorde).GetField("m_currentWave", Inst);
    static readonly FieldInfo s_fiEndTotal = typeof(GameChallengeEndlessHorde).GetField("m_totalWavesInOnslaught", Inst);
    static readonly FieldInfo s_fiEndOnslaught = typeof(GameChallengeEndlessHorde).GetField("m_onslaughtNumber", Inst);
    static readonly FieldInfo s_fiEndSkip = typeof(GameChallengeEndlessHorde).GetField("m_skipWave", Inst);

    static bool s_applied;
    static CampaignDefinition s_pickedCampaign;
    static int s_pendingWave;
    static object s_waveLoop;
    static float s_nextButtonCheck;

    static GameChallenge s_skipChallenge;
    static int s_skipTarget;
    static float s_skipUntil, s_skipNext;

    public static void Apply(Harmony harmony)
    {
        if (s_applied || harmony == null) return;
        s_applied = true;
        Patch(harmony, typeof(CampaignDefinitionDatabase), "GetFirstCampaignInStyle", null, "PostfixCampaign");
        Patch(harmony, typeof(GameChallengeHordeWaveDefense), "StartChallenge", "PrefixDefenseStart", "PostfixDefenseStart");
        Patch(harmony, typeof(GameChallengeEndlessHorde), "StartChallenge", "PrefixEndlessStart", null);
        PatchWaveLoop(harmony, typeof(GameChallengeHordeWaveDefense));
        PatchWaveLoop(harmony, typeof(GameChallengeEndlessHorde));
    }

    // O Mono embute a funcao que cria o laco em quem chama, entao o gancho fica no passo dele.
    static void PatchWaveLoop(Harmony harmony, Type owner)
    {
        foreach (Type t in owner.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
            if (t.Name.StartsWith("<WaitForWaves_Coroutine>"))
                Patch(harmony, t, "MoveNext", "PrefixWaveLoop", null);
    }

    static void Patch(Harmony harmony, Type type, string method, string prefix, string postfix)
    {
        MethodInfo target = type.GetMethod(method, Inst | BindingFlags.DeclaredOnly);
        if (target == null)
        {
            Debug.LogWarning("[Farewell/Horda] " + type.Name + "." + method + " nao encontrado.");
            return;
        }
        try
        {
            harmony.Patch(target,
                prefix != null ? new HarmonyMethod(typeof(HordaSolo), prefix) : null,
                postfix != null ? new HarmonyMethod(typeof(HordaSolo), postfix) : null, null, null, null);
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/Horda] Falha em " + type.Name + "." + method + ": " + ex.Message);
        }
    }

    // ---- Entrada na partida ----

    public static void Open()
    {
        OpenStyle(CampaignDefinition.CampaignStyle.None);
    }

    // None = escolha do modo e da onda; Survival ou EndlessHorde = lista de mapas.
    public static void OpenStyle(CampaignDefinition.CampaignStyle style)
    {
        ApplicationManager app = ApplicationManager.Instance;
        if (app == null || s_miChangeState == null) return;
        s_miChangeState.Invoke(app, new object[]
        {
            style == CampaignDefinition.CampaignStyle.None ? new GameState_HordaSolo(style) : new GameState_HordaSoloMapas(style)
        });
    }

    internal static void ChangeState(GameState state)
    {
        ApplicationManager app = ApplicationManager.Instance;
        if (app != null && s_miChangeState != null) s_miChangeState.Invoke(app, new object[] { state });
    }

    public static void BackToMainMenu()
    {
        ApplicationManager app = ApplicationManager.Instance;
        if (app == null || s_miTitle == null) return;
        s_pickedCampaign = null;
        s_pendingWave = 0;
        s_miTitle.Invoke(app, null);
    }

    public static void StartMatch(CampaignDefinition campaign, LevelDefinition level)
    {
        ApplicationManager app = ApplicationManager.Instance;
        if (app == null || campaign == null || level == null || s_miChangeState == null) return;
        Missoes.Arm(-1);
        s_pickedCampaign = campaign;
        s_pendingWave = StartWaves[StartWaveIndex];
        Debug.Log("[Farewell/Horda] " + campaign.Style + " " + level.SceneName + ", onda " + s_pendingWave);
        s_miChangeState.Invoke(app, new object[]
        {
            new GameState_CreateMatch(true, campaign.Style, level, ConnectionManager.RoomPrivacy.Private, BackToMainMenu)
        });
    }

    public static List<KeyValuePair<CampaignDefinition, LevelDefinition>> GetMaps()
    {
        List<KeyValuePair<CampaignDefinition, LevelDefinition>> maps = new List<KeyValuePair<CampaignDefinition, LevelDefinition>>();
        GameplayDatabase db = GameBridge.GameplayDatabase;
        if (db == null || db.CampaignDefinitionDatabase == null) return maps;
        AddMaps(maps, db.CampaignDefinitionDatabase.OrderedSurvivalCampaigns);
        AddMaps(maps, db.CampaignDefinitionDatabase.OrderedEndlessHordeCampaigns);
        return maps;
    }

    static void AddMaps(List<KeyValuePair<CampaignDefinition, LevelDefinition>> maps, CampaignDefinition[] campaigns)
    {
        if (campaigns == null) return;
        for (int c = 0; c < campaigns.Length; c++)
        {
            if (campaigns[c] == null || campaigns[c].Levels == null) continue;
            for (int l = 0; l < campaigns[c].Levels.Length; l++)
                if (campaigns[c].Levels[l] != null)
                    maps.Add(new KeyValuePair<CampaignDefinition, LevelDefinition>(campaigns[c], campaigns[c].Levels[l]));
        }
    }

    // O jogo sempre pega a primeira campanha do estilo; aqui vale a que foi escolhida na tela.
    static void PostfixCampaign(CampaignDefinition.CampaignStyle __0, ref CampaignDefinition __result)
    {
        if (s_pickedCampaign == null || s_pickedCampaign.Style != __0) return;
        __result = s_pickedCampaign;
        s_pickedCampaign = null;
    }

    static int TakePendingWave()
    {
        int wave = PhotonNetwork.offlineMode ? s_pendingWave : 0;
        s_pendingWave = 0;
        return wave;
    }

    static void PrefixDefenseStart(GameChallengeHordeWaveDefense __instance, ref int __state)
    {
        __state = 0;
        int wave = TakePendingWave();
        HordeWaveDefinition[] waves = DefenseWaves(__instance);
        if (wave <= 1 || waves == null || waves.Length == 0) return;
        __state = Mathf.Clamp(wave - 1, 0, waves.Length - 1);
        s_fiDefStart.SetValue(__instance, __state);
        s_fiDefCur.SetValue(__instance, __state);
    }

    // Comecar no meio pula o que as ondas anteriores ligariam: deixa os pontos de defesa como estariam.
    static void PostfixDefenseStart(GameChallengeHordeWaveDefense __instance, int __state)
    {
        HordeWaveDefinition[] waves = DefenseWaves(__instance);
        if (__state <= 0 || waves == null) return;
        List<ActivatableProp> on = new List<ActivatableProp>();
        for (int i = 0; i < __state && i < waves.Length; i++)
        {
            if (waves[i] == null) continue;
            if (waves[i].DefensePointsToActivateAtStart != null)
                foreach (ActivatableProp p in waves[i].DefensePointsToActivateAtStart)
                    if (p != null && !on.Contains(p)) on.Add(p);
            if (waves[i].DefensePointsToDeactivateAtEnd != null)
                foreach (ActivatableProp p in waves[i].DefensePointsToDeactivateAtEnd)
                    on.Remove(p);
        }
        for (int i = 0; i < on.Count; i++) on[i].SetActiveState(true);
    }

    static void PrefixEndlessStart(GameChallengeEndlessHorde __instance)
    {
        int wave = TakePendingWave();
        int total = EndlessTotal(__instance);
        if (wave <= 1 || total <= 0) return;
        s_fiEndStart.SetValue(__instance, (wave - 1) % total);
        s_fiEndCur.SetValue(__instance, (wave - 1) % total);
        s_fiEndOnslaught.SetValue(__instance, (wave - 1) / total);
    }

    static void PrefixWaveLoop(object __instance)
    {
        s_waveLoop = __instance;
    }

    static HordeWaveDefinition[] DefenseWaves(GameChallengeHordeWaveDefense ch)
    {
        HordeWaveDefenseChallengeAction action = s_fiDefAction != null ? s_fiDefAction.GetValue(ch) as HordeWaveDefenseChallengeAction : null;
        return action != null ? action.Waves : null;
    }

    static int EndlessTotal(GameChallengeEndlessHorde ch)
    {
        return s_fiEndTotal != null ? (int)s_fiEndTotal.GetValue(ch) : 0;
    }

    // ---- Pular onda no meio da partida ----

    // A onda atual vive numa variavel local do laco do jogo; m_currentWave e so uma copia dela.
    static FieldInfo LoopWaveField(GameChallenge ch)
    {
        if (s_waveLoop == null) return null;
        FieldInfo owner = null, wave = null;
        foreach (FieldInfo f in s_waveLoop.GetType().GetFields(Inst))
        {
            if (f.Name == "<>f__this") owner = f;
            else if (f.FieldType == typeof(int) && f.Name.StartsWith("<currentWave>")) wave = f;
        }
        return owner != null && wave != null && ReferenceEquals(owner.GetValue(s_waveLoop), ch) ? wave : null;
    }

    public static bool JumpTo(GameChallenge ch, int targetWave, out string msg)
    {
        msg = "Entre numa partida de horda para mudar a onda.";
        GameChallengeEndlessHorde endless = ch as GameChallengeEndlessHorde;
        GameChallengeHordeWaveDefense defense = ch as GameChallengeHordeWaveDefense;
        int wave = Mathf.Max(1, targetWave);
        int index;
        FieldInfo loop = LoopWaveField(ch);
        if (endless != null)
        {
            int total = EndlessTotal(endless);
            if (total <= 0) return false;
            index = (wave - 1) % total;
            if (loop == null) return Schedule(wave, out msg);
            s_fiEndStart.SetValue(endless, index);
            s_fiEndOnslaught.SetValue(endless, (wave - 1) / total);
            s_fiEndSkip.SetValue(endless, true);
        }
        else if (defense != null)
        {
            HordeWaveDefinition[] waves = DefenseWaves(defense);
            if (waves == null || waves.Length == 0) return false;
            wave = Mathf.Min(wave, waves.Length);
            index = wave - 1;
            if (loop == null) return Schedule(wave, out msg);
            s_fiDefStart.SetValue(defense, index);
            PostfixDefenseStart(defense, index);
        }
        else return false;

        loop.SetValue(s_waveLoop, index - 1);
        s_skipChallenge = ch;
        s_skipTarget = index;
        s_skipUntil = Time.time + 90f;
        s_skipNext = 0f;
        msg = "Indo para a onda " + wave + "...";
        return true;
    }

    // A contagem ainda nem comecou (o jogo espera o painel fechar): a partida ja nasce na onda pedida.
    static bool Schedule(int wave, out string msg)
    {
        s_pendingWave = wave;
        msg = "A partida vai começar na onda " + wave + ".";
        return true;
    }

    // A onda so acaba quando o ultimo grupo nasce e morre, entao limpa o mapa ate virar.
    static void TickSkip()
    {
        if (s_skipChallenge == null || Time.time < s_skipNext) return;
        s_skipNext = Time.time + 0.5f;
        GameManager gm = GameBridge.GameManager;
        GameChallenge now = gm != null && gm.Mode != null ? gm.Mode.GameChallenge : null;
        FieldInfo loop = LoopWaveField(s_skipChallenge);
        if (!ReferenceEquals(now, s_skipChallenge) || Time.time > s_skipUntil
            || loop == null || (int)loop.GetValue(s_waveLoop) >= s_skipTarget)
        {
            s_skipChallenge = null;
            return;
        }
        gm.KillAllEnemies();
    }

    // ---- Botao no menu principal ----

    static MainMenuPanel s_cachedMainMenu;

    internal static MainMenuPanel GetMainMenuPanel()
    {
        if (s_cachedMainMenu == null) s_cachedMainMenu = UnityEngine.Object.FindObjectOfType<MainMenuPanel>();
        return s_cachedMainMenu;
    }

    public static void Tick(bool enabled)
    {
        TickSkip();
        if (Time.unscaledTime < s_nextButtonCheck) return;
        s_nextButtonCheck = Time.unscaledTime + 0.25f;
        ApplicationManager app = ApplicationManager.Instance;
        if (app == null || !(app.State is GameState_MainMenu)) return;
        MainMenuPanel panel = GetMainMenuPanel();
        if (panel == null || !EnsureMenuButton(panel, ButtonName, "HORDA SOLO", enabled, Open)) return;
        Debug.Log("[Farewell/Horda] Botao no menu principal. Mapas: " + GetMaps().Count);
    }

    // Devolve true so quando acabou de criar o botao.
    internal static bool EnsureMenuButton(MainMenuPanel panel, string name, string label, bool enabled, UnityAction onClick)
    {
        if (panel.PlayOfflineButton == null) return false;
        Transform parent = panel.PlayOfflineButton.transform.parent;
        Transform existing = parent != null ? parent.Find(name) : null;
        if (existing != null)
        {
            if (existing.gameObject.activeSelf != enabled) existing.gameObject.SetActive(enabled);
            FitMenu(panel, parent as RectTransform);
            return false;
        }
        if (parent == null || !enabled) return false;

        GameObject clone = (GameObject)UnityEngine.Object.Instantiate(panel.PlayOfflineButton.gameObject);
        clone.name = name;
        clone.transform.SetParent(parent, false);
        clone.transform.localScale = panel.PlayOfflineButton.transform.localScale;
        clone.transform.SetSiblingIndex(panel.PlayOfflineButton.transform.GetSiblingIndex() + 1);
        SetLabel(clone, label);
        Button btn = clone.GetComponent<Button>();
        btn.onClick = new Button.ButtonClickedEvent();
        btn.onClick.AddListener(onClick);
        clone.SetActive(true);
        return true;
    }

    // Com HORDA SOLO e MODS a lista passa do fim da tela: encolhe a partir do topo ate SAIR caber.
    static void FitMenu(MainMenuPanel panel, RectTransform list)
    {
        if (list == null || panel.ExitButton == null) return;
        RectTransform exit = panel.ExitButton.transform as RectTransform;
        RectTransform top = panel.PlayOnlineButton != null ? panel.PlayOnlineButton.transform as RectTransform : null;
        RectTransform screen = UIManager.Instance.GetCanvas().transform as RectTransform;
        if (exit == null || top == null || screen == null || exit.parent != list) return;
        Vector3[] c = new Vector3[4];
        screen.GetWorldCorners(c);
        float limit = c[0].y + (c[1].y - c[0].y) * 0.03f;
        exit.GetWorldCorners(c);
        float bottom = c[0].y;
        top.GetWorldCorners(c);
        Vector3 anchor = c[1];
        if (bottom >= limit || anchor.y <= limit) return;
        list.localScale *= (anchor.y - limit) / (anchor.y - bottom);
        top.GetWorldCorners(c);
        list.position += anchor - c[1];
    }

    internal static void SetLabel(GameObject root, string text)
    {
        foreach (Component c in root.GetComponentsInChildren<Component>(true))
        {
            if (c == null || c.GetType().Name != "Localize") continue;
            ((Behaviour)c).enabled = false;
            UnityEngine.Object.Destroy(c);
        }
        foreach (Text t in root.GetComponentsInChildren<Text>(true)) t.text = text;
    }
}

public class GameState_HordaSolo : GameState_OfflineShellUI
{
    readonly CampaignDefinition.CampaignStyle style;

    public GameState_HordaSolo(CampaignDefinition.CampaignStyle s)
    {
        style = s;
    }

    protected override PanelController CreatePanelController()
    {
        UIManager ui = UIManager.Instance;
        return new HordaSoloPanel(ui.CreatePanel<GenericSelectionPanel>(ui.PanelPrefabs.GenericSelectionPanel), style);
    }
}

// O jogo ignora a troca para um estado do mesmo tipo, por isso a lista de mapas tem o seu.
public sealed class GameState_HordaSoloMapas : GameState_HordaSolo
{
    public GameState_HordaSoloMapas(CampaignDefinition.CampaignStyle s) : base(s) { }
}

public sealed class HordaSoloPanel : PanelController
{
    readonly GenericSelectionPanel panel;
    readonly CampaignDefinition.CampaignStyle style;
    readonly HashSet<GameObject> mapButtons = new HashSet<GameObject>();
    ChapterInfoWidget info;
    GenericSelectionItem waveItem;

    public HordaSoloPanel(GenericSelectionPanel p, CampaignDefinition.CampaignStyle s) : base(p)
    {
        panel = p;
        style = s;
    }

    public override void Initialize()
    {
        base.Initialize();
        bool modes = style == CampaignDefinition.CampaignStyle.None;
        bool endless = style == CampaignDefinition.CampaignStyle.EndlessHorde;
        SetTitle(panel.TitlePrefaceLocalization, panel.TitlePrefaceLabel, modes ? "ESCOLHA O MODO" : "ESCOLHA O MAPA");
        SetTitle(panel.TitleLocalization, panel.TitleLabel, endless ? "HORDA INFINITA SOLO" : "HORDA SOLO");
        if (modes) AddModes(); else AddMaps();
        panel.BackButton.onClick.AddListener(Back);
    }

    void AddModes()
    {
        AddItem("HORDA", "ModeSelection_HordeDescription",
            delegate { HordaSolo.OpenStyle(CampaignDefinition.CampaignStyle.Survival); });
        AddItem("HORDA INFINITA", "ModeSelection_EndlessHordeDescription",
            delegate { HordaSolo.OpenStyle(CampaignDefinition.CampaignStyle.EndlessHorde); });
        waveItem = AddItem("", "", delegate
        {
            HordaSolo.StartWaveIndex = (HordaSolo.StartWaveIndex + 1) % HordaSolo.StartWaves.Length;
            RefreshWave();
        });
        RefreshWave();
    }

    void AddMaps()
    {
        UIManager ui = UIManager.Instance;
        info = ui.CreateWidget<ChapterInfoWidget>(ui.PanelPrefabs.ChapterInfo, panel.transform);
        info.ChapterName.gameObject.SetActive(false);
        info.gameObject.SetActive(false);
        foreach (KeyValuePair<CampaignDefinition, LevelDefinition> map in HordaSolo.GetMaps())
        {
            CampaignDefinition campaign = map.Key;
            LevelDefinition level = map.Value;
            if (campaign.Style != style) continue;
            string name = I2.Loc.LocalizationManager.GetTermTranslation(level.PrettySceneNameLocalizationKey);
            if (string.IsNullOrEmpty(name)) name = level.PrettySceneName;
            GenericSelectionItem item = AddItem(name.ToUpper(), style == CampaignDefinition.CampaignStyle.EndlessHorde
                ? "ModeSelection_EndlessHordeDescription" : "ModeSelection_HordeDescription",
                delegate { HordaSolo.StartMatch(campaign, level); });
            if (item == null) break;
            item.Button.event_OnButtonSelected += delegate { info.ChapterPreview.sprite = level.LoadingImage; };
            mapButtons.Add(item.Button.gameObject);
        }
    }

    protected override void UpdateController()
    {
        base.UpdateController();
        if (info != null)
        {
            UnityEngine.EventSystems.EventSystem es = UnityEngine.EventSystems.EventSystem.current;
            GameObject selected = es != null ? es.currentSelectedGameObject : null;
            info.gameObject.SetActive(selected != null && mapButtons.Contains(selected));
        }
        PlayerInput input = ApplicationManager.Instance.PlayerInput;
        if (input != null && input.MenuClose.WasPressed)
        {
            input.MenuClose.ClearInputState();
            Back();
        }
    }

    void Back()
    {
        if (style == CampaignDefinition.CampaignStyle.None) HordaSolo.BackToMainMenu();
        else HordaSolo.Open();
    }

    GenericSelectionItem AddItem(string text, string descriptionKey, UnityAction onClick)
    {
        GenericSelectionItem item = panel.AllocateGenericSelectionItem();
        if (item == null) return null;
        if (item.Checkbox != null) item.Checkbox.SetActive(false);
        HordaSolo.SetLabel(item.gameObject, text);
        item.Button.SetDescriptionLocalizationKey(descriptionKey);
        item.Button.onClick.AddListener(onClick);
        return item;
    }

    void RefreshWave()
    {
        if (waveItem != null)
            HordaSolo.SetLabel(waveItem.gameObject, "ONDA INICIAL: " + HordaSolo.StartWaves[HordaSolo.StartWaveIndex]);
    }

    internal static void SetTitle(Behaviour localize, Text label, string text)
    {
        if (localize != null) localize.enabled = false;
        if (label != null) label.text = text;
    }
}
