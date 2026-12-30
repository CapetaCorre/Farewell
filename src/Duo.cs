using System;
using UnityEngine;
using System.Collections.Generic;

internal sealed class Duo
{
    public bool direction = true, aura = true, special = true;
    public bool showDistance = true, compactMode = false, reduceMotion = false;
    public bool menuOpen = false;
    public bool synergyAlert = true;
    public float scale = 1f, opacity = 1f;
    public int lowAuraThreshold = 25;

    public delegate void SynergyCallback();
    public SynergyCallback OnSynergyReady;

    const byte EventCode = 176;
    const string Signature = "Farewell/1";
    const int HysteresisMargin = 4;

    bool share;
    PlayerCharacter partner;
    int actor, view;

    // Aura e especial recebidos, por jogador: em sala de 3 ou 4 cada aliado manda os seus.
    struct RemoteState { public int View, Aura; public bool Ready; public float Expires; }
    readonly Dictionary<int, RemoteState> remote = new Dictionary<int, RemoteState>(4);

    // Estado visual suave (atualizado por quadro)
    Vector2 smoothEdgePos;
    bool hasSmoothPos;
    float smoothAngle;
    bool hasSmoothAngle;

    // Estado de alertas com histerese e transicao
    bool wasLowAura;
    float lowAuraPulseTimer;
    bool wasSpecialReady;
    float specialToastTimer;
    bool lastDataValid;
    bool localSpecialReady;
    bool wasSynergyReady;

    // Cenarios de teste (F6)
    int previewScenario;
    static readonly string[] ScenarioNames =
    {
        "ATRÁS DA CÂMERA",
        "CANTO SUPERIOR",
        "AURA CRÍTICA",
        "ESPECIAL PRONTO",
        "PARCEIRO CAÍDO",
        "DADOS AUSENTES"
    };

    // Texturas vetoriais procedurais (cache)
    Texture2D arrowTex;
    Texture2D badgeTex;
    Texture2D ringTex;
    GUIStyle labelStyle;
    GUIStyle smallStyle;
    GUIStyle badgeStyle;
    readonly GUIContent tmpContent = new GUIContent();
    int pinnedActorId;
    public int PinnedActorId { get { return pinnedActorId; } set { pinnedActorId = value; } }

    struct AllyCardData
    {
        public bool valid;
        public int actorId;
        public string initial;
        public string name;
        public Color accent;
        public int aura;
        public bool full;
        public bool down;
        public float dist;
        public string statusText;
        public Texture2D portrait;
    }
    readonly AllyCardData[] squadCards = new AllyCardData[3];
    int squadCount;

    public string PinnedAllyName
    {
        get
        {
            if (pinnedActorId <= 0) return "Automático";
            for (int i = 0; i < squadCount; i++)
                if (squadCards[i].valid && squadCards[i].actorId == pinnedActorId)
                    return squadCards[i].name;
            return "ID " + pinnedActorId;
        }
    }

    public string CyclePinnedAlly()
    {
        if (squadCount <= 0)
        {
            pinnedActorId = 0;
            return "";
        }
        if (pinnedActorId <= 0)
        {
            pinnedActorId = squadCards[0].actorId;
            return squadCards[0].name;
        }
        for (int i = 0; i < squadCount; i++)
        {
            if (squadCards[i].actorId == pinnedActorId)
            {
                if (i + 1 < squadCount)
                {
                    pinnedActorId = squadCards[i + 1].actorId;
                    return squadCards[i + 1].name;
                }
                pinnedActorId = 0;
                return "";
            }
        }
        pinnedActorId = 0;
        return "";
    }

    // Caches anti-GC / anti-CPU (OnGUI roda 2+ vezes por quadro)
    static readonly GUIContent s_tmpContent = new GUIContent();
    static GUIStyle s_noticeStyle;
    static int s_noticeFontSize = -1;
    PlayerCharacter cachedPartner;
    Color cachedAccent = new Color(0.45f, 0.86f, 1f);
    string cachedEmblem = "D";
    float nextOcclusionAt;
    bool cachedOccluded;
    readonly object[] sendPayload = new object[4];
    readonly RaiseEventOptions sendOpts = new RaiseEventOptions();
    string bannerText = "";
    string bannerMode, bannerRolled;
    int bannerSecs = int.MinValue;

    static GUIContent Tmp(string text)
    {
        s_tmpContent.text = text;
        return s_tmpContent;
    }

    public int PreviewScenario { get { return previewScenario; } }
    public string PreviewScenarioName { get { return ScenarioNames[previewScenario % ScenarioNames.Length]; } }

    public int CyclePreviewScenario()
    {
        previewScenario = (previewScenario + 1) % ScenarioNames.Length;
        lowAuraPulseTimer = 1.2f;
        specialToastTimer = 2.8f;
        return previewScenario;
    }

    public bool ToggleSharing()
    {
        share = !share;
        if (share) PhotonNetwork.OnEventCall += Receive;
        else Dispose();
        return share;
    }

    public void Dispose()
    {
        PhotonNetwork.OnEventCall -= Receive;
        share = false;
        Clear();
        DestroyTextures();
    }

    public void Clear()
    {
        partner = null;
        cachedPartner = null;
        actor = view = 0;
        remote.Clear();
        hasSmoothPos = false;
        hasSmoothAngle = false;
        wasLowAura = false;
        wasSpecialReady = false;
        lastDataValid = false;
        localSpecialReady = false;
        wasSynergyReady = false;
        lowAuraPulseTimer = 0f;
        specialToastTimer = 0f;
        squadCount = 0;
    }

    void DestroyTextures()
    {
        if (arrowTex) { UnityEngine.Object.Destroy(arrowTex); arrowTex = null; }
        if (badgeTex) { UnityEngine.Object.Destroy(badgeTex); badgeTex = null; }
        if (ringTex) { UnityEngine.Object.Destroy(ringTex); ringTex = null; }
    }

    static bool PrivatePair()
    {
        return PhotonNetwork.inRoom && !PhotonNetwork.offlineMode && PhotonNetwork.room != null
            && !PhotonNetwork.room.visible && PhotonNetwork.room.playerCount >= 2 && PhotonNetwork.room.playerCount <= 4;
    }

    // Coleta de dados (chamada a ~250 ms pelo Luz.cs)
    public void Update(PlayerCharacter local, List<PlayerCharacter> players, SkinManager skins = null, DuoSkinSync skinSync = null)
    {
        if (players == null || players.Count < 2) { Clear(); return; }
        // Atualiza mini-cards compactos para até 3 aliados (Formação de Quatro)
        squadCount = 0;
        for (int i = 0; i < players.Count && squadCount < 3; i++)
        {
            PlayerCharacter p = players[i];
            if (!p || p == local || p.Data == null) continue;
            AllyCardData cd = new AllyCardData();
            cd.valid = true;
            cd.actorId = p.Data.PhotonPlayerID;
            string pname = p.name; // .name copia a string a cada leitura
            cd.name = pname;
            cd.initial = GetPartnerInitial(pname);
            cd.accent = GetPartnerColor(pname);
            cd.down = p.IsDead;
            cd.dist = local ? Vector3.Distance(local.transform.position, p.transform.position) : 0f;
            bool own = p.photonView && p.photonView.isMine;
            RemoteState rs;
            if (p.Stats && own)
            {
                cd.aura = p.Stats.MaxShield > 0 ? Mathf.RoundToInt(p.Stats.ShieldPercentage * 100) : -1;
                cd.full = p.Stats.MaxSpecial > 0 && p.Stats.CurrentSpecial >= p.Stats.MaxSpecial;
            }
            else if (p.photonView && TryRemote(cd.actorId, p.photonView.viewID, out rs))
            {
                cd.aura = rs.Aura;
                cd.full = rs.Ready;
            }
            else
            {
                cd.aura = -1;
                cd.full = false;
            }
            cd.statusText = cd.down
                ? "RESGATE"
                : (cd.full ? "★ " : "") + (cd.aura >= 0 ? cd.aura + "% " : "") + Mathf.RoundToInt(cd.dist) + "m";
            // Tenta carregar foto real (preview.png) da skin mod do aliado
            cd.portrait = null;
            if (p.Data != null && skins != null && skinSync != null)
            {
                string skinId = skinSync.GetRemoteSkin(p.Data.PhotonPlayerID);
                if (!string.IsNullOrEmpty(skinId))
                {
                    var entry = skins.GetEntry(skinId);
                    if (entry != null && entry.Thumbnail) cd.portrait = entry.Thumbnail;
                }
            }
            squadCards[squadCount++] = cd;
        }

        PlayerCharacter next = null;
        if (pinnedActorId > 0)
        {
            for (int i = 0; i < players.Count; i++)
            {
                if (players[i] && players[i] != local && players[i].Data != null && players[i].Data.PhotonPlayerID == pinnedActorId)
                {
                    next = players[i];
                    break;
                }
            }
        }
        if (!next && partner && partner != local && players.Contains(partner))
            next = partner;
        if (!next)
        {
            for (int i = 0; i < players.Count; i++)
            {
                if (players[i] && players[i] != local) { next = players[i]; break; }
            }
        }
        partner = next;
        if (!partner || partner == local || partner.Data == null || !partner.photonView)
        {
            Clear();
            return;
        }
        if (actor != partner.Data.PhotonPlayerID || view != partner.photonView.viewID)
            hasSmoothPos = false;
        actor = partner.Data.PhotonPlayerID;
        view = partner.photonView.viewID;

        if (local && local.Stats)
            localSpecialReady = local.Stats.MaxSpecial > 0 && local.Stats.CurrentSpecial >= local.Stats.MaxSpecial;
        else
            localSpecialReady = false;

        if (!share || !PrivatePair() || actor <= 0 || actor == PhotonNetwork.player.ID || !local || !local.Stats || !local.photonView) return;
        var stats = local.Stats;
        int value = stats.MaxShield > 0 ? Mathf.RoundToInt(stats.ShieldPercentage * 100) : -1;
        bool full = stats.MaxSpecial > 0 && stats.CurrentSpecial >= stats.MaxSpecial;
        sendPayload[0] = Signature;
        sendPayload[1] = local.photonView.viewID;
        sendPayload[2] = value;
        sendPayload[3] = full;
        // Sem alvo = todos os outros da sala. Antes ia so para o aliado escolhido, e com 3 ou 4 jogadores
        // quem nao se escolheu mutuamente nunca via a aura.
        PhotonNetwork.RaiseEvent(EventCode, sendPayload, false, sendOpts);
    }

    void Receive(byte code, object payload, int sender)
    {
        if (code != EventCode || sender <= 0 || !share || !PrivatePair()) return;
        var data = payload as object[];
        if (data == null || data.Length != 4 || !Signature.Equals(data[0]) || !(data[1] is int)
            || !(data[2] is int) || !(data[3] is bool)) return;
        int val = (int)data[2];
        if (val < -1 || val > 100) return;
        if (remote.Count >= 8 && !remote.ContainsKey(sender)) remote.Clear();
        remote[sender] = new RemoteState { View = (int)data[1], Aura = val, Ready = (bool)data[3], Expires = Time.realtimeSinceStartup + 2f };
    }

    // O viewID confirma que o estado e do personagem atual daquele jogador, e nao de um ja destruido.
    bool TryRemote(int actorId, int viewId, out RemoteState rs)
    {
        rs = new RemoteState();
        return share && remote.TryGetValue(actorId, out rs) && rs.View == viewId
            && Time.realtimeSinceStartup < rs.Expires && PrivatePair();
    }

    // Textos do HUD: OnGUI roda 2+ vezes por quadro e os numeros mudam poucas vezes por segundo.
    struct TextMemo
    {
        int kind, a, b;
        string label, text;
        public string Get(int k, int x, int y, string l)
        {
            if (text != null && k == kind && x == a && y == b && string.Equals(l, label)) return text;
            kind = k; a = x; b = y; label = l;
            switch (k)
            {
                case 0: text = y + "m"; break;
                case 1: text = x + "%"; break;
                case 2: text = x + "% · " + y + "m"; break;
                case 3: text = "RESGATE " + y + "m"; break;
                case 4: text = x + "% " + y + "m"; break;
                case 5: text = x + "% "; break;
                case 6: text = l + " CAÍDO"; break;
                case 7: text = l + "  ·  AURA " + x + "%  ·  ESPECIAL PRONTO"; break;
                case 8: text = l + "  ·  AURA " + x + "%"; break;
                default: text = l + "  ·  ESPECIAL PRONTO"; break;
            }
            return text;
        }
    }
    TextMemo edgeText, worldText, bannerMemo;

    // Atualizacao visual por quadro
    public void Draw(Camera camera)
    {
        if (!camera || !partner) return;

        bool isDown = partner.IsDead;
        bool own = partner.photonView && partner.photonView.isMine;
        int value = -1;
        bool full = false;
        bool dataValid = false;
        RemoteState rs;

        if (partner.Stats && own)
        {
            value = partner.Stats.MaxShield > 0 ? Mathf.RoundToInt(partner.Stats.ShieldPercentage * 100) : -1;
            full = partner.Stats.MaxSpecial > 0 && partner.Stats.CurrentSpecial >= partner.Stats.MaxSpecial;
            dataValid = true;
        }
        else if (TryRemote(actor, view, out rs))
        {
            value = rs.Aura;
            full = rs.Ready;
            dataValid = true;
        }

        UpdateAlertTimers(dataValid && !isDown, value, full);

        Vector3 headPos = partner.transform.position + Vector3.up * (isDown ? 0.6f : 1.7f);
        Vector3 vp = camera.WorldToViewportPoint(headPos);
        float dist = Vector3.Distance(camera.transform.position, partner.transform.position);

        Vector2 delta = new Vector2((vp.x - 0.5f) * Screen.width, (0.5f - vp.y) * Screen.height);
        bool outside = vp.z <= 0f || vp.x < 0.03f || vp.x > 0.97f || vp.y < 0.04f || vp.y > 0.96f;
        if (vp.z < 0f) delta = -delta;
        if (delta.sqrMagnitude < 1f) delta = Vector2.down;

        if (!ReferenceEquals(partner, cachedPartner))
        {
            cachedPartner = partner;
            string pname = partner.name;
            cachedAccent = GetPartnerColor(pname);
            cachedEmblem = GetPartnerInitial(pname);
        }
        Color accent = cachedAccent;
        string emblem = cachedEmblem;
        string label = isDown ? "RESGATE" : "DUPLA";

        Vector2 screenPos = new Vector2(vp.x * Screen.width, (1f - vp.y) * Screen.height);
        bool occluded = false;
        if (!outside && vp.z > 0f && dist > 3f)
        {
            // Raycast throttled (~8x/s) em vez de 1 por chamada de OnGUI
            float nowT = Time.realtimeSinceStartup;
            if (nowT >= nextOcclusionAt)
            {
                nextOcclusionAt = nowT + 0.125f;
                cachedOccluded = false;
                Vector3 toPartner = headPos - camera.transform.position;
                RaycastHit hit;
                if (Physics.Raycast(camera.transform.position, toPartner.normalized, out hit, toPartner.magnitude - 0.8f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) // gatilho invisivel nao tapa ninguem
                {
                    if (hit.transform && !hit.transform.IsChildOf(partner.transform))
                        cachedOccluded = true;
                }
            }
            occluded = cachedOccluded;
        }

        DrawHud(outside, delta, screenPos, dist, occluded, isDown, value, full, dataValid, accent, emblem, label);
        if (squadCount > 1)
            DrawSquadCards(Mathf.Clamp(Screen.height / 1080f, 0.65f, 2f) * Mathf.Clamp(scale, 0.6f, 1.8f), Mathf.Clamp01(opacity) * (menuOpen ? 0.35f : 1f));
    }

    void DrawSquadCards(float uiScale, float alpha)
    {
        if (alpha <= 0.02f || squadCount <= 0) return;
        EnsureStyles();
        EnsureTextures();

        float cardW = 148f * uiScale;
        float cardH = 34f * uiScale;
        float gap = 6f * uiScale;
        float startX = Mathf.Max(14f, Screen.width * 0.015f);
        float startY = Screen.height * 0.32f;

        Color saved = GUI.color;
        for (int i = 0; i < squadCount; i++)
        {
            AllyCardData cd = squadCards[i];
            if (!cd.valid) continue;
            bool isPinned = pinnedActorId > 0 && cd.actorId == pinnedActorId;
            Rect r = new Rect(startX, startY + i * (cardH + gap), cardW, cardH);

            GUI.color = cd.down
                ? new Color(0.28f, 0.04f, 0.05f, 0.90f * alpha)
                : new Color(0.03f, 0.045f, 0.075f, 0.84f * alpha);
            GUI.DrawTexture(r, Texture2D.whiteTexture);

            Color accent = cd.down ? new Color(1f, 0.32f, 0.28f, alpha) : new Color(cd.accent.r, cd.accent.g, cd.accent.b, alpha);
            GUI.color = accent;
            GUI.DrawTexture(new Rect(r.x, r.y, Mathf.Max(3f, 4f * uiScale), r.height), Texture2D.whiteTexture);

            if (isPinned)
            {
                GUI.color = new Color(1f, 0.88f, 0.38f, 0.95f * alpha);
                GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1.5f), Texture2D.whiteTexture);
            }

            float bsz = 26f * uiScale;
            Rect br = new Rect(r.x + 7f * uiScale, r.y + (r.height - bsz) * 0.5f, bsz, bsz);
            if (cd.portrait)
            {
                GUI.color = new Color(0.05f, 0.06f, 0.09f, 0.96f * alpha);
                GUI.DrawTexture(new Rect(br.x - 1f, br.y - 1f, br.width + 2f, br.height + 2f), Texture2D.whiteTexture);
                GUI.color = new Color(1f, 1f, 1f, alpha);
                GUI.DrawTexture(br, cd.portrait, ScaleMode.ScaleAndCrop);
                GUI.color = accent;
                GUI.DrawTexture(new Rect(br.x - 1f, br.yMax - 1f, br.width + 2f, 2f), Texture2D.whiteTexture);
            }
            else
            {
                GUI.color = new Color(0.06f, 0.08f, 0.12f, 0.95f * alpha);
                GUI.DrawTexture(br, badgeTex);
                GUI.color = accent;
                GUI.DrawTexture(br, ringTex);
                badgeStyle.fontSize = Mathf.Clamp(Mathf.RoundToInt(11f * uiScale), 9, 18);
                GUI.color = new Color(1f, 1f, 1f, alpha);
                GUI.Label(br, cd.down ? "+" : cd.initial, badgeStyle);
            }

            float barX = br.xMax + 7f * uiScale;
            float barW = r.xMax - barX - 8f * uiScale;
            float barH = Mathf.Max(4f, 5f * uiScale);
            Rect barBg = new Rect(barX, r.y + r.height - barH - 6f * uiScale, barW, barH);
            GUI.color = new Color(1f, 1f, 1f, 0.14f * alpha);
            GUI.DrawTexture(barBg, Texture2D.whiteTexture);
            if (!cd.down && cd.aura >= 0)
            {
                float frac = Mathf.Clamp01(cd.aura / 100f);
                GUI.color = cd.aura <= lowAuraThreshold ? new Color(1f, 0.42f, 0.32f, alpha) : accent;
                GUI.DrawTexture(new Rect(barBg.x, barBg.y, barBg.width * frac, barH), Texture2D.whiteTexture);
            }

            smallStyle.fontSize = Mathf.Clamp(Mathf.RoundToInt(11f * uiScale), 9, 18);
            GUI.color = cd.full ? new Color(1f, 0.88f, 0.38f, alpha) : new Color(0.95f, 0.97f, 1f, alpha);
            tmpContent.text = cd.statusText ?? "";
            GUI.Label(new Rect(barX, r.y + 3f * uiScale, barW, 18f * uiScale), tmpContent, smallStyle);
        }
        GUI.color = saved;
    }

    public void DrawPreview()
    {
        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
        if (lowAuraPulseTimer > 0f) lowAuraPulseTimer = Mathf.Max(0f, lowAuraPulseTimer - dt);
        if (specialToastTimer > 0f) specialToastTimer = Mathf.Max(0f, specialToastTimer - dt);

        bool outside = true;
        bool isDown = false;
        bool occluded = false;
        bool dataValid = true;
        int value = 72;
        bool full = false;
        float dist = 18.4f;
        Vector2 delta = new Vector2(0f, 1f);
        Vector2 screenPos = new Vector2(Screen.width * 0.52f, Screen.height * 0.42f);
        Color accent = new Color(0.92f, 0.24f, 0.28f); // Ruby
        string emblem = "R";

        switch (previewScenario)
        {
            case 0: // Atras da camera
                delta = new Vector2(0.08f, 1f);
                value = 64;
                break;
            case 1: // Canto superior direito
                delta = new Vector2(1f, -0.58f);
                value = 82;
                dist = 26.2f;
                break;
            case 2: // Aura critica
                delta = new Vector2(0.95f, -0.25f);
                value = Mathf.Max(0, lowAuraThreshold - 4);
                lowAuraPulseTimer = Mathf.PingPong(Time.unscaledTime * 1.4f, 1f);
                break;
            case 3: // Especial pronto
                delta = new Vector2(-0.92f, -0.30f);
                value = 88;
                full = true;
                specialToastTimer = 2.0f;
                break;
            case 4: // Parceiro caido
                delta = new Vector2(0.85f, 0.45f);
                isDown = true;
                value = 0;
                dist = 14.8f;
                break;
            case 5: // Dados ausentes / expirados
                delta = new Vector2(1f, -0.35f);
                dataValid = false;
                value = -1;
                full = false;
                break;
        }

        DrawHud(outside, delta, screenPos, dist, occluded, isDown, value, full, dataValid, accent, emblem, "PRÉVIA · " + PreviewScenarioName);
    }

    void UpdateAlertTimers(bool dataValid, int value, bool full)
    {
        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
        if (lowAuraPulseTimer > 0f) lowAuraPulseTimer = Mathf.Max(0f, lowAuraPulseTimer - dt);
        if (specialToastTimer > 0f) specialToastTimer = Mathf.Max(0f, specialToastTimer - dt);

        if (!dataValid)
        {
            lastDataValid = false;
            wasLowAura = false;
            wasSpecialReady = false;
            return;
        }

        if (value >= 0)
        {
            bool isLow = wasLowAura
                ? value < lowAuraThreshold + HysteresisMargin
                : value <= lowAuraThreshold;
            if (isLow && !wasLowAura && lastDataValid)
                lowAuraPulseTimer = reduceMotion ? 0f : 1.4f;
            wasLowAura = isLow;
        }
        else
        {
            wasLowAura = false;
        }

        if (full && !wasSpecialReady && lastDataValid)
            specialToastTimer = 3.0f;
        wasSpecialReady = full;
        lastDataValid = true;
    }

    void DrawHud(
        bool outside,
        Vector2 delta,
        Vector2 screenPos,
        float dist,
        bool occluded,
        bool isDown,
        int value,
        bool full,
        bool dataValid,
        Color accent,
        string emblem,
        string label)
    {
        EnsureTextures();
        EnsureStyles();

        float uiScale = Mathf.Clamp(Screen.height / 1080f, 0.65f, 2f) * Mathf.Clamp(scale, 0.6f, 1.8f);
        float alpha = Mathf.Clamp01(opacity) * (menuOpen ? 0.35f : 1f);
        if (alpha <= 0.02f) return;

        bool isLowAura = aura && dataValid && !isDown && value >= 0
            && (wasLowAura ? value < lowAuraThreshold + HysteresisMargin : value <= lowAuraThreshold);
        bool isSpecial = special && dataValid && !isDown && full;
        bool isSynergy = synergyAlert && isSpecial && (localSpecialReady || label.StartsWith("PRÉVIA", StringComparison.Ordinal));
        if (isSynergy && !wasSynergyReady)
        {
            if (OnSynergyReady != null) OnSynergyReady();
        }
        wasSynergyReady = isSynergy;

        Color savedColor = GUI.color;

        if (direction && (outside || isDown))
        {
            Vector2 targetPos = ClampToSafeEdge(delta, uiScale);
            if (!hasSmoothPos || reduceMotion)
            {
                smoothEdgePos = targetPos;
                hasSmoothPos = true;
            }
            else
            {
                float t = 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime);
                smoothEdgePos = Vector2.Lerp(smoothEdgePos, targetPos, t);
            }

            float targetAngle = Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg;
            if (!hasSmoothAngle || reduceMotion)
            {
                smoothAngle = targetAngle;
                hasSmoothAngle = true;
            }
            else
            {
                float t = 1f - Mathf.Exp(-16f * Time.unscaledDeltaTime);
                smoothAngle = Mathf.LerpAngle(smoothAngle, targetAngle, t);
            }

            DrawEdgeMarker(smoothEdgePos, smoothAngle, uiScale, alpha, dist, isDown, value, dataValid, isLowAura, isSpecial, accent, emblem);
        }
        else if (!outside && (isDown || occluded || dist > 12f || !compactMode))
        {
            DrawWorldMarker(screenPos, uiScale, alpha, dist, occluded, isDown, value, dataValid, isLowAura, isSpecial, accent, emblem);
        }

        // Alertas combinados na parte inferior central (sem sobrepor HUD de combate)
        if (isDown)
        {
            DrawBottomBanner(uiScale, alpha, bannerMemo.Get(6, 0, 0, label), new Color(1f, 0.38f, 0.34f), true);
        }
        else if (isSynergy)
        {
            float pulse = !reduceMotion ? 1f + Mathf.Sin(Time.unscaledTime * 8f) * 0.04f : 1f;
            DrawBottomBanner(uiScale * pulse, alpha, "★ DUPLA PRONTA ★", new Color(1f, 0.88f, 0.32f), false);
        }
        else if (isLowAura && isSpecial)
        {
            float pulse = (!reduceMotion && lowAuraPulseTimer > 0f) ? 1f + Mathf.Sin(Time.unscaledTime * 10f) * 0.06f : 1f;
            DrawBottomBanner(uiScale * pulse, alpha, bannerMemo.Get(7, value, 0, label), new Color(1f, 0.68f, 0.36f), false);
        }
        else if (isLowAura)
        {
            float pulse = (!reduceMotion && lowAuraPulseTimer > 0f) ? 1f + Mathf.Sin(Time.unscaledTime * 10f) * 0.08f : 1f;
            DrawBottomBanner(uiScale * pulse, alpha, bannerMemo.Get(8, value, 0, label), new Color(1f, 0.48f, 0.38f), false);
        }
        else if (isSpecial && (specialToastTimer > 0f || !compactMode))
        {
            DrawBottomBanner(uiScale, alpha, bannerMemo.Get(9, 0, 0, label), new Color(1f, 0.88f, 0.38f), false);
        }

        GUI.color = savedColor;
    }

    Vector2 ClampToSafeEdge(Vector2 delta, float uiScale)
    {
        Vector2 center = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        float marginX = Mathf.Max(78f * uiScale, Screen.width * 0.045f);
        float marginY = Mathf.Max(72f * uiScale, Screen.height * 0.065f);

        float ratio = Mathf.Max(
            Mathf.Abs(delta.x) / Mathf.Max(1f, center.x - marginX),
            Mathf.Abs(delta.y) / Mathf.Max(1f, center.y - marginY));
        Vector2 pos = center + delta / Mathf.Max(0.001f, ratio);

        // Evita minimapa (canto superior esquerdo)
        if (pos.y < Screen.height * 0.28f && pos.x < Screen.width * 0.22f)
            pos.y = Screen.height * 0.30f;

        // Evita HUD de combate (canto inferior direito)
        if (pos.y > Screen.height * 0.72f && pos.x > Screen.width * 0.72f)
            pos.y = Screen.height * 0.69f;

        return pos;
    }

    void DrawEdgeMarker(
        Vector2 pos,
        float angleDeg,
        float uiScale,
        float alpha,
        float dist,
        bool isDown,
        int value,
        bool dataValid,
        bool isLowAura,
        bool isSpecial,
        Color accent,
        string emblem)
    {
        float badgeSize = 44f * uiScale;
        float arrowSize = 26f * uiScale;
        float orbit = badgeSize * 0.68f;

        Color ringColor = isDown
            ? new Color(1f, 0.28f, 0.26f, alpha)
            : isLowAura
                ? new Color(1f, 0.45f, 0.34f, alpha)
                : isSpecial
                    ? new Color(1f, 0.88f, 0.38f, alpha)
                    : new Color(accent.r, accent.g, accent.b, alpha);

        // Fundo circular escuro com contorno (legivel em fundo claro ou escuro)
        Rect badgeRect = new Rect(pos.x - badgeSize * 0.5f, pos.y - badgeSize * 0.5f, badgeSize, badgeSize);
        GUI.color = new Color(0.04f, 0.05f, 0.08f, 0.88f * alpha);
        GUI.DrawTexture(badgeRect, badgeTex);

        // Anel colorido de aura (ou contorno de alerta)
        GUI.color = dataValid || isDown ? ringColor : new Color(0.75f, 0.80f, 0.88f, 0.65f * alpha);
        GUI.DrawTexture(badgeRect, ringTex);

        // Emblema central reto (nunca gira)
        badgeStyle.fontSize = Mathf.Clamp(Mathf.RoundToInt(20f * uiScale), 12, 34);
        GUI.color = isDown ? new Color(1f, 0.92f, 0.88f, alpha) : new Color(1f, 1f, 1f, alpha);
        GUI.Label(badgeRect, isDown ? "+" : emblem, badgeStyle);

        // Apenas a seta gira ao redor do emblema
        float rad = angleDeg * Mathf.Deg2Rad;
        Vector2 arrowPos = pos + new Vector2(Mathf.Cos(rad), Mathf.Sin(rad)) * orbit;
        Rect arrowRect = new Rect(arrowPos.x - arrowSize * 0.5f, arrowPos.y - arrowSize * 0.5f, arrowSize, arrowSize);
        Matrix4x4 savedMat = GUI.matrix;
        GUIUtility.RotateAroundPivot(angleDeg, arrowPos);
        GUI.color = isDown ? new Color(1f, 0.32f, 0.28f, alpha) : new Color(1f, 1f, 1f, alpha);
        GUI.DrawTexture(arrowRect, arrowTex);
        GUI.matrix = savedMat;

        // Etiqueta inferior opcional (distancia / aura)
        if (!compactMode || isDown || isLowAura)
        {
            string sub = "";
            if (isDown)
                sub = showDistance ? edgeText.Get(3, 0, Mathf.RoundToInt(dist), null) : "RESGATE";
            else if (dataValid && aura && value >= 0 && showDistance)
                sub = edgeText.Get(2, value, Mathf.RoundToInt(dist), null);
            else if (dataValid && aura && value >= 0)
                sub = edgeText.Get(1, value, 0, null);
            else if (showDistance)
                sub = edgeText.Get(0, 0, Mathf.RoundToInt(dist), null);

            if (sub.Length > 0)
            {
                smallStyle.fontSize = Mathf.Clamp(Mathf.RoundToInt(13f * uiScale), 10, 24);
                Vector2 sz = smallStyle.CalcSize(Tmp(sub)) + new Vector2(12f * uiScale, 4f * uiScale);
                Rect subRect = new Rect(pos.x - sz.x * 0.5f, pos.y + badgeSize * 0.58f, sz.x, sz.y);
                GUI.color = new Color(0.03f, 0.04f, 0.07f, 0.85f * alpha);
                GUI.DrawTexture(subRect, Texture2D.whiteTexture);
                GUI.color = isDown || isLowAura ? new Color(1f, 0.72f, 0.62f, alpha) : new Color(0.95f, 0.97f, 1f, alpha);
                GUI.Label(subRect, sub, smallStyle);
            }
        }
    }

    void DrawWorldMarker(
        Vector2 screenPos,
        float uiScale,
        float alpha,
        float dist,
        bool occluded,
        bool isDown,
        int value,
        bool dataValid,
        bool isLowAura,
        bool isSpecial,
        Color accent,
        string emblem)
    {
        bool closeAndClear = !isDown && !occluded && dist <= 12f;
        float size = (closeAndClear ? 22f : 32f) * uiScale;
        float markerAlpha = closeAndClear ? alpha * 0.65f : alpha;
        Rect rect = new Rect(screenPos.x - size * 0.5f, screenPos.y - size - 8f * uiScale, size, size);

        GUI.color = new Color(0.04f, 0.05f, 0.08f, 0.82f * markerAlpha);
        GUI.DrawTexture(rect, badgeTex);
        GUI.color = isDown ? new Color(1f, 0.30f, 0.28f, markerAlpha) : new Color(accent.r, accent.g, accent.b, markerAlpha);
        GUI.DrawTexture(rect, ringTex);

        badgeStyle.fontSize = Mathf.Clamp(Mathf.RoundToInt((closeAndClear ? 11f : 15f) * uiScale), 9, 26);
        GUI.color = new Color(1f, 1f, 1f, markerAlpha);
        GUI.Label(rect, isDown ? "+" : emblem, badgeStyle);

        if (!closeAndClear && (showDistance || (dataValid && isLowAura) || isDown))
        {
            string info = isDown
                ? "RESGATE"
                : isLowAura
                    ? worldText.Get(showDistance ? 4 : 5, value, showDistance ? Mathf.RoundToInt(dist) : 0, null)
                    : showDistance ? worldText.Get(0, 0, Mathf.RoundToInt(dist), null) : "";
            if (info.Length > 0)
            {
                smallStyle.fontSize = Mathf.Clamp(Mathf.RoundToInt(12f * uiScale), 10, 22);
                Vector2 sz = smallStyle.CalcSize(Tmp(info)) + new Vector2(10f * uiScale, 2f * uiScale);
                Rect infoRect = new Rect(screenPos.x - sz.x * 0.5f, rect.y - sz.y - 2f, sz.x, sz.y);
                GUI.color = new Color(0.03f, 0.04f, 0.07f, 0.78f * markerAlpha);
                GUI.DrawTexture(infoRect, Texture2D.whiteTexture);
                GUI.color = isDown || isLowAura ? new Color(1f, 0.68f, 0.58f, markerAlpha) : new Color(0.95f, 0.97f, 1f, markerAlpha);
                GUI.Label(infoRect, info, smallStyle);
            }
        }
    }

    public void DrawRandomizerBanner(bool active, string modeLabel, string rolledName, float timeRemaining, float intervalTotal, float bannerAlpha)
    {
        if (!active) return;
        EnsureStyles();
        float uiScale = Mathf.Clamp(Screen.height / 1080f, 0.65f, 2f) * Mathf.Clamp(scale, 0.6f, 1.8f);
        float alpha = Mathf.Clamp01(opacity) * (menuOpen ? 0.3f : 1f);
        if (alpha <= 0.02f) return;

        bool isChaos = !string.IsNullOrEmpty(modeLabel) && modeLabel.IndexOf("CHAOS", StringComparison.OrdinalIgnoreCase) >= 0;
        Color accent = isChaos ? new Color(1f, 0.44f, 0.28f, alpha) : new Color(0.45f, 0.85f, 1f, alpha);

        // Texto so e remontado quando modo, skin ou segundo exibido mudam (antes: 3-4 strings por OnGUI)
        int secs = intervalTotal > 0.1f ? Mathf.CeilToInt(Mathf.Max(0f, timeRemaining)) : -1;
        if (secs != bannerSecs || !ReferenceEquals(modeLabel, bannerMode) || !ReferenceEquals(rolledName, bannerRolled))
        {
            bannerSecs = secs;
            bannerMode = modeLabel;
            bannerRolled = rolledName;
            string t = string.IsNullOrEmpty(rolledName) ? modeLabel : (modeLabel + "  ·  " + rolledName);
            if (secs >= 0) t += "  (" + secs + "s)";
            bannerText = t ?? "";
        }
        string text = bannerText;

        smallStyle.fontSize = Mathf.Clamp(Mathf.RoundToInt(13f * uiScale), 10, 22);
        Vector2 sz = smallStyle.CalcSize(Tmp(text)) + new Vector2(22f * uiScale, 8f * uiScale);
        float barH = Mathf.Max(2f, 3f * uiScale);
        float w = Mathf.Max(sz.x, 140f * uiScale);
        float h = sz.y + barH;
        float topY = Mathf.Max(14f, Screen.height * 0.028f);
        Rect box = new Rect((Screen.width - w) * 0.5f, topY, w, h);

        float pulse = Mathf.Clamp01(bannerAlpha);
        float bgAlpha = Mathf.Lerp(0.58f, 0.90f, pulse) * alpha;
        Color saved = GUI.color;
        GUI.color = new Color(0.03f, 0.04f, 0.07f, bgAlpha);
        GUI.DrawTexture(box, Texture2D.whiteTexture);

        GUI.color = new Color(accent.r, accent.g, accent.b, Mathf.Lerp(0.75f, 1f, pulse) * alpha);
        GUI.Label(new Rect(box.x, box.y, box.width, sz.y), text, smallStyle);

        if (intervalTotal > 0.1f)
        {
            float frac = Mathf.Clamp01(timeRemaining / intervalTotal);
            Rect barBg = new Rect(box.x, box.y + sz.y, box.width, barH);
            GUI.color = new Color(1f, 1f, 1f, 0.12f * alpha);
            GUI.DrawTexture(barBg, Texture2D.whiteTexture);
            GUI.color = new Color(accent.r, accent.g, accent.b, 0.90f * alpha);
            GUI.DrawTexture(new Rect(barBg.x, barBg.y, barBg.width * frac, barH), Texture2D.whiteTexture);
        }
        GUI.color = saved;
    }

    void DrawBottomBanner(float uiScale, float alpha, string text, Color color, bool urgent)
    {
        labelStyle.fontSize = Mathf.Clamp(Mathf.RoundToInt(18f * uiScale), 13, 34);
        Vector2 sz = labelStyle.CalcSize(Tmp(text)) + new Vector2(24f * uiScale, 10f * uiScale);
        Vector2 pos = new Vector2(Screen.width * 0.5f, Screen.height * 0.83f);
        Rect box = new Rect(pos.x - sz.x * 0.5f, pos.y - sz.y * 0.5f, sz.x, sz.y);

        GUI.color = urgent
            ? new Color(0.28f, 0.04f, 0.05f, 0.92f * alpha)
            : new Color(0.03f, 0.04f, 0.07f, 0.88f * alpha);
        GUI.DrawTexture(box, Texture2D.whiteTexture);

        // Barra superior de destaque (legivel em qualquer fundo)
        GUI.color = new Color(color.r, color.g, color.b, 0.92f * alpha);
        GUI.DrawTexture(new Rect(box.x, box.y, box.width, Mathf.Max(2f, 3f * uiScale)), Texture2D.whiteTexture);

        GUI.color = new Color(color.r, color.g, color.b, alpha);
        GUI.Label(box, text, labelStyle);
    }

    static Color GetPartnerColor(string name)
    {
        if (string.IsNullOrEmpty(name)) return new Color(0.45f, 0.86f, 1f);
        string n = name.ToLowerInvariant();
        if (n.Contains("ruby")) return new Color(0.94f, 0.24f, 0.28f);
        if (n.Contains("weiss")) return new Color(0.76f, 0.88f, 1f);
        if (n.Contains("blake")) return new Color(0.66f, 0.44f, 0.95f);
        if (n.Contains("yang")) return new Color(1f, 0.78f, 0.22f);
        return new Color(0.45f, 0.86f, 1f);
    }

    static string GetPartnerInitial(string name)
    {
        if (string.IsNullOrEmpty(name)) return "D";
        string n = name.ToLowerInvariant();
        if (n.Contains("ruby")) return "R";
        if (n.Contains("weiss")) return "W";
        if (n.Contains("blake")) return "B";
        if (n.Contains("yang")) return "Y";
        return char.ToUpperInvariant(name[0]).ToString();
    }

    void EnsureStyles()
    {
        if (labelStyle == null)
            labelStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
        if (smallStyle == null)
            smallStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
        if (badgeStyle == null)
            badgeStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
    }

    void EnsureTextures()
    {
        if (!arrowTex) arrowTex = BuildArrowTexture(48);
        if (!badgeTex) badgeTex = BuildCircleTexture(64, false);
        if (!ringTex) ringTex = BuildCircleTexture(64, true);
    }

    static Texture2D BuildArrowTexture(int size)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        var px = new Color32[size * size];
        float inv = 1f / (size - 1);
        for (int y = 0; y < size; y++)
        {
            float py = y * inv * 2f - 1f;
            for (int x = 0; x < size; x++)
            {
                float pxn = x * inv * 2f - 1f;
                // Triangulo apontando para +X (direita) com contorno escuro
                float halfH = Mathf.Lerp(0.68f, 0f, (pxn + 0.55f) / 1.45f);
                bool inOuter = pxn >= -0.68f && pxn <= 0.94f && Mathf.Abs(py) <= Mathf.Max(0f, halfH + 0.14f);
                bool inInner = pxn >= -0.50f && pxn <= 0.72f && Mathf.Abs(py) <= Mathf.Max(0f, halfH - 0.04f);
                if (inInner) px[y * size + x] = new Color32(255, 255, 255, 255);
                else if (inOuter) px[y * size + x] = new Color32(12, 16, 24, 235);
                else px[y * size + x] = new Color32(0, 0, 0, 0);
            }
        }
        tex.SetPixels32(px);
        tex.Apply(false, true);
        return tex;
    }

    static Texture2D BuildCircleTexture(int size, bool ringOnly)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        var px = new Color32[size * size];
        float c = (size - 1) * 0.5f;
        float rOuter = c - 1f;
        float rInner = ringOnly ? rOuter - size * 0.11f : 0f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                float a = Mathf.Clamp01(rOuter - d + 0.5f);
                if (ringOnly) a *= Mathf.Clamp01(d - rInner + 0.5f);
                byte ab = (byte)Mathf.RoundToInt(a * 255f);
                px[y * size + x] = new Color32(255, 255, 255, ab);
            }
        tex.SetPixels32(px);
        tex.Apply(false, true);
        return tex;
    }

    public static void Label(Vector2 pos, string text, Color color)
    {
        if (s_noticeStyle == null)
            s_noticeStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
        int fs = Mathf.Clamp(Screen.height / 47, 15, 38);
        if (fs != s_noticeFontSize) { s_noticeFontSize = fs; s_noticeStyle.fontSize = fs; }
        var st = s_noticeStyle;
        Vector2 size = st.CalcSize(Tmp(text)) + new Vector2(24, 12);
        Rect box = new Rect(pos.x - size.x / 2, pos.y - size.y / 2, size.x, size.y);
        Color saved = GUI.color;
        GUI.color = new Color(.025f, .035f, .055f, .88f);
        GUI.DrawTexture(box, Texture2D.whiteTexture);
        GUI.color = color;
        GUI.Label(box, text, st);
        GUI.color = saved;
    }
}
