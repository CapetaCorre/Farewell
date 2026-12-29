using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;

// Este Unity ainda chama Process no último módulo desativado se não houver substituto.
public sealed class FarewellModalModule : BaseInputModule
{
    public override bool ShouldActivateModule() { return isActiveAndEnabled; }
    public override void Process() {}
}

// A janela e o provador compartilham a mesma posse do cursor. Trocar entre
// eles não deve devolver o clique de abertura para o jogo.
internal sealed class FarewellInputLock
{
    // RWBY 1.10.0r consulta este campo em AllowPlayerControl e volta a
    // prender o cursor em GameState_Main.Update. Não há setter público.
    static readonly FieldInfo cursorFlag = typeof(GameState_Main).GetField(
        "m_cursorLock", BindingFlags.Instance | BindingFlags.NonPublic);
    GameState_Main state;
    PlayerInput actions;
    EventSystem events;
    BaseInputModule[] modules;
    FarewellModalModule sink;
    bool held, restoreFlag, restoreActions, visible;
    CursorLockMode cursorMode;

    public void Acquire(bool menuOpen)
    {
        if (!held)
        {
            cursorMode = Cursor.lockState;
            visible = Cursor.visible;
            held = true;
        }

        var app = ApplicationManager.Instance;
        var current = app ? app.State as GameState_Main : null;
        if (!object.ReferenceEquals(current, state))
        {
            ReleaseState();
            state = current;
            if (state != null && cursorFlag != null && cursorFlag.FieldType == typeof(bool)
                && !cursorFlag.IsInitOnly && (bool)cursorFlag.GetValue(state))
            {
                cursorFlag.SetValue(state, false);
                restoreFlag = true;
            }
        }

        // InControl lê ataques e navegação diretamente, fora do EventSystem.
        var input = app ? app.PlayerInput : null;
        if (!object.ReferenceEquals(input, actions))
        {
            ReleaseActions();
            actions = input;
            restoreActions = actions != null && actions.Enabled;
            if (restoreActions) actions.Enabled = false;
        }

        // Manter EventSystem.current disponível para o PanelController do jogo.
        var active = EventSystem.current;
        if (active != events)
        {
            ReleaseModules();
            events = active;
            if (events)
            {
                modules = events.GetComponents<BaseInputModule>();
                sink = events.gameObject.AddComponent<FarewellModalModule>();
                for (int i = 0; i < modules.Length; i++)
                {
                    if (modules[i] && modules[i].enabled) modules[i].enabled = false;
                    else modules[i] = null;
                }
            }
        }
        CursorLockMode target = menuOpen ? CursorLockMode.Confined : CursorLockMode.None;
        if (Cursor.lockState != target) Cursor.lockState = target;
        if (!Cursor.visible) Cursor.visible = true;
    }

    void ReleaseModules()
    {
        if (sink)
        {
            sink.enabled=false;
            UnityEngine.Object.Destroy(sink);
            sink=null;
        }
        if (modules != null)
            for (int i = 0; i < modules.Length; i++)
                if (modules[i]) modules[i].enabled = true;
        modules = null;
        events = null;
    }

    void ReleaseActions()
    {
        if (restoreActions && actions != null) actions.Enabled = true;
        actions = null;
        restoreActions = false;
    }

    void ReleaseState()
    {
        if (restoreFlag && state != null) cursorFlag.SetValue(state, true);
        state = null;
        restoreFlag = false;
    }

    public void Release()
    {
        if (!held) return;
        ReleaseActions();
        ReleaseState();
        ReleaseModules();
        Cursor.lockState = cursorMode;
        Cursor.visible = visible;
        held = false;
    }
}
