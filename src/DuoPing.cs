using System;
using System.Collections.Generic;
using InControl;
using UnityEngine;

internal sealed class DuoPing
{
    public const int TypeHere = 0;
    public const int TypeDanger = 1;
    public const int TypeHelp = 2;
    public const int TypeTogether = 3;

    static readonly string[] TypeNames = { "AQUI", "PERIGO", "AJUDA", "VAMOS JUNTOS" };
    static readonly string[] TypeIcons = { "●", "!", "?", "»" };
    static readonly Color[] TypeColors =
    {
        new Color(0.32f, 0.84f, 1.00f), // Aqui
        new Color(1.00f, 0.30f, 0.26f), // Perigo
        new Color(1.00f, 0.82f, 0.24f), // Ajuda
        new Color(0.34f, 0.92f, 0.52f)  // Vamos juntos
    };

    const byte EventCode = 176;
    const string PingSig = "Farewell/Ping1";
    const string AckSig = "Farewell/PingAck1";
    const string CancelSig = "Farewell/PingCancel1";
    const float PingDuration = 12f;
    const float HoldThreshold = 0.26f;
    const float MinSendInterval = 0.6f;

    struct ActivePing
    {
        public bool Active;
        public int Id;
        public int Type;
        public Vector3 WorldPos;
        public float CreatedAt;
        public float ExpiresAt;
        public bool FromPartner;
        public bool Confirmed;
        public float ConfirmedAt;
    }

    ActivePing current;
    int nextPingId = 1;
    bool shareEnabled;
    int partnerActor;
    float lastSendTime;
    float lastReceiveTime;

    // Estado da roda radial
    bool holding;
    float holdStart;
    bool wheelOpen;
    int wheelSelection = TypeHere;
    Vector2 wheelCenter;

    public bool Muted;
    public float Scale = 1f;
    public float Opacity = 1f;
    public bool MenuOrPhotoOpen;

    public delegate void PulseCallback(float left, float right, float duration);
    public delegate void NoticeCallback(string message);

    // Callbacks para pulso no DualSense e notificacoes
    public PulseCallback OnPulse;
    public NoticeCallback OnNotice;

    readonly GUIContent titleContent = new GUIContent();
    int titleMetres = int.MinValue, titleType = -1, titleState = -1;
    GUIStyle labelStyle;
    GUIStyle iconStyle;
    GUIStyle wheelStyle;

    public bool IsWheelOpen { get { return wheelOpen; } }

    public void SetSharing(bool enabled)
    {
        if (shareEnabled == enabled) return;
        shareEnabled = enabled;
        if (shareEnabled) PhotonNetwork.OnEventCall += OnPhotonEvent;
        else PhotonNetwork.OnEventCall -= OnPhotonEvent;
    }

    public void Dispose()
    {
        SetSharing(false);
        Clear();
    }

    public void Clear()
    {
        current.Active = false;
        holding = false;
        wheelOpen = false;
        partnerActor = 0;
    }

    public void SyncPartner(PlayerCharacter local, List<PlayerCharacter> players)
    {
        int newActor = 0;
        if (players != null && players.Count == 2)
        {
            PlayerCharacter partner = players[0] == local ? players[1] : players[0];
            if (partner && partner != local && partner.Data != null)
                newActor = partner.Data.PhotonPlayerID;
        }
        if (newActor != partnerActor)
        {
            partnerActor = newActor;
            if (current.Active && current.FromPartner)
                current.Active = false;
        }
    }

    static bool PrivatePair()
    {
        return PhotonNetwork.inRoom && !PhotonNetwork.offlineMode && PhotonNetwork.room != null
            && !PhotonNetwork.room.visible && PhotonNetwork.room.playerCount == 2;
    }

    public void UpdateInput(Camera cam, PlayerCharacter local, KeyCode pingKey, KeyCode confirmKey, int controllerBtnIdx)
    {
        float now = Time.realtimeSinceStartup;
        if (current.Active && now >= current.ExpiresAt)
            current.Active = false;

        if (!cam || !local || MenuOrPhotoOpen || Time.timeScale <= 0.01f)
        {
            holding = false;
            wheelOpen = false;
            return;
        }

        // Cancelar marca propria com Backspace
        if (current.Active && !current.FromPartner && Input.GetKeyDown(KeyCode.Backspace))
        {
            CancelLocalPing();
            return;
        }

        // Confirmar marca do parceiro com tecla dedicada ou DPadDown
        bool confirmPressed = (confirmKey != KeyCode.None && Input.GetKeyDown(confirmKey)) || GetControllerConfirmDown();
        if (confirmPressed && current.Active && current.FromPartner && !current.Confirmed)
        {
            ConfirmPartnerPing();
            return;
        }

        bool down = (pingKey != KeyCode.None && Input.GetKeyDown(pingKey)) || GetControllerPingDown(controllerBtnIdx);
        bool held = (pingKey != KeyCode.None && Input.GetKey(pingKey)) || GetControllerPingHeld(controllerBtnIdx);
        bool up = (pingKey != KeyCode.None && Input.GetKeyUp(pingKey)) || GetControllerPingUp(controllerBtnIdx);

        if (down && !holding)
        {
            holding = true;
            holdStart = now;
            wheelOpen = false;
            wheelSelection = TypeHere;
            wheelCenter = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        }

        if (holding && held)
        {
            if (!wheelOpen && now - holdStart >= HoldThreshold)
                wheelOpen = true;

            if (wheelOpen)
                UpdateWheelSelection();
        }

        if (holding && (up || !held))
        {
            int chosen = wheelOpen ? wheelSelection : TypeHere;
            holding = false;
            wheelOpen = false;
            PlacePingFromCamera(cam, local, chosen);
        }
    }

    void UpdateWheelSelection()
    {
        if (Input.GetKeyDown(KeyCode.Alpha1)) { wheelSelection = TypeHere; return; }
        if (Input.GetKeyDown(KeyCode.Alpha2)) { wheelSelection = TypeDanger; return; }
        if (Input.GetKeyDown(KeyCode.Alpha3)) { wheelSelection = TypeHelp; return; }
        if (Input.GetKeyDown(KeyCode.Alpha4)) { wheelSelection = TypeTogether; return; }

        InputDevice dev = InputManager.ActiveDevice;
        if (dev != null)
        {
            Vector2 rs = dev.RightStick.Vector;
            if (rs.sqrMagnitude > 0.25f)
            {
                wheelSelection = DirectionToType(rs.x, rs.y);
                return;
            }
        }

        Vector2 mouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
        Vector2 diff = mouse - wheelCenter;
        if (diff.sqrMagnitude > 400f)
            wheelSelection = DirectionToType(diff.x, -diff.y);
    }

    static int DirectionToType(float x, float y)
    {
        if (Mathf.Abs(y) >= Mathf.Abs(x))
            return y >= 0f ? TypeHere : TypeHelp;     // Cima = Aqui, Baixo = Ajuda
        return x >= 0f ? TypeDanger : TypeTogether;   // Direita = Perigo, Esquerda = Vamos juntos
    }

    void PlacePingFromCamera(Camera cam, PlayerCharacter local, int type)
    {
        float now = Time.realtimeSinceStartup;
        if (now - lastSendTime < MinSendInterval) return;
        lastSendTime = now;

        Ray ray = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
        Vector3 hitPos = ray.origin + ray.direction * 22f;
        RaycastHit[] hits = Physics.RaycastAll(ray, 140f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore); // sem gatilhos invisiveis
        float bestDist = float.MaxValue;
        for (int i = 0; i < hits.Length; i++)
        {
            Transform tr = hits[i].transform;
            if (!tr || (local && tr.IsChildOf(local.transform))) continue;
            if (hits[i].distance < bestDist)
            {
                bestDist = hits[i].distance;
                hitPos = hits[i].point + Vector3.up * 0.25f;
            }
        }

        int id = nextPingId++;
        current = new ActivePing
        {
            Active = true,
            Id = id,
            Type = Mathf.Clamp(type, 0, 3),
            WorldPos = hitPos,
            CreatedAt = now,
            ExpiresAt = now + PingDuration,
            FromPartner = false,
            Confirmed = false
        };

        if (shareEnabled && PrivatePair() && partnerActor > 0 && partnerActor != PhotonNetwork.player.ID)
        {
            var data = new object[] { PingSig, id, current.Type, hitPos.x, hitPos.y, hitPos.z };
            PhotonNetwork.RaiseEvent(EventCode, data, false, new RaiseEventOptions { TargetActors = new[] { partnerActor } });
        }

        if (OnNotice != null) OnNotice("Marca: " + TypeNames[current.Type]);
    }

    public void CancelLocalPing()
    {
        if (!current.Active || current.FromPartner) return;
        int id = current.Id;
        current.Active = false;
        if (shareEnabled && PrivatePair() && partnerActor > 0)
        {
            var data = new object[] { CancelSig, id };
            PhotonNetwork.RaiseEvent(EventCode, data, false, new RaiseEventOptions { TargetActors = new[] { partnerActor } });
        }
        if (OnNotice != null) OnNotice("Marca cancelada");
    }

    void ConfirmPartnerPing()
    {
        current.Confirmed = true;
        current.ConfirmedAt = Time.realtimeSinceStartup;
        if (shareEnabled && PrivatePair() && partnerActor > 0)
        {
            var data = new object[] { AckSig, current.Id };
            PhotonNetwork.RaiseEvent(EventCode, data, false, new RaiseEventOptions { TargetActors = new[] { partnerActor } });
        }
        if (!Muted && OnPulse != null) OnPulse(0.10f, 0.45f, 0.08f);
        if (OnNotice != null) OnNotice("Marca confirmada");
    }

    void OnPhotonEvent(byte code, object payload, int sender)
    {
        if (code != EventCode || !shareEnabled || !PrivatePair() || sender != partnerActor) return;
        var data = payload as object[];
        if (data == null || data.Length < 2) return;
        string sig = data[0] as string;
        if (string.IsNullOrEmpty(sig)) return;

        float now = Time.realtimeSinceStartup;
        if (sig == PingSig && data.Length == 6 &&
            data[1] is int && data[2] is int &&
            data[3] is float && data[4] is float && data[5] is float)
        {
            if (now - lastReceiveTime < 0.4f) return;
            int id = (int)data[1];
            int type = (int)data[2];
            float x = (float)data[3], y = (float)data[4], z = (float)data[5];
            if (type < 0 || type > 3) return;
            if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z) ||
                float.IsInfinity(x) || float.IsInfinity(y) || float.IsInfinity(z) ||
                Mathf.Abs(x) > 50000f || Mathf.Abs(y) > 50000f || Mathf.Abs(z) > 50000f) return;

            lastReceiveTime = now;
            current = new ActivePing
            {
                Active = true,
                Id = id,
                Type = type,
                WorldPos = new Vector3(x, y, z),
                CreatedAt = now,
                ExpiresAt = now + PingDuration,
                FromPartner = true,
                Confirmed = false
            };
            if (!Muted && OnPulse != null) OnPulse(0.18f, 0.35f, 0.09f);
            if (OnNotice != null) OnNotice("Dupla marcou: " + TypeNames[type]);
        }
        else if (sig == AckSig && data.Length == 2 && data[1] is int)
        {
            int id = (int)data[1];
            if (current.Active && !current.FromPartner && current.Id == id)
            {
                current.Confirmed = true;
                current.ConfirmedAt = now;
                if (!Muted && OnPulse != null) OnPulse(0.12f, 0.60f, 0.11f);
                if (OnNotice != null) OnNotice("Dupla confirmou a marca!");
            }
        }
        else if (sig == CancelSig && data.Length == 2 && data[1] is int)
        {
            int id = (int)data[1];
            if (current.Active && current.FromPartner && current.Id == id)
                current.Active = false;
        }
    }

    public void Draw(Camera cam, bool partnerDown)
    {
        if (!cam) return;
        EnsureStyles();
        Color saved = GUI.color;

        if (wheelOpen)
            DrawWheel();

        if (current.Active)
            DrawPingMarker(cam, partnerDown);

        GUI.color = saved;
    }

    void DrawWheel()
    {
        float r = 92f * Mathf.Clamp(Scale, 0.7f, 1.5f);
        Vector2[] offsets =
        {
            new Vector2(0f, -r),  // 0: Aqui (Cima)
            new Vector2(r, 0f),   // 1: Perigo (Direita)
            new Vector2(0f, r),   // 2: Ajuda (Baixo)
            new Vector2(-r, 0f)   // 3: Vamos juntos (Esquerda)
        };

        for (int i = 0; i < 4; i++)
        {
            bool sel = (i == wheelSelection);
            Vector2 p = wheelCenter + offsets[i];
            float w = sel ? 132f : 114f;
            float h = sel ? 42f : 34f;
            Rect box = new Rect(p.x - w * 0.5f, p.y - h * 0.5f, w, h);
            Color c = TypeColors[i];

            GUI.color = sel
                ? new Color(c.r * 0.35f, c.g * 0.35f, c.b * 0.35f, 0.94f)
                : new Color(0.04f, 0.05f, 0.08f, 0.84f);
            GUI.DrawTexture(box, Texture2D.whiteTexture);

            GUI.color = new Color(c.r, c.g, c.b, sel ? 1f : 0.65f);
            GUI.DrawTexture(new Rect(box.x, box.y, box.width, sel ? 3f : 2f), Texture2D.whiteTexture);

            GUI.color = sel ? Color.white : new Color(0.9f, 0.92f, 0.96f, 0.9f);
            GUI.Label(box, TypeIcons[i] + "  " + TypeNames[i], wheelStyle);
        }
    }

    void DrawPingMarker(Camera cam, bool partnerDown)
    {
        float alpha = Mathf.Clamp(Opacity, 0.2f, 1f) * (partnerDown ? 0.45f : 1f);
        float uiScale = Mathf.Clamp(Scale, 0.6f, 1.6f) * Mathf.Clamp(Screen.height / 1080f, 0.75f, 1.35f);

        Vector3 vp = cam.WorldToViewportPoint(current.WorldPos);
        float dist = Vector3.Distance(cam.transform.position, current.WorldPos);
        bool outside = vp.z <= 0f || vp.x < 0.04f || vp.x > 0.96f || vp.y < 0.05f || vp.y > 0.95f;

        Color accent = TypeColors[current.Type];
        Vector2 pos;
        if (outside)
        {
            Vector2 delta = new Vector2((vp.x - 0.5f) * Screen.width, (0.5f - vp.y) * Screen.height);
            if (vp.z < 0f) delta = -delta;
            if (delta.sqrMagnitude < 1f) delta = Vector2.down;
            float left = Screen.width * 0.05f, right = Screen.width * 0.95f;
            float top = Screen.height * 0.10f, bottom = Screen.height * 0.86f;
            Vector2 c = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            float sx = Mathf.Abs(delta.x) > 0.001f ? (delta.x > 0 ? right - c.x : c.x - left) / Mathf.Abs(delta.x) : 1e6f;
            float sy = Mathf.Abs(delta.y) > 0.001f ? (delta.y > 0 ? bottom - c.y : c.y - top) / Mathf.Abs(delta.y) : 1e6f;
            pos = c + delta * Mathf.Min(sx, sy);
        }
        else
        {
            pos = new Vector2(vp.x * Screen.width, (1f - vp.y) * Screen.height);
        }

        int metres = Mathf.RoundToInt(dist);
        int state = current.Confirmed ? 1 : current.FromPartner ? 2 : 0;
        if (titleMetres != metres || titleType != current.Type || titleState != state)
        {
            titleMetres = metres; titleType = current.Type; titleState = state;
            titleContent.text = TypeIcons[titleType] + " " + TypeNames[titleType] + " " + metres + "m"
                + (state == 1 ? " [OK]" : state == 2 ? " [H]" : "");
        }

        labelStyle.fontSize = Mathf.Clamp(Mathf.RoundToInt(13f * uiScale), 10, 22);
        Vector2 sz = labelStyle.CalcSize(titleContent) + new Vector2(16f * uiScale, 8f * uiScale);
        Rect box = new Rect(pos.x - sz.x * 0.5f, pos.y - sz.y * 0.5f, sz.x, sz.y);

        GUI.color = new Color(0.03f, 0.04f, 0.07f, 0.86f * alpha);
        GUI.DrawTexture(box, Texture2D.whiteTexture);

        float remain = Mathf.Clamp01((current.ExpiresAt - Time.realtimeSinceStartup) / PingDuration);
        GUI.color = new Color(accent.r, accent.g, accent.b, 0.95f * alpha);
        GUI.DrawTexture(new Rect(box.x, box.y, box.width * remain, 3f), Texture2D.whiteTexture);

        GUI.color = new Color(1f, 1f, 1f, alpha);
        GUI.Label(box, titleContent, labelStyle);
    }

    static InputControlType MapControllerButton(int idx)
    {
        switch (idx)
        {
            case 1: return InputControlType.DPadUp;
            case 2: return InputControlType.RightStickButton;
            case 3: return InputControlType.LeftStickButton;
            default: return InputControlType.TouchPadTap;
        }
    }

    static bool GetControllerPingDown(int idx)
    {
        InputDevice dev = InputManager.ActiveDevice;
        return dev != null && dev.GetControl(MapControllerButton(idx)).WasPressed;
    }

    static bool GetControllerPingHeld(int idx)
    {
        InputDevice dev = InputManager.ActiveDevice;
        return dev != null && dev.GetControl(MapControllerButton(idx)).IsPressed;
    }

    static bool GetControllerPingUp(int idx)
    {
        InputDevice dev = InputManager.ActiveDevice;
        return dev != null && dev.GetControl(MapControllerButton(idx)).WasReleased;
    }

    static bool GetControllerConfirmDown()
    {
        InputDevice dev = InputManager.ActiveDevice;
        return dev != null && dev.GetControl(InputControlType.DPadDown).WasPressed;
    }

    void EnsureStyles()
    {
        if (labelStyle == null)
            labelStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
        if (iconStyle == null)
            iconStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
        if (wheelStyle == null)
            wheelStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 13 };
    }
}
