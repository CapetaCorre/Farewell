using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

internal sealed class SkinRandomizer
{
    public delegate void RollNoticeCallback(string message);
    public RollNoticeCallback OnRollNotice = null;

    // Filtro tematico (Ideia #17 — Chaos Tematico): 0=Todos, 1=Festival, 2=Angelical, 3=Combate
    public static readonly string[] ThemeFilterLabels =
    {
        "Todos", "Festival", "Angelical", "Combate"
    };

    const string ChallengeCodeAlphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    // Limites seguros de performance para o Modo Chaos (evita gargalo de CPU/GPU em hordas grandes)
    const int MaxChaosSlots = 6;
    const int MaxSwapsPerRollBatch = 2;
    const float ChaosScanInterval = 1.75f;
    const float MaxChaosDistanceSqr = 42f * 42f;
    const float BannerFadeInSec = 0.25f;
    const float BannerHoldSec = 3.2f;
    const float BannerFadeOutSec = 0.65f;

    sealed class ChaosActorSlot
    {
        public Component Actor;
        public BaseCharacter BaseChar;
        public int InstanceId;
        public bool IsBossCandidate;
        public string LastSkinId = "";
        public SkinManager Manager;
    }

    // PRNG deterministico xorshift32 (zero-GC, independente de UnityEngine.Random global!)
    struct SeededRng
    {
        uint state;

        public void Seed(uint seed)
        {
            state = seed != 0u ? seed : 0x9E3779B9u;
        }

        public uint NextUInt()
        {
            uint x = state != 0u ? state : 0x9E3779B9u;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            state = x;
            return x;
        }

        public int Range(int minInclusive, int maxExclusive)
        {
            if (maxExclusive <= minInclusive + 1) return minInclusive;
            uint span = (uint)(maxExclusive - minInclusive);
            return minInclusive + (int)(NextUInt() % span);
        }

        public float Range(float minInclusive, float maxInclusive)
        {
            if (maxInclusive <= minInclusive) return minInclusive;
            float t = (NextUInt() & 0x00FFFFFFu) / 16777215f;
            return minInclusive + (maxInclusive - minInclusive) * t;
        }
    }

    // Propriedades de leitura direta para o HUD (Duo.DrawRandomizerBanner) e Menu.cs
    public bool IsActive { get; private set; }
    public string ModeLabel { get; private set; }
    public string LastRolledName { get; private set; }
    public float TimeRemaining { get; private set; }
    public float IntervalTotal { get; private set; }
    public float BannerAlpha { get; private set; }
    public int PoolCount { get { return candidatePool.Count; } }
    public int ActiveChaosCount { get; private set; }
    public int RollSequenceIndex { get; private set; }

    /// <summary>
    /// Filtro tematico do Chaos/Randomizer (Ideia #17): 0=Todos, 1=Festival, 2=Angelical, 3=Combate.
    /// Pode ser sincronizado por Config.cs / Menu.cs ou embutido no Codigo de Desafio.
    /// </summary>
    public int ThemeFilter
    {
        get { return themeFilter; }
        set
        {
            int clamped = Mathf.Clamp(value, 0, 3);
            if (themeFilter != clamped)
            {
                themeFilter = clamped;
                UpdateModeLabel(lastMode >= 0 ? lastMode : 0);
            }
        }
    }

    public string ActiveThemeFilterLabel
    {
        get { return ThemeFilterLabels[Mathf.Clamp(themeFilter, 0, ThemeFilterLabels.Length - 1)]; }
    }

    /// <summary>
    /// Codigo/Seed de Desafio (Ideia #23): quando UseChallengeSeed == true (ou ChallengeSeedString preenchida),
    /// toda a sala repete exatamente a mesma sequencia de skins e intervalos de tempo!
    /// </summary>
    public bool UseChallengeSeed
    {
        get { return useChallengeSeed; }
        set
        {
            if (useChallengeSeed != value)
            {
                useChallengeSeed = value;
                if (useChallengeSeed && activeSeedValue == 0u)
                    GenerateNewChallengeCode(themeFilter, lastMode == 1);
                ResetDeterministicSequence();
                UpdateModeLabel(lastMode >= 0 ? lastMode : 0);
            }
        }
    }

    public string ChallengeCode { get { return activeChallengeCode; } }
    public uint NumericSeed { get { return activeSeedValue; } }

    readonly List<string> candidatePool = new List<string>(24);
    readonly List<string> unfilteredFallbackPool = new List<string>(24);
    readonly List<string> filteredPickBuf = new List<string>(24);
    readonly ChaosActorSlot[] chaosSlots = new ChaosActorSlot[MaxChaosSlots];
    readonly List<Component> nearbyEnemiesBuf = new List<Component>(16);
    readonly Queue<int> pendingChaosRollSlots = new Queue<int>(MaxChaosSlots);

    int themeFilter; // 0=Todos, 1=Festival, 2=Angelical, 3=Combate
    bool useChallengeSeed;
    uint activeSeedValue;
    string activeChallengeCode = "";
    SeededRng playerRng;
    SeededRng chaosRng;

    string baseDirectory;
    bool wasEnabled;
    int lastMode = -1;
    float nextRollAt;
    float lastRollAt = -999f;
    float nextChaosScanAt;
    float nextChaosStepAt;
    float nextPrewarmCheckAt;
    string lastLocalRolledId = "";
    int prewarmedCatalogCount = -1;

    // Escolha feita pelo jogador antes do sorteio mexer na configuracao. Volta quando o sorteio e desligado.
    bool hasUserChoice, userSkinEnabled, wroteSkinEnabled;
    string userActiveSkin, userBindings, wroteActiveSkin, wroteBindings;

    // Cache de compatibilidade: EvaluateCompatibility le weights.txt do disco e varre todos os Transforms do
    // personagem por skin. Antes rodava a cada 4s + em cada sorteio; agora so quando personagem/catalogo/config mudam.
    readonly List<string> compatBaseIds = new List<string>(24);
    readonly List<string> playableIdsCache = new List<string>(8);
    int compatPlayerId;
    int compatCatalogCount = -1;
    string compatCharKey = "";
    bool compatIncludeOriginal, compatIncludePlayable;
    bool compatValid;
    bool includePlayableCached;

    public SkinRandomizer()
    {
        ModeLabel = "RANDO";
        LastRolledName = "Original";
        IntervalTotal = 25f;
        TimeRemaining = 25f;
        GenerateNewChallengeCode(0, false, activateSeed: false);
        for (int i = 0; i < MaxChaosSlots; i++)
            chaosSlots[i] = new ChaosActorSlot();
    }

    public void Initialize(string modDirectory)
    {
        baseDirectory = modDirectory;
    }

    /// <summary>
    /// Aplica uma string de seed numerica (ex: "123456") ou codigo curto compartilhavel (ex: "FW-F7K9M2").
    /// Codigos com prefixo FW-T/F/A/C ou CX-T/F/A/C tambem podem carregar o filtro tematico do desafio!
    /// </summary>
    public bool SetChallengeSeedOrCode(string rawInput, bool applyEmbeddedTheme = true)
    {
        if (string.IsNullOrEmpty(rawInput))
        {
            useChallengeSeed = false;
            ResetDeterministicSequence();
            UpdateModeLabel(lastMode >= 0 ? lastMode : 0);
            return false;
        }

        string clean = rawInput.Trim().ToUpperInvariant();
        if (clean.Length == 0)
        {
            useChallengeSeed = false;
            UpdateModeLabel(lastMode >= 0 ? lastMode : 0);
            return false;
        }

        int parsedTheme;
        uint parsedSeed = ParseSeedOrCode(clean, out parsedTheme);
        if (applyEmbeddedTheme && parsedTheme >= 0 && parsedTheme <= 3)
            themeFilter = parsedTheme;

        activeSeedValue = parsedSeed != 0u ? parsedSeed : 0xA53C9E17u;
        activeChallengeCode = FormatShareableChallengeCode(activeSeedValue, themeFilter, lastMode == 1);
        useChallengeSeed = true;
        ResetDeterministicSequence();
        UpdateModeLabel(lastMode >= 0 ? lastMode : 0);
        return true;
    }

    public string GenerateNewChallengeCode(int forThemeFilter, bool isChaosMode, bool activateSeed = true)
    {
        uint tickBits = (uint)(Environment.TickCount ^ (int)(Time.realtimeSinceStartup * 1000f));
        if (tickBits == 0u) tickBits = 0x5F3759DFu;
        tickBits ^= tickBits << 13;
        tickBits ^= tickBits >> 17;
        tickBits ^= tickBits << 5;

        themeFilter = Mathf.Clamp(forThemeFilter, 0, 3);
        activeSeedValue = (tickBits & 0x00FFFFFFu) != 0u ? (tickBits & 0x00FFFFFFu) : 0x0042AF19u;
        activeChallengeCode = FormatShareableChallengeCode(activeSeedValue, themeFilter, isChaosMode);
        if (activateSeed)
            useChallengeSeed = true;
        ResetDeterministicSequence();
        UpdateModeLabel(isChaosMode ? 1 : (lastMode >= 0 ? lastMode : 0));
        return activeChallengeCode;
    }

    public void ResetDeterministicSequence()
    {
        uint baseSeed = activeSeedValue != 0u ? activeSeedValue : 0x9E3779B9u;
        playerRng.Seed(baseSeed ^ ((uint)(themeFilter + 1) * 0x9E3779B1u));
        chaosRng.Seed((baseSeed * 1664525u + 1013904223u) ^ 0xC4A055EEu);
        RollSequenceIndex = 0;
        lastLocalRolledId = "";
        if (wasEnabled)
            nextRollAt = Time.realtimeSinceStartup + 0.25f;
    }

    public static string FormatShareableChallengeCode(uint seed24, int themeIdx, bool chaosMode)
    {
        char modeChar = chaosMode ? 'X' : 'R';
        char themeChar;
        switch (Mathf.Clamp(themeIdx, 0, 3))
        {
            case 1: themeChar = 'F'; break; // Festival
            case 2: themeChar = 'A'; break; // Angelical
            case 3: themeChar = 'C'; break; // Combate
            default: themeChar = 'T'; break; // Todos
        }

        uint v = (seed24 & 0x00FFFFFFu);
        if (v == 0u) v = 1u;
        var sb = new StringBuilder(10);
        sb.Append('F').Append(modeChar).Append('-').Append(themeChar);
        for (int i = 0; i < 5; i++)
        {
            int idx = (int)((v >> (i * 5)) & 31u);
            sb.Append(ChallengeCodeAlphabet[idx]);
        }
        return sb.ToString();
    }

    static uint ParseSeedOrCode(string upper, out int embeddedTheme)
    {
        embeddedTheme = -1;

        // 1) Tenta numero inteiro puro (ex: "20261228")
        uint numeric;
        if (uint.TryParse(upper, NumberStyles.Integer, CultureInfo.InvariantCulture, out numeric) && numeric != 0u)
            return numeric;

        // 2) Tenta nosso formato compacto FR-Fxxxxx / FX-Axxxxx / FW-Cxxxxx
        string compact = upper.Replace(" ", "");
        int dash = compact.IndexOf('-');
        if (dash == 2 && (compact[0] == 'F') && compact.Length == 9)
        {
            char tc = compact[3];
            if (tc == 'T') embeddedTheme = 0;
            else if (tc == 'F') embeddedTheme = 1;
            else if (tc == 'A') embeddedTheme = 2;
            else if (tc == 'C') embeddedTheme = 3;

            if (embeddedTheme >= 0)
            {
                uint decoded = 0u;
                bool valid = true;
                for (int i = 0; i < 5; i++)
                {
                    int digit = ChallengeCodeAlphabet.IndexOf(compact[4 + i]);
                    if (digit < 0) { valid = false; break; }
                    decoded |= ((uint)digit << (i * 5));
                }
                if (valid && decoded != 0u)
                    return decoded & 0x00FFFFFFu;
            }
        }

        // 3) Qualquer palavra/frase amigavel (ex: "BEACON-DUO", "MIKU2026") vira FNV-1a 24-bit deterministico!
        uint fnv = 2166136261u;
        for (int i = 0; i < compact.Length; i++)
            fnv = (fnv ^ compact[i]) * 16777619u;
        uint folded = (fnv ^ (fnv >> 24)) & 0x00FFFFFFu;
        return folded != 0u ? folded : 0x0077A1B3u;
    }

    bool ConfigIsOurs(LuzConfig cfg)
    {
        return hasUserChoice && cfg.SkinEnabled == wroteSkinEnabled && string.Equals(cfg.ActiveSkin ?? "", wroteActiveSkin)
            && string.Equals(cfg.SkinBindings ?? "", wroteBindings);
    }

    void RememberUserChoice(LuzConfig cfg)
    {
        if (ConfigIsOurs(cfg)) return; // ainda e a skin que o proprio sorteio pos
        hasUserChoice = true;
        userSkinEnabled = cfg.SkinEnabled;
        userActiveSkin = cfg.ActiveSkin ?? "";
        userBindings = cfg.SkinBindings ?? "";
    }

    void NoteWritten(LuzConfig cfg)
    {
        wroteSkinEnabled = cfg.SkinEnabled;
        wroteActiveSkin = cfg.ActiveSkin ?? "";
        wroteBindings = cfg.SkinBindings ?? "";
    }

    // Se o jogador trocou de skin a mao com o sorteio ligado, a escolha nova e que vale.
    void RestoreUserChoice(LuzConfig cfg, SkinManager localSkins)
    {
        bool ours = ConfigIsOurs(cfg);
        hasUserChoice = false;
        if (!ours) return;
        cfg.SkinEnabled = userSkinEnabled;
        cfg.ActiveSkin = userActiveSkin;
        cfg.SkinBindings = userBindings;
        localSkins.LoadPerCharacterBindings(userBindings);
    }

    public void CopyChallengeCodeToClipboard()
    {
        if (string.IsNullOrEmpty(activeChallengeCode))
            activeChallengeCode = FormatShareableChallengeCode(activeSeedValue, themeFilter, lastMode == 1);
        GUIUtility.systemCopyBuffer = activeChallengeCode;
    }

    public bool PasteChallengeCodeFromClipboard()
    {
        string clip = GUIUtility.systemCopyBuffer;
        if (string.IsNullOrEmpty(clip)) return false;
        return SetChallengeSeedOrCode(clip, applyEmbeddedTheme: true);
    }

    public void ForceRollNow()
    {
        if (!IsActive)
        {
            nextRollAt = 0f;
            return;
        }
        nextRollAt = Time.realtimeSinceStartup;
    }

    void UpdateModeLabel(int mode)
    {
        string baseLbl = mode == 1 ? "CHAOS" : "RANDO";
        if (themeFilter > 0 && themeFilter < ThemeFilterLabels.Length)
            baseLbl = baseLbl + "•" + ThemeFilterLabels[themeFilter].ToUpperInvariant();
        if (useChallengeSeed && !string.IsNullOrEmpty(activeChallengeCode))
            baseLbl = baseLbl + " #" + activeChallengeCode;
        ModeLabel = baseLbl;
    }

    /// <summary>
    /// Chamado no Update/LateUpdate do Luz.cs. Gerencia o cronometro aleatorio (15s..45s),
    /// o pre-cache zero-travada, o sorteio do jogador local e os slots limitados do modo Chaos.
    /// </summary>
    public void Update(
        PlayerCharacter local,
        List<PlayerCharacter> allPlayers,
        LuzConfig cfg,
        SkinManager localSkins,
        DuoSkinSync skinSync,
        bool pauseRolls)
    {
        if (cfg == null || localSkins == null || !local || local.IsDead)
        {
            // Morrer nao reinicia o sorteio: com o codigo de desafio, quem caia voltava ao primeiro
            // passo da sequencia e ficava com skins diferentes das dos amigos.
            if (ActiveChaosCount > 0 || AnyChaosSlotInUse())
                RestoreAllChaosSlots();
            IsActive = false;
            BannerAlpha = 0f;
            return;
        }

        bool wantActive = cfg.RandomizerEnabled;
        if (!wantActive)
        {
            if (wasEnabled)
            {
                wasEnabled = false;
                StopAndRestoreChaos();
            }
            if (hasUserChoice) RestoreUserChoice(cfg, localSkins);
            IsActive = false;
            BannerAlpha = 0f;
            return;
        }

        IsActive = true;
        int mode = Mathf.Clamp(cfg.RandomizerMode, 0, 1);

        if (lastMode != mode)
        {
            if (lastMode == 1 && mode == 0)
                RestoreAllChaosSlots();
            lastMode = mode;
            if (!string.IsNullOrEmpty(activeChallengeCode))
                activeChallengeCode = FormatShareableChallengeCode(activeSeedValue, themeFilter, mode == 1);
            UpdateModeLabel(mode);
        }

        float now = Time.realtimeSinceStartup;

        // 1) Pre-aquecimento Zero-Travada quando liga o Randomizer ou quando o catalogo muda
        if (!wasEnabled || now >= nextPrewarmCheckAt)
        {
            nextPrewarmCheckAt = now + 4.0f;
            RebuildCandidatePool(local, cfg, localSkins, skinSync);
            if (prewarmedCatalogCount != localSkins.Catalog.Count || includePlayableCached != cfg.RandomizerIncludePlayableChars)
            {
                prewarmedCatalogCount = localSkins.Catalog.Count;
                includePlayableCached = cfg.RandomizerIncludePlayableChars;
                if (SkinThemesManager.ActiveInstance != null)
                    SkinThemesManager.ActiveInstance.SyncWithCatalog(localSkins);
                localSkins.PrewarmSkinAssets(unfilteredFallbackPool);
            }
        }

        if (!wasEnabled)
        {
            wasEnabled = true;
            if (useChallengeSeed)
                ResetDeterministicSequence();
            UpdateModeLabel(mode);
            ScheduleNextInterval(cfg, now);
            // Dispara o primeiro sorteio curto apos 0.35s para feedback imediato ao ativar
            IntervalTotal = Mathf.Max(5f, IntervalTotal);
            nextRollAt = now + 0.35f;
        }

        // Atualiza timer e alpha do banner discreto
        TimeRemaining = Mathf.Max(0f, nextRollAt - now);
        UpdateBannerAlpha(cfg, now);

        // No modo Chaos, varre inimigos/NPCs vivos proximos periodicamente e remove mortos na hora
        if (mode == 1)
            MaintainChaosTargets(local, now);

        // Pausa novos sorteios enquanto o Modo Foto / Provador 360 estiver congelando a cena
        if (pauseRolls)
            return;

        // 2) Chegou a hora do sorteio!
        if (now >= nextRollAt)
        {
            RebuildCandidatePool(local, cfg, localSkins, skinSync);
            ExecuteRollCycle(local, cfg, localSkins, mode, now);
            ScheduleNextInterval(cfg, now);
            TimeRemaining = Mathf.Max(0f, nextRollAt - now);
        }

        // 3) Processa fila escalonada do Chaos (no maximo MaxSwapsPerRollBatch por frame para manter 0 hitch!)
        if (mode == 1 && pendingChaosRollSlots.Count > 0 && now >= nextChaosStepAt)
        {
            nextChaosStepAt = now + 0.08f;
            int processed = 0;
            while (pendingChaosRollSlots.Count > 0 && processed < MaxSwapsPerRollBatch)
            {
                int slotIdx = pendingChaosRollSlots.Dequeue();
                if (ApplyRandomSkinToChaosSlot(slotIdx, cfg, localSkins))
                    processed++;
            }
        }
    }

    public void TickChaosManagers()
    {
        if (ActiveChaosCount == 0 && !AnyChaosSlotInUse()) return;
        int active = 0;
        for (int i = 0; i < MaxChaosSlots; i++)
        {
            ChaosActorSlot slot = chaosSlots[i];
            if (slot.Actor == null || (slot.BaseChar != null && slot.BaseChar.IsDead) || !slot.Actor.gameObject.activeInHierarchy)
            {
                if ((slot.Manager != null && slot.Manager.IsApplied) || slot.Actor != null)
                    ClearSingleChaosSlot(slot);
                continue;
            }
            if (slot.Manager != null)
            {
                if (slot.Manager.IsStale)
                {
                    ClearSingleChaosSlot(slot); // skins recarregadas: a proxima varredura veste de novo
                    continue;
                }
                slot.Manager.Tick();
                if (slot.Manager.IsApplied)
                    active++;
            }
        }
        ActiveChaosCount = active;
    }

    void ExecuteRollCycle(PlayerCharacter local, LuzConfig cfg, SkinManager localSkins, int mode, float now)
    {
        if (candidatePool.Count == 0)
        {
            LastRolledName = "Sem skins no pool";
            lastRollAt = now;
            return;
        }

        string currentId = cfg.SkinEnabled ? (cfg.ActiveSkin ?? "") : "";
        if (cfg.SkinEnabled && cfg.SkinPerCharacter && !string.IsNullOrEmpty(localSkins.CurrentCharacterKey))
        {
            string bound = localSkins.GetSkinForCharacter(localSkins.CurrentCharacterKey);
            if (!string.IsNullOrEmpty(bound)) currentId = bound;
        }

        // Com Challenge Seed ativa, nao filtra por currentId arbitrario anterior ao inicio da sequencia no passo #0,
        // garantindo que todos os amigos na sala obtenham exatamente a mesma sequencia de skins!
        string avoidCurrent = (useChallengeSeed && RollSequenceIndex == 0) ? lastLocalRolledId : currentId;
        string picked = PickFromPool(candidatePool, avoidCurrent, lastLocalRolledId, cfg.RandomizerNoRepeat, useChaosRng: false);
        lastLocalRolledId = picked;
        RollSequenceIndex++;

        float fadeSec = Mathf.Clamp(cfg.RandomizerFadeSec, 0f, 1.5f);
        localSkins.CrossfadeDuration = fadeSec;
        RememberUserChoice(cfg);

        if (string.IsNullOrEmpty(picked))
        {
            if (cfg.SkinPerCharacter && !string.IsNullOrEmpty(localSkins.CurrentCharacterKey))
            {
                localSkins.SetSkinForCharacter(localSkins.CurrentCharacterKey, "");
                cfg.SkinBindings = localSkins.SavePerCharacterBindings();
            }
            cfg.SkinEnabled = false;
            cfg.ActiveSkin = "";
            localSkins.ApplyToActor(local, "", cfg.SkinHideWeapon, fadeSec);
            LastRolledName = "Original (" + SkinManager.DetectCharacterKey(local) + ")";
        }
        else
        {
            cfg.SkinEnabled = true;
            if (cfg.SkinPerCharacter && !string.IsNullOrEmpty(localSkins.CurrentCharacterKey))
            {
                localSkins.SetSkinForCharacter(localSkins.CurrentCharacterKey, picked);
                cfg.SkinBindings = localSkins.SavePerCharacterBindings();
            }
            else
            {
                cfg.ActiveSkin = picked;
            }
            localSkins.ApplyToActor(local, picked, cfg.SkinHideWeapon, fadeSec);
            LastRolledName = SkinManager.FormatSkinDisplayName(picked);
        }

        NoteWritten(cfg);
        lastRollAt = now;

        if (mode == 1)
        {
            pendingChaosRollSlots.Clear();
            for (int i = 0; i < MaxChaosSlots; i++)
            {
                if (chaosSlots[i].Actor != null)
                    pendingChaosRollSlots.Enqueue(i);
            }
            nextChaosStepAt = now + 0.04f;
        }

        if (OnRollNotice != null)
            OnRollNotice("[" + ModeLabel + "] " + LastRolledName);
    }

    public void InvalidateCompatCache()
    {
        compatValid = false;
    }

    void RebuildCompatBase(PlayerCharacter local, LuzConfig cfg, SkinManager localSkins)
    {
        string pChar = SkinManager.DetectCharacterKey(local);
        int pid = local.GetInstanceID();
        if (compatValid && pid == compatPlayerId && compatCatalogCount == localSkins.Catalog.Count &&
            compatIncludeOriginal == cfg.RandomizerIncludeOriginal && compatIncludePlayable == cfg.RandomizerIncludePlayableChars &&
            string.Equals(pChar, compatCharKey))
            return;

        compatValid = true;
        compatPlayerId = pid;
        compatCatalogCount = localSkins.Catalog.Count;
        compatCharKey = pChar;
        compatIncludeOriginal = cfg.RandomizerIncludeOriginal;
        compatIncludePlayable = cfg.RandomizerIncludePlayableChars;

        if (SkinThemesManager.ActiveInstance != null)
            SkinThemesManager.ActiveInstance.SyncWithCatalog(localSkins);

        compatBaseIds.Clear();
        for (int i = 0; i < localSkins.Catalog.Count; i++)
        {
            SkinCatalogEntry e = localSkins.Catalog[i];
            if (e == null || string.IsNullOrEmpty(e.Id)) continue;

            string reason;
            SkinCompatStatus st = localSkins.EvaluateCompatibility(e.Id, local, out reason);
            if (st == SkinCompatStatus.Incompatible) continue;

            if (e.Kind == SkinKind.TextureOverride &&
                !string.IsNullOrEmpty(pChar) &&
                !string.Equals(e.TargetCharacter, "Any", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(e.TargetCharacter, pChar, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            compatBaseIds.Add(e.Id);
        }

        playableIdsCache.Clear();
        if (cfg.RandomizerIncludePlayableChars)
        {
            // Licencas Steam/DLC checadas em GetLicensedPlayableSkinIds (intacto); so cacheamos o resultado
            List<string> playables = SkinManager.GetLicensedPlayableSkinIds();
            for (int i = 0; i < playables.Count; i++)
            {
                string id = playables[i];
                string charName = id.Substring(SkinManager.PlayableSkinPrefix.Length);
                if (cfg.RandomizerIncludeOriginal && string.Equals(charName, pChar, StringComparison.OrdinalIgnoreCase))
                    continue;
                playableIdsCache.Add(id);
            }
        }
    }

    void RebuildCandidatePool(PlayerCharacter local, LuzConfig cfg, SkinManager localSkins, DuoSkinSync skinSync)
    {
        RebuildCompatBase(local, cfg, localSkins);
        candidatePool.Clear();
        unfilteredFallbackPool.Clear();

        if (cfg.RandomizerIncludeOriginal)
            unfilteredFallbackPool.Add("");

        bool online = skinSync != null && cfg.DuoOnline && cfg.DuoShareSkin;
        for (int i = 0; i < compatBaseIds.Count; i++)
        {
            string id = compatBaseIds[i];
            if (online && !skinSync.IsSkinSharedByAllPeers(id, localSkins.ComputeSkinShortHash(id)))
                continue;
            unfilteredFallbackPool.Add(id);
        }

        for (int i = 0; i < playableIdsCache.Count; i++)
            unfilteredFallbackPool.Add(playableIdsCache[i]);

        // Ordena de forma deterministica quando Challenge Seed estiver ativa (mesma ordem independente do SO/filesystem!)
        if (useChallengeSeed && unfilteredFallbackPool.Count > 1)
            unfilteredFallbackPool.Sort(StringComparer.OrdinalIgnoreCase);

        // Aplica filtro do Chaos Tematico (Ideia #17): 0=Todos, 1=Festival, 2=Angelical, 3=Combate
        SkinThemesManager tm = SkinThemesManager.ActiveInstance;
        if (themeFilter > 0)
        {
            for (int i = 0; i < unfilteredFallbackPool.Count; i++)
            {
                string id = unfilteredFallbackPool[i];
                SkinCatalogEntry entry = !string.IsNullOrEmpty(id) ? localSkins.GetEntry(id) : null;
                bool matches = tm != null
                    ? tm.MatchesCategoryFilter(id, themeFilter, entry)
                    : ((int)SkinThemesManager.ClassifySkinCategory(id, entry != null ? entry.ThemeTag : null) == themeFilter);
                if (matches)
                    candidatePool.Add(id);
            }
        }

        // Se Todos (0) ou se o filtro tematico escolhido nao encontrou nenhuma skin instalada, faz fallback seguro para o pool completo
        if (candidatePool.Count == 0)
        {
            for (int i = 0; i < unfilteredFallbackPool.Count; i++)
                candidatePool.Add(unfilteredFallbackPool[i]);
        }

        if (candidatePool.Count == 0)
            candidatePool.Add("");
    }

    int NextRandomIndex(int count, bool useChaosRng)
    {
        if (count <= 1) return 0;
        if (!useChallengeSeed)
            return UnityEngine.Random.Range(0, count);
        return useChaosRng ? chaosRng.Range(0, count) : playerRng.Range(0, count);
    }

    float NextRandomFloat(float minVal, float maxVal)
    {
        if (!useChallengeSeed)
            return UnityEngine.Random.Range(minVal, maxVal);
        return playerRng.Range(minVal, maxVal);
    }

    string PickFromPool(List<string> pool, string currentId, string previousRolledId, bool avoidRepeat, bool useChaosRng)
    {
        if (pool.Count == 0) return "";
        if (pool.Count == 1 || !avoidRepeat)
            return pool[NextRandomIndex(pool.Count, useChaosRng)];

        filteredPickBuf.Clear();
        for (int i = 0; i < pool.Count; i++)
        {
            string cand = pool[i];
            if (!string.Equals(cand, currentId, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(cand, previousRolledId, StringComparison.OrdinalIgnoreCase))
            {
                filteredPickBuf.Add(cand);
            }
        }
        if (filteredPickBuf.Count == 0)
        {
            for (int i = 0; i < pool.Count; i++)
            {
                if (!string.Equals(pool[i], currentId, StringComparison.OrdinalIgnoreCase))
                    filteredPickBuf.Add(pool[i]);
            }
        }
        List<string> src = filteredPickBuf.Count > 0 ? filteredPickBuf : pool;
        return src[NextRandomIndex(src.Count, useChaosRng)];
    }

    // ---- Modo Chaos: Gerenciamento Seguro de Inimigos / NPCs na Cena ----

    void MaintainChaosTargets(PlayerCharacter local, float now)
    {
        if (now < nextChaosScanAt) return;
        nextChaosScanAt = now + ChaosScanInterval;

        Vector3 myPos = local.transform.position;
        int freeSlots = 0;
        for (int i = 0; i < MaxChaosSlots; i++)
        {
            ChaosActorSlot s = chaosSlots[i];
            if (s.Actor == null || (s.BaseChar != null && s.BaseChar.IsDead) || !s.Actor.gameObject.activeInHierarchy ||
                (s.Actor.transform.position - myPos).sqrMagnitude > MaxChaosDistanceSqr * 1.4f)
            {
                ClearSingleChaosSlot(s);
                freeSlots++;
            }
        }

        if (freeSlots == 0 || candidatePool.Count == 0) return;

        nearbyEnemiesBuf.Clear();
        BaseCharacter[] chars = UnityEngine.Object.FindObjectsOfType<BaseCharacter>();
        for (int i = 0; i < chars.Length; i++)
        {
            BaseCharacter bc = chars[i];
            if (!bc || bc is PlayerCharacter || bc.IsDead || !bc.gameObject.activeInHierarchy) continue;
            if ((bc.transform.position - myPos).sqrMagnitude > MaxChaosDistanceSqr) continue;
            if (IsActorAlreadyInChaosSlots(bc.GetInstanceID())) continue;
            nearbyEnemiesBuf.Add(bc);
            if (nearbyEnemiesBuf.Count >= 12) break;
        }

        if (nearbyEnemiesBuf.Count == 0)
        {
            nextChaosScanAt = now + ChaosScanInterval * 2f;
            return;
        }

        int enemyCursor = 0;
        for (int i = 0; i < MaxChaosSlots && enemyCursor < nearbyEnemiesBuf.Count; i++)
        {
            ChaosActorSlot slot = chaosSlots[i];
            if (slot.Actor != null) continue;

            Component target = nearbyEnemiesBuf[enemyCursor++];
            BaseCharacter bc = target as BaseCharacter;
            slot.Actor = target;
            slot.BaseChar = bc;
            slot.InstanceId = target.GetInstanceID();
            slot.IsBossCandidate = DetectBossOrEliteEnemy(bc);
            slot.LastSkinId = "";
            pendingChaosRollSlots.Enqueue(i);
        }
        if (pendingChaosRollSlots.Count > 0 && nextChaosStepAt < now)
            nextChaosStepAt = now + 0.05f;
    }

    static bool DetectBossOrEliteEnemy(BaseCharacter bc)
    {
        if (!bc) return false;
        string nm = (bc.name ?? "").ToLowerInvariant();
        if (nm.Contains("alpha") || nm.Contains("mutant") || nm.Contains("boss") ||
            nm.Contains("ursa_major") || nm.Contains("lieutenant") || nm.Contains("merlot"))
            return true;
        return bc.transform.lossyScale.y > 1.35f;
    }

    bool AnyChaosSlotInUse()
    {
        for (int i = 0; i < MaxChaosSlots; i++)
        {
            ChaosActorSlot s = chaosSlots[i];
            if (s.Actor != null || (s.Manager != null && (s.Manager.IsApplied || s.Manager.IsCrossfading))) return true;
        }
        return false;
    }

    bool IsActorAlreadyInChaosSlots(int instanceId)
    {
        for (int i = 0; i < MaxChaosSlots; i++)
        {
            if (chaosSlots[i].Actor != null && chaosSlots[i].InstanceId == instanceId)
                return true;
        }
        return false;
    }

    bool ApplyRandomSkinToChaosSlot(int slotIdx, LuzConfig cfg, SkinManager masterSkins)
    {
        if (slotIdx < 0 || slotIdx >= MaxChaosSlots) return false;
        ChaosActorSlot slot = chaosSlots[slotIdx];
        if (slot.Actor == null || (slot.BaseChar != null && slot.BaseChar.IsDead))
        {
            ClearSingleChaosSlot(slot);
            return false;
        }

        filteredPickBuf.Clear();
        // No Chaos Tematico (Ideia #17), chefes/alphas priorizam variantes de destaque (ex: Angelical / Riven / Miku) dentro do tema!
        if (slot.IsBossCandidate && themeFilter > 0)
        {
            for (int i = 0; i < candidatePool.Count; i++)
            {
                string cid = candidatePool[i];
                if (string.IsNullOrEmpty(cid) || cid.StartsWith(SkinManager.PlayableSkinPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (cfg.RandomizerNoRepeat && string.Equals(cid, slot.LastSkinId, StringComparison.OrdinalIgnoreCase))
                    continue;
                filteredPickBuf.Add(cid);
            }
        }

        if (filteredPickBuf.Count == 0)
        {
            for (int i = 0; i < candidatePool.Count; i++)
            {
                string cid = candidatePool[i];
                if (string.IsNullOrEmpty(cid)) continue;
                if (cfg.RandomizerNoRepeat && string.Equals(cid, slot.LastSkinId, StringComparison.OrdinalIgnoreCase))
                    continue;
                filteredPickBuf.Add(cid);
            }
        }
        if (filteredPickBuf.Count == 0)
        {
            for (int i = 0; i < candidatePool.Count; i++)
                if (!string.IsNullOrEmpty(candidatePool[i])) filteredPickBuf.Add(candidatePool[i]);
        }
        if (filteredPickBuf.Count == 0) return false;

        string chosen = filteredPickBuf[NextRandomIndex(filteredPickBuf.Count, useChaosRng: true)];
        if (slot.Manager == null)
        {
            slot.Manager = new SkinManager();
            if (masterSkins != null) slot.Manager.InitializeShared(masterSkins);
            else if (!string.IsNullOrEmpty(baseDirectory)) slot.Manager.Initialize(baseDirectory);
        }
        float fade = Mathf.Clamp(cfg.RandomizerFadeSec, 0f, 1.2f);
        bool applied = slot.Manager.ApplyToActor(slot.Actor, chosen, hideWeaponOverride: false, crossfadeSec: fade);
        if (applied)
        {
            slot.LastSkinId = chosen;
            return true;
        }

        ClearSingleChaosSlot(slot);
        return false;
    }

    static void ClearSingleChaosSlot(ChaosActorSlot slot)
    {
        if (slot == null) return;
        if (slot.Manager != null) slot.Manager.Restore();
        slot.Actor = null;
        slot.BaseChar = null;
        slot.InstanceId = 0;
        slot.IsBossCandidate = false;
        slot.LastSkinId = "";
    }

    public void RestoreAllChaosSlots()
    {
        pendingChaosRollSlots.Clear();
        for (int i = 0; i < MaxChaosSlots; i++)
            ClearSingleChaosSlot(chaosSlots[i]);
        ActiveChaosCount = 0;
    }

    void ScheduleNextInterval(LuzConfig cfg, float now)
    {
        float minS = Mathf.Clamp(cfg.RandomizerMinSec, 5f, 180f);
        float maxS = Mathf.Clamp(cfg.RandomizerMaxSec, minS, 240f);
        IntervalTotal = NextRandomFloat(minS, maxS);
        nextRollAt = now + IntervalTotal;
    }

    void UpdateBannerAlpha(LuzConfig cfg, float now)
    {
        float sinceRoll = now - lastRollAt;
        float toastAlpha = 0f;
        if (sinceRoll >= 0f && sinceRoll < (BannerFadeInSec + BannerHoldSec + BannerFadeOutSec))
        {
            if (sinceRoll < BannerFadeInSec)
                toastAlpha = sinceRoll / BannerFadeInSec;
            else if (sinceRoll < BannerFadeInSec + BannerHoldSec)
                toastAlpha = 1f;
            else
                toastAlpha = 1f - ((sinceRoll - BannerFadeInSec - BannerHoldSec) / BannerFadeOutSec);
        }

        if (cfg.RandomizerShowTimer)
        {
            float urgent = TimeRemaining <= 3.0f ? Mathf.Lerp(0.78f, 1.0f, 1f - (TimeRemaining / 3.0f)) : 0.78f;
            BannerAlpha = Mathf.Max(toastAlpha, urgent);
        }
        else
        {
            BannerAlpha = Mathf.Clamp01(toastAlpha);
        }
    }

    public void StopAndRestoreChaos()
    {
        RestoreAllChaosSlots();
        wasEnabled = false;
        IsActive = false;
        BannerAlpha = 0f;
    }

    public void Dispose()
    {
        StopAndRestoreChaos();
        for (int i = 0; i < MaxChaosSlots; i++)
            if (chaosSlots[i].Manager != null) chaosSlots[i].Manager.Dispose();
    }
}
