using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

internal static class LithiumPatches
{
    public static bool Enabled = true;
    public static int AppliedCount { get; private set; }

    static bool s_applied;

    const BindingFlags kAllFlags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    // =========================================================================
    // Camera.main cache (1x por frame)
    // =========================================================================
    static int s_camFrame = -1;
    static Camera s_cachedMainCam;

    static Camera GetCachedMainCamera()
    {
        int f = Time.frameCount;
        if (f != s_camFrame)
        {
            s_camFrame = f;
            s_cachedMainCam = Camera.main;
        }
        return s_cachedMainCam;
    }

    // =========================================================================
    // MaterialPropertyBlock compartilhado + cache de Shader.PropertyToID
    // =========================================================================
    static MaterialPropertyBlock s_sharedMpb;
    static int s_colorPropId;
    static readonly Dictionary<string, int> s_propIdCache = new Dictionary<string, int>(16);

    static MaterialPropertyBlock GetSharedMpb()
    {
        if (s_sharedMpb == null)
        {
            s_sharedMpb = new MaterialPropertyBlock();
            s_colorPropId = Shader.PropertyToID("_Color");
        }
        return s_sharedMpb;
    }

    static int GetShaderPropertyId(string propName)
    {
        if (string.IsNullOrEmpty(propName))
        {
            if (s_colorPropId == 0)
                s_colorPropId = Shader.PropertyToID("_Color");
            return s_colorPropId;
        }
        int id;
        if (!s_propIdCache.TryGetValue(propName, out id))
        {
            id = Shader.PropertyToID(propName);
            if (s_propIdCache.Count > 128)
                s_propIdCache.Clear();
            s_propIdCache[propName] = id;
        }
        return id;
    }

    // =========================================================================
    // FieldRefs / MethodInfos cacheados por patch
    // =========================================================================

    // 1. PatternAI.Update
    static FieldInfo s_fiPatternBase;
    static MethodInfo s_miPatternResetChain;
    static MethodInfo s_miPatternUseAbility;
    static FieldBox<PatternAI, PatternAI.PatternBehavior[]> s_frPatternBehaviors;
    static FieldBox<PatternAI, float> s_frPatternTurnSpeed;
    static FieldBox<PatternAI, float> s_frPatternConeDeg;
    static FieldBox<PatternAI, PatternAI.PatternBehavior> s_frPatternEquippedBehavior;
    static FieldBox<PatternAI, PatternAI.AbilityChain> s_frPatternEquippedChain;
    static FieldBox<PatternAI, Roost.Timer> s_frPatternAbilityTimer;
    static FieldBox<PatternAI, Roost.Timer> s_frPatternFallbackTimer;
    static FieldBox<PatternAI, int> s_frPatternChainCounter;
    static FieldBox<PatternAI, BaseEntity> s_frPatternTarget;
    static FieldBox<PatternAI, bool> s_frPatternAbilityInitiated;
    static FieldBox<PatternAI, bool> s_frPatternInTransition;

    // 2. TargetingFilters.GetFilteredTargets
    static readonly List<BaseEntity> s_targetScratch = new List<BaseEntity>(32);
    static readonly BaseEntity[] s_noTargets = new BaseEntity[0];

    // 3. PlayerData.GetCharacterUpgrades (cache fixo de 8 slots sem GC/leak)
    sealed class UpgradeCacheSlot
    {
        public PlayerData Owner;
        public readonly string[] Snapshot = new string[16];
        public CharacterUpgrade[] Result;
        public CharacterUpgradeDatabase LastDb;
    }
    static readonly UpgradeCacheSlot[] s_upgradeCache = new UpgradeCacheSlot[8];
    static int s_upgradeCacheNextEvict;

    // 4. DynamicBone.LateUpdate
    static FieldBox<DynamicBone, float> s_frBoneWeight;
    static FieldBox<DynamicBone, bool> s_frBoneDistantDisabled;
    static FieldBox<DynamicBone, Vector3> s_frBoneObjectMove;
    static FieldBox<DynamicBone, Vector3> s_frBoneObjectPrevPos;
    static Action<DynamicBone> s_boneSkipUpdateParticles;
    static Action<DynamicBone> s_boneResetParticlesPos;

    // 6. InteractIcon.Update
    static FieldBox<InteractIcon, RectTransform> s_frInteractRect;
    static FieldBox<InteractIcon, CanvasGroup> s_frInteractCanvasGroup;
    static FieldBox<InteractIcon, Text> s_frInteractInfoUi;
    static readonly Dictionary<int, Transform> s_interactRootCache = new Dictionary<int, Transform>(32);

    // 7. GameChallengeBoss.Update
    static FieldBox<GameChallengeBoss, BossChallengeAction> s_frBossAction;
    static FieldBox<GameChallengeBoss, BaseEntity> s_frBossEntity;
    static FieldBox<GameChallengeBoss, BossChallengeAction.BossTaunt> s_frBossCurrentTaunt;
    static FieldBox<GameChallengeBoss, List<CharacterMessageAction>> s_frBossRemainingMsgs;
    static FieldBox<GameChallengeBoss, Roost.Timer> s_frBossTauntTimer;

    // 8. ScoreboardController.UpdateController
    static FieldBox<ScoreboardController, Scoreboard> s_frScoreboardOverlay;

    // 9. CombatText.Update
    static FieldBox<CombatText, float> s_frCombatMaxSpeed;
    static FieldBox<CombatText, float> s_frCombatMinSpeed;
    static FieldBox<CombatText, float> s_frCombatLifeTime;
    static FieldBox<CombatText, float> s_frCombatT;
    static readonly Dictionary<int, Renderer> s_combatRendererCache = new Dictionary<int, Renderer>(64);

    // 10. GlowMaterial.Update
    static FieldBox<GlowMaterial, Renderer[]> s_frGlowRenderers;
    static FieldBox<GlowMaterial, string> s_frGlowProperty;
    static FieldBox<GlowMaterial, float> s_frGlowSpeed;
    static FieldBox<GlowMaterial, Color> s_frGlowStartColor;
    static FieldBox<GlowMaterial, Color> s_frGlowEndColor;

    // 11. InterfaceMovement.Button.Update
    static FieldBox<InterfaceMovement.Button, Renderer> s_frButtonRenderer;
    sealed class ButtonStateEntry
    {
        public InterfaceMovement.ButtonManager Manager;
        public float Alpha;
        public float LastAppliedAlpha;
        public bool Initialized;
    }
    static readonly Dictionary<int, ButtonStateEntry> s_buttonCache = new Dictionary<int, ButtonStateEntry>(32);

    // =========================================================================
    // Apply(Harmony)
    // =========================================================================
    public static void Apply(Harmony harmony)
    {
        if (s_applied || harmony == null)
            return;
        s_applied = true;
        AppliedCount = 0;

        for (int i = 0; i < s_upgradeCache.Length; i++)
        {
            if (s_upgradeCache[i] == null)
                s_upgradeCache[i] = new UpgradeCacheSlot();
        }
        GetSharedMpb();

        Type self = typeof(LithiumPatches);

        // 1. PatternAI.Update
        try
        {
            MethodInfo target = typeof(PatternAI).GetMethod("Update", kAllFlags, null, Type.EmptyTypes, null);
            FieldInfo fiBase = typeof(EntityComponent<GrimmCharacter>).GetField("<m_base>k__BackingField", kAllFlags);
            FieldInfo fiBehaviors = typeof(PatternAI).GetField("m_patternBehaviors", kAllFlags);
            FieldInfo fiTurnSpeed = typeof(PatternAI).GetField("m_turnSpeed", kAllFlags);
            FieldInfo fiCone = typeof(PatternAI).GetField("m_detectionConeDegrees", kAllFlags);
            FieldInfo fiEqBehavior = typeof(PatternAI).GetField("m_equippedBehvaior", kAllFlags);
            FieldInfo fiEqChain = typeof(PatternAI).GetField("m_equippedAbilityChain", kAllFlags);
            FieldInfo fiAbTimer = typeof(PatternAI).GetField("m_abilityTimer", kAllFlags);
            FieldInfo fiFbTimer = typeof(PatternAI).GetField("m_fallbackTimer", kAllFlags);
            FieldInfo fiCounter = typeof(PatternAI).GetField("m_chainCounter", kAllFlags);
            FieldInfo fiTarget = typeof(PatternAI).GetField("m_target", kAllFlags);
            FieldInfo fiInitiated = typeof(PatternAI).GetField("m_abilityInitiated", kAllFlags);
            FieldInfo fiInTrans = typeof(PatternAI).GetField("m_inPatternTransition", kAllFlags);
            MethodInfo miReset = typeof(PatternAI).GetMethod("ResetAbilityChain", kAllFlags, null, Type.EmptyTypes, null);
            MethodInfo miUse = typeof(PatternAI).GetMethod("UseAbility", kAllFlags, null, new Type[] { typeof(AbilityData) }, null);
            MethodInfo prefix = self.GetMethod("Prefix_PatternAI_Update", kAllFlags);

            if (target != null && fiBase != null && fiBehaviors != null && fiTurnSpeed != null &&
                fiCone != null && fiEqBehavior != null && fiEqChain != null && fiAbTimer != null &&
                fiFbTimer != null && fiCounter != null && fiTarget != null && fiInitiated != null &&
                fiInTrans != null && miReset != null && miUse != null && prefix != null)
            {
                s_fiPatternBase = fiBase;
                s_miPatternResetChain = miReset;
                s_miPatternUseAbility = miUse;
                s_frPatternBehaviors = new FieldBox<PatternAI, PatternAI.PatternBehavior[]>(fiBehaviors);
                s_frPatternTurnSpeed = new FieldBox<PatternAI, float>(fiTurnSpeed);
                s_frPatternConeDeg = new FieldBox<PatternAI, float>(fiCone);
                s_frPatternEquippedBehavior = new FieldBox<PatternAI, PatternAI.PatternBehavior>(fiEqBehavior);
                s_frPatternEquippedChain = new FieldBox<PatternAI, PatternAI.AbilityChain>(fiEqChain);
                s_frPatternAbilityTimer = new FieldBox<PatternAI, Roost.Timer>(fiAbTimer);
                s_frPatternFallbackTimer = new FieldBox<PatternAI, Roost.Timer>(fiFbTimer);
                s_frPatternChainCounter = new FieldBox<PatternAI, int>(fiCounter);
                s_frPatternTarget = new FieldBox<PatternAI, BaseEntity>(fiTarget);
                s_frPatternAbilityInitiated = new FieldBox<PatternAI, bool>(fiInitiated);
                s_frPatternInTransition = new FieldBox<PatternAI, bool>(fiInTrans);

                harmony.Patch(target, new HarmonyMethod(prefix), null, null, null, null);
                AppliedCount++;
            }
            else
            {
                Debug.LogWarning("[Farewell/Lithium] Falha ao localizar membros de PatternAI.Update");
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/Lithium] Erro ao aplicar patch PatternAI.Update: " + ex.Message);
        }

        // 2. TargetingFilters.GetFilteredTargets
        try
        {
            MethodInfo target = typeof(TargetingFilters).GetMethod("GetFilteredTargets", kAllFlags, null, new Type[] { typeof(BaseEntity), typeof(TargetingFilters) }, null);
            MethodInfo miPass = typeof(TargetingFilters).GetMethod("DoesTargetPassFilter", kAllFlags, null, new Type[] { typeof(BaseEntity), typeof(BaseEntity), typeof(TargetingFilters) }, null);
            MethodInfo prefix = self.GetMethod("Prefix_TargetingFilters_GetFilteredTargets", kAllFlags);
            if (target != null && miPass != null && prefix != null)
            {
                harmony.Patch(target, new HarmonyMethod(prefix), null, null, null, null);
                AppliedCount++;
            }
            else
            {
                Debug.LogWarning("[Farewell/Lithium] Falha ao localizar membros de TargetingFilters.GetFilteredTargets");
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/Lithium] Erro ao aplicar patch TargetingFilters.GetFilteredTargets: " + ex.Message);
        }

        // 3. PlayerData.GetCharacterUpgrades
        try
        {
            MethodInfo target = typeof(PlayerData).GetMethod("GetCharacterUpgrades", kAllFlags, null, Type.EmptyTypes, null);
            FieldInfo fiPurchased = typeof(PlayerData).GetField("PurchasedCharacterUpgrades", kAllFlags);
            MethodInfo prefix = self.GetMethod("Prefix_PlayerData_GetCharacterUpgrades", kAllFlags);
            if (target != null && fiPurchased != null && prefix != null)
            {
                harmony.Patch(target, new HarmonyMethod(prefix), null, null, null, null);
                AppliedCount++;
            }
            else
            {
                Debug.LogWarning("[Farewell/Lithium] Falha ao localizar membros de PlayerData.GetCharacterUpgrades");
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/Lithium] Erro ao aplicar patch PlayerData.GetCharacterUpgrades: " + ex.Message);
        }

        // 4. DynamicBone.LateUpdate
        try
        {
            MethodInfo target = typeof(DynamicBone).GetMethod("LateUpdate", kAllFlags, null, Type.EmptyTypes, null);
            FieldInfo fiWeight = typeof(DynamicBone).GetField("m_Weight", kAllFlags);
            FieldInfo fiDistDis = typeof(DynamicBone).GetField("m_DistantDisabled", kAllFlags);
            FieldInfo fiObjMove = typeof(DynamicBone).GetField("m_ObjectMove", kAllFlags);
            FieldInfo fiObjPrev = typeof(DynamicBone).GetField("m_ObjectPrevPosition", kAllFlags);
            MethodInfo miSkip = typeof(DynamicBone).GetMethod("SkipUpdateParticles", kAllFlags, null, Type.EmptyTypes, null);
            MethodInfo miReset = typeof(DynamicBone).GetMethod("ResetParticlesPosition", kAllFlags, null, Type.EmptyTypes, null);
            MethodInfo prefix = self.GetMethod("Prefix_DynamicBone_LateUpdate", kAllFlags);

            if (target != null && fiWeight != null && fiDistDis != null && fiObjMove != null &&
                fiObjPrev != null && miSkip != null && miReset != null && prefix != null)
            {
                s_frBoneWeight = new FieldBox<DynamicBone, float>(fiWeight);
                s_frBoneDistantDisabled = new FieldBox<DynamicBone, bool>(fiDistDis);
                s_frBoneObjectMove = new FieldBox<DynamicBone, Vector3>(fiObjMove);
                s_frBoneObjectPrevPos = new FieldBox<DynamicBone, Vector3>(fiObjPrev);
                s_boneSkipUpdateParticles = (Action<DynamicBone>)Delegate.CreateDelegate(typeof(Action<DynamicBone>), miSkip);
                s_boneResetParticlesPos = (Action<DynamicBone>)Delegate.CreateDelegate(typeof(Action<DynamicBone>), miReset);

                harmony.Patch(target, new HarmonyMethod(prefix), null, null, null, null);
                AppliedCount++;
            }
            else
            {
                Debug.LogWarning("[Farewell/Lithium] Falha ao localizar membros de DynamicBone.LateUpdate");
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/Lithium] Erro ao aplicar patch DynamicBone.LateUpdate: " + ex.Message);
        }

        // 5. Roost.Billboard.LateUpdate
        try
        {
            MethodInfo target = typeof(Roost.Billboard).GetMethod("LateUpdate", kAllFlags, null, Type.EmptyTypes, null);
            MethodInfo prefix = self.GetMethod("Prefix_Billboard_LateUpdate", kAllFlags);
            if (target != null && prefix != null)
            {
                harmony.Patch(target, new HarmonyMethod(prefix), null, null, null, null);
                AppliedCount++;
            }
            else
            {
                Debug.LogWarning("[Farewell/Lithium] Falha ao localizar membros de Roost.Billboard.LateUpdate");
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/Lithium] Erro ao aplicar patch Roost.Billboard.LateUpdate: " + ex.Message);
        }

        // 6. InteractIcon.Update
        try
        {
            MethodInfo target = typeof(InteractIcon).GetMethod("Update", kAllFlags, null, Type.EmptyTypes, null);
            FieldInfo fiRect = typeof(InteractIcon).GetField("m_rectTransform", kAllFlags);
            FieldInfo fiCg = typeof(InteractIcon).GetField("m_canvasGroup", kAllFlags);
            FieldInfo fiInfo = typeof(InteractIcon).GetField("m_infoUI", kAllFlags);
            MethodInfo prefix = self.GetMethod("Prefix_InteractIcon_Update", kAllFlags);

            if (target != null && fiRect != null && fiCg != null && fiInfo != null && prefix != null)
            {
                s_frInteractRect = new FieldBox<InteractIcon, RectTransform>(fiRect);
                s_frInteractCanvasGroup = new FieldBox<InteractIcon, CanvasGroup>(fiCg);
                s_frInteractInfoUi = new FieldBox<InteractIcon, Text>(fiInfo);

                harmony.Patch(target, new HarmonyMethod(prefix), null, null, null, null);
                AppliedCount++;
            }
            else
            {
                Debug.LogWarning("[Farewell/Lithium] Falha ao localizar membros de InteractIcon.Update");
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/Lithium] Erro ao aplicar patch InteractIcon.Update: " + ex.Message);
        }

        // 7. GameChallengeBoss.Update
        try
        {
            MethodInfo target = typeof(GameChallengeBoss).GetMethod("Update", kAllFlags, null, Type.EmptyTypes, null);
            FieldInfo fiAction = typeof(GameChallengeBoss).GetField("m_bossChallengeAction", kAllFlags);
            FieldInfo fiEntity = typeof(GameChallengeBoss).GetField("m_bossEntity", kAllFlags);
            FieldInfo fiTaunt = typeof(GameChallengeBoss).GetField("m_currentBossTaunt", kAllFlags);
            FieldInfo fiMsgs = typeof(GameChallengeBoss).GetField("m_remainingTauntMessages", kAllFlags);
            FieldInfo fiTimer = typeof(GameChallengeBoss).GetField("m_bossTauntTimer", kAllFlags);
            MethodInfo prefix = self.GetMethod("Prefix_GameChallengeBoss_Update", kAllFlags);

            if (target != null && fiAction != null && fiEntity != null && fiTaunt != null &&
                fiMsgs != null && fiTimer != null && prefix != null)
            {
                s_frBossAction = new FieldBox<GameChallengeBoss, BossChallengeAction>(fiAction);
                s_frBossEntity = new FieldBox<GameChallengeBoss, BaseEntity>(fiEntity);
                s_frBossCurrentTaunt = new FieldBox<GameChallengeBoss, BossChallengeAction.BossTaunt>(fiTaunt);
                s_frBossRemainingMsgs = new FieldBox<GameChallengeBoss, List<CharacterMessageAction>>(fiMsgs);
                s_frBossTauntTimer = new FieldBox<GameChallengeBoss, Roost.Timer>(fiTimer);

                harmony.Patch(target, new HarmonyMethod(prefix), null, null, null, null);
                AppliedCount++;
            }
            else
            {
                Debug.LogWarning("[Farewell/Lithium] Falha ao localizar membros de GameChallengeBoss.Update");
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/Lithium] Erro ao aplicar patch GameChallengeBoss.Update: " + ex.Message);
        }

        // 8. ScoreboardController.UpdateController
        try
        {
            MethodInfo target = typeof(ScoreboardController).GetMethod("UpdateController", kAllFlags, null, Type.EmptyTypes, null);
            FieldInfo fiOverlay = typeof(ScoreboardController).GetField("m_scoreboardOverlay", kAllFlags);
            MethodInfo prefix = self.GetMethod("Prefix_ScoreboardController_UpdateController", kAllFlags);

            if (target != null && fiOverlay != null && prefix != null)
            {
                s_frScoreboardOverlay = new FieldBox<ScoreboardController, Scoreboard>(fiOverlay);
                harmony.Patch(target, new HarmonyMethod(prefix), null, null, null, null);
                AppliedCount++;
            }
            else
            {
                Debug.LogWarning("[Farewell/Lithium] Falha ao localizar membros de ScoreboardController.UpdateController");
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/Lithium] Erro ao aplicar patch ScoreboardController.UpdateController: " + ex.Message);
        }

        // 9. CombatText.Update
        try
        {
            MethodInfo target = typeof(CombatText).GetMethod("Update", kAllFlags, null, Type.EmptyTypes, null);
            FieldInfo fiMax = typeof(CombatText).GetField("maxSpeed", kAllFlags);
            FieldInfo fiMin = typeof(CombatText).GetField("minSpeed", kAllFlags);
            FieldInfo fiLife = typeof(CombatText).GetField("lifeTime", kAllFlags);
            FieldInfo fiT = typeof(CombatText).GetField("t", kAllFlags);
            MethodInfo prefix = self.GetMethod("Prefix_CombatText_Update", kAllFlags);

            if (target != null && fiMax != null && fiMin != null && fiLife != null && fiT != null && prefix != null)
            {
                s_frCombatMaxSpeed = new FieldBox<CombatText, float>(fiMax);
                s_frCombatMinSpeed = new FieldBox<CombatText, float>(fiMin);
                s_frCombatLifeTime = new FieldBox<CombatText, float>(fiLife);
                s_frCombatT = new FieldBox<CombatText, float>(fiT);

                harmony.Patch(target, new HarmonyMethod(prefix), null, null, null, null);
                AppliedCount++;
            }
            else
            {
                Debug.LogWarning("[Farewell/Lithium] Falha ao localizar membros de CombatText.Update");
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/Lithium] Erro ao aplicar patch CombatText.Update: " + ex.Message);
        }

        // 10. GlowMaterial.Update
        try
        {
            MethodInfo target = typeof(GlowMaterial).GetMethod("Update", kAllFlags, null, Type.EmptyTypes, null);
            FieldInfo fiRends = typeof(GlowMaterial).GetField("m_renderers", kAllFlags);
            FieldInfo fiProp = typeof(GlowMaterial).GetField("m_materialProperty", kAllFlags);
            FieldInfo fiSpeed = typeof(GlowMaterial).GetField("m_speed", kAllFlags);
            FieldInfo fiStart = typeof(GlowMaterial).GetField("m_startColor", kAllFlags);
            FieldInfo fiEnd = typeof(GlowMaterial).GetField("m_endColor", kAllFlags);
            MethodInfo prefix = self.GetMethod("Prefix_GlowMaterial_Update", kAllFlags);

            if (target != null && fiRends != null && fiProp != null && fiSpeed != null &&
                fiStart != null && fiEnd != null && prefix != null)
            {
                s_frGlowRenderers = new FieldBox<GlowMaterial, Renderer[]>(fiRends);
                s_frGlowProperty = new FieldBox<GlowMaterial, string>(fiProp);
                s_frGlowSpeed = new FieldBox<GlowMaterial, float>(fiSpeed);
                s_frGlowStartColor = new FieldBox<GlowMaterial, Color>(fiStart);
                s_frGlowEndColor = new FieldBox<GlowMaterial, Color>(fiEnd);

                harmony.Patch(target, new HarmonyMethod(prefix), null, null, null, null);
                AppliedCount++;
            }
            else
            {
                Debug.LogWarning("[Farewell/Lithium] Falha ao localizar membros de GlowMaterial.Update");
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/Lithium] Erro ao aplicar patch GlowMaterial.Update: " + ex.Message);
        }

        // 11. InterfaceMovement.Button.Update
        try
        {
            MethodInfo target = typeof(InterfaceMovement.Button).GetMethod("Update", kAllFlags, null, Type.EmptyTypes, null);
            FieldInfo fiRend = typeof(InterfaceMovement.Button).GetField("cachedRenderer", kAllFlags);
            FieldInfo fiFocused = typeof(InterfaceMovement.ButtonManager).GetField("focusedButton", kAllFlags);
            MethodInfo prefix = self.GetMethod("Prefix_InterfaceButton_Update", kAllFlags);

            if (target != null && fiRend != null && fiFocused != null && prefix != null)
            {
                s_frButtonRenderer = new FieldBox<InterfaceMovement.Button, Renderer>(fiRend);
                harmony.Patch(target, new HarmonyMethod(prefix), null, null, null, null);
                AppliedCount++;
            }
            else
            {
                Debug.LogWarning("[Farewell/Lithium] Falha ao localizar membros de InterfaceMovement.Button.Update");
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/Lithium] Erro ao aplicar patch InterfaceMovement.Button.Update: " + ex.Message);
        }

        Debug.Log("[Farewell/Lithium] " + AppliedCount + "/11 patches aplicados");
    }

    // =========================================================================
    // PATCH 1: PatternAI.Update()
    // Reproduz o IL original sem LINQ/closures e com sqrMagnitude.
    // =========================================================================
    static readonly object[] s_singleAbilityArg = new object[1];

    static bool Prefix_PatternAI_Update(PatternAI __instance)
    {
        if (!Enabled) return true;

        GameManager gm = GameManager.Instance;
        if (gm == null || !gm.AllowEntityControl)
            return false;

        GrimmCharacter baseChar = (GrimmCharacter)s_fiPatternBase.GetValue(__instance);
        if (baseChar == null || !baseChar.IsControlledLocally || baseChar.IsDead || baseChar.IsHit || baseChar.InAction)
            return false;

        if (s_frPatternAbilityInitiated.Get(__instance))
        {
            PatternAI.PatternBehavior eqB = s_frPatternEquippedBehavior.Get(__instance);
            PatternAI.AbilityChain eqC = s_frPatternEquippedChain.Get(__instance);
            if (eqC != null)
                s_frPatternAbilityTimer.Set(__instance, new Roost.Timer(eqC.AbilityCooldown));
            if (eqB != null)
                s_frPatternFallbackTimer.Set(__instance, new Roost.Timer(eqB.FallbackTime));
            s_frPatternAbilityInitiated.Set(__instance, false);
        }

        PatternAI.PatternBehavior currentBehavior = s_frPatternEquippedBehavior.Get(__instance);
        if (currentBehavior == null)
            return true;

        float hpPct = baseChar.Stats.HealthPercentage;
        if (hpPct < currentBehavior.MinHealthPercentage && !s_frPatternInTransition.Get(__instance))
        {
            if (currentBehavior.PatternTransitionChain != null &&
                currentBehavior.PatternTransitionChain.Abilities != null &&
                currentBehavior.PatternTransitionChain.Abilities.Length > 0)
            {
                s_frPatternEquippedChain.Set(__instance, currentBehavior.PatternTransitionChain);
                s_frPatternInTransition.Set(__instance, true);
            }

            // Equivalente exato a: Where(b => b.MinHealthPercentage < hpPct).OrderByDescending(b => b.MinHealthPercentage).FirstOrDefault()
            PatternAI.PatternBehavior[] behaviors = s_frPatternBehaviors.Get(__instance);
            PatternAI.PatternBehavior bestBehavior = null;
            float bestMinHp = float.NegativeInfinity;
            if (behaviors != null)
            {
                for (int i = 0; i < behaviors.Length; i++)
                {
                    PatternAI.PatternBehavior b = behaviors[i];
                    if (b != null && b.MinHealthPercentage < hpPct)
                    {
                        if (bestBehavior == null || b.MinHealthPercentage > bestMinHp)
                        {
                            bestBehavior = b;
                            bestMinHp = b.MinHealthPercentage;
                        }
                    }
                }
            }

            s_frPatternEquippedBehavior.Set(__instance, bestBehavior);
            currentBehavior = bestBehavior;
            if (currentBehavior == null)
                return false;

            if (!s_frPatternInTransition.Get(__instance))
            {
                PatternAI.AbilityChain[] attackChains = currentBehavior.AttackChains;
                if (attackChains != null && attackChains.Length > 0)
                {
                    s_frPatternEquippedChain.Set(__instance, attackChains[UnityEngine.Random.Range(0, attackChains.Length)]);
                }
            }

            s_frPatternChainCounter.Set(__instance, 0);
            s_frPatternFallbackTimer.Set(__instance, new Roost.Timer(currentBehavior.FallbackTime));
            PatternAI.AbilityChain newChain = s_frPatternEquippedChain.Get(__instance);
            if (newChain != null)
                s_frPatternAbilityTimer.Set(__instance, new Roost.Timer(newChain.AbilityCooldown));
        }

        // Equivalente exato a: gm.Entities.Where(e => m_base.IsHostileTowards(e)).OrderBy(e => Distance(pos, e.pos)).FirstOrDefault()
        Transform selfTr = __instance.transform;
        Vector3 selfPos = selfTr.position;
        List<BaseEntity> entities = gm.Entities;
        BaseEntity bestTarget = null;
        float bestDistSqr = float.PositiveInfinity;
        if (entities != null)
        {
            int entCount = entities.Count;
            for (int i = 0; i < entCount; i++)
            {
                BaseEntity ent = entities[i];
                if (ent != null && baseChar.IsHostileTowards(ent))
                {
                    Vector3 diff = ent.transform.position - selfPos;
                    float distSqr = diff.sqrMagnitude;
                    if (bestTarget == null || distSqr < bestDistSqr)
                    {
                        bestTarget = ent;
                        bestDistSqr = distSqr;
                    }
                }
            }
        }
        s_frPatternTarget.Set(__instance, bestTarget);

        if (bestTarget != null)
        {
            Vector3 lookVec = bestTarget.transform.position - selfPos;
            Quaternion targetRot = Quaternion.LookRotation(lookVec);
            selfTr.rotation = Quaternion.Slerp(selfTr.rotation, targetRot, Time.deltaTime * s_frPatternTurnSpeed.Get(__instance));
            Vector3 euler = selfTr.eulerAngles;
            selfTr.eulerAngles = new Vector3(0f, euler.y, 0f);
        }

        Roost.Timer abTimer = s_frPatternAbilityTimer.Get(__instance);
        if (abTimer != null && abTimer.HasElapsed)
        {
            PatternAI.AbilityChain chain = s_frPatternEquippedChain.Get(__instance);
            if (chain == null || chain.Abilities == null)
                return false;

            if (s_frPatternChainCounter.Get(__instance) >= chain.Abilities.Length)
            {
                s_miPatternResetChain.Invoke(__instance, null);
                chain = s_frPatternEquippedChain.Get(__instance);
                if (chain == null || chain.Abilities == null)
                    return false;
            }

            if (!s_frPatternAbilityInitiated.Get(__instance))
            {
                bool canUse = false;
                int idx = s_frPatternChainCounter.Get(__instance);
                if (s_frPatternInTransition.Get(__instance))
                {
                    canUse = true;
                }
                else if (bestTarget != null)
                {
                    Transform baseTr = baseChar.transform;
                    float angle = Vector3.Angle(baseTr.forward, bestTarget.transform.position - baseTr.position);
                    if (angle < s_frPatternConeDeg.Get(__instance) * 0.5f)
                    {
                        AbilityData abData = chain.Abilities[idx];
                        if (abData != null && TargetingFilters.DoesTargetPassFilter(baseChar, bestTarget, abData.TargetingFilters))
                        {
                            canUse = true;
                        }
                    }
                }

                if (canUse)
                {
                    s_singleAbilityArg[0] = chain.Abilities[idx];
                    s_miPatternUseAbility.Invoke(__instance, s_singleAbilityArg);
                    s_singleAbilityArg[0] = null;
                    s_frPatternChainCounter.Set(__instance, idx + 1);
                }
                else
                {
                    Roost.Timer fbTimer = s_frPatternFallbackTimer.Get(__instance);
                    if (fbTimer != null && fbTimer.HasElapsed)
                    {
                        s_miPatternResetChain.Invoke(__instance, null);
                    }
                }
            }
        }

        return false;
    }

    // =========================================================================
    // PATCH 2: TargetingFilters.GetFilteredTargets
    // Cada chamada recebe a sua propria copia. As 4 listas reaproveitadas de antes eram limpas enquanto
    // um golpe em area ainda percorria uma delas, e os alvos restantes eram pulados.
    // =========================================================================
    static bool Prefix_TargetingFilters_GetFilteredTargets(
        BaseEntity attacker,
        TargetingFilters targetingFilters,
        ref IEnumerable<BaseEntity> __result)
    {
        if (!Enabled) return true;

        List<BaseEntity> list = s_targetScratch;
        list.Clear();

        GameManager gm = GameManager.Instance;
        if (gm != null)
        {
            List<BaseEntity> entities = gm.Entities;
            if (entities != null)
            {
                int count = entities.Count;
                for (int i = 0; i < count; i++)
                {
                    BaseEntity ent = entities[i];
                    if (TargetingFilters.DoesTargetPassFilter(attacker, ent, targetingFilters))
                    {
                        list.Add(ent);
                    }
                }
            }
        }

        __result = list.Count == 0 ? s_noTargets : list.ToArray();
        list.Clear();
        return false;
    }

    // =========================================================================
    // PATCH 3: PlayerData.GetCharacterUpgrades
    // Cache de 8 slots por instancia de PlayerData + snapshot dos 16 IDs de upgrade.
    // =========================================================================
    static bool Prefix_PlayerData_GetCharacterUpgrades(
        PlayerData __instance,
        ref IEnumerable<CharacterUpgrade> __result)
    {
        if (!Enabled) return true;

        ApplicationManager app = ApplicationManager.Instance;
        if (app == null || app.GameplayDatabase == null || app.GameplayDatabase.CharacterUpgradeDatabase == null)
            return true;

        CharacterUpgradeDatabase db = app.GameplayDatabase.CharacterUpgradeDatabase;
        string[] purchased = __instance.PurchasedCharacterUpgrades;
        if (purchased != null && purchased.Length > 16) return true; // o cache so compara 16

        UpgradeCacheSlot slot = null;
        int emptyIdx = -1;
        for (int i = 0; i < s_upgradeCache.Length; i++)
        {
            UpgradeCacheSlot candidate = s_upgradeCache[i];
            if (object.ReferenceEquals(candidate.Owner, __instance))
            {
                slot = candidate;
                break;
            }
            if (emptyIdx < 0 && candidate.Owner == null)
            {
                emptyIdx = i;
            }
        }

        if (slot == null)
        {
            int targetIdx = emptyIdx >= 0 ? emptyIdx : (s_upgradeCacheNextEvict++ & 7);
            slot = s_upgradeCache[targetIdx];
            slot.Owner = __instance;
            slot.LastDb = null;
        }

        int maxSlots = purchased != null ? (purchased.Length < 16 ? purchased.Length : 16) : 0;
        bool match = object.ReferenceEquals(slot.LastDb, db);
        if (match)
        {
            for (int i = 0; i < 16; i++)
            {
                string cur = i < maxSlots ? purchased[i] : null;
                if (slot.Snapshot[i] != cur)
                {
                    match = false;
                    break;
                }
            }
        }

        if (!match)
        {
            slot.LastDb = db;
            var found = new List<CharacterUpgrade>(16);
            for (int i = 0; i < 16; i++)
            {
                string cur = i < maxSlots ? purchased[i] : null;
                slot.Snapshot[i] = cur;
                if (!string.IsNullOrEmpty(cur))
                {
                    CharacterUpgrade upg = db.Find(cur);
                    if (upg != null)
                        found.Add(upg);
                }
            }
            slot.Result = found.ToArray(); // lista nova: quem ainda percorre a anterior nao e afetado
        }

        __result = slot.Result;
        return false;
    }

    // =========================================================================
    // PATCH 4: DynamicBone.LateUpdate
    // Culling por distancia/frustum traseiro + Camera.main cacheada 1x/frame.
    // =========================================================================
    static bool Prefix_DynamicBone_LateUpdate(DynamicBone __instance)
    {
        if (!Enabled) return true;

        float weight = s_frBoneWeight.Get(__instance);
        if (weight <= 0f)
            return false;

        Camera cam = GetCachedMainCamera();
        if (cam != null)
        {
            Transform camTr = cam.transform;
            Transform boneTr = __instance.m_Root != null ? __instance.m_Root : __instance.transform;
            Vector3 toBone = boneTr.position - camTr.position;
            float distSqr = toBone.sqrMagnitude;

            // Respeita tambem m_DistantDisable original caso o prefab tenha limite menor configurado
            bool originalDistCull = false;
            if (__instance.m_DistantDisable)
            {
                Transform refTr = __instance.m_ReferenceObject != null ? __instance.m_ReferenceObject : camTr;
                float refDistSqr = (boneTr.position - refTr.position).sqrMagnitude;
                float maxDist = __instance.m_DistanceToObject;
                originalDistCull = refDistSqr > maxDist * maxDist;
            }

            bool cull = originalDistCull || distSqr > (35f * 35f);
            if (!cull && distSqr > 9f)
            {
                if (Vector3.Dot(toBone, camTr.forward) < -2.5f)
                    cull = true;
            }

            if (cull)
            {
                Transform selfTr = __instance.transform;
                Vector3 curPos = selfTr.position;
                s_frBoneObjectMove.Set(__instance, curPos - s_frBoneObjectPrevPos.Get(__instance));
                s_frBoneObjectPrevPos.Set(__instance, curPos);
                s_boneSkipUpdateParticles(__instance);
                s_frBoneObjectMove.Set(__instance, Vector3.zero);
                if (__instance.m_DistantDisable)
                    s_frBoneDistantDisabled.Set(__instance, true);
                return false;
            }

            // Se estava culled pelo m_DistantDisable e voltou ao alcance, reseta particulas sem chamar Camera.main
            if (__instance.m_DistantDisable)
            {
                if (s_frBoneDistantDisabled.Get(__instance))
                {
                    s_boneResetParticlesPos(__instance);
                    s_frBoneDistantDisabled.Set(__instance, false);
                }
                // Evita Camera.main dentro de CheckDistance caso m_ReferenceObject esteja nulo
                if (__instance.m_ReferenceObject == null)
                    __instance.m_ReferenceObject = camTr;
            }
        }

        return true;
    }

    // =========================================================================
    // PATCH 5: Roost.Billboard.LateUpdate
    // Substitui 3 chamadas de Camera.main por GetCachedMainCamera().
    // =========================================================================
    static bool Prefix_Billboard_LateUpdate(Roost.Billboard __instance)
    {
        if (!Enabled) return true;

        Camera cam = GetCachedMainCamera();
        if (cam != null)
        {
            Transform tr = __instance.transform;
            Quaternion camRot = cam.transform.rotation;
            tr.LookAt(tr.position + camRot * Vector3.forward, camRot * Vector3.up);
        }
        return false;
    }

    // =========================================================================
    // PATCH 6: InteractIcon.Update
    // Usa GetCachedMainCamera(), cacheia transform.root e faz dirty-check em Text.text.
    // =========================================================================
    static bool Prefix_InteractIcon_Update(InteractIcon __instance)
    {
        if (!Enabled) return true;

        Interact target = __instance.targetInteract;
        CanvasGroup cg = s_frInteractCanvasGroup.Get(__instance);

        if (target != null)
        {
            Camera cam = GetCachedMainCamera();
            Transform pivot = target.GetPivot();
            if (cam != null && pivot != null)
            {
                int id = __instance.GetInstanceID();
                Transform rootTr;
                if (!s_interactRootCache.TryGetValue(id, out rootTr) || rootTr == null)
                {
                    if (s_interactRootCache.Count > 128)
                        s_interactRootCache.Clear();
                    rootTr = __instance.transform.root;
                    s_interactRootCache[id] = rootTr;
                }

                Vector3 screenPos = cam.WorldToScreenPoint(pivot.position) - rootTr.position;
                Vector3 rootScale = rootTr.localScale;
                if (rootScale.x != 0f) screenPos.x /= rootScale.x;
                if (rootScale.y != 0f) screenPos.y /= rootScale.y;

                RectTransform rt = s_frInteractRect.Get(__instance);
                if (rt != null)
                    rt.anchoredPosition = new Vector2(screenPos.x, screenPos.y);

                Text infoUi = s_frInteractInfoUi.Get(__instance);
                if (infoUi != null)
                {
                    // Compara com o que esta na tela: outro codigo pode ter trocado o texto nesse meio tempo.
                    string newText = target.GetInfoText();
                    if (infoUi.text != (newText ?? "")) infoUi.text = newText;
                }
            }

            if (cg != null && cg.alpha < 1f)
            {
                cg.alpha += 5f * Time.deltaTime;
            }
        }
        else
        {
            if (cg != null && cg.alpha > 0f)
            {
                cg.alpha -= 5f * Time.deltaTime;
            }
        }

        return false;
    }

    // =========================================================================
    // PATCH 7: GameChallengeBoss.Update
    // Replica o IL original sem LINQ Where/OrderByDescending/First.
    // =========================================================================
    static bool Prefix_GameChallengeBoss_Update(GameChallengeBoss __instance)
    {
        if (!Enabled) return true;

        GameManager gm = GameManager.Instance;
        if (gm == null)
            return true;

        GameData gameData = gm.GameData;
        if (gameData == null)
            return false;

        BaseEntity boss = s_frBossEntity.Get(__instance);
        bool isBossAlive = boss != null && boss.IsAlive;

        if (isBossAlive)
        {
            float hpPct = boss.Stats.HealthPercentage;
            gameData.ObjectiveBarHealth = hpPct;
            if (boss.Definition != null)
                gameData.ObjectiveBarLabelLocalizationKey = boss.Definition.NameLocalizationKey;

            BossChallengeAction action = s_frBossAction.Get(__instance);
            BossChallengeAction.BossTaunt[] taunts = action != null ? action.BossTaunts : null;
            if (taunts != null && taunts.Length > 0)
            {
                BossChallengeAction.BossTaunt currentTaunt = s_frBossCurrentTaunt.Get(__instance);
                if (currentTaunt == null || hpPct < currentTaunt.MinHealthPercentage)
                {
                    // Equivalente exato a: taunts.Where(t => !(t.MinHealthPercentage > hpPct)).OrderByDescending(t => t.MinHealthPercentage).First()
                    BossChallengeAction.BossTaunt bestTaunt = null;
                    float bestMinHp = float.NegativeInfinity;
                    for (int i = 0; i < taunts.Length; i++)
                    {
                        BossChallengeAction.BossTaunt candidate = taunts[i];
                        if (candidate != null && candidate.MinHealthPercentage <= hpPct)
                        {
                            if (bestTaunt == null || candidate.MinHealthPercentage > bestMinHp)
                            {
                                bestTaunt = candidate;
                                bestMinHp = candidate.MinHealthPercentage;
                            }
                        }
                    }

                    // Fallback seguro caso todos os thresholds sejam > hpPct (evita InvalidOperationException do First())
                    if (bestTaunt == null)
                        bestTaunt = taunts[0];

                    s_frBossCurrentTaunt.Set(__instance, bestTaunt);
                    if (bestTaunt != null)
                    {
                        s_frBossTauntTimer.Set(__instance, new Roost.Timer(bestTaunt.MessageIntervalSeconds));
                        if (bestTaunt.TauntMessageActions != null)
                            s_frBossRemainingMsgs.Set(__instance, new List<CharacterMessageAction>(bestTaunt.TauntMessageActions));
                        else
                            s_frBossRemainingMsgs.Set(__instance, new List<CharacterMessageAction>());

                        if (bestTaunt.TierChangeTriggeredAction != null)
                            bestTaunt.TierChangeTriggeredAction.Activate(null);
                    }
                }
                else
                {
                    Roost.Timer timer = s_frBossTauntTimer.Get(__instance);
                    if (timer != null && timer.HasElapsed)
                    {
                        List<CharacterMessageAction> remaining = s_frBossRemainingMsgs.Get(__instance);
                        if (remaining != null && remaining.Count > 0)
                        {
                            int pickIdx = UnityEngine.Random.Range(0, remaining.Count);
                            CharacterMessageAction msg = remaining[pickIdx];
                            if (msg != null)
                                msg.Activate(null);
                            remaining.Remove(msg);
                            s_frBossTauntTimer.Set(__instance, new Roost.Timer(currentTaunt.MessageIntervalSeconds));
                        }
                    }
                }
            }
        }

        gameData.ShowObjectiveBarUI = isBossAlive;
        return false;
    }

    // =========================================================================
    // PATCH 8: ScoreboardController.UpdateController
    // Corta execucao quando o placar (Tab) esta invisivel (elimina 6 HashSet + ToList + closure/frame).
    // =========================================================================
    static bool Prefix_ScoreboardController_UpdateController(ScoreboardController __instance)
    {
        if (!Enabled) return true;

        // So durante a partida, onde o jogo liga a visibilidade antes de atualizar. Na tela de fim de jogo ele
        // mostra o placar por outro caminho, e pular ali podia deixar os numeros finais sem atualizar.
        ApplicationManager app = ApplicationManager.Instance;
        if (app == null || !(app.State is GameState_Main)) return true;

        Scoreboard overlay = s_frScoreboardOverlay.Get(__instance);
        return overlay == null || overlay.IsVisible;
    }

    // =========================================================================
    // PATCH 9: CombatText.Update
    // Usa textMesh.color (vertex color, zero Material clone) ou MaterialPropertyBlock fallback.
    // =========================================================================
    static bool Prefix_CombatText_Update(CombatText __instance)
    {
        if (!Enabled) return true;

        float lifeTime = s_frCombatLifeTime.Get(__instance);
        float t = s_frCombatT.Get(__instance);
        if (lifeTime > 0f)
            t += Time.deltaTime / lifeTime;
        else
            t = 1f;
        s_frCombatT.Set(__instance, t);

        float speed = Mathf.Lerp(
            s_frCombatMaxSpeed.Get(__instance),
            s_frCombatMinSpeed.Get(__instance),
            Mathf.Sin(t * 3.14159274f * 0.5f));

        Transform tr = __instance.transform;
        tr.position = tr.position + Vector3.up * speed;

        Color col = Color.Lerp(__instance.startColor, __instance.endColor, t);
        TextMesh tm = __instance.textMesh;
        if (tm != null)
        {
            tm.color = col;
        }
        else
        {
            int id = __instance.GetInstanceID();
            Renderer rend;
            if (!s_combatRendererCache.TryGetValue(id, out rend) || rend == null)
            {
                if (s_combatRendererCache.Count > 256)
                    s_combatRendererCache.Clear();
                rend = __instance.GetComponent<Renderer>();
                s_combatRendererCache[id] = rend;
            }
            if (rend != null)
            {
                MaterialPropertyBlock mpb = GetSharedMpb();
                rend.GetPropertyBlock(mpb);
                mpb.SetColor(s_colorPropId, col);
                rend.SetPropertyBlock(mpb);
            }
        }

        if (t >= 1f)
        {
            Roost.Util.DestroyGameObject(__instance.gameObject);
        }

        return false;
    }

    // =========================================================================
    // PATCH 10: GlowMaterial.Update
    // Aplica cor pulsante via MaterialPropertyBlock + Shader.PropertyToID cacheado (zero Material clone).
    // =========================================================================
    static bool Prefix_GlowMaterial_Update(GlowMaterial __instance)
    {
        if (!Enabled) return true;

        Renderer[] renderers = s_frGlowRenderers.Get(__instance);
        if (renderers == null || renderers.Length <= 0)
            return false;

        float pingPong = Mathf.PingPong(Time.time * s_frGlowSpeed.Get(__instance), 1f);
        Color col = Color.Lerp(s_frGlowStartColor.Get(__instance), s_frGlowEndColor.Get(__instance), pingPong);
        int propId = GetShaderPropertyId(s_frGlowProperty.Get(__instance));
        MaterialPropertyBlock mpb = GetSharedMpb();

        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer r = renderers[i];
            if (r != null)
            {
                r.GetPropertyBlock(mpb);
                mpb.SetColor(propId, col);
                r.SetPropertyBlock(mpb);
            }
        }

        return false;
    }

    // =========================================================================
    // PATCH 11: InterfaceMovement.Button.Update
    // Cacheia ButtonManager por GetInstanceID() e aplica alpha via MaterialPropertyBlock sobre sharedMaterial.
    // =========================================================================
    static bool Prefix_InterfaceButton_Update(InterfaceMovement.Button __instance)
    {
        if (!Enabled) return true;

        int id = __instance.GetInstanceID();
        ButtonStateEntry entry;
        if (!s_buttonCache.TryGetValue(id, out entry))
        {
            if (s_buttonCache.Count > 256)
                s_buttonCache.Clear();
            entry = new ButtonStateEntry();
            s_buttonCache[id] = entry;
        }

        if (entry.Manager == null)
        {
            Transform parent = __instance.transform.parent;
            if (parent != null)
                entry.Manager = parent.GetComponent<InterfaceMovement.ButtonManager>();
        }

        bool isFocused = entry.Manager != null && entry.Manager.focusedButton == __instance;
        Renderer rend = s_frButtonRenderer.Get(__instance);
        if (rend == null)
        {
            rend = __instance.GetComponent<Renderer>();
            s_frButtonRenderer.Set(__instance, rend);
            if (rend == null)
                return false;
        }

        Material sharedMat = rend.sharedMaterial;
        Color baseColor = sharedMat != null ? sharedMat.color : Color.white;
        if (!entry.Initialized)
        {
            entry.Alpha = baseColor.a;
            entry.LastAppliedAlpha = -1f;
            entry.Initialized = true;
        }

        float targetAlpha = isFocused ? 1f : 0.5f;
        entry.Alpha = Mathf.MoveTowards(entry.Alpha, targetAlpha, Time.deltaTime * 3f);

        if (Mathf.Abs(entry.Alpha - entry.LastAppliedAlpha) > 0.0005f)
        {
            entry.LastAppliedAlpha = entry.Alpha;
            baseColor.a = entry.Alpha;
            MaterialPropertyBlock mpb = GetSharedMpb();
            rend.GetPropertyBlock(mpb);
            mpb.SetColor(s_colorPropId, baseColor);
            rend.SetPropertyBlock(mpb);
        }

        return false;
    }
}
