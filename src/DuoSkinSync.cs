using System;
using System.Collections.Generic;
using UnityEngine;

internal sealed class RemoteSkinState
{
    public int ActorId;
    public PlayerCharacter Player;
    public bool HasSkin;
    public string SkinId = "";
    public bool HideWeapon;
    public float LastSeen;
    public Dictionary<string, string> SkinHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

internal sealed class DuoSkinSync
{
    const byte EventCode = 176;
    const string SkinSig = "LuzDaDupla/Skin1";
    const string HashSig = "LuzDaDupla/SkinHash1";
    const float SendInterval = 1.5f;
    const float HashInterval = 5.0f;
    const float HashRefreshInterval = 30.0f;

    // Reuso de payload/opcoes Photon (antes: 2 object[] + 2 RaiseEventOptions por envio)
    static readonly RaiseEventOptions OthersOpts = new RaiseEventOptions { Receivers = ReceiverGroup.Others };
    readonly object[] skinPayload = new object[3];
    readonly object[] hashPayload = new object[2];
    string lastSentSkinId;
    bool lastSentHide;
    float lastHashSentAt = -999f;
    int lastPeerSignature;
    int lastStatusCount = -1, lastStatusSync = -1;
    bool lastStatusSquad;

    bool shareEnabled;
    float nextSendTime;
    float nextHashTime;
    string lastHashPayload = "";

    readonly Dictionary<int, RemoteSkinState> remotes = new Dictionary<int, RemoteSkinState>();
    readonly List<int> staleActors = new List<int>(4);
    readonly List<RemoteSkinState> activeRemotes = new List<RemoteSkinState>(4);

    // Compatibilidade com propriedades legadas (aponta pro primeiro parceiro ativo)
    public bool RemoteHasSkin { get; private set; }
    public string RemoteSkinId { get; private set; }
    public bool RemoteHideWeapon { get; private set; }
    public float RemoteLastSeen { get; private set; }
    public string StatusNote { get; private set; }
    public int ConnectedPeersCount { get; private set; }

    public List<RemoteSkinState> ActiveRemotes { get { return activeRemotes; } }

    public string GetRemoteSkin(int actorId)
    {
        RemoteSkinState st;
        if (remotes.TryGetValue(actorId, out st) && st != null && st.HasSkin)
            return st.SkinId;
        return "";
    }

    public DuoSkinSync()
    {
        RemoteSkinId = "";
        StatusNote = "Inativo";
    }

    public void SetSharing(bool enabled)
    {
        if (shareEnabled == enabled) return;
        shareEnabled = enabled;
        if (shareEnabled)
        {
            PhotonNetwork.OnEventCall += OnPhotonEvent;
            StatusNote = "Aguardando squad (ate 4)";
        }
        else
        {
            PhotonNetwork.OnEventCall -= OnPhotonEvent;
            ClearAllRemotes();
            StatusNote = "Desligado";
        }
    }

    public void Dispose()
    {
        SetSharing(false);
    }

    public void ClearAllRemotes()
    {
        remotes.Clear();
        activeRemotes.Clear();
        RemoteHasSkin = false;
        RemoteSkinId = "";
        RemoteHideWeapon = false;
        RemoteLastSeen = 0f;
        ConnectedPeersCount = 0;
        lastSentSkinId = null;
        lastHashPayload = "";
        lastHashSentAt = -999f;
        lastPeerSignature = 0;
        lastStatusCount = -1;
    }

    static bool SquadRoom()
    {
        return PhotonNetwork.inRoom && !PhotonNetwork.offlineMode && PhotonNetwork.room != null
            && PhotonNetwork.room.playerCount >= 2 && PhotonNetwork.room.playerCount <= 4;
    }

    public bool IsSkinSharedByAllPeers(string skinId, string localHash)
    {
        if (string.IsNullOrEmpty(skinId)) return true;
        if (!shareEnabled || !SquadRoom() || activeRemotes.Count == 0) return true;
        for (int i = 0; i < activeRemotes.Count; i++)
        {
            var r = activeRemotes[i];
            if (r.SkinHashes.Count == 0) continue; // peer sem handshake ainda, nao bloqueia
            string peerHash;
            if (!r.SkinHashes.TryGetValue(skinId, out peerHash)) return false;
            if (!string.IsNullOrEmpty(localHash) && !string.IsNullOrEmpty(peerHash)
                && !string.Equals(localHash, peerHash, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    public PlayerCharacter Update(PlayerCharacter local, List<PlayerCharacter> players, LuzConfig cfg, SkinManager localSkins)
    {
        activeRemotes.Clear();
        int myActor = PhotonNetwork.player != null ? PhotonNetwork.player.ID : -1;

        if (players != null)
        {
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (!p || p == local || p.Data == null) continue;
                int aid = p.Data.PhotonPlayerID;
                if (aid <= 0 || aid == myActor) continue;
                RemoteSkinState st;
                if (!remotes.TryGetValue(aid, out st))
                {
                    st = new RemoteSkinState { ActorId = aid };
                    remotes[aid] = st;
                }
                st.Player = p;
                activeRemotes.Add(st);
            }
        }

        // Remove desconectados
        staleActors.Clear();
        foreach (var kv in remotes)
        {
            bool found = false;
            for (int i = 0; i < activeRemotes.Count; i++)
                if (activeRemotes[i].ActorId == kv.Key) { found = true; break; }
            if (!found) staleActors.Add(kv.Key);
        }
        for (int i = 0; i < staleActors.Count; i++) remotes.Remove(staleActors[i]);

        float now = Time.realtimeSinceStartup;
        ConnectedPeersCount = 0;
        PlayerCharacter primaryPartner = activeRemotes.Count > 0 ? activeRemotes[0].Player : null;

        // Expiracao por peer
        RemoteHasSkin = false;
        RemoteSkinId = "";
        RemoteHideWeapon = false;
        RemoteLastSeen = 0f;
        for (int i = 0; i < activeRemotes.Count; i++)
        {
            var st = activeRemotes[i];
            if (st.LastSeen > 0f && now - st.LastSeen > 8f)
            {
                st.HasSkin = false;
                st.SkinId = "";
                st.HideWeapon = false;
            }
            if (st.LastSeen > 0f && now - st.LastSeen <= 8f) ConnectedPeersCount++;
            if (i == 0)
            {
                RemoteHasSkin = st.HasSkin;
                RemoteSkinId = st.SkinId;
                RemoteHideWeapon = st.HideWeapon;
                RemoteLastSeen = st.LastSeen;
            }
        }

        if (!shareEnabled || !SquadRoom() || activeRemotes.Count == 0)
        {
            StatusNote = shareEnabled ? "Aguardando squad (ate 4)" : "Desligado";
            lastStatusSquad = false;
            return primaryPartner;
        }

        if (!lastStatusSquad || lastStatusCount != activeRemotes.Count || lastStatusSync != ConnectedPeersCount)
        {
            lastStatusSquad = true;
            lastStatusCount = activeRemotes.Count;
            lastStatusSync = ConnectedPeersCount;
            StatusNote = "Squad: " + (activeRemotes.Count + 1) + "/4 (" + ConnectedPeersCount + " sync)";
        }

        // Assinatura do conjunto de peers: quando alguem entra/troca, reenviamos o manifesto na hora
        int peerSig = 17;
        for (int i = 0; i < activeRemotes.Count; i++) peerSig = peerSig * 31 + activeRemotes[i].ActorId;

        // 1. Envia estado da NOSSA skin para todos os outros jogadores da sala (ate 3)
        string localSkinId = "";
        if (cfg.SkinEnabled)
        {
            if (cfg.SkinPerCharacter && localSkins != null && !string.IsNullOrEmpty(localSkins.CurrentCharacterKey))
                localSkinId = localSkins.GetSkinForCharacter(localSkins.CurrentCharacterKey) ?? "";
            else
                localSkinId = cfg.ActiveSkin ?? "";
        }

        bool changed = !string.Equals(localSkinId, lastSentSkinId) || cfg.SkinHideWeapon != lastSentHide;
        if (now >= nextSendTime || changed)
        {
            nextSendTime = now + SendInterval;
            lastSentSkinId = localSkinId;
            lastSentHide = cfg.SkinHideWeapon;
            skinPayload[0] = SkinSig;
            skinPayload[1] = localSkinId;
            skinPayload[2] = cfg.SkinHideWeapon;
            PhotonNetwork.RaiseEvent(EventCode, skinPayload, false, OthersOpts);
        }

        // 2. Handshake de catalogo (skinId=shortHash) para validar integridade do Randomizer
        if ((now >= nextHashTime || peerSig != lastPeerSignature) && localSkins != null)
        {
            nextHashTime = now + HashInterval;
            string hashList = localSkins.BuildCatalogHashManifest();
            // Antes: "|| now > 10f" era sempre verdadeiro -> manifesto inteiro reenviado a cada 5s.
            // Agora: so quando o catalogo muda, quando o squad muda, ou refresh de seguranca a cada 30s.
            if (hashList != lastHashPayload || peerSig != lastPeerSignature || now - lastHashSentAt >= HashRefreshInterval)
            {
                lastHashPayload = hashList;
                lastPeerSignature = peerSig;
                lastHashSentAt = now;
                hashPayload[0] = HashSig;
                hashPayload[1] = hashList;
                PhotonNetwork.RaiseEvent(EventCode, hashPayload, false, OthersOpts);
            }
        }

        return primaryPartner;
    }

    void OnPhotonEvent(byte code, object payload, int sender)
    {
        if (code != EventCode || !shareEnabled || !SquadRoom()) return;
        if (PhotonNetwork.player != null && sender == PhotonNetwork.player.ID) return;
        var data = payload as object[];
        if (data == null || data.Length < 2 || !(data[0] is string)) return;
        string sig = (string)data[0];

        RemoteSkinState st;
        if (!remotes.TryGetValue(sender, out st))
        {
            st = new RemoteSkinState { ActorId = sender };
            remotes[sender] = st;
        }

        if (SkinSig.Equals(sig) && data.Length == 3 && (data[1] is string) && (data[2] is bool))
        {
            string id = ((string)data[1]).Trim();
            if (id.IndexOf("..") >= 0 || id.IndexOf('/') >= 0 || id.IndexOf('\\') >= 0) return;

            st.SkinId = id;
            st.HideWeapon = (bool)data[2];
            st.HasSkin = !string.IsNullOrEmpty(id);
            st.LastSeen = Time.realtimeSinceStartup;
        }
        else if (HashSig.Equals(sig) && (data[1] is string))
        {
            string manifest = (string)data[1];
            st.SkinHashes.Clear();
            if (!string.IsNullOrEmpty(manifest))
            {
                string[] parts = manifest.Split(';');
                for (int i = 0; i < parts.Length; i++)
                {
                    int eq = parts[i].IndexOf('=');
                    if (eq <= 0) continue;
                    string sid = parts[i].Substring(0, eq).Trim();
                    string sh = parts[i].Substring(eq + 1).Trim();
                    if (sid.IndexOf("..") >= 0 || sid.IndexOf('/') >= 0 || sid.IndexOf('\\') >= 0) continue;
                    if (sid.Length > 0) st.SkinHashes[sid] = sh;
                }
            }
            st.LastSeen = Time.realtimeSinceStartup;
        }
    }
}
