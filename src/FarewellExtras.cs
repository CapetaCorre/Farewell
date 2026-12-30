using System;
using System.Collections.Generic;
using System.Reflection;
using Steamworks;
using UnityEngine;

// Recursos Proprietarios #2, #3, #4 e #6 do Farewell (Zero GVK):
// - #2: Pause Real automatico no Singleplayer quando o menu ESC (InGameMenuPanel) abre.
// - #3: Numeros de HP e Dano Flutuantes zero-alloc nos GrimmCharacter vivos.
// - #4: Troca de Personagem Mid-Game Solo (mantendo posicao, rotacao, progresso e respeitando DLC Steam).
// - #6: Sandbox Solo (Game Speed, Low Gravity + Air Jump, God Mode / Infinite Special, Spawn / Kill All Grimm,
//       Survival Wave Selector + Security Nodes/Turrets, e Bot Parceiro IA Solo leve!).
internal sealed class FarewellExtras : IDisposable
{
    struct GrimmTrackerSlot
    {
        public GrimmCharacter Grimm;
        public int InstanceId;
        public int LastHp;
        public int MaxHp;
        public string CachedHpText;
        public int LastFormattedHp;
        public int LastFormattedMax;
    }

    struct DamagePopup
    {
        public bool Active;
        public Vector3 WorldPos;
        public float SpawnTime;
        public int Amount;
        public bool IsBigHit;
        public string Text;
    }

    const int MaxTrackedGrimm = 36;
    const int MaxDamagePopups = 32;

    static readonly FieldInfo s_fiInGameCtrl = typeof(GameState_Main).GetField("m_inGameMenuController", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo s_fiPlayerCtrl = typeof(GameState_Main).GetField("m_playerController", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo s_fiMicroCtrl = typeof(GameState_Main).GetField("m_microprogressionController", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo s_fiPcChar = typeof(PlayerController).GetField("m_playerCharacter", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo s_fiMicroChar = typeof(MicroprogressionController).GetField("m_playerCharacter", BindingFlags.Instance | BindingFlags.NonPublic);

    static readonly FieldInfo s_fiGrimmCurHp = typeof(GrimmCharacter).GetField("m_healthBarCurrentHealth", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo s_fiGrimmMaxHp = typeof(GrimmCharacter).GetField("m_healthBarMaxHealth", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo s_fiBaseGravity = typeof(BaseCharacter).GetField("m_gravity", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo s_fiBaseGravSpeed = typeof(BaseCharacter).GetField("m_gravitySpeed", BindingFlags.Instance | BindingFlags.NonPublic);

    static readonly FieldInfo s_fiModeChallenge = typeof(GameMode).GetField("m_currentGameChallenge", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo s_fiHordeAction = typeof(GameChallengeEndlessHorde).GetField("m_action", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo s_fiWavesCur = typeof(GameChallengeWaves).GetField("m_currentWave", BindingFlags.Instance | BindingFlags.NonPublic);

    // Pause Real Solo
    bool m_pausedByEsc;
    float m_savedPrePauseScale = 1f;
    int m_lastSceneHash = -1;

    // Sandbox Solo state
    bool m_sandboxTimeApplied;
    bool m_lowGravApplied;
    float m_origPlayerGravity;
    bool m_origGravityCaptured;
    PlayerCharacter m_gravityPlayer;

    // HP & Damage Numbers (pool pre-alocado zero-alloc no loop)
    readonly GrimmTrackerSlot[] m_grimmSlots = new GrimmTrackerSlot[MaxTrackedGrimm];
    int m_grimmCount;
    float m_nextGrimmScan;
    readonly DamagePopup[] m_popups = new DamagePopup[MaxDamagePopups];
    int m_popupCursor;
    GUIStyle m_hpLabelStyle;
    GUIStyle m_dmgPopupStyle;
    GUIStyle m_dmgCritStyle;

    // Personagens jogaveis licenciados cacheados
    readonly List<PlayableCharacterDefinition> m_licensedDefs = new List<PlayableCharacterDefinition>(8);
    readonly List<string> m_licensedLabels = new List<string>(8);
    bool m_defsScanned;

    // Bot Parceiro IA Solo (Esquadrao de ate 3 parceiras opt-in)
    public const int MaxBotPartners = 3;

    sealed class BotPartnerSlot
    {
        public GameObject Root;
        public Animation Anim;
        public string HeroName = "";
        public int CharacterIndex = -1;
        public float AttackCooldown;
        public string IdleClip;
        public string RunClip;
        public string AttackClip;
        public int CurrentAnimMode = -1;
        public GrimmCharacter CurrentTarget;
    }

    readonly BotPartnerSlot[] m_bots = new BotPartnerSlot[MaxBotPartners];

    public FarewellExtras()
    {
        for (int i = 0; i < MaxBotPartners; i++)
            m_bots[i] = new BotPartnerSlot();
    }

    public bool IsSoloPauseActive { get { return m_pausedByEsc; } }
    public int ActiveBotCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < MaxBotPartners; i++)
                if (m_bots[i] != null && m_bots[i].Root != null) count++;
            return count;
        }
    }
    public bool HasActiveBot { get { return ActiveBotCount > 0; } }
    public string ActiveBotName
    {
        get
        {
            for (int i = 0; i < MaxBotPartners; i++)
                if (m_bots[i] != null && m_bots[i].Root != null)
                    return m_bots[i].HeroName;
            return "";
        }
    }

    public string GetBotSlotName(int slotIndex)
    {
        if (slotIndex < 0 || slotIndex >= MaxBotPartners) return "";
        BotPartnerSlot s = m_bots[slotIndex];
        return (s != null && s.Root != null) ? (s.HeroName ?? "") : "";
    }

    public List<string> GetLicensedCharacterNames()
    {
        EnsureCharacterDefsScanned();
        return m_licensedLabels;
    }

    void EnsureCharacterDefsScanned()
    {
        if (m_defsScanned && m_licensedDefs.Count >= 4) return;
        GameplayDatabase db = GameBridge.GameplayDatabase;
        if (db == null || db.PlayableTeams == null) return;

        m_defsScanned = true;
        m_licensedDefs.Clear();
        m_licensedLabels.Clear();

        PlayableTeamDefinition[] teams = db.PlayableTeams.GetOrderedPlayableTeamDefinitions();
        if (teams == null) return;

        for (int t = 0; t < teams.Length; t++)
        {
            PlayableTeamDefinition team = teams[t];
            if (team == null || team.TeamRoster == null) continue;

            if (team.Product != null && team.Product.SteamAppID > 0)
            {
                bool owned = false;
                try { owned = SteamApps.BIsSubscribedApp(new AppId_t((uint)team.Product.SteamAppID)); }
                catch { owned = false; }
                if (!owned) continue;
            }

            for (int c = 0; c < team.TeamRoster.Length; c++)
            {
                PlayableCharacterDefinition def = team.TeamRoster[c];
                if (def == null) continue;
                m_licensedDefs.Add(def);
                m_licensedLabels.Add(CleanCharacterLabel(def.ID, def.Name));
            }
        }
    }

    static string CleanCharacterLabel(string id, string rawName)
    {
        string src = !string.IsNullOrEmpty(rawName) ? rawName : (id ?? "Hero");
        string low = src.ToLowerInvariant();
        if (low.Contains("ruby")) return "Ruby";
        if (low.Contains("weiss")) return "Weiss";
        if (low.Contains("blake")) return "Blake";
        if (low.Contains("yang")) return "Yang";
        if (low.Contains("jaune")) return "Jaune";
        if (low.Contains("nora")) return "Nora";
        if (low.Contains("pyrrha")) return "Pyrrha";
        if (low.Contains("ren")) return "Ren";
        return src;
    }

    static bool IsEscPausePanelOpen()
    {
        ApplicationManager app = ApplicationManager.Instance;
        GameState_Main gs = app != null ? app.State as GameState_Main : null;
        if (gs == null || s_fiInGameCtrl == null) return false;
        // O painel do ESC e criado ao entrar na partida e escondido so pelo CanvasGroup: o GameObject fica
        // sempre ativo. AllowPlayerControl e falso apenas com o menu visivel ou com um submenu dele aberto.
        PanelController ctrl = s_fiInGameCtrl.GetValue(gs) as PanelController;
        return ctrl != null && !ctrl.AllowPlayerControl;
    }

    public void Tick(LuzConfig cfg, PlayerCharacter local, Camera cam, bool photoModeActive, bool farewellMenuOpen)
    {
        if (cfg == null) return;

        int sceneHash = UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetHashCode();
        if (sceneHash != m_lastSceneHash)
        {
            m_lastSceneHash = sceneHash;
            ReleaseSoloPause();
            ClearBotPartner();
            m_grimmCount = 0;
            ClearPopups();
        }

        bool isSolo = GameBridge.IsSoloMatchFast();

        // 1. Pause Real no Singleplayer (quando menu ESC abre ou quando menu Farewell abre via ESC)
        UpdateSoloRealPause(cfg, isSolo, photoModeActive, farewellMenuOpen);

        // 2. Numeros de HP & Dano nos Grimm (permitido e leve, apenas leitura visual!)
        if ((cfg.ShowGrimmHpNumbers || cfg.ShowFloatingDamage) && local != null && cam != null)
            UpdateGrimmHealthTracking(cfg, local.transform.position);
        else if (m_grimmCount > 0)
            m_grimmCount = 0;

        // 3. Sandbox Solo (100% bloqueado se nao for partida solo confirmada!)
        if (!isSolo || local == null || local.IsDead)
        {
            RestoreSandboxOverrides();
            if (!isSolo && HasActiveBot)
                ClearAllBotPartners();
            return;
        }

        UpdateSoloSandbox(cfg, local, photoModeActive);
        if (HasActiveBot && !m_pausedByEsc && !photoModeActive)
            UpdateAllBotPartnersAI(local);
    }

    void UpdateSoloRealPause(LuzConfig cfg, bool isSolo, bool photoModeActive, bool farewellMenuOpen)
    {
        if (photoModeActive)
        {
            // O Modo Foto gerencia seu proprio Time.timeScale = 0. Se ele abriu com a pausa solo ativa,
            // m_pausedByEsc continua marcado para o tempo ser devolvido na saida (o foto salvou 0).
            return;
        }

        ApplicationManager app = ApplicationManager.Instance;
        bool inMainGameplay = app != null && (app.State is GameState_Main);
        bool shouldFreeze = inMainGameplay && cfg.AutoRealPauseSolo && isSolo && (IsEscPausePanelOpen() || farewellMenuOpen);
        if (shouldFreeze)
        {
            if (!m_pausedByEsc)
            {
                m_savedPrePauseScale = Time.timeScale > 0.01f ? Time.timeScale : 1f;
                m_pausedByEsc = true;
            }
            if (Time.timeScale != 0f)
                Time.timeScale = 0f;
        }
        else if (m_pausedByEsc)
        {
            ReleaseSoloPause();
        }
    }

    void ReleaseSoloPause()
    {
        if (!m_pausedByEsc) return;
        m_pausedByEsc = false;
        Time.timeScale = m_savedPrePauseScale > 0.01f ? m_savedPrePauseScale : 1f;
    }

    void UpdateSoloSandbox(LuzConfig cfg, PlayerCharacter local, bool photoModeActive)
    {
        // A) Game Speed / Slow-Motion Solo
        if (!m_pausedByEsc && !photoModeActive)
        {
            float wantSpeed = Mathf.Clamp(GrimmLab.SoloSpeed(cfg.SoloGameSpeed), 0.20f, 2.00f);
            if (Mathf.Abs(wantSpeed - 1.0f) > 0.02f)
            {
                m_sandboxTimeApplied = true;
                if (Mathf.Abs(Time.timeScale - wantSpeed) > 0.01f)
                    Time.timeScale = wantSpeed;
            }
            else if (m_sandboxTimeApplied)
            {
                m_sandboxTimeApplied = false;
                Time.timeScale = 1.0f;
            }
        }

        // B) God Mode & Infinite Special Solo
        CharacterStats stats = local.Stats;
        if (stats != null)
        {
            if (cfg.SoloGodMode)
            {
                if (stats.CurrentHealth < stats.MaxHealth)
                    stats.AddHealth(Mathf.CeilToInt(stats.MaxHealth - stats.CurrentHealth + 10f));
                if (stats.MaxShield > 0 && stats.ShieldPercentage < 0.99f)
                    stats.AddShield(stats.MaxShield);
            }
            if (cfg.SoloInfiniteSpecial && stats.MaxSpecial > 0 && stats.CurrentSpecial < stats.MaxSpecial)
            {
                stats.AddSpecial(stats.MaxSpecial - stats.CurrentSpecial);
            }
        }

        // C) Low Gravity + Air Jump Solo
        if (s_fiBaseGravity != null)
        {
            if (m_gravityPlayer != local)
            {
                m_gravityPlayer = local;
                m_origPlayerGravity = (float)s_fiBaseGravity.GetValue(local);
                m_origGravityCaptured = true;
            }

            if (cfg.SoloLowGravity && m_origGravityCaptured)
            {
                m_lowGravApplied = true;
                s_fiBaseGravity.SetValue(local, m_origPlayerGravity * 0.36f);
                if (cfg.SoloAirJump && Input.GetKeyDown(KeyCode.Space) && s_fiBaseGravSpeed != null)
                {
                    // Impulso vertical limpo no ar
                    s_fiBaseGravSpeed.SetValue(local, 10.5f);
                }
            }
            else if (m_lowGravApplied && m_origGravityCaptured)
            {
                m_lowGravApplied = false;
                s_fiBaseGravity.SetValue(local, m_origPlayerGravity);
            }
        }
        if (cfg.SoloAirJump && !cfg.SoloLowGravity && Input.GetKeyDown(KeyCode.Space) && s_fiBaseGravSpeed != null)
        {
            float curVy = (float)s_fiBaseGravSpeed.GetValue(local);
            if (curVy < 4.5f)
                s_fiBaseGravSpeed.SetValue(local, 11.2f);
        }
    }

    void RestoreSandboxOverrides()
    {
        if (m_sandboxTimeApplied && !m_pausedByEsc)
        {
            m_sandboxTimeApplied = false;
            if (Time.timeScale > 0.01f) Time.timeScale = 1.0f;
        }
        if (m_lowGravApplied && m_origGravityCaptured && m_gravityPlayer != null && s_fiBaseGravity != null)
        {
            s_fiBaseGravity.SetValue(m_gravityPlayer, m_origPlayerGravity);
            m_lowGravApplied = false;
        }
    }

    // ---- Recurso #3: Numeros de HP & Dano Flutuantes nos Grimm (Zero-Alloc Loop) ----

    void UpdateGrimmHealthTracking(LuzConfig cfg, Vector3 playerPos)
    {
        float now = Time.unscaledTime;
        if (now >= m_nextGrimmScan)
        {
            m_nextGrimmScan = now + 0.25f;
            ScanLiveGrimm(playerPos);
        }

        for (int i = 0; i < m_grimmCount; i++)
        {
            GrimmCharacter g = m_grimmSlots[i].Grimm;
            if (g == null || g.IsDead || !g.gameObject.activeInHierarchy) continue;

            int curHp, maxHp;
            ReadGrimmHp(g, out curHp, out maxHp);
            if (maxHp <= 0) continue;

            int prevHp = m_grimmSlots[i].LastHp;
            if (cfg.ShowFloatingDamage && prevHp > 0 && curHp < prevHp && curHp >= 0)
            {
                int dmg = prevHp - curHp;
                if (dmg > 0)
                    PushDamagePopup(GetGrimmHeadAnchor(g), dmg, dmg >= maxHp * 0.22f || dmg >= 250);
            }

            m_grimmSlots[i].LastHp = curHp;
            m_grimmSlots[i].MaxHp = maxHp;
        }
    }

    void ScanLiveGrimm(Vector3 playerPos)
    {
        GameManager gm = GameBridge.GameManager;
        List<BaseEntity> entities = gm != null ? gm.Entities : null;
        if (entities == null)
        {
            m_grimmCount = 0;
            return;
        }

        // Preserva LastHp dos Grimm ja rastreados usando array temporario na pilha/fixo
        int oldCount = m_grimmCount;
        int writeIdx = 0;
        const float maxDistSqr = 58f * 58f;

        for (int i = 0; i < entities.Count && writeIdx < MaxTrackedGrimm; i++)
        {
            GrimmCharacter g = entities[i] as GrimmCharacter;
            if (g == null || g.IsDead || !g.gameObject.activeInHierarchy) continue;
            if ((g.transform.position - playerPos).sqrMagnitude > maxDistSqr) continue;

            int id = g.GetInstanceID();
            int curHp, maxHp;
            ReadGrimmHp(g, out curHp, out maxHp);

            int prevHp = curHp;
            string cachedTxt = null;
            int lastFmtHp = -1, lastFmtMax = -1;
            for (int k = 0; k < oldCount; k++)
            {
                if (m_grimmSlots[k].InstanceId == id)
                {
                    prevHp = m_grimmSlots[k].LastHp;
                    cachedTxt = m_grimmSlots[k].CachedHpText;
                    lastFmtHp = m_grimmSlots[k].LastFormattedHp;
                    lastFmtMax = m_grimmSlots[k].LastFormattedMax;
                    break;
                }
            }

            m_grimmSlots[writeIdx] = new GrimmTrackerSlot
            {
                Grimm = g,
                InstanceId = id,
                LastHp = prevHp,
                MaxHp = maxHp,
                CachedHpText = cachedTxt,
                LastFormattedHp = lastFmtHp,
                LastFormattedMax = lastFmtMax
            };
            writeIdx++;
        }
        m_grimmCount = writeIdx;
    }

    static void ReadGrimmHp(GrimmCharacter g, out int curHp, out int maxHp)
    {
        curHp = 0;
        maxHp = 0;
        if (g.Stats != null && g.Stats.MaxHealth > 0f)
        {
            curHp = Mathf.Max(0, Mathf.RoundToInt(g.Stats.CurrentHealth));
            maxHp = Mathf.Max(1, Mathf.RoundToInt(g.Stats.MaxHealth));
            return;
        }
        if (s_fiGrimmCurHp != null && s_fiGrimmMaxHp != null)
        {
            curHp = Mathf.Max(0, (int)s_fiGrimmCurHp.GetValue(g));
            maxHp = Mathf.Max(0, (int)s_fiGrimmMaxHp.GetValue(g));
        }
    }

    static Vector3 GetGrimmHeadAnchor(GrimmCharacter g)
    {
        Transform hb = g.HealthBarTransform;
        if (hb != null) return hb.position + Vector3.up * 0.32f;
        return g.transform.position + Vector3.up * 2.1f;
    }

    void PushDamagePopup(Vector3 worldPos, int dmg, bool bigHit)
    {
        int idx = m_popupCursor;
        m_popupCursor = (m_popupCursor + 1) % MaxDamagePopups;
        float jitterX = ((idx % 5) - 2) * 0.14f;
        m_popups[idx] = new DamagePopup
        {
            Active = true,
            WorldPos = worldPos + new Vector3(jitterX, 0.15f, 0f),
            SpawnTime = Time.unscaledTime,
            Amount = dmg,
            IsBigHit = bigHit,
            Text = "-" + dmg.ToString()
        };
    }

    void ClearPopups()
    {
        for (int i = 0; i < MaxDamagePopups; i++)
            m_popups[i].Active = false;
    }

    void EnsureGuiStyles()
    {
        if (m_hpLabelStyle != null) return;
        m_hpLabelStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter
        };
        m_hpLabelStyle.normal.textColor = new Color(0.95f, 0.97f, 1.0f, 0.95f);

        m_dmgPopupStyle = new GUIStyle(m_hpLabelStyle) { fontSize = 15 };
        m_dmgCritStyle = new GUIStyle(m_hpLabelStyle) { fontSize = 18 };
    }

    public void DrawOverlay(LuzConfig cfg, Camera cam)
    {
        if (cfg == null || cam == null || Event.current.type != EventType.Repaint) return;
        if (!cfg.ShowGrimmHpNumbers && !cfg.ShowFloatingDamage) return;

        EnsureGuiStyles();
        float sh = Screen.height;

        if (cfg.ShowGrimmHpNumbers)
        {
            for (int i = 0; i < m_grimmCount; i++)
            {
                GrimmCharacter g = m_grimmSlots[i].Grimm;
                if (g == null || g.IsDead || m_grimmSlots[i].MaxHp <= 0) continue;

                Vector3 vp = cam.WorldToScreenPoint(GetGrimmHeadAnchor(g));
                if (vp.z <= 0.5f || vp.z > 55f) continue;

                int cur = m_grimmSlots[i].LastHp;
                int max = m_grimmSlots[i].MaxHp;
                if (m_grimmSlots[i].CachedHpText == null ||
                    m_grimmSlots[i].LastFormattedHp != cur ||
                    m_grimmSlots[i].LastFormattedMax != max)
                {
                    m_grimmSlots[i].LastFormattedHp = cur;
                    m_grimmSlots[i].LastFormattedMax = max;
                    m_grimmSlots[i].CachedHpText = cur.ToString() + " / " + max.ToString();
                }

                string label = m_grimmSlots[i].CachedHpText;
                Rect r = new Rect(vp.x - 65f, sh - vp.y - 22f, 130f, 20f);
                Color prev = GUI.color;
                GUI.color = new Color(0f, 0f, 0f, 0.78f);
                GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), label, m_hpLabelStyle);
                float ratio = Mathf.Clamp01(cur / (float)Mathf.Max(1, max));
                GUI.color = Color.Lerp(new Color(1f, 0.32f, 0.36f, 0.96f), new Color(0.92f, 0.97f, 1f, 0.96f), ratio);
                GUI.Label(r, label, m_hpLabelStyle);
                GUI.color = prev;
            }
        }

        if (cfg.ShowFloatingDamage)
        {
            float now = Time.unscaledTime;
            for (int i = 0; i < MaxDamagePopups; i++)
            {
                if (!m_popups[i].Active) continue;
                float age = now - m_popups[i].SpawnTime;
                if (age >= 0.95f)
                {
                    m_popups[i].Active = false;
                    continue;
                }

                float t = age / 0.95f;
                Vector3 wp = m_popups[i].WorldPos + Vector3.up * (age * 1.15f);
                Vector3 vp = cam.WorldToScreenPoint(wp);
                if (vp.z <= 0.3f) continue;

                float alpha = 1f - t * t;
                GUIStyle st = m_popups[i].IsBigHit ? m_dmgCritStyle : m_dmgPopupStyle;
                Rect r = new Rect(vp.x - 50f, sh - vp.y - 14f, 100f, 26f);

                Color prev = GUI.color;
                GUI.color = new Color(0f, 0f, 0f, alpha * 0.85f);
                GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), m_popups[i].Text, st);
                GUI.color = m_popups[i].IsBigHit
                    ? new Color(1.0f, 0.80f, 0.22f, alpha)
                    : new Color(1.0f, 0.38f, 0.44f, alpha);
                GUI.Label(r, m_popups[i].Text, st);
                GUI.color = prev;
            }
        }
    }

    // ---- Recurso #4: Troca de Personagem Mid-Game Solo ----

    public bool SwitchCharacterMidGameSolo(int characterIndex, out string statusMsg)
    {
        statusMsg = "";
        if (!GameBridge.IsSoloMatchFast())
        {
            statusMsg = "Disponível apenas em partida solo.";
            return false;
        }

        EnsureCharacterDefsScanned();
        if (characterIndex < 0 || characterIndex >= m_licensedDefs.Count)
        {
            statusMsg = "Personagem indisponível.";
            return false;
        }

        GameManager gm = GameBridge.GameManager;
        ApplicationManager app = ApplicationManager.Instance;
        PlayerCharacter oldPlayer = gm != null ? gm.LocalPlayer : null;
        if (gm == null || app == null || app.Data == null || oldPlayer == null)
        {
            statusMsg = "Entre em uma partida solo primeiro.";
            return false;
        }

        PlayableCharacterDefinition targetDef = m_licensedDefs[characterIndex];
        string label = m_licensedLabels[characterIndex];

        try
        {
            Vector3 pos = oldPlayer.transform.position + Vector3.up * 0.08f;
            Quaternion rot = oldPlayer.transform.rotation;

            PlayerData localPd = null;
            PlayerData[] slots = app.Data.Players;
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i] != null && slots[i].GetPlayerCharacter() == oldPlayer)
                {
                    localPd = slots[i];
                    break;
                }
            }
            if (localPd == null && slots.Length > 0) localPd = slots[0];
            if (localPd == null)
            {
                statusMsg = "Slot de jogador não encontrado.";
                return false;
            }

            // Passa pela selecao do proprio jogo: ela carrega XP, pontos e melhorias da
            // personagem nova. Trocar so o ID deixava as melhorias da anterior, e o ataque
            // em dupla rodava com os dados errados e travava a jogadora invencivel.
            string oldId = localPd.CharacterDefinitionID;
            int costume = localPd.CostumeIndex;
            app.SelectCharacterDefinition(targetDef.ID);
            if (localPd.CharacterDefinitionID != targetDef.ID)
            {
                statusMsg = "O jogo recusou a troca para " + label + ".";
                return false;
            }
            localPd.CostumeIndex = costume;
            PlayerCharacter newPlayer = gm.NetworkInstantiateEntity<PlayerCharacter>(targetDef, pos, rot, localPd.CostumeIndex);
            if (newPlayer == null)
            {
                app.SelectCharacterDefinition(oldId);
                localPd.CostumeIndex = costume;
                statusMsg = "Falha ao instanciar " + label + ".";
                return false;
            }

            int newViewId = newPlayer.photonView != null ? newPlayer.photonView.viewID : -1;
            localPd.CharacterPhotonViewID = newViewId;

            if (gm.Mode != null && gm.Mode.GameChallenge != null)
                gm.Mode.GameChallenge.OnPlayerSpawn(newPlayer);

            // Reatribui LocalPlayer, Camera e controladores de HUD do GameState_Main
            PropertyInfo piLocal = typeof(GameManager).GetProperty("LocalPlayer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (piLocal != null)
            {
                MethodInfo setter = piLocal.GetSetMethod(true);
                if (setter != null) setter.Invoke(gm, new object[] { newPlayer });
            }

            if (gm.PlayerCamera != null)
                gm.PlayerCamera.SetFollowTarget(newPlayer, newPlayer.transform);

            GameState_Main gsMain = app.State as GameState_Main;
            if (gsMain != null)
            {
                if (s_fiPlayerCtrl != null && s_fiPcChar != null)
                {
                    object pCtrl = s_fiPlayerCtrl.GetValue(gsMain);
                    if (pCtrl != null) s_fiPcChar.SetValue(pCtrl, newPlayer);
                }
                if (s_fiMicroCtrl != null && s_fiMicroChar != null)
                {
                    object mCtrl = s_fiMicroCtrl.GetValue(gsMain);
                    if (mCtrl != null) s_fiMicroChar.SetValue(mCtrl, newPlayer);
                }
            }

            // Remove o personagem antigo de forma limpa
            if (oldPlayer.photonView != null && PhotonNetwork.inRoom)
            {
                try { PhotonNetwork.Destroy(oldPlayer.gameObject); }
                catch { UnityEngine.Object.Destroy(oldPlayer.gameObject); }
            }
            else
            {
                UnityEngine.Object.Destroy(oldPlayer.gameObject);
            }

            statusMsg = "Personagem alterado para " + label + "!";
            return true;
        }
        catch (Exception ex)
        {
            statusMsg = "Erro ao trocar personagem: " + ex.Message;
            return false;
        }
    }

    // ---- Recurso #6: Grimm Spawn / KillAll, Survival Waves & Bot Parceiro IA Solo ----

    public bool KillAllGrimmSolo(out string msg)
    {
        if (!GameBridge.IsSoloMatchFast())
        {
            msg = "Apenas em partida solo.";
            return false;
        }
        GameManager gm = GameBridge.GameManager;
        if (gm == null)
        {
            msg = "Partida inativa.";
            return false;
        }
        gm.KillAllEnemies();
        msg = "Todos os Grimm ativos foram eliminados.";
        return true;
    }

    public bool SpawnTestGrimmSolo(int debugIndex, out string msg)
    {
        msg = "";
        if (!GameBridge.IsSoloMatchFast())
        {
            msg = "Apenas em partida solo.";
            return false;
        }
        GameManager gm = GameBridge.GameManager;
        GameplayDatabase db = GameBridge.GameplayDatabase;
        PlayerCharacter lp = gm != null ? gm.LocalPlayer : null;
        if (gm == null || db == null || db.Enemies == null || db.Enemies.DebugEnemies == null || db.Enemies.DebugEnemies.Length == 0 || lp == null)
        {
            msg = "Banco de Grimm indisponível.";
            return false;
        }

        EnemyDefinition[] list = db.Enemies.DebugEnemies;
        EnemyDefinition def = list[Mathf.Clamp(debugIndex, 0, list.Length - 1)];
        if (def == null)
        {
            msg = "Definição de Grimm nula.";
            return false;
        }

        Vector3 spawnPos = lp.transform.position + lp.transform.forward * 5.5f + Vector3.up * 0.25f;
        Quaternion spawnRot = Quaternion.LookRotation(-lp.transform.forward, Vector3.up);
        gm.Debug_SpawnEntity(def, spawnPos, spawnRot);
        msg = "Grimm invocado: " + (!string.IsNullOrEmpty(def.Name) ? def.Name : def.ID);
        return true;
    }

    public bool JumpToSurvivalWaveSolo(int targetWave, out string msg)
    {
        msg = "";
        if (!GameBridge.IsSoloMatchFast())
        {
            msg = "Apenas em partida solo.";
            return false;
        }
        GameManager gm = GameBridge.GameManager;
        if (gm == null || gm.Mode == null)
        {
            msg = "Modo de jogo inativo.";
            return false;
        }

        GameChallenge ch = gm.Mode.GameChallenge;
        if (ch == null && s_fiModeChallenge != null)
            ch = s_fiModeChallenge.GetValue(gm.Mode) as GameChallenge;

        if (ch is GameChallengeEndlessHorde || ch is GameChallengeHordeWaveDefense)
            return HordaSolo.JumpTo(ch, targetWave, out msg);

        GameChallengeWaves stdWaves = ch as GameChallengeWaves;
        if (stdWaves != null && s_fiWavesCur != null)
        {
            s_fiWavesCur.SetValue(stdWaves, Mathf.Max(0, targetWave - 1));
            gm.KillAllEnemies();
            msg = "Onda avançada para " + targetWave + "!";
            return true;
        }

        msg = "Entre no modo Horde / Survival para alterar a Wave.";
        return false;
    }

    public bool ActivateAllDefenseAndTurretsSolo(out string msg)
    {
        msg = "";
        if (!GameBridge.IsSoloMatchFast())
        {
            msg = "Apenas em partida solo.";
            return false;
        }
        GameManager gm = GameBridge.GameManager;
        ApplicationManager app = ApplicationManager.Instance;
        if (gm == null || app == null || app.Data == null)
        {
            msg = "Partida inativa.";
            return false;
        }

        int activated = 0;

        // Restaura Security Nodes / Defense Points salvos no GameData
        GameData gd = app.Data;
        if (gd.HordeSavedDefensePointData != null)
        {
            for (int i = 0; i < gd.HordeSavedDefensePointData.Length; i++)
            {
                if (gd.HordeSavedDefensePointData[i] != null)
                {
                    gd.HordeSavedDefensePointData[i].ActiveState = true;
                    gd.HordeSavedDefensePointData[i].Health = Mathf.Max(gd.HordeSavedDefensePointData[i].Health, 1000);
                    activated++;
                }
            }
        }
        if (gd.HordeDefensePointHealthValues != null)
        {
            for (int i = 0; i < gd.HordeDefensePointHealthValues.Length; i++)
                gd.HordeDefensePointHealthValues[i] = 1f;
        }

        // Ativa Turrets presentes no mapa
        Turret[] turrets = UnityEngine.Object.FindObjectsOfType<Turret>();
        for (int i = 0; i < turrets.Length; i++)
        {
            Turret t = turrets[i];
            if (!t) continue;
            t.gameObject.SetActive(true);
            t.Reset();
            if (t.Stats != null && t.Stats.MaxHealth > 0f)
                t.Stats.AddHealth(Mathf.CeilToInt(t.Stats.MaxHealth));
            activated++;
        }

        GameChallenge ch = gm.Mode != null ? gm.Mode.GameChallenge : null;
        GameChallengeEndlessHorde endless = ch as GameChallengeEndlessHorde;
        if (endless != null && s_fiHordeAction != null && gm.LocalPlayer != null)
        {
            EndlessHordeChallengeAction act = s_fiHordeAction.GetValue(endless) as EndlessHordeChallengeAction;
            if (act != null && act.Turrets != null)
            {
                for (int i = 0; i < act.Turrets.Length; i++)
                {
                    ActivatableTurretData atd = act.Turrets[i];
                    if (atd == null || atd.Switches == null) continue;
                    for (int s = 0; s < atd.Switches.Length; s++)
                    {
                        if (atd.Switches[s] != null)
                        {
                            try { atd.Switches[s].Activate(); activated++; } catch { }
                        }
                    }
                }
            }
        }

        msg = activated > 0
            ? "Security Nodes & Turrets ativados/reparados (" + activated + ")!"
            : "Nenhuma Turret/Security Node encontrada neste mapa.";
        return activated > 0;
    }

    // ---- Bot Parceiro IA Solo Leve (Esquadrao de ate 3 Aliadas + Combate Real contra Grimm) ----

    static Vector3 GetSlotFormationOffset(int slotIndex, Transform playerTf)
    {
        if (slotIndex == 0) return -playerTf.forward * 1.9f + playerTf.right * 1.6f;
        if (slotIndex == 1) return -playerTf.forward * 1.9f - playerTf.right * 1.6f;
        return -playerTf.forward * 3.1f;
    }

    public bool SpawnOrReplaceBotPartnerSolo(int characterIndex, PlayerCharacter local, out string msg)
    {
        return SpawnOrReplaceBotInSlotSolo(0, characterIndex, local, out msg);
    }

    public bool SpawnOrReplaceBotInSlotSolo(int slotIndex, int characterIndex, PlayerCharacter local, out string msg)
    {
        msg = "";
        if (slotIndex < 0 || slotIndex >= MaxBotPartners)
        {
            msg = "Slot de parceira inválido.";
            return false;
        }
        if (!GameBridge.IsSoloMatchFast() || local == null)
        {
            msg = "Entre em uma partida solo para invocar uma Parceira IA.";
            return false;
        }

        EnsureCharacterDefsScanned();
        if (m_licensedDefs.Count == 0)
        {
            msg = "Catálogo de personagens ainda não carregado.";
            return false;
        }

        int idx = Mathf.Clamp(characterIndex, 0, m_licensedDefs.Count - 1);
        PlayableCharacterDefinition def = m_licensedDefs[idx];
        string heroName = m_licensedLabels[idx];

        RemoveBotSlot(slotIndex);

        try
        {
            if (def.Prefab == null)
            {
                msg = "Prefab de " + heroName + " indisponível.";
                return false;
            }

            Vector3 spawnPos = local.transform.position + GetSlotFormationOffset(slotIndex, local.transform) + Vector3.up * 0.1f;
            GameObject bot = new GameObject("Farewell_SoloBot_" + slotIndex + "_" + heroName);
            bot.transform.position = spawnPos;
            bot.transform.rotation = local.transform.rotation;

            // Instancia apenas a hierarquia visual/animacao do prefab (desativando scripts de rede/input do jogador para zero conflito!)
            bool wasPrefabActive = def.Prefab.gameObject.activeSelf;
            def.Prefab.gameObject.SetActive(false);
            GameObject visualModel = null;
            try
            {
                visualModel = (GameObject)UnityEngine.Object.Instantiate(def.Prefab.gameObject);
                visualModel.name = "BotVisual";
                MonoBehaviour[] scripts = visualModel.GetComponentsInChildren<MonoBehaviour>(true);
                for (int i = 0; i < scripts.Length; i++)
                {
                    if (scripts[i] != null)
                        UnityEngine.Object.DestroyImmediate(scripts[i]);
                }
                CharacterController cc = visualModel.GetComponent<CharacterController>();
                if (cc != null) UnityEngine.Object.DestroyImmediate(cc);
                Rigidbody[] rbs = visualModel.GetComponentsInChildren<Rigidbody>(true);
                for (int i = 0; i < rbs.Length; i++)
                    if (rbs[i] != null) UnityEngine.Object.DestroyImmediate(rbs[i]);
                Collider[] cols = visualModel.GetComponentsInChildren<Collider>(true);
                for (int i = 0; i < cols.Length; i++)
                    if (cols[i] != null) UnityEngine.Object.DestroyImmediate(cols[i]);

                visualModel.transform.SetParent(bot.transform, false);
                visualModel.transform.localPosition = Vector3.zero;
                visualModel.transform.localRotation = Quaternion.identity;
                visualModel.SetActive(true);
            }
            finally
            {
                def.Prefab.gameObject.SetActive(wasPrefabActive);
            }

            BotPartnerSlot slot = m_bots[slotIndex];
            slot.Root = bot;
            slot.HeroName = heroName;
            slot.CharacterIndex = idx;
            slot.AttackCooldown = 0.15f * slotIndex;
            slot.Anim = visualModel != null ? visualModel.GetComponentInChildren<Animation>(true) : null;
            slot.CurrentAnimMode = -1;
            slot.CurrentTarget = null;
            CacheBotSlotAnimations(slot);
            PlayBotSlotAnim(slot, false, false);

            msg = "Parceira IA #" + (slotIndex + 1) + " invocada: " + heroName + "!";
            return true;
        }
        catch (Exception ex)
        {
            RemoveBotSlot(slotIndex);
            msg = "Erro ao criar Bot IA: " + ex.Message;
            return false;
        }
    }

    public bool SpawnFullTeamSquadSolo(PlayerCharacter local, out string msg)
    {
        msg = "";
        if (!GameBridge.IsSoloMatchFast() || local == null)
        {
            msg = "Entre em uma partida solo para invocar a equipe.";
            return false;
        }

        EnsureCharacterDefsScanned();
        if (m_licensedDefs.Count < 2)
        {
            msg = "Catálogo de personagens insuficiente.";
            return false;
        }

        string localKey = SkinManager.DetectCharacterKey(local);
        bool preferJnpr = string.Equals(localKey, "Jaune", StringComparison.OrdinalIgnoreCase)
            || string.Equals(localKey, "Nora", StringComparison.OrdinalIgnoreCase)
            || string.Equals(localKey, "Pyrrha", StringComparison.OrdinalIgnoreCase)
            || string.Equals(localKey, "Ren", StringComparison.OrdinalIgnoreCase);

        List<int> picks = new List<int>(3);
        int teamStart = (preferJnpr && m_licensedLabels.Count >= 8) ? 4 : 0;
        int teamEnd = Mathf.Min(m_licensedLabels.Count, teamStart + 4);
        for (int i = teamStart; i < teamEnd && picks.Count < MaxBotPartners; i++)
        {
            if (!string.Equals(m_licensedLabels[i], localKey, StringComparison.OrdinalIgnoreCase))
                picks.Add(i);
        }
        for (int i = 0; i < m_licensedLabels.Count && picks.Count < MaxBotPartners; i++)
        {
            if (!string.Equals(m_licensedLabels[i], localKey, StringComparison.OrdinalIgnoreCase) && !picks.Contains(i))
                picks.Add(i);
        }

        ClearAllBotPartners();
        int spawned = 0;
        for (int s = 0; s < picks.Count && s < MaxBotPartners; s++)
        {
            string dummy;
            if (SpawnOrReplaceBotInSlotSolo(s, picks[s], local, out dummy))
                spawned++;
        }

        msg = spawned > 0
            ? ("Equipe invocada (" + spawned + " parceiras IA)!")
            : "Não foi possível invocar a equipe.";
        return spawned > 0;
    }

    public void RemoveBotSlot(int slotIndex)
    {
        if (slotIndex < 0 || slotIndex >= MaxBotPartners) return;
        BotPartnerSlot slot = m_bots[slotIndex];
        if (slot == null) return;
        if (slot.Root != null)
        {
            UnityEngine.Object.Destroy(slot.Root);
            slot.Root = null;
        }
        slot.Anim = null;
        slot.HeroName = "";
        slot.CharacterIndex = -1;
        slot.IdleClip = null;
        slot.RunClip = null;
        slot.AttackClip = null;
        slot.CurrentAnimMode = -1;
        slot.CurrentTarget = null;
    }

    public void ClearBotPartner()
    {
        ClearAllBotPartners();
    }

    public void ClearAllBotPartners()
    {
        for (int i = 0; i < MaxBotPartners; i++)
            RemoveBotSlot(i);
    }

    static void CacheBotSlotAnimations(BotPartnerSlot slot)
    {
        if (slot == null || slot.Anim == null) return;
        slot.IdleClip = null;
        slot.RunClip = null;
        slot.AttackClip = null;

        foreach (AnimationState st in slot.Anim)
        {
            if (st == null || string.IsNullOrEmpty(st.name)) continue;
            string n = st.name.ToLowerInvariant();
            if (slot.AttackClip == null && (n.Contains("attack") || n.Contains("heavy") || n.Contains("light") || n.Contains("combo")))
                slot.AttackClip = st.name;
            else if (slot.RunClip == null && (n.Contains("run") || n.Contains("sprint") || n.Contains("jog")))
                slot.RunClip = st.name;
            else if (slot.IdleClip == null && n.Contains("idle"))
                slot.IdleClip = st.name;
        }
    }

    void UpdateAllBotPartnersAI(PlayerCharacter local)
    {
        if (local == null) return;
        float dt = Time.deltaTime;
        if (dt <= 0.0001f) return;

        for (int i = 0; i < MaxBotPartners; i++)
        {
            BotPartnerSlot slot = m_bots[i];
            if (slot != null && slot.Root != null)
                UpdateBotSlotAI(i, slot, local, dt);
        }
    }

    void UpdateBotSlotAI(int slotIndex, BotPartnerSlot slot, PlayerCharacter local, float dt)
    {
        Vector3 botPos = slot.Root.transform.position;
        Vector3 playerPos = local.transform.position;
        Vector3 formationOffset = GetSlotFormationOffset(slotIndex, local.transform);

        // Se o jogador se distanciou demais (> 26m), teleporta o bot para perto
        if ((playerPos - botPos).sqrMagnitude > 26f * 26f)
        {
            botPos = playerPos + formationOffset + Vector3.up * 0.1f;
            slot.Root.transform.position = botPos;
        }

        GrimmCharacter targetGrimm = FindTargetGrimmForSlot(slotIndex, playerPos, botPos, 18f);
        slot.CurrentTarget = targetGrimm;
        bool moving = false;
        bool attacking = false;

        if (slot.AttackCooldown > 0f)
            slot.AttackCooldown -= dt;

        if (targetGrimm != null)
        {
            // Espalha os bots em angulos diferentes ao redor do Grimm para nao empilharem
            float angleRad = slotIndex * 2.094395f;
            Vector3 flankPoint = targetGrimm.transform.position + new Vector3(Mathf.Cos(angleRad), 0f, Mathf.Sin(angleRad)) * 1.45f;
            Vector3 toEnemy = targetGrimm.transform.position - botPos;
            toEnemy.y = 0f;
            float enemyDist = toEnemy.magnitude;

            Vector3 toFlank = flankPoint - botPos;
            toFlank.y = 0f;

            if (toEnemy.sqrMagnitude > 0.01f)
            {
                Quaternion wantRot = Quaternion.LookRotation(toEnemy.normalized, Vector3.up);
                slot.Root.transform.rotation = Quaternion.Slerp(slot.Root.transform.rotation, wantRot, dt * 11f);
            }

            if (enemyDist > 2.25f)
            {
                moving = true;
                Vector3 moveDir = toFlank.sqrMagnitude > 0.05f ? toFlank.normalized : toEnemy.normalized;
                botPos += moveDir * (7.5f * dt);
            }
            else
            {
                attacking = true;
                if (slot.AttackCooldown <= 0f)
                {
                    slot.AttackCooldown = 0.62f;
                    DealBotDamageToGrimm(targetGrimm);
                }
            }
        }
        else
        {
            Vector3 followAnchor = playerPos + formationOffset;
            Vector3 toFollow = followAnchor - botPos;
            toFollow.y = 0f;
            float dist = toFollow.magnitude;
            if (dist > 0.65f)
            {
                moving = true;
                float spd = Mathf.Clamp(dist * 3.2f, 3.0f, 8.2f);
                botPos += toFollow.normalized * (spd * dt);
                Quaternion wantRot = Quaternion.LookRotation(toFollow.normalized, Vector3.up);
                slot.Root.transform.rotation = Quaternion.Slerp(slot.Root.transform.rotation, wantRot, dt * 9f);
            }
        }

        RaycastHit hit;
        if (Physics.Raycast(botPos + Vector3.up * 1.8f, Vector3.down, out hit, 6f))
            botPos.y = Mathf.Lerp(botPos.y, hit.point.y, dt * 16f);
        else
            botPos.y = Mathf.Lerp(botPos.y, playerPos.y, dt * 8f);

        slot.Root.transform.position = botPos;
        PlayBotSlotAnim(slot, moving, attacking);
    }

    GrimmCharacter FindTargetGrimmForSlot(int slotIndex, Vector3 playerPos, Vector3 botPos, float maxRadius)
    {
        GameManager gm = GameBridge.GameManager;
        List<BaseEntity> entities = gm != null ? gm.Entities : null;
        if (entities == null) return null;

        GrimmCharacter best = null;
        float bestScore = float.MaxValue;
        float maxPlayerSqr = maxRadius * maxRadius;

        for (int i = 0; i < entities.Count; i++)
        {
            GrimmCharacter g = entities[i] as GrimmCharacter;
            if (g == null || g.IsDead || !g.gameObject.activeInHierarchy) continue;
            if ((g.transform.position - playerPos).sqrMagnitude > maxPlayerSqr) continue;

            float score = (g.transform.position - botPos).sqrMagnitude;
            for (int prev = 0; prev < slotIndex; prev++)
            {
                if (m_bots[prev] != null && m_bots[prev].Root != null && m_bots[prev].CurrentTarget == g)
                    score += 36f; // Prefere distribuir alvos diferentes entre os bots quando houver varios Grimm
            }

            if (score < bestScore)
            {
                bestScore = score;
                best = g;
            }
        }
        return best;
    }

    void DealBotDamageToGrimm(GrimmCharacter grimm)
    {
        if (grimm == null || grimm.IsDead || grimm.Stats == null) return;
        int dmg = 65;
        bool killed = grimm.Stats.CalculateDamage(dmg, null);
        PushDamagePopup(GetGrimmHeadAnchor(grimm), dmg, false);

        if ((killed || grimm.Stats.CurrentHealth <= 0f) && !grimm.IsDead)
        {
            GameManager gm = GameBridge.GameManager;
            PlayerCharacter lp = gm != null ? gm.LocalPlayer : null;
            try
            {
                if (gm != null && lp != null)
                    gm.EntityKilled(grimm, lp, new List<BaseEntity>(0), null);
            }
            catch { }
        }
    }

    static void PlayBotSlotAnim(BotPartnerSlot slot, bool moving, bool attacking)
    {
        if (slot == null || slot.Anim == null) return;
        int mode = attacking ? 2 : (moving ? 1 : 0);
        string bestClip = mode == 2 ? slot.AttackClip : (mode == 1 ? slot.RunClip : slot.IdleClip);
        if (string.IsNullOrEmpty(bestClip)) return;

        if (slot.CurrentAnimMode != mode || !slot.Anim.IsPlaying(bestClip))
        {
            slot.CurrentAnimMode = mode;
            slot.Anim[bestClip].wrapMode = attacking ? WrapMode.Once : WrapMode.Loop;
            slot.Anim.CrossFade(bestClip, 0.14f);
        }
    }

    public void Dispose()
    {
        ReleaseSoloPause();
        RestoreSandboxOverrides();
        ClearAllBotPartners();
        ClearPopups();
        m_grimmCount = 0;
    }
}
