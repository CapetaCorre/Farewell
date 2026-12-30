using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

// Impede que melhorias de uma personagem entrem em outra. Tambem limpa, na proxima
// selecao, perfis que versoes antigas da troca no meio da partida deixaram misturados.
public static class UpgradeGuard
{
    static bool s_applied;

    public static void Apply(Harmony harmony)
    {
        if (s_applied) return;
        MethodInfo target = typeof(PlayerData).GetMethod("AddCharacterUpgrade", new Type[] { typeof(CharacterUpgrade) });
        if (target == null)
        {
            Debug.LogWarning("[Farewell/UpgradeGuard] AddCharacterUpgrade nao encontrado.");
            return;
        }
        harmony.Patch(target, new HarmonyMethod(typeof(UpgradeGuard).GetMethod("Prefix")), null, null, null, null);
        s_applied = true;
        Debug.Log("[Farewell/UpgradeGuard] Ativo.");
    }

    public static bool Prefix(PlayerData __instance, CharacterUpgrade __0)
    {
        ApplicationManager app = ApplicationManager.Instance;
        if (__0 == null || app == null || app.GameplayDatabase == null || app.GameplayDatabase.PlayableCharacters == null)
            return true;
        PlayableCharacterDefinition def = app.GameplayDatabase.PlayableCharacters.Find(__instance.CharacterDefinitionID);
        if (def == null || def.CharacterUpgrades == null || def.CharacterUpgrades.Length == 0) return true;
        if (Has(def.CharacterUpgrades, __0) || Has(def.StartingUpgrades, __0)) return true;
        Debug.LogWarning("[Farewell/UpgradeGuard] Melhoria de outra personagem ignorada: " + __0.name);
        return false;
    }

    static bool Has(CharacterUpgrade[] list, CharacterUpgrade upgrade)
    {
        if (list == null) return false;
        for (int i = 0; i < list.Length; i++)
            if (list[i] != null && list[i].ID == upgrade.ID) return true;
        return false;
    }
}
