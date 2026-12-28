using System;
using System.Collections.Generic;
using UnityEngine;

internal sealed class SkinRandomizer
{
    public delegate void RollNoticeCallback(string message);
    public RollNoticeCallback OnRollNotice = null;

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
        public string LastSkinId = "";
        public readonly SkinManager Manager = new SkinManager();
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

    readonly List<string> candidatePool = new List<string>(24);
    readonly List<string> filteredPickBuf = new List<string>(24);
    readonly ChaosActorSlot[] chaosSlots = new ChaosActorSlot[MaxChaosSlots];
    readonly List<Component> nearbyEnemiesBuf = new List<Component>(16);
    readonly Queue<int> pendingChaosRollSlots = new Queue<int>(MaxChaosSlots);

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
        for (int i = 0; i < MaxChaosSlots; i++)
            chaosSlots[i] = new ChaosActorSlot();
    }

    public void Initialize(string modDirectory)
    {
        baseDirectory = modDirectory;
        for (int i = 0; i < MaxChaosSlots; i++)
            chaosSlots[i].Manager.Initialize(modDirectory);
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
            if (wasEnabled || ActiveChaosCount > 0)
                StopAndRestoreChaos();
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
            IsActive = false;
            BannerAlpha = 0f;
            return;
        }

        IsActive = true;
        int mode = Mathf.Clamp(cfg.RandomizerMode, 0, 1);
        ModeLabel = mode == 1 ? "CHAOS" : "RANDO";

        // Se desligou o modo Chaos (voltou para Rando), limpa imediatamente os inimigos/NPCs transformados
        if (lastMode == 1 && mode == 0)
            RestoreAllChaosSlots();
        lastMode = mode;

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
                localSkins.PrewarmSkinAssets(candidatePool);
            }
        }

        if (!wasEnabled)
        {
            wasEnabled = true;
            ScheduleNextInterval(cfg, now);
            // Dispara o primeiro sorteio curto apos 0.6s para feedback imediato ao ativar
            IntervalTotal = Mathf.Max(5f, IntervalTotal);
            nextRollAt = now + 0.35f;
        }

        // Atualiza timer e alpha do banner discreto
        TimeRemaining = Mathf.Max(0f, nextRollAt - now);
        UpdateBannerAlpha(cfg, now);

        // No modo Chaos, varre inimigos/NPCs vivos proximos periodicamente e remove mortos na hora
        if (mode == 1)
            MaintainChaosTargets(local, now, cfg);

        // Pausa novos sorteios enquanto o Modo Foto / Provador 360 estiver congelando a cena
        if (pauseRolls)
            return; // TickChaosManagers ja roda 1x por quadro no Luz.LateUpdate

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
                if (ApplyRandomSkinToChaosSlot(slotIdx, cfg))
                    processed++;
            }
        }
    }

    public void TickChaosManagers()
    {
        // Chamado 1x por quadro pelo Luz.LateUpdate; evita tocar nos 6 slots quando o Chaos esta ocioso
        if (ActiveChaosCount == 0 && !AnyChaosSlotInUse()) return;
        int active = 0;
        for (int i = 0; i < MaxChaosSlots; i++)
        {
            ChaosActorSlot slot = chaosSlots[i];
            if (slot.Actor == null || (slot.BaseChar != null && slot.BaseChar.IsDead) || !slot.Actor.gameObject.activeInHierarchy)
            {
                if (slot.Manager.IsApplied || slot.Actor != null)
                    ClearSingleChaosSlot(slot);
                continue;
            }
            slot.Manager.Tick();
            if (slot.Manager.IsApplied)
                active++;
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

        // Sorteia para o jogador local (o DuoSkinSync propaga automaticamente para os ate 3 colegas na sala!)
        string currentId = cfg.SkinEnabled ? (cfg.ActiveSkin ?? "") : "";
        if (cfg.SkinEnabled && cfg.SkinPerCharacter && !string.IsNullOrEmpty(localSkins.CurrentCharacterKey))
        {
            string bound = localSkins.GetSkinForCharacter(localSkins.CurrentCharacterKey);
            if (!string.IsNullOrEmpty(bound)) currentId = bound;
        }

        string picked = PickFromPool(candidatePool, currentId, lastLocalRolledId, cfg.RandomizerNoRepeat);
        lastLocalRolledId = picked;

        float fadeSec = Mathf.Clamp(cfg.RandomizerFadeSec, 0f, 1.5f);
        localSkins.CrossfadeDuration = fadeSec;

        if (string.IsNullOrEmpty(picked))
        {
            // Caiu em "Original do Jogo"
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

        lastRollAt = now;

        // No modo Chaos, enfileira os inimigos/NPCs rastreados para receberem skins escalonadas nos proximos frames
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
            // Licencas Steam/DLC checadas em GetLicensedPlayableSkinIds (sem alteracao); so cacheamos o resultado
            List<string> playables = SkinManager.GetLicensedPlayableSkinIds();
            for (int i = 0; i < playables.Count; i++)
            {
                string id = playables[i];
                string charName = id.Substring(SkinManager.PlayableSkinPrefix.Length);
                // Se "Original" ja esta no pool, evita colocar @Char:Ruby quando jogando de Ruby para nao dobrar o peso do original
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

        if (cfg.RandomizerIncludeOriginal)
            candidatePool.Add(""); // "" representa o visual original nativo da personagem

        // 1) Skins customizadas compativeis (cache) + filtro barato de integridade em squad ate 4 (hash ja cacheado)
        bool online = skinSync != null && cfg.DuoOnline && cfg.DuoShareSkin;
        for (int i = 0; i < compatBaseIds.Count; i++)
        {
            string id = compatBaseIds[i];
            if (online && !skinSync.IsSkinSharedByAllPeers(id, localSkins.ComputeSkinShortHash(id)))
                continue;
            candidatePool.Add(id);
        }

        // 2) Personagens jogaveis licenciados na conta Steam ("@Char:Ruby" .. "@Char:Ren", respeitando DLC!)
        for (int i = 0; i < playableIdsCache.Count; i++)
            candidatePool.Add(playableIdsCache[i]);

        // Fallback seguro: se o filtro online removeu todas as pastas customizadas e Original estava desligado, garante Original
        if (candidatePool.Count == 0)
            candidatePool.Add("");
    }

    string PickFromPool(List<string> pool, string currentId, string previousRolledId, bool avoidRepeat)
    {
        if (pool.Count == 0) return "";
        if (pool.Count == 1 || !avoidRepeat)
            return pool[UnityEngine.Random.Range(0, pool.Count)];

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
        return src[UnityEngine.Random.Range(0, src.Count)];
    }

    // ---- Modo Chaos: Gerenciamento Seguro de Inimigos / NPCs na Cena ----

    void MaintainChaosTargets(PlayerCharacter local, float now, LuzConfig cfg)
    {
        if (now < nextChaosScanAt) return;
        nextChaosScanAt = now + ChaosScanInterval;

        // Limpa slots invalidos ou muito distantes (> 42m) para reciclar nos inimigos em combate ativo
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

        // Busca BaseCharacters (GrimmCharacter / Androids / NPCs) vivos em raio proximo
        // FindObjectsOfType varre a cena inteira: com slots livres mas sem inimigos por perto, espaca a proxima varredura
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
            slot.Actor = target;
            slot.BaseChar = target as BaseCharacter;
            slot.InstanceId = target.GetInstanceID();
            slot.LastSkinId = "";
            pendingChaosRollSlots.Enqueue(i);
        }
        if (pendingChaosRollSlots.Count > 0 && nextChaosStepAt < now)
            nextChaosStepAt = now + 0.05f;
    }

    bool AnyChaosSlotInUse()
    {
        for (int i = 0; i < MaxChaosSlots; i++)
        {
            ChaosActorSlot s = chaosSlots[i];
            if (s.Actor != null || s.Manager.IsApplied || s.Manager.IsCrossfading) return true;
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

    bool ApplyRandomSkinToChaosSlot(int slotIdx, LuzConfig cfg)
    {
        if (slotIdx < 0 || slotIdx >= MaxChaosSlots) return false;
        ChaosActorSlot slot = chaosSlots[slotIdx];
        if (slot.Actor == null || (slot.BaseChar != null && slot.BaseChar.IsDead))
        {
            ClearSingleChaosSlot(slot);
            return false;
        }

        // No Chaos para criaturas Grimm/Androids, prioriza skins 3D rigged / personagens jogaveis (que usam retargeting de ossos)
        filteredPickBuf.Clear();
        for (int i = 0; i < candidatePool.Count; i++)
        {
            string cid = candidatePool[i];
            if (string.IsNullOrEmpty(cid)) continue;
            if (cfg.RandomizerNoRepeat && string.Equals(cid, slot.LastSkinId, StringComparison.OrdinalIgnoreCase))
                continue;
            filteredPickBuf.Add(cid);
        }
        if (filteredPickBuf.Count == 0)
        {
            for (int i = 0; i < candidatePool.Count; i++)
                if (!string.IsNullOrEmpty(candidatePool[i])) filteredPickBuf.Add(candidatePool[i]);
        }
        if (filteredPickBuf.Count == 0) return false;

        string chosen = filteredPickBuf[UnityEngine.Random.Range(0, filteredPickBuf.Count)];
        float fade = Mathf.Clamp(cfg.RandomizerFadeSec, 0f, 1.2f);
        bool applied = slot.Manager.ApplyToActor(slot.Actor, chosen, hideWeaponOverride: false, crossfadeSec: fade);
        if (applied)
        {
            slot.LastSkinId = chosen;
            return true;
        }

        // Se a criatura nao for humanoide o suficiente (ex: Deathstalker escorpiao), libera o slot sem erro visual
        ClearSingleChaosSlot(slot);
        return false;
    }

    static void ClearSingleChaosSlot(ChaosActorSlot slot)
    {
        if (slot == null) return;
        slot.Manager.Restore();
        slot.Actor = null;
        slot.BaseChar = null;
        slot.InstanceId = 0;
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
        IntervalTotal = UnityEngine.Random.Range(minS, maxS);
        nextRollAt = now + IntervalTotal;
    }

    void UpdateBannerAlpha(LuzConfig cfg, float now)
    {
        // Se o usuario habilitou o cronometro continuo no HUD, mantem visivel de forma discreta (0.85) e pulsa para 1.0 no sorteio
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
            // Nos ultimos 3s antes do proximo sorteio tambem sobe suavemente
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
            chaosSlots[i].Manager.Dispose();
    }
}
