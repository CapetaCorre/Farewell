using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;

internal static class InputGatePatches
{
    static bool s_applied;
    public static int AppliedCount { get; private set; }

    public static void Apply(Harmony harmony)
    {
        if (s_applied || harmony == null) return;
        s_applied = true;

        TryPatch(
            harmony,
            "GameState_Main.AllowPlayerControl",
            AccessTools.Method(typeof(GameState_Main), "AllowPlayerControl"),
            new HarmonyMethod(typeof(InputGatePatches), "PrefixAllowPlayerControl"),
            null);

        TryPatch(
            harmony,
            "GameState_Main.Update",
            AccessTools.Method(typeof(GameState_Main), "Update"),
            null,
            new HarmonyMethod(typeof(InputGatePatches), "PostfixGameStateMainUpdate"));

        TryPatch(
            harmony,
            "PanelController.Update",
            AccessTools.Method(typeof(PanelController), "Update"),
            new HarmonyMethod(typeof(InputGatePatches), "PrefixPanelControllerUpdate"),
            null);

        MethodInfo onPointerEnter = typeof(ShellUIButton).GetMethod(
            "OnPointerEnter",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            new Type[] { typeof(PointerEventData) },
            null);
        TryPatch(
            harmony,
            "ShellUIButton.OnPointerEnter",
            onPointerEnter,
            new HarmonyMethod(typeof(InputGatePatches), "PrefixShellUIButtonEnter"),
            null);
    }

    static void TryPatch(
        Harmony harmony,
        string label,
        MethodInfo target,
        HarmonyMethod prefix,
        HarmonyMethod postfix)
    {
        try
        {
            if (target == null)
            {
                Debug.LogWarning("[Farewell/InputGate] Metodo nao encontrado: " + label);
                return;
            }
            harmony.Patch(target, prefix, postfix, null, null, null);
            AppliedCount++;
            Debug.Log("[Farewell/InputGate] Patch aplicado: " + label);
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/InputGate] Falha ao aplicar patch " + label + ": " + ex.Message);
        }
    }

    static bool PrefixAllowPlayerControl(ref bool __result)
    {
        if (FarewellInputLock.IsBlockingGameplay)
        {
            __result = false;
            return false;
        }
        return true;
    }

    static void PostfixGameStateMainUpdate()
    {
        if (!FarewellInputLock.IsBlockingGameplay) return;
        Cursor.lockState = FarewellInputLock.IsMenuOpen ? CursorLockMode.Confined : CursorLockMode.None;
        Cursor.visible = true;
    }

    static bool PrefixPanelControllerUpdate(PanelController __instance)
    {
        if (!FarewellInputLock.IsBlockingGameplay) return true;
        if (__instance is LevelIntroPanelController || __instance is CharacterSelectionController)
            return true;
        if (!FarewellInputLock.IsInActiveGameplay() && !FarewellInputLock.IsMenuOpen)
            return true;
        return false;
    }

    static bool PrefixShellUIButtonEnter()
    {
        return !FarewellInputLock.IsBlockingGameplay;
    }
}
