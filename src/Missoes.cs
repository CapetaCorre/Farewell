using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

// Missoes proprias do Farewell nos mapas de horda do jogo: o desafio nativo fica de fora e as ondas
// daqui nascem em volta do jogador. Quem manda e o jogador 1; a copia 2 so recebe neve, fantasmas e texto.
public static class Missoes
{
    const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const string ButtonName = "Farewell_MissoesBtn";
    const int MaxFalls = 3, MaxAlive = 14;

    public sealed class Missao
    {
        public string Name, Scene, Text;
        public bool Snow, Ghosts;
        public float Seconds; // 0 = sem limite
        public int[][] Waves; // pares: indice do Grimm, quantidade
    }

    // Indices de GrimmLab.Definition: 0 Creep, 1 Creep Alpha, 2 Creep mutante, 3 Deathstalker pequeno,
    // 4 Beowolf, 5 Beowolf Alpha, 6 Beowolf mutante, 7 Boarbatusk, 8 Ursa, 9 Ursa Major.
    public static readonly Missao[] All =
    {
        new Missao { Name = "TRAILER VERMELHO", Scene = "Emerald_Forest_Endless_Horde", Snow = true,
            Text = "Neve na floresta e uma alcateia inteira de Beowolves. Aguente as cinco ondas.",
            Waves = new int[][] { new int[] { 4, 5 }, new int[] { 4, 8 }, new int[] { 4, 9, 5, 1 }, new int[] { 4, 11, 5, 2 }, new int[] { 4, 10, 5, 4 } } },
        new Missao { Name = "LIMPEZA NA FLORESTA", Scene = "Emerald_Forest_Horde_01",
            Text = "Os Grimm tomaram a Floresta Esmeralda. Limpe tudo, dos Creeps até a Ursa Major.",
            Waves = new int[][] { new int[] { 0, 8 }, new int[] { 0, 5, 7, 3 }, new int[] { 4, 5, 7, 3 }, new int[] { 4, 5, 8, 2 }, new int[] { 5, 2, 8, 2, 9, 1 } } },
        new Missao { Name = "CAÇA A FANTASMAS", Scene = "Mountain_Glenn_Endless_Horde", Ghosts = true, Seconds = 300f,
            Text = "Grimm invisíveis em Mountain Glenn. Eles só aparecem de perto ou quando apanham. Você tem 5 minutos.",
            Waves = new int[][] { new int[] { 0, 4 }, new int[] { 4, 4 }, new int[] { 4, 3, 1, 3 }, new int[] { 5, 2, 4, 4 } } },
        new Missao { Name = "BEOWOLVES MUTANTES", Scene = "Mountain_Glenn_Horde_01",
            Text = "Uma matilha mutante saiu do laboratório e chegou a Mountain Glenn. Acabe com ela.",
            Waves = new int[][] { new int[] { 6, 2 }, new int[] { 6, 3 }, new int[] { 6, 4 }, new int[] { 6, 3, 2, 4 }, new int[] { 6, 6 } } }
    };

    static readonly FieldInfo s_fiStateAi = typeof(RWBYAI.AIState).GetField("m_ai", Inst);
    static readonly FieldInfo s_fiForce = typeof(RWBYAI).GetField("m_destinationForce", Inst);
    static readonly FieldInfo s_fiDest = typeof(RWBYAI).GetField("m_destination", Inst);

    static bool s_applied;
    static int s_armed = -1, s_remote = -1;
    static bool s_started, s_over;
    static int s_wave, s_scene;
    static float s_nextWave, s_nextSpawn, s_nextFar, s_clock, s_leaveAt, s_nextButtonCheck, s_nextGhostClean;
    static string s_hud = "";
    static int s_hudMission = -1, s_hudFalls = -1, s_hudLimit = -1, s_hudSec = -1;
    static readonly Queue<int> s_queue = new Queue<int>();
    static readonly List<GrimmCharacter> s_alive = new List<GrimmCharacter>();
    static readonly HashSet<GrimmCharacter> s_aliveSet = new HashSet<GrimmCharacter>();
    static readonly Dictionary<GrimmCharacter, Ghost> s_ghosts = new Dictionary<GrimmCharacter, Ghost>();
    static readonly NavMeshPath s_navPath = new NavMeshPath();

    sealed class Ghost
    {
        public Renderer[] Parts;
        public bool Shown = true;
        public float Health = -1f, Until, Phase;
    }

    public static int Armed { get { return s_armed; } }
    public static string Hud { get { return s_hud; } }
    // O que vale nesta copia: a missao daqui ou a que o jogador 1 mandou.
    public static int Current { get { return DuplaLocal.IsSecond ? s_remote : (s_started ? s_armed : -1); } }
    public static bool Snow { get { return Current >= 0 && All[Current].Snow; } }

    public static void SetRemote(int id, string hud)
    {
        s_remote = id >= 0 && id < All.Length ? id : -1;
        s_hud = hud ?? "";
    }

    public static void Arm(int id) { s_armed = id >= 0 && id < All.Length ? id : -1; }

    public static void Apply(Harmony h)
    {
        if (s_applied || h == null) return;
        s_applied = true;
        Patch(h, typeof(GameChallengeAction), "OnActivated", "PrefixChallenge", null);
        Patch(h, typeof(GameMode), "AreAllPlayersDead", null, "PostfixAllDead");
        Patch(h, typeof(GameChallenge), "AreAllPlayersDead", null, "PostfixAllDead");
        Patch(h, typeof(RWBYAI.IdleState), "Update", null, "PostfixIdle");
    }

    static void Patch(Harmony h, Type type, string method, string prefix, string postfix)
    {
        MethodInfo target = type.GetMethod(method, Inst | BindingFlags.DeclaredOnly);
        if (target == null)
        {
            Debug.LogWarning("[Farewell/Missoes] " + type.Name + "." + method + " nao encontrado.");
            return;
        }
        try
        {
            h.Patch(target, prefix != null ? new HarmonyMethod(typeof(Missoes), prefix) : null,
                postfix != null ? new HarmonyMethod(typeof(Missoes), postfix) : null, null, null, null);
        }
        catch (Exception ex) { Debug.LogWarning("[Farewell/Missoes] Falha em " + type.Name + "." + method + ": " + ex.Message); }
    }

    // Na campanha a missao armada nao vale: o mapa tem a historia dele.
    static bool HordeMap()
    {
        GameManager gm = GameBridge.GameManager;
        if (gm == null || gm.GameData == null) return false;
        CampaignDefinition c = gm.GameplayDatabase.CampaignDefinitionDatabase.Find(gm.GameData.CampaignID);
        return c != null && (c.Style == CampaignDefinition.CampaignStyle.Survival || c.Style == CampaignDefinition.CampaignStyle.EndlessHorde);
    }

    static bool PrefixChallenge()
    {
        return s_armed < 0 || !(PhotonNetwork.offlineMode || DuplaLocal.IsHosting) || !HordeMap();
    }

    // Todos caidos nao encerra quando ha renascimento (missao, ou tempo escolhido no painel).
    static void PostfixAllDead(ref bool __result)
    {
        if (__result && (s_started || (GrimmLab.RespawnSeconds > 0.5f && GrimmLab.CanUse))) __result = false;
    }

    // Longe demais a IA ficaria passeando: vem atras do jogador vivo mais perto.
    static void PostfixIdle(RWBYAI.IdleState __instance)
    {
        if (!s_started || s_fiStateAi == null || s_fiDest == null || s_fiForce == null) return;
        RWBYAI ai = s_fiStateAi.GetValue(__instance) as RWBYAI;
        GrimmCharacter g = ai != null ? ai.GetComponent<GrimmCharacter>() : null;
        if (g == null || GrimmLab.IsAlly(g) || !s_aliveSet.Contains(g)) return;
        PlayerCharacter p = NearestPlayer(g.transform.position);
        if (p == null) return;
        s_fiDest.SetValue(ai, p.transform.position);
        s_fiForce.SetValue(ai, 1f);
    }

    static PlayerCharacter NearestPlayer(Vector3 from)
    {
        GameManager gm = GameBridge.GameManager;
        if (gm == null || gm.GameData == null) return null;
        PlayerCharacter best = null;
        float range = float.MaxValue;
        foreach (PlayerData d in gm.GameData.ValidPlayers)
        {
            PlayerCharacter p = d.GetPlayerCharacter();
            if (p == null || p.IsDead) continue;
            float m = (p.transform.position - from).sqrMagnitude;
            if (m >= range) continue;
            range = m;
            best = p;
        }
        return best;
    }

    // ---- Entrada ----

    public static void Open() { HordaSolo.ChangeState(new GameState_Missoes()); }

    public static KeyValuePair<CampaignDefinition, LevelDefinition> MapOf(Missao m)
    {
        foreach (KeyValuePair<CampaignDefinition, LevelDefinition> map in HordaSolo.GetMaps())
            if (map.Value.SceneName == m.Scene) return map;
        return new KeyValuePair<CampaignDefinition, LevelDefinition>();
    }

    public static void Start(int id)
    {
        if (id < 0 || id >= All.Length) return;
        KeyValuePair<CampaignDefinition, LevelDefinition> map = MapOf(All[id]);
        if (map.Value == null)
        {
            if (GrimmLab.LuzBehaviourNotify != null) GrimmLab.LuzBehaviourNotify("Não achei o mapa desta missão.");
            return;
        }
        HordaSolo.StartMatch(map.Key, map.Value);
        Arm(id);
        Debug.Log("[Farewell/Missoes] " + All[id].Name);
    }

    // ---- Partida ----

    public static void Tick(bool enabled)
    {
        ApplicationManager app = ApplicationManager.Instance;
        int scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetHashCode();
        if (scene != s_scene)
        {
            s_scene = scene;
            Reset();
        }
        if (app == null) return;
        if (app.State is GameState_MainMenu)
        {
            s_armed = -1;
            EnsureButton(enabled && !DuplaLocal.IsSecond);
            return;
        }
        TickGhosts();
        if (DuplaLocal.IsSecond || s_armed < 0 || !(app.State is GameState_Main)) return;
        GameManager gm = GameBridge.GameManager;
        if (gm == null || gm.LocalPlayer == null || !GrimmLab.CanUse) return;
        if (!s_started)
        {
            if (!HordeMap()) return;
            s_started = true;
            s_wave = -1;
            s_clock = 0f;
            s_nextWave = Time.time + 7f;
            Title(All[s_armed].Name, All[s_armed].Snow ? "A alcateia já sentiu seu cheiro" : "Prepare-se");
        }
        Run(gm, All[s_armed]);
    }

    internal static void Reset()
    {
        s_started = s_over = false;
        s_queue.Clear();
        s_alive.Clear();
        s_aliveSet.Clear();
        s_ghosts.Clear();
        s_hud = "";
        s_hudMission = s_hudFalls = s_hudLimit = s_hudSec = -1;
        s_remote = -1;
    }

    static void Run(GameManager gm, Missao m)
    {
        if (s_over)
        {
            if (Time.time < s_leaveAt) return;
            s_leaveAt = float.MaxValue;
            GrimmLab.Dismount();
            if (ApplicationManager.Instance != null) ApplicationManager.Instance.ReturnToLobby();
            return;
        }
        for (int i = s_alive.Count - 1; i >= 0; i--)
        {
            GrimmCharacter g = s_alive[i];
            if (g == null || g.IsDead || GrimmLab.IsAlly(g))
            {
                s_aliveSet.Remove(g);
                s_alive.RemoveAt(i);
            }
        }
        int falls = 0, players = 0;
        foreach (PlayerData d in gm.GameData.ValidPlayers) { falls += d.Transient.Deaths; players++; }
        int limit = MaxFalls * Mathf.Max(1, players);
        if (s_wave >= 0) s_clock += Time.deltaTime;
        int secLeft = m.Seconds > 0f ? Mathf.CeilToInt(Mathf.Max(0f, m.Seconds - s_clock)) : -1;
        if (s_hudMission != s_armed || s_hudFalls != falls || s_hudLimit != limit || s_hudSec != secLeft)
        {
            s_hudMission = s_armed;
            s_hudFalls = falls;
            s_hudLimit = limit;
            s_hudSec = secLeft;
            s_hud = m.Name + "   •   QUEDAS " + falls + "/" + limit + (secLeft >= 0 ? "   •   " + Clock(secLeft) : "");
        }
        GameData data = gm.GameData;
        data.ShowWaveUI = data.ShowEnemyCountUI = s_wave >= 0;
        data.RespawnTimeSeconds = 8f;
        data.WaveCount = m.Waves.Length;
        data.CurrentWave = s_wave + 1;
        data.EnemyCount = s_alive.Count + s_queue.Count;

        if (falls >= limit) { Finish(m, false, "Quedas demais"); return; }
        if (m.Seconds > 0f && s_clock >= m.Seconds) { Finish(m, false, "O tempo acabou"); return; }

        if (s_queue.Count > 0)
        {
            if (Time.time < s_nextSpawn || s_alive.Count >= MaxAlive) return;
            s_nextSpawn = Time.time + 0.35f;
            PlayerCharacter p = AnyPlayer();
            if (p == null) return;
            Vector3 pos = SpawnPoint(p);
            Vector3 look = p.transform.position - pos;
            look.y = 0f;
            GrimmCharacter g = GrimmLab.Spawn(GrimmLab.Definition(s_queue.Peek()), pos, look.sqrMagnitude > 0.1f ? Quaternion.LookRotation(look) : Quaternion.identity);
            s_queue.Dequeue();
            if (g != null)
            {
                s_alive.Add(g);
                s_aliveSet.Add(g);
            }
            return;
        }
        if (s_alive.Count > 0)
        {
            BringBack();
            s_nextWave = Time.time + 5f;
            return;
        }
        if (s_wave == m.Waves.Length - 1) { Finish(m, true, "Tempo: " + Clock(s_clock)); return; }
        if (Time.time < s_nextWave) return;
        s_wave++;
        int[] w = m.Waves[s_wave];
        for (int i = 0; i + 1 < w.Length; i += 2)
        {
            int n = Mathf.Max(1, Mathf.RoundToInt(w[i + 1] * GrimmLab.EnemyCount));
            for (int k = 0; k < n; k++) s_queue.Enqueue(w[i]);
        }
        s_nextWave = Time.time + 5f;
        Title(s_wave == m.Waves.Length - 1 ? "ÚLTIMA ONDA" : "ONDA " + (s_wave + 1), m.Name);
    }

    static void Finish(Missao m, bool won, string detail)
    {
        s_over = true;
        s_queue.Clear();
        s_leaveAt = Time.time + 7f;
        GameManager gm = GameBridge.GameManager;
        if (gm != null && gm.GameData != null)
        {
            GameData data = gm.GameData;
            data.ShowWaveUI = data.ShowEnemyCountUI = false;
            data.RespawnTimeSeconds = GameData.kRegularRespawnTimeSeconds;
        }
        s_hud = "";
        s_hudMission = -1;
        if (gm != null && gm.GameplayDatabase != null && gm.GameplayDatabase.HitInfo != null)
        {
            foreach (GrimmCharacter g in s_alive)
                if (g != null && !g.IsDead) g.Damage(g, gm.GameplayDatabase.HitInfo.KillVolumeAttack);
        }
        Title(won ? "MISSÃO CUMPRIDA" : "MISSÃO FALHOU", detail);
        Debug.Log("[Farewell/Missoes] " + m.Name + (won ? " cumprida. " : " falhou. ") + detail);
    }

    static string Clock(float seconds)
    {
        int t = Mathf.CeilToInt(seconds);
        return (t / 60) + ":" + (t % 60).ToString("00");
    }

    static void Title(string title, string subtitle)
    {
        ApplicationManager app = ApplicationManager.Instance;
        if (app != null && app.State != null) app.State.ShowTitleMessage(title, subtitle);
    }

    static PlayerCharacter AnyPlayer()
    {
        GameManager gm = GameBridge.GameManager;
        if (gm == null || gm.GameData == null) return null;
        List<PlayerCharacter> live = new List<PlayerCharacter>();
        foreach (PlayerData d in gm.GameData.ValidPlayers)
        {
            PlayerCharacter p = d.GetPlayerCharacter();
            if (p != null && !p.IsDead) live.Add(p);
        }
        return live.Count == 0 ? null : live[UnityEngine.Random.Range(0, live.Count)];
    }

    // Em volta do jogador, no mesmo piso e com caminho livre ate ele.
    static Vector3 SpawnPoint(PlayerCharacter p)
    {
        Vector3 center = p.transform.position;
        NavMeshHit hit;
        Vector3 ground = NavMesh.SamplePosition(center, out hit, 6f, NavMesh.AllAreas) ? hit.position : center;
        for (int i = 0; i < 14; i++)
        {
            float a = UnityEngine.Random.value * Mathf.PI * 2f, r = UnityEngine.Random.Range(12f, 20f) * (i > 8 ? 0.6f : 1f);
            Vector3 want = ground + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
            if (!NavMesh.SamplePosition(want, out hit, 3.5f, NavMesh.AllAreas) || Mathf.Abs(hit.position.y - ground.y) > 6f) continue;
            if (NavMesh.CalculatePath(hit.position, ground, NavMesh.AllAreas, s_navPath) && s_navPath.status == NavMeshPathStatus.PathComplete) return hit.position;
        }
        return ground + p.transform.forward * 7f;
    }

    // Quem ficou preso longe ou caiu do mapa volta para perto, senao a onda nao termina.
    static void BringBack()
    {
        if (Time.time < s_nextFar) return;
        s_nextFar = Time.time + 6f;
        foreach (GrimmCharacter g in s_alive)
        {
            PlayerCharacter p = NearestPlayer(g.transform.position);
            if (p != null && Vector3.Distance(p.transform.position, g.transform.position) > 38f)
                g.transform.position = SpawnPoint(p) + Vector3.up * 0.25f;
        }
    }

    // ---- Fantasmas ----

    static void TickGhosts()
    {
        if (Current < 0 || !All[Current].Ghosts) return;
        GameManager gm = GameBridge.GameManager;
        PlayerCharacter lp = gm != null ? gm.LocalPlayer : null;
        if (lp == null || gm.Entities == null) return;
        if (s_ghosts.Count > 0 && Time.time >= s_nextGhostClean)
        {
            s_nextGhostClean = Time.time + 2f;
            List<GrimmCharacter> deadKeys = null;
            foreach (KeyValuePair<GrimmCharacter, Ghost> kv in s_ghosts)
            {
                if (kv.Key != null) continue;
                if (deadKeys == null) deadKeys = new List<GrimmCharacter>();
                deadKeys.Add(kv.Key);
            }
            if (deadKeys != null)
                for (int i = 0; i < deadKeys.Count; i++) s_ghosts.Remove(deadKeys[i]);
        }
        Vector3 lpPos = lp.transform.position;
        foreach (BaseEntity e in gm.Entities)
        {
            GrimmCharacter g = e as GrimmCharacter;
            if (g == null || g.Stats == null) continue;
            Ghost s;
            if (!s_ghosts.TryGetValue(g, out s))
            {
                s = new Ghost();
                s.Parts = Array.FindAll(g.GetComponentsInChildren<Renderer>(), delegate(Renderer r) { return r.enabled; });
                s.Phase = UnityEngine.Random.value * 5f;
                s_ghosts[g] = s;
            }
            float hp = g.Stats.HealthPercentage;
            if (s.Health >= 0f && hp < s.Health - 0.0001f) s.Until = Time.time + 1.6f;
            s.Health = hp;
            bool show = g.IsDead || GrimmLab.IsAlly(g) || Time.time < s.Until
                || (g.transform.position - lpPos).sqrMagnitude < 30.25f
                || Mathf.Repeat(Time.time + s.Phase, 5f) < 0.18f;
            if (show == s.Shown) continue;
            s.Shown = show;
            foreach (Renderer r in s.Parts) if (r != null) r.enabled = show;
        }
    }

    public static void Draw()
    {
        if (Current >= 0 && s_hud.Length > 0)
            Duo.Label(new Vector2(Screen.width * 0.5f, Screen.height * 0.035f), s_hud, new Color(1f, 0.86f, 0.62f));
    }

    static void EnsureButton(bool enabled)
    {
        if (Time.unscaledTime < s_nextButtonCheck) return;
        s_nextButtonCheck = Time.unscaledTime + 0.25f;
        MainMenuPanel panel = HordaSolo.GetMainMenuPanel();
        if (panel != null) HordaSolo.EnsureMenuButton(panel, ButtonName, "MISSÕES EXTRAS", enabled, Open);
    }
}

public sealed class GameState_Missoes : GameState_OfflineShellUI
{
    protected override PanelController CreatePanelController()
    {
        UIManager ui = UIManager.Instance;
        return new MissoesPanel(ui.CreatePanel<GenericSelectionPanel>(ui.PanelPrefabs.GenericSelectionPanel));
    }
}

public sealed class MissoesPanel : PanelController
{
    readonly GenericSelectionPanel panel;
    readonly Dictionary<GameObject, int> buttons = new Dictionary<GameObject, int>();
    readonly LevelDefinition[] levels = new LevelDefinition[Missoes.All.Length];
    ChapterInfoWidget info;
    GameObject lastSelected;
    Text[] descTexts;

    public MissoesPanel(GenericSelectionPanel p) : base(p) { panel = p; }

    public override void Initialize()
    {
        base.Initialize();
        HordaSoloPanel.SetTitle(panel.TitlePrefaceLocalization, panel.TitlePrefaceLabel, "ESCOLHA A MISSÃO");
        HordaSoloPanel.SetTitle(panel.TitleLocalization, panel.TitleLabel, "MISSÕES EXTRAS");
        UIManager ui = UIManager.Instance;
        info = ui.CreateWidget<ChapterInfoWidget>(ui.PanelPrefabs.ChapterInfo, panel.transform);
        info.ChapterName.gameObject.SetActive(false);
        info.gameObject.SetActive(false);
        for (int i = 0; i < Missoes.All.Length; i++)
        {
            int id = i;
            levels[i] = Missoes.MapOf(Missoes.All[i]).Value;
            GenericSelectionItem item = panel.AllocateGenericSelectionItem();
            if (item == null) break;
            if (item.Checkbox != null) item.Checkbox.SetActive(false);
            HordaSolo.SetLabel(item.gameObject, Missoes.All[i].Name);
            item.Button.SetDescriptionLocalizationKey("ModeSelection_HordeDescription");
            item.Button.onClick.AddListener(delegate { Missoes.Start(id); });
            buttons[item.Button.gameObject] = id;
        }
        descTexts = panel.DescriptionBar != null ? panel.DescriptionBar.GetComponentsInChildren<Text>(true) : null;
        panel.BackButton.onClick.AddListener(HordaSolo.BackToMainMenu);
    }

    protected override void UpdateController()
    {
        base.UpdateController();
        UnityEngine.EventSystems.EventSystem es = UnityEngine.EventSystems.EventSystem.current;
        GameObject selected = es != null ? es.currentSelectedGameObject : null;
        if (selected != lastSelected)
        {
            lastSelected = selected;
            int id = 0;
            bool has = selected != null && buttons.TryGetValue(selected, out id);
            if (info.gameObject.activeSelf != has) info.gameObject.SetActive(has);
            if (has)
            {
                Missoes.Missao m = Missoes.All[id];
                if (levels[id] != null) info.ChapterPreview.sprite = levels[id].LoadingImage;
                if (descTexts != null)
                    for (int i = 0; i < descTexts.Length; i++)
                        if (descTexts[i] != null) descTexts[i].text = m.Text;
            }
        }
        PlayerInput input = ApplicationManager.Instance.PlayerInput;
        if (input == null || !input.MenuClose.WasPressed) return;
        input.MenuClose.ClearInputState();
        HordaSolo.BackToMainMenu();
    }
}
