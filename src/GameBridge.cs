using System.Collections.Generic;
using UnityEngine;

internal static class GameBridge
{
    static readonly List<PlayerCharacter> playersBuffer = new List<PlayerCharacter>(4);

    public static GameManager GameManager
    {
        get { return GameManager.Instance; }
    }

    public static GameplayDatabase GameplayDatabase
    {
        get
        {
            ApplicationManager app = ApplicationManager.Instance;
            return app ? app.GameplayDatabase : null;
        }
    }

    public static List<PlayerCharacter> GetAllPlayers()
    {
        playersBuffer.Clear();
        ApplicationManager app = ApplicationManager.Instance;
        if (!app) return playersBuffer;
        GameData data = app.Data;
        if (data == null || data.Players == null) return playersBuffer;

        PlayerData[] slots = data.Players;
        for (int i = 0; i < slots.Length; i++)
        {
            PlayerData pd = slots[i];
            if (pd == null) continue;
            PlayerCharacter pc = pd.GetPlayerCharacter();
            if (pc) playersBuffer.Add(pc);
        }
        return playersBuffer;
    }

    public static bool IsSoloMatchFast()
    {
        if (PhotonNetwork.inRoom && !PhotonNetwork.offlineMode &&
            PhotonNetwork.room != null && PhotonNetwork.room.playerCount > 1)
            return false;

        ApplicationManager app = ApplicationManager.Instance;
        if (!app) return false;
        GameData data = app.Data;
        if (data == null || data.Players == null) return false;

        int activeChars = 0;
        PlayerData[] slots = data.Players;
        for (int i = 0; i < slots.Length; i++)
        {
            PlayerData pd = slots[i];
            if (pd == null) continue;
            PlayerCharacter pc = pd.GetPlayerCharacter();
            if (pc)
            {
                activeChars++;
                if (activeChars > 1) return false;
            }
        }
        return activeChars == 1;
    }
}
