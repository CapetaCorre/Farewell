using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using InControl;
using UnityEngine;

internal sealed class DualSenseManager
{
    readonly List<DualSenseDevice> devices = new List<DualSenseDevice>();
    float nextScan, scanUntil;
    int lastHidCount = -1;

    // So o controle deste jogador recebe vibracao, luz e gatilhos; o outro e da segunda copia do jogo.
    DualSenseDevice Mine
    {
        get
        {
            if (DuplaLocal.Active) return DuplaLocal.MyPad() as DualSenseDevice;
            DualSenseDevice active = InputManager.ActiveDevice as DualSenseDevice;
            return active != null && devices.Contains(active) ? active : devices.Count > 0 ? devices[0] : null;
        }
    }

    public bool Connected { get { return devices.Count > 0; } }

    public void Update()
    {
        for (int i = devices.Count - 1; i >= 0; i--)
            if (!devices[i].IsConnected) Detach(i);

        if (Time.realtimeSinceStartup < nextScan) return;
        nextScan = Time.realtimeSinceStartup + 2f;
        ApplicationManager app = ApplicationManager.Instance;
        bool inMatch = app != null && app.State is GameState_Main;
        if (!inMatch || (devices.Count == 0 && NewHardware()))
        {
            DualSenseHid hid;
            while ((hid = DualSenseHid.TryOpen(IsOpen)) != null)
            {
                DualSenseDevice device = new DualSenseDevice(hid);
                devices.Add(device);
                InputManager.AttachDevice(device);
                Debug.Log("[Luz] DualSense PS5 conectado (" + (hid.IsBluetooth ? "Bluetooth" : "USB") + ")");
            }
        }
        if (devices.Count > 0) DetachDuplicateUnityDevices();
    }

    // Listar os HID do Windows custa alguns ms no thread do jogo. Durante a partida quem nao tem DualSense
    // pagava isso a cada 2 s; agora so quando algo foi ligado ou desligado (e por 10 s, ate o driver subir).
    bool NewHardware()
    {
        int count = DualSenseHid.RawDeviceCount();
        if (count < 0) return true;
        if (count != lastHidCount)
        {
            lastHidCount = count;
            scanUntil = Time.realtimeSinceStartup + 10f;
        }
        return Time.realtimeSinceStartup < scanUntil;
    }

    bool IsOpen(string path)
    {
        foreach (DualSenseDevice d in devices) if (d.Path == path) return true;
        return false;
    }

    public void UpdateGameplay(PlayerCharacter local, LuzConfig cfg)
    {
        DualSenseDevice device = Mine;
        if (device != null && device.IsConnected) device.UpdateGameplay(local, cfg);
    }

    public void Pulse(float left, float right, float duration)
    {
        DualSenseDevice device = Mine;
        if (device != null && device.IsConnected) device.TriggerExternalPulse(left, right, duration);
    }

    void DetachDuplicateUnityDevices()
    {
        var toDetach = new List<InputDevice>();
        foreach (InputDevice d in InputManager.Devices)
        {
            if (d == null || d is DualSenseDevice) continue;
            string n = (d.Name ?? "") + " " + (d.Meta ?? "");
            if (n.IndexOf("Wireless Controller", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("DualSense", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                toDetach.Add(d);
            }
        }
        foreach (InputDevice d in toDetach)
        {
            InputManager.DetachDevice(d);
            Debug.Log("[Luz] Removido dispositivo duplicado: " + d.Name);
        }
    }

    void Detach(int index)
    {
        DualSenseDevice device = devices[index];
        devices.RemoveAt(index);
        try { InputManager.DetachDevice(device); } catch { }
        device.Dispose();
        Debug.Log("[Luz] DualSense PS5 desconectado");
    }

    public void Dispose()
    {
        for (int i = devices.Count - 1; i >= 0; i--) Detach(i);
    }
}

internal sealed class DualSenseDevice : InputDevice
{
    delegate void UpdateStickDel(InputDevice dev, Vector2 value, ulong updateTick, float deltaTime);
    delegate void UpdateValDel(InputDevice dev, InputControlType type, float value, ulong updateTick, float deltaTime);
    delegate void UpdateStateDel(InputDevice dev, InputControlType type, bool state, ulong updateTick, float deltaTime);

    static readonly UpdateStickDel fnLeftStick = (UpdateStickDel)Delegate.CreateDelegate(typeof(UpdateStickDel), typeof(InputDevice).GetMethod("UpdateLeftStickWithValue", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic));
    static readonly UpdateStickDel fnRightStick = (UpdateStickDel)Delegate.CreateDelegate(typeof(UpdateStickDel), typeof(InputDevice).GetMethod("UpdateRightStickWithValue", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic));
    static readonly UpdateValDel fnValue = (UpdateValDel)Delegate.CreateDelegate(typeof(UpdateValDel), typeof(InputDevice).GetMethod("UpdateWithValue", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic));
    static readonly UpdateStateDel fnState = (UpdateStateDel)Delegate.CreateDelegate(typeof(UpdateStateDel), typeof(InputDevice).GetMethod("UpdateWithState", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic));

    readonly DualSenseHid hid;

    // Rumble do jogo (RumbleManager) + pulsos reativos
    float gameLeft, gameRight;
    float pulseLeft, pulseRight, pulseUntil;
    float specialSecondAt, specialSecondUntil;

    // Rastreio de estado do jogador
    PlayerCharacter trackedPlayer;
    float lastHitEnemyTime = -1f;
    float lastShield = -1f;
    bool wasSpecialFull;

    // Estado de saída enviado ao DualSense
    byte sentLeft, sentRight;
    byte sentR2Mode, sentR2P1, sentR2P2, sentR2P3;
    byte sentL2Mode, sentL2P1, sentL2P2;
    byte sentR, sentG, sentB;
    float nextOutputTime;

    bool wroteOutput;

    public bool IsConnected { get { return hid != null && hid.IsConnected; } }
    public string Path { get { return hid != null ? hid.Path : ""; } }

    public DualSenseDevice(DualSenseHid hid) : base("PlayStation 5 DualSense")
    {
        this.hid = hid;
        Meta = "Sony DualSense HID (" + (hid.IsBluetooth ? "Bluetooth" : "USB") + ") #" + ((uint)(hid.Path ?? "").GetHashCode()).ToString("x8");

        AddControl(InputControlType.LeftStickLeft, "Left Stick Left", 0.15f, 0.95f);
        AddControl(InputControlType.LeftStickRight, "Left Stick Right", 0.15f, 0.95f);
        AddControl(InputControlType.LeftStickUp, "Left Stick Up", 0.15f, 0.95f);
        AddControl(InputControlType.LeftStickDown, "Left Stick Down", 0.15f, 0.95f);

        AddControl(InputControlType.RightStickLeft, "Right Stick Left", 0.15f, 0.95f);
        AddControl(InputControlType.RightStickRight, "Right Stick Right", 0.15f, 0.95f);
        AddControl(InputControlType.RightStickUp, "Right Stick Up", 0.15f, 0.95f);
        AddControl(InputControlType.RightStickDown, "Right Stick Down", 0.15f, 0.95f);

        AddControl(InputControlType.LeftTrigger, "L2");
        AddControl(InputControlType.RightTrigger, "R2");

        AddControl(InputControlType.DPadUp, "D-Pad Up");
        AddControl(InputControlType.DPadDown, "D-Pad Down");
        AddControl(InputControlType.DPadLeft, "D-Pad Left");
        AddControl(InputControlType.DPadRight, "D-Pad Right");

        AddControl(InputControlType.Action1, "Cross");
        AddControl(InputControlType.Action2, "Circle");
        AddControl(InputControlType.Action3, "Square");
        AddControl(InputControlType.Action4, "Triangle");

        AddControl(InputControlType.LeftBumper, "L1");
        AddControl(InputControlType.RightBumper, "R1");

        AddControl(InputControlType.LeftStickButton, "L3");
        AddControl(InputControlType.RightStickButton, "R3");

        AddControl(InputControlType.Options, "Options");
        AddControl(InputControlType.Share, "Create");
        AddControl(InputControlType.TouchPadTap, "Touchpad");
        AddControl(InputControlType.Command, "Options");
    }

    public override void Update(ulong updateTick, float deltaTime)
    {
        if (hid == null || !hid.IsConnected) return;
        DualSenseState s = hid.GetState();

        float lx = (s.LX - 127.5f) / 127.5f;
        float ly = -(s.LY - 127.5f) / 127.5f;
        float rx = (s.RX - 127.5f) / 127.5f;
        float ry = -(s.RY - 127.5f) / 127.5f;

        fnLeftStick(this, new Vector2(lx, ly), updateTick, deltaTime);
        fnRightStick(this, new Vector2(rx, ry), updateTick, deltaTime);

        fnValue(this, InputControlType.LeftTrigger, s.L2 / 255f, updateTick, deltaTime);
        fnValue(this, InputControlType.RightTrigger, s.R2 / 255f, updateTick, deltaTime);

        int hat = s.Buttons0 & 0x0F;
        bool dUp = hat == 0 || hat == 1 || hat == 7;
        bool dRight = hat == 1 || hat == 2 || hat == 3;
        bool dDown = hat == 3 || hat == 4 || hat == 5;
        bool dLeft = hat == 5 || hat == 6 || hat == 7;

        fnState(this, InputControlType.DPadUp, dUp, updateTick, deltaTime);
        fnState(this, InputControlType.DPadRight, dRight, updateTick, deltaTime);
        fnState(this, InputControlType.DPadDown, dDown, updateTick, deltaTime);
        fnState(this, InputControlType.DPadLeft, dLeft, updateTick, deltaTime);

        fnState(this, InputControlType.Action3, (s.Buttons0 & 0x10) != 0, updateTick, deltaTime); // Square
        fnState(this, InputControlType.Action1, (s.Buttons0 & 0x20) != 0, updateTick, deltaTime); // Cross
        fnState(this, InputControlType.Action2, (s.Buttons0 & 0x40) != 0, updateTick, deltaTime); // Circle
        fnState(this, InputControlType.Action4, (s.Buttons0 & 0x80) != 0, updateTick, deltaTime); // Triangle

        fnState(this, InputControlType.LeftBumper, (s.Buttons1 & 0x01) != 0, updateTick, deltaTime);
        fnState(this, InputControlType.RightBumper, (s.Buttons1 & 0x02) != 0, updateTick, deltaTime);
        fnState(this, InputControlType.Share, (s.Buttons1 & 0x10) != 0, updateTick, deltaTime);
        fnState(this, InputControlType.Options, (s.Buttons1 & 0x20) != 0, updateTick, deltaTime);
        fnState(this, InputControlType.Command, (s.Buttons1 & 0x20) != 0, updateTick, deltaTime);
        fnState(this, InputControlType.LeftStickButton, (s.Buttons1 & 0x40) != 0, updateTick, deltaTime);
        fnState(this, InputControlType.RightStickButton, (s.Buttons1 & 0x80) != 0, updateTick, deltaTime);
        fnState(this, InputControlType.TouchPadTap, (s.Buttons2 & 0x02) != 0, updateTick, deltaTime);
    }

    public override void Vibrate(float leftMotor, float rightMotor)
    {
        gameLeft = Mathf.Clamp01(leftMotor);
        gameRight = Mathf.Clamp01(rightMotor);
    }

    public void TriggerExternalPulse(float left, float right, float duration)
    {
        if (hid == null || !hid.IsConnected) return;
        TriggerPulse(Mathf.Clamp01(left), Mathf.Clamp01(right), Mathf.Clamp(duration, 0.02f, 0.5f), Time.realtimeSinceStartup);
    }

    public void UpdateGameplay(PlayerCharacter local, LuzConfig cfg)
    {
        if (hid == null || !hid.IsConnected) return;
        float now = Time.realtimeSinceStartup;
        bool useTriggers = cfg == null || cfg.DualSenseTriggers;
        bool useLed = cfg == null || cfg.DualSenseLed;
        float rumbleScale = cfg != null ? cfg.DualSenseRumble : 1f;

        byte r2Mode = 0x00, r2p1 = 0, r2p2 = 0, r2p3 = 0;
        byte l2Mode = 0x00, l2p1 = 0, l2p2 = 0;
        byte ledR = 30, ledG = 80, ledB = 220;

        if (local && !local.IsDead && local.Stats)
        {
            if (trackedPlayer != local)
            {
                trackedPlayer = local;
                lastHitEnemyTime = local.LastTimeHitEnemy;
                lastShield = local.Stats.ShieldPercentage * local.Stats.MaxShield;
                wasSpecialFull = local.Stats.MaxSpecial > 0f && local.Stats.CurrentSpecial >= local.Stats.MaxSpecial;
            }

            // 1. Acerto de golpe no inimigo -> pulso seco no motor direito
            float hitTime = local.LastTimeHitEnemy;
            if (hitTime > lastHitEnemyTime + 0.001f)
            {
                lastHitEnemyTime = hitTime;
                TriggerPulse(0.12f, 0.45f, 0.06f, now);
            }

            // 2. Dano recebido na aura -> tranco no motor esquerdo
            float shield = local.Stats.ShieldPercentage * local.Stats.MaxShield;
            if (shield < lastShield - 0.5f)
            {
                float drop = Mathf.Clamp01((lastShield - shield) / Mathf.Max(1f, local.Stats.MaxShield) * 4f);
                TriggerPulse(Mathf.Max(0.45f, 0.75f * drop), 0.25f, 0.14f, now);
            }
            lastShield = shield;

            // 3. Especial ficou pronto -> toque duplo curto
            bool specialFull = local.Stats.MaxSpecial > 0f && local.Stats.CurrentSpecial >= local.Stats.MaxSpecial;
            if (specialFull && !wasSpecialFull)
            {
                TriggerPulse(0.08f, 0.60f, 0.08f, now);
                specialSecondAt = now + 0.16f;
                specialSecondUntil = now + 0.24f;
            }
            wasSpecialFull = specialFull;

            // 4. Gatilhos adaptativos em combate (R2 Weapon, L2 Resistance)
            bool lowAura = local.Stats.MaxShield > 0f && local.Stats.ShieldPercentage <= 0.25f;
            if (useTriggers)
            {
                r2Mode = 0x02; // Weapon
                r2p1 = 0x02;
                r2p2 = 0x05;
                r2p3 = lowAura ? (byte)0x07 : (byte)0x06;

                l2Mode = 0x01; // Continuous Resistance
                l2p1 = 0x02;
                l2p2 = lowAura ? (byte)0x06 : (byte)0x03;
            }

            // 5. Lightbar com a cor da personagem (ou pulso vermelho com aura baixa)
            if (useLed)
            {
                GetCharacterColor(local, out ledR, out ledG, out ledB);
                if (lowAura)
                {
                    float p = Mathf.PingPong(now * 4f, 1f);
                    ledR = (byte)(80 + 175 * p);
                    ledG = (byte)(ledG * 0.15f);
                    ledB = (byte)(ledB * 0.15f);
                }
            }
            else { ledR = ledG = ledB = 0; }
        }
        else
        {
            trackedPlayer = null;
            if (!useLed) { ledR = ledG = ledB = 0; }
        }

        float effLeft = gameLeft;
        float effRight = gameRight;
        if (now < pulseUntil)
        {
            if (pulseLeft > effLeft) effLeft = pulseLeft;
            if (pulseRight > effRight) effRight = pulseRight;
        }
        if (now >= specialSecondAt && now < specialSecondUntil)
        {
            if (0.60f > effRight) effRight = 0.60f;
            if (0.08f > effLeft) effLeft = 0.08f;
        }

        byte outLeft = (byte)(Mathf.Clamp01(effLeft * rumbleScale) * 255f);
        byte outRight = (byte)(Mathf.Clamp01(effRight * rumbleScale) * 255f);

        bool changed = outLeft != sentLeft || outRight != sentRight ||
                       r2Mode != sentR2Mode || r2p1 != sentR2P1 || r2p2 != sentR2P2 || r2p3 != sentR2P3 ||
                       l2Mode != sentL2Mode || l2p1 != sentL2P1 || l2p2 != sentL2P2 ||
                       ledR != sentR || ledG != sentG || ledB != sentB;

        bool stopping = (outLeft == 0 && outRight == 0) && (sentLeft != 0 || sentRight != 0);
        if (!changed) return;
        if (!stopping && now < nextOutputTime) return;

        sentLeft = outLeft;
        sentRight = outRight;
        sentR2Mode = r2Mode; sentR2P1 = r2p1; sentR2P2 = r2p2; sentR2P3 = r2p3;
        sentL2Mode = l2Mode; sentL2P1 = l2p1; sentL2P2 = l2p2;
        sentR = ledR; sentG = ledG; sentB = ledB;
        nextOutputTime = now + 0.016f;

        wroteOutput = true;
        hid.SendOutput(outLeft, outRight, r2Mode, r2p1, r2p2, r2p3, l2Mode, l2p1, l2p2, ledR, ledG, ledB);
    }

    void TriggerPulse(float left, float right, float duration, float now)
    {
        if (now >= pulseUntil || left >= pulseLeft || right >= pulseRight)
        {
            pulseLeft = left;
            pulseRight = right;
            pulseUntil = now + duration;
        }
    }

    static void GetCharacterColor(PlayerCharacter player, out byte r, out byte g, out byte b)
    {
        string n = (player.name ?? "").ToLowerInvariant();
        if (player.PlayableCharacterDefinition != null && !string.IsNullOrEmpty(player.PlayableCharacterDefinition.name))
            n += " " + player.PlayableCharacterDefinition.name.ToLowerInvariant();

        if (n.Contains("ruby")) { r = 220; g = 20; b = 35; return; }
        if (n.Contains("weiss")) { r = 120; g = 210; b = 255; return; }
        if (n.Contains("blake")) { r = 150; g = 50; b = 230; return; }
        if (n.Contains("yang")) { r = 255; g = 190; b = 20; return; }
        r = 180; g = 190; b = 210;
    }

    public void Dispose()
    {
        if (hid != null)
        {
            if (hid.IsConnected && wroteOutput)
                hid.SendOutput(0, 0, 0, 0, 0, 0, 0, 0, 0, 30, 80, 220);
            hid.Dispose();
        }
    }
}

internal struct DualSenseState
{
    public byte LX, LY, RX, RY, L2, R2, Buttons0, Buttons1, Buttons2;
}

internal sealed class DualSenseHid : IDisposable
{
    const ushort SonyVid = 0x054C;
    const ushort DualSensePid = 0x0CE6;
    const ushort DualSenseEdgePid = 0x0DF2;

    const uint GENERIC_READ = 0x80000000;
    const uint GENERIC_WRITE = 0x40000000;
    const uint FILE_SHARE_READ = 0x00000001;
    const uint FILE_SHARE_WRITE = 0x00000002;
    const uint OPEN_EXISTING = 3;
    const int DIGCF_PRESENT = 0x02;
    const int DIGCF_DEVICEINTERFACE = 0x10;
    static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

    readonly IntPtr handle;
    readonly int inputLen;
    readonly int outputLen;
    readonly bool isBt;
    readonly object stateLock = new object();
    readonly object writeLock = new object();
    readonly AutoResetEvent writeSignal = new AutoResetEvent(false);
    byte[] pendingReport;
    DualSenseState state;
    volatile bool running;
    bool disposed;
    Thread readThread;
    Thread writeThread;

    public string Path { get; private set; }
    public bool IsBluetooth { get { return isBt; } }
    public bool IsConnected { get { return running; } }

    DualSenseHid(string path, IntPtr handle, int inputLen, int outputLen, bool isBt)
    {
        Path = path;
        this.handle = handle;
        this.inputLen = inputLen;
        this.outputLen = outputLen;
        this.isBt = isBt;
        state = new DualSenseState { LX = 128, LY = 128, RX = 128, RY = 128 };
        running = true;
        readThread = new Thread(ReadLoop) { IsBackground = true, Name = "DualSenseHID" };
        readThread.Start();
        writeThread = new Thread(WriteLoop) { IsBackground = true, Name = "DualSenseHID_Out" };
        writeThread.Start();
    }

    public DualSenseState GetState()
    {
        lock (stateLock) return state;
    }

    void ReadLoop()
    {
        byte[] buf = new byte[Math.Max(inputLen, 78)];
        while (running)
        {
            uint read = 0;
            if (!ReadFile(handle, buf, (uint)inputLen, out read, IntPtr.Zero) || read == 0)
            {
                running = false;
                break;
            }

            DualSenseState next = default(DualSenseState);
            bool valid = false;

            if (buf[0] == 0x01 && read >= 11 && !isBt)
            {
                next.LX = buf[1];
                next.LY = buf[2];
                next.RX = buf[3];
                next.RY = buf[4];
                next.L2 = buf[5];
                next.R2 = buf[6];
                next.Buttons0 = buf[8];
                next.Buttons1 = buf[9];
                next.Buttons2 = buf[10];
                valid = true;
            }
            else if (buf[0] == 0x31 && read >= 12)
            {
                next.LX = buf[2];
                next.LY = buf[3];
                next.RX = buf[4];
                next.RY = buf[5];
                next.L2 = buf[6];
                next.R2 = buf[7];
                next.Buttons0 = buf[9];
                next.Buttons1 = buf[10];
                next.Buttons2 = buf[11];
                valid = true;
            }
            else if (buf[0] == 0x01 && read >= 10 && isBt)
            {
                next.LX = buf[1];
                next.LY = buf[2];
                next.RX = buf[3];
                next.RY = buf[4];
                next.Buttons0 = buf[5];
                next.Buttons1 = buf[6];
                next.Buttons2 = buf[7];
                next.L2 = buf[8];
                next.R2 = buf[9];
                valid = true;
            }

            if (valid)
            {
                lock (stateLock) state = next;
            }
        }
    }

    public void SendOutput(byte leftHeavy, byte rightLight,
        byte r2Mode, byte r2p1, byte r2p2, byte r2p3,
        byte l2Mode, byte l2p1, byte l2p2,
        byte ledR, byte ledG, byte ledB)
    {
        if (!running || handle == INVALID_HANDLE_VALUE) return;
        try
        {
            int len = isBt ? Math.Max(outputLen, 78) : Math.Max(outputLen, 48);
            byte[] report = new byte[len];
            int b;

            if (!isBt)
            {
                report[0] = 0x02;
                b = 1;
            }
            else
            {
                report[0] = 0x31;
                report[1] = 0x02;
                b = 2;
            }

            report[b + 0] = 0x0F; // rumble + right trigger + left trigger
            report[b + 1] = 0x04; // lightbar RGB
            report[b + 2] = rightLight;
            report[b + 3] = leftHeavy;

            // Right Trigger (R2)
            report[b + 10] = r2Mode;
            report[b + 11] = r2p1;
            report[b + 12] = r2p2;
            report[b + 13] = r2p3;

            // Left Trigger (L2)
            report[b + 21] = l2Mode;
            report[b + 22] = l2p1;
            report[b + 23] = l2p2;

            // Lightbar RGB
            report[b + 44] = ledR;
            report[b + 45] = ledG;
            report[b + 46] = ledB;

            if (isBt)
            {
                uint crc = ComputeBtCrc32(report, 74);
                report[74] = (byte)(crc & 0xFF);
                report[75] = (byte)((crc >> 8) & 0xFF);
                report[76] = (byte)((crc >> 16) & 0xFF);
                report[77] = (byte)((crc >> 24) & 0xFF);
            }

            lock (writeLock)
            {
                pendingReport = report;
            }
            try { writeSignal.Set(); } catch { }
        }
        catch { }
    }

    void WriteLoop()
    {
        while (true)
        {
            // Ao desligar ainda envia o ultimo relatorio: e o que solta os gatilhos e apaga a vibracao.
            bool last = !running;
            if (!last) try { writeSignal.WaitOne(100); } catch { break; }
            if (handle == INVALID_HANDLE_VALUE) break;
            byte[] report = null;
            lock (writeLock)
            {
                report = pendingReport;
                pendingReport = null;
            }
            if (report == null)
            {
                if (last) break;
                continue;
            }
            try
            {
                uint written;
                if (!WriteFile(handle, report, (uint)report.Length, out written, IntPtr.Zero))
                {
                    running = false;
                    break;
                }
            }
            catch
            {
                running = false;
                break;
            }
        }
    }

    static uint ComputeBtCrc32(byte[] data, int length)
    {
        uint crc = 0xFFFFFFFFu;
        crc = Crc32Byte(crc, 0xA2);
        for (int i = 0; i < length; i++)
            crc = Crc32Byte(crc, data[i]);
        return ~crc;
    }

    static uint Crc32Byte(uint crc, byte b)
    {
        crc ^= b;
        for (int j = 0; j < 8; j++)
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : (crc >> 1);
        return crc;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        running = false;
        try { writeSignal.Set(); } catch { }
        // O CloseHandle espera a leitura em andamento terminar. Com o controle dormindo ela nao termina
        // nunca, e o jogo travava ao fechar: primeiro os threads saem, depois o handle fecha.
        bool written = Join(writeThread, 250);
        bool read = Join(readThread, 60);
        if (!read || !written)
        {
            try { CancelIoEx(handle, IntPtr.Zero); } catch (EntryPointNotFoundException) { }
            read = Join(readThread, 200);
            written = Join(writeThread, 100);
        }
        if (!read || !written)
        {
            Debug.LogWarning("[Luz] DualSense nao respondeu ao desligar.");
            return; // melhor deixar o handle para o Windows fechar do que travar a saida
        }
        if (handle != INVALID_HANDLE_VALUE) CloseHandle(handle);
        try { writeSignal.Close(); } catch { }
    }

    static bool Join(Thread t, int ms)
    {
        return t == null || !t.IsAlive || t.Join(ms);
    }

    // Quantos dispositivos de entrada o Windows ve. Chamada barata, serve para saber se algo mudou.
    public static int RawDeviceCount()
    {
        try
        {
            uint count = 0;
            return GetRawInputDeviceList(IntPtr.Zero, ref count, (uint)(IntPtr.Size == 8 ? 16 : 8)) == uint.MaxValue ? -1 : (int)count;
        }
        catch { return -1; }
    }

    // Aparelhos da Sony que nao sao DualSense: nao precisa abrir de novo a cada busca.
    static readonly HashSet<string> notDualSense = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public static DualSenseHid TryOpen(Predicate<string> skip)
    {
        Guid hidGuid;
        HidD_GetHidGuid(out hidGuid);
        IntPtr devInfo = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (devInfo == INVALID_HANDLE_VALUE) return null;

        try
        {
            var ifaceData = new SP_DEVICE_INTERFACE_DATA();
            ifaceData.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
            uint index = 0;
            while (SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref hidGuid, index++, ref ifaceData))
            {
                uint requiredSize = 0;
                SetupDiGetDeviceInterfaceDetail(devInfo, ref ifaceData, IntPtr.Zero, 0, out requiredSize, IntPtr.Zero);
                if (requiredSize == 0) continue;

                IntPtr detailBuf = Marshal.AllocHGlobal((int)requiredSize);
                try
                {
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(devInfo, ref ifaceData, detailBuf, requiredSize, out requiredSize, IntPtr.Zero))
                        continue;

                    IntPtr pathPtr = new IntPtr(detailBuf.ToInt64() + 4);
                    string path = Marshal.PtrToStringAuto(pathPtr);
                    // O fabricante aparece no caminho (USB vid_054c, Bluetooth vid&0002054c). Sem este filtro
                    // todo teclado, mouse e controle do PC era aberto em cada busca.
                    if (string.IsNullOrEmpty(path) || path.IndexOf("054c", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (notDualSense.Contains(path) || (skip != null && skip(path))) continue;

                    IntPtr h = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                    if (h == INVALID_HANDLE_VALUE) continue;

                    var attr = new HIDD_ATTRIBUTES();
                    attr.Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES));
                    if (HidD_GetAttributes(h, ref attr) && attr.VendorID == SonyVid &&
                        (attr.ProductID == DualSensePid || attr.ProductID == DualSenseEdgePid))
                    {
                        IntPtr preparsed;
                        int inLen = 64, outLen = 48;
                        if (HidD_GetPreparsedData(h, out preparsed))
                        {
                            try
                            {
                                HIDP_CAPS caps;
                                if (HidP_GetCaps(preparsed, out caps) >= 0)
                                {
                                    inLen = caps.InputReportByteLength;
                                    outLen = caps.OutputReportByteLength;
                                }
                            }
                            finally { HidD_FreePreparsedData(preparsed); }
                        }

                        bool bt = inLen >= 78 || path.IndexOf("{00001124-0000-1000-8000-00805f9b34fb}", StringComparison.OrdinalIgnoreCase) >= 0;
                        return new DualSenseHid(path, h, inLen, outLen, bt);
                    }
                    if (attr.VendorID == SonyVid) notDualSense.Add(path);
                    CloseHandle(h);
                }
                finally { Marshal.FreeHGlobal(detailBuf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(devInfo); }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")]
    static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll")]
    static extern bool HidD_GetAttributes(IntPtr hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll")]
    static extern bool HidD_GetPreparsedData(IntPtr hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll")]
    static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll")]
    static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, int flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
    static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint GetRawInputDeviceList(IntPtr list, ref uint count, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CancelIoEx(IntPtr file, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    static extern IntPtr CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadFile(IntPtr hFile, [Out] byte[] lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool WriteFile(IntPtr hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr hObject);
}
