using System;
using UnityEngine;
using PhotonHashtable = ExitGames.Client.Photon.Hashtable;

internal sealed class PhotonModSync
{
    const string KeyVersion = "fw_ver";
    const string KeySyncHash = "fw_sync";
    const float PollIntervalSeconds = 1.5f;

    float m_nextPollTime;
    bool m_wasInOnlineRoom;
    string m_lastPublishedVer;
    string m_lastPublishedHash;

    public string Summary { get; private set; }
    public int FarewellPeerCount { get; private set; }
    public int VanillaPeerCount { get; private set; }
    public bool HasSyncMismatch { get; private set; }

    public PhotonModSync()
    {
        Reset();
    }

    public void Reset()
    {
        Summary = "Offline";
        FarewellPeerCount = 0;
        VanillaPeerCount = 0;
        HasSyncMismatch = false;
        m_wasInOnlineRoom = false;
        m_lastPublishedVer = null;
        m_lastPublishedHash = null;
        m_nextPollTime = 0f;
    }

    public void Update(bool enabled)
    {
        try
        {
            if (!enabled)
            {
                if (m_wasInOnlineRoom || Summary != "Offline")
                    Reset();
                return;
            }

            bool inOnlineRoom = PhotonNetwork.inRoom && !PhotonNetwork.offlineMode;
            float now = Time.unscaledTime;

            if (!inOnlineRoom)
            {
                if (m_wasInOnlineRoom || Summary != "Offline")
                    Reset();
                return;
            }

            bool justEntered = !m_wasInOnlineRoom;
            m_wasInOnlineRoom = true;

            if (!justEntered && now < m_nextPollTime)
                return;

            m_nextPollTime = now + PollIntervalSeconds;

            string localVer = Farewell.BuildId ?? "";
            string localHash = FarewellLoaderBridge.GetSyncedModsHash() ?? "";

            PublishLocalProperties(localVer, localHash, justEntered);
            InspectRoomPeers(localHash);
        }
        catch
        {
            // Nunca lanca excecao nem interrompe a sessao Photon.
        }
    }

    void PublishLocalProperties(string localVer, string localHash, bool force)
    {
        PhotonPlayer localPlayer = PhotonNetwork.player;
        if (localPlayer == null) return;

        if (!force &&
            string.Equals(m_lastPublishedVer, localVer, StringComparison.Ordinal) &&
            string.Equals(m_lastPublishedHash, localHash, StringComparison.Ordinal))
        {
            return;
        }

        PhotonHashtable ht = new PhotonHashtable();
        ht[KeyVersion] = localVer;
        ht[KeySyncHash] = localHash;
        localPlayer.SetCustomProperties(ht, null, false);

        m_lastPublishedVer = localVer;
        m_lastPublishedHash = localHash;
    }

    void InspectRoomPeers(string localHash)
    {
        int fwPeers = 0;
        int vanillaPeers = 0;
        bool mismatch = false;

        PhotonPlayer[] others = PhotonNetwork.otherPlayers;
        if (others != null)
        {
            for (int i = 0; i < others.Length; i++)
            {
                PhotonPlayer p = others[i];
                if (p == null) continue;

                PhotonHashtable props = p.customProperties;
                string peerVer = ReadStringProp(props, KeyVersion);
                string peerHash = ReadStringProp(props, KeySyncHash);

                if (!string.IsNullOrEmpty(peerVer))
                {
                    fwPeers++;
                    if (!string.Equals(peerHash, localHash, StringComparison.OrdinalIgnoreCase))
                        mismatch = true;
                }
                else
                {
                    vanillaPeers++;
                    if (!string.IsNullOrEmpty(localHash))
                        mismatch = true;
                }
            }
        }

        FarewellPeerCount = fwPeers;
        VanillaPeerCount = vanillaPeers;
        HasSyncMismatch = mismatch;

        int totalOthers = fwPeers + vanillaPeers;
        if (totalOthers == 0)
        {
            Summary = string.IsNullOrEmpty(localHash)
                ? "Sala online (solo)"
                : ("Sala online (solo | sync " + localHash + ")");
        }
        else if (mismatch)
        {
            Summary = "Co-op: " + fwPeers + " Farewell, " + vanillaPeers + " Vanilla [DIVERGENCIA]";
        }
        else
        {
            Summary = "Co-op: " + fwPeers + " Farewell, " + vanillaPeers + " Vanilla [OK]";
        }
    }

    static string ReadStringProp(PhotonHashtable props, string key)
    {
        if (props == null || !props.ContainsKey(key)) return "";
        object val = props[key];
        return val != null ? val.ToString() : "";
    }
}
