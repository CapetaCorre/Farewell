using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

// Grimm aliado, montaria, ajustes de Grimm, modo sem aura, renascimento e camera lenta.
// So vale jogando sozinho ou na dupla local; na dupla quem manda e o jogador 1, e a copia 2 recebe o estado pela sala.
public static class GrimmLab
{
    const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const byte SyncEvent = 177;
    const string SyncTag = "farewell-lab";
    public const int MaxAllies = 8;
    const int MaxGrimm = 45;
    const float SlowScale = 0.35f;

    // Ajustes da sessao: voltam ao normal quando o jogo fecha, como o resto do sandbox.
    public static float EnemyCount = 1f, EnemyHealth = 1f, EnemyDamage = 1f, EnemySpeed = 1f, EnemySize = 1f, AllyDamage = 1f, AllyHealth = 6f;
    public static bool NoAura;
    public static float RespawnSeconds; // 0 = tempo do jogo
    public static bool SlowMotion;

    static readonly HashSet<int> s_allies = new HashSet<int>();
    static readonly Dictionary<int, int> s_ownHealth = new Dictionary<int, int>();
    static readonly Queue<KeyValuePair<EnemyDefinition, Vector3>> s_extra = new Queue<KeyValuePair<EnemyDefinition, Vector3>>();
    static bool s_applied, s_ownSpawn, s_listening, s_auraOff, s_slowApplied, s_spectateOff;
    static float s_extraCarry, s_nextSync, s_nextClean, s_nextExtra;
    static int s_scene;

    static GrimmCharacter s_mount;
    static PlayerCharacter s_rider;
    static float s_nextMountAttack;
    static Transform s_saddle;
    static bool s_saddleSearched;
    static Vector3 s_seat;

    static readonly FieldInfo s_fiForce = typeof(RWBYAI).GetField("m_destinationForce", Inst);
    static readonly FieldInfo s_fiDest = typeof(RWBYAI).GetField("m_destination", Inst);
    static readonly FieldInfo s_fiAbilities = typeof(RWBYAI).GetField("m_abilities", Inst);
    static readonly FieldInfo s_fiDefaultAbility = typeof(RWBYAI).GetField("m_defaultAbility", Inst);
    static readonly FieldInfo s_fiMotion = typeof(BaseCharacter).GetField("m_characterControlledMotion", Inst);
    static readonly FieldInfo s_fiKilled = typeof(BaseEntity).GetField("event_OnKilled", Inst);
    static readonly FieldInfo s_fiIdleName = typeof(BaseCharacter).GetField("m_baseAnimations", Inst);
    static readonly FieldInfo s_fiAnimation = FindAnimationField();
    static readonly FieldInfo s_fiStateAi = typeof(RWBYAI.AIState).GetField("m_ai", Inst);
    static readonly FieldInfo s_fiRecharge = typeof(CharacterStats).GetField("m_shieldRechargeCoroutineKeeper", Inst);

    static FieldInfo FindAnimationField()
    {
        for (Type t = typeof(BaseCharacter); t != null; t = t.BaseType)
        {
            FieldInfo f = t.GetField("m_animation", Inst);
            if (f != null) return f;
        }
        return null;
    }

    // ---- Permissoes ----

    // Quem pode mexer: jogando sozinho ou sendo o jogador 1 da dupla local.
    public static bool CanUse
    {
        get
        {
            if (DuplaLocal.IsSecond) return false;
            if (DuplaLocal.Active) return DuplaLocal.PartnerInRoom && PhotonNetwork.isMasterClient;
            return GameBridge.IsSoloMatchFast();
        }
    }

    // A copia 2 obedece ao que o jogador 1 mandou.
    static bool Live { get { return CanUse || (DuplaLocal.IsSecond && DuplaLocal.PartnerInRoom); } }

    public static bool IsAlly(BaseEntity e)
    {
        return e != null && s_allies.Count > 0 && e.photonView != null && s_allies.Contains(e.photonView.viewID);
    }

    public static int AllyCount { get { return s_allies.Count; } }
    public static bool Mounted { get { return s_mount != null; } }

    // ---- Ganchos ----

    public static void Apply(Harmony h)
    {
        if (s_applied || h == null) return;
        s_applied = true;
        Patch(h, typeof(GrimmCharacter), "IsHostileTowards", null, "PostfixGrimmHostile");
        Patch(h, typeof(PlayerCharacter), "IsHostileTowards", null, "PostfixFriendHostile");
        Patch(h, typeof(Turret), "IsHostileTowards", null, "PostfixFriendHostile");
        Patch(h, typeof(RWBYAI), "GetAggroTarget", null, "PostfixAggro");
        Patch(h, typeof(RWBYAI.IdleState), "Update", null, "PostfixIdle");
        Patch(h, typeof(RWBYAI), "Attack", "PrefixAiAttack", null);
        Patch(h, typeof(BaseEntity), "get_DamageMultiplier", null, "PostfixDamage");
        Patch(h, typeof(GameManager), "KillAllEnemies", "PrefixKillAll", null);
        Patch(h, typeof(GameMode), "OnEntityCreated", null, "PostfixCreated");
        Patch(h, typeof(GrimmCharacter), "Start", null, "PostfixGrimmStart");
        Patch(h, typeof(CharacterStats), "ShieldAbsorbDamage", "PrefixAbsorb", null);
        Patch(h, typeof(PlayerController), "OnKilled", "PrefixPlayerKilled", "PostfixPlayerKilled");
        Patch(h, typeof(MicroprogressionController), "Update", "PrefixHeldPad", null);
        Patch(h, typeof(PlayerCharacter), "Update", "PrefixHeldPad", null);
    }

    static void Patch(Harmony h, Type type, string method, string prefix, string postfix)
    {
        MethodInfo target = type.GetMethod(method, Inst | BindingFlags.DeclaredOnly);
        if (target == null)
        {
            Debug.LogWarning("[Farewell/Grimm] " + type.Name + "." + method + " nao encontrado.");
            return;
        }
        try
        {
            h.Patch(target,
                prefix != null ? new HarmonyMethod(typeof(GrimmLab), prefix) : null,
                postfix != null ? new HarmonyMethod(typeof(GrimmLab), postfix) : null, null, null, null);
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Farewell/Grimm] Falha em " + type.Name + "." + method + ": " + ex.Message);
        }
    }

    static void PostfixGrimmHostile(GrimmCharacter __instance, BaseEntity __0, ref bool __result)
    {
        if (s_allies.Count == 0 || __0 == null) return;
        GrimmCharacter other = __0 as GrimmCharacter;
        if (IsAlly(__instance)) __result = other != null && !other.IsDead && !IsAlly(other);
        else if (other != null && !other.IsDead && IsAlly(other)) __result = true;
    }

    static void PostfixFriendHostile(BaseEntity __0, ref bool __result)
    {
        if (__result && IsAlly(__0)) __result = false;
    }

    // Aliado persegue o Grimm mais perto; inimigo se distrai com um aliado que esteja na cara dele.
    static void PostfixAggro(RWBYAI __instance, ref BaseEntity __result)
    {
        if (s_allies.Count == 0 || __instance == null) return;
        GameManager gm = GameBridge.GameManager;
        if (gm == null || gm.Entities == null) return;
        GrimmCharacter me = __instance.GetComponent<GrimmCharacter>();
        if (me == null) return;
        if (IsAlly(me))
        {
            __result = Nearest(me, me.transform.position, 28f);
            return;
        }
        float limitSq = 81f;
        if (__result != null)
        {
            float curSq = (me.transform.position - __result.transform.position).sqrMagnitude;
            if (curSq < limitSq) limitSq = curSq;
        }
        BaseEntity ally = null;
        foreach (BaseEntity e in gm.Entities)
        {
            if (!IsAlly(e) || e.IsDead) continue;
            float dSq = (me.transform.position - e.transform.position).sqrMagnitude;
            if (dSq >= limitSq) continue;
            limitSq = dSq;
            ally = e;
        }
        if (ally != null) __result = ally;
    }

    static GrimmCharacter Nearest(BaseEntity seeker, Vector3 from, float range)
    {
        GameManager gm = GameBridge.GameManager;
        if (gm == null || gm.Entities == null) return null;
        GrimmCharacter best = null;
        float rangeSq = range * range;
        foreach (BaseEntity e in gm.Entities)
        {
            GrimmCharacter g = e as GrimmCharacter;
            if (g == null || g == seeker || g.IsDead || IsAlly(g)) continue;
            float dSq = (from - g.transform.position).sqrMagnitude;
            if (dSq >= rangeSq) continue;
            rangeSq = dSq;
            best = g;
        }
        return best;
    }

    // Sem inimigo por perto o aliado acompanha o jogador em vez de passear.
    static void PostfixIdle(RWBYAI.IdleState __instance)
    {
        if (s_allies.Count == 0 || s_fiStateAi == null || s_fiDest == null || s_fiForce == null) return;
        RWBYAI ai = s_fiStateAi.GetValue(__instance) as RWBYAI;
        GameManager gm = GameBridge.GameManager;
        PlayerCharacter lp = gm != null ? gm.LocalPlayer : null;
        if (ai == null || lp == null || !IsAlly(ai.GetComponent<BaseEntity>())) return;
        float dSq = (ai.transform.position - lp.transform.position).sqrMagnitude;
        s_fiDest.SetValue(ai, lp.transform.position);
        s_fiForce.SetValue(ai, dSq > 121f ? 1f : (dSq > 36f ? 0.5f : 0f));
    }

    static bool PrefixAiAttack(RWBYAI __instance)
    {
        return s_mount == null || __instance.gameObject != s_mount.gameObject;
    }

    static void PostfixDamage(BaseEntity __instance, ref float __result)
    {
        if (!(__instance is GrimmCharacter) || !Live) return;
        __result *= IsAlly(__instance) ? AllyDamage : EnemyDamage;
    }

    static bool PrefixKillAll(GameManager __instance)
    {
        if (s_allies.Count == 0) return true;
        foreach (BaseEntity e in __instance.Entities.ToArray())
            if (e is GrimmCharacter && !IsAlly(e))
                e.Damage(e, __instance.GameplayDatabase.HitInfo.KillVolumeAttack);
        return false;
    }

    static void PostfixCreated(BaseEntity __0)
    {
        GrimmCharacter g = __0 as GrimmCharacter;
        if (g == null || !CanUse) return;
        CharacterStats stats = g.Stats;
        if (stats != null && Mathf.Abs(EnemyHealth - 1f) > 0.01f)
        {
            stats.m_stats.maxHealth = Mathf.Max(1, Mathf.RoundToInt(stats.m_stats.maxHealth * EnemyHealth));
            stats.m_stats.curHealth = stats.m_stats.maxHealth;
        }
        if (Mathf.Abs(EnemySpeed - 1f) > 0.01f) g.MovementSpeedModifier *= EnemySpeed;
        if (s_ownSpawn || EnemyCount <= 1.01f || g.EnemyDefinition == null) return;
        s_extraCarry += EnemyCount - 1f;
        while (s_extraCarry >= 1f)
        {
            s_extraCarry -= 1f;
            s_extra.Enqueue(new KeyValuePair<EnemyDefinition, Vector3>(g.EnemyDefinition, g.transform.position));
        }
    }

    static void PostfixGrimmStart(GrimmCharacter __instance)
    {
        if (Live && Mathf.Abs(EnemySize - 1f) > 0.01f) __instance.transform.localScale *= EnemySize;
    }

    // Sem aura: o golpe vai direto na vida, com o dano que o proprio jogo usa quando a aura acabou.
    static bool PrefixAbsorb(CharacterStats __instance, int __0, HitInfo __1, ref int __result)
    {
        if (!NoAura || !Live) return true;
        GameManager gm = GameBridge.GameManager;
        PlayerCharacter lp = gm != null ? gm.LocalPlayer : null;
        if (lp == null || __instance != lp.Stats) return true;
        __instance.m_stats.currentShield = 0;
        int raw = __1 != null ? __1.NoShieldHealthDamage : 0;
        if (raw <= 0) __result = __0;
        else __result = Mathf.Max(1, Mathf.RoundToInt(raw * EnemyDamage));
        return false;
    }

    static void PrefixPlayerKilled(ref float __state)
    {
        GameManager gm = GameBridge.GameManager;
        GameData data = gm != null ? gm.GameData : null;
        if (data == null) return;
        __state = data.RespawnTimeSeconds;
        if (Live && RespawnSeconds > 0.5f) data.RespawnTimeSeconds = RespawnSeconds;
    }

    static void PostfixPlayerKilled(float __state)
    {
        GameManager gm = GameBridge.GameManager;
        if (gm != null && gm.GameData != null && __state > 0f) gm.GameData.RespawnTimeSeconds = __state;
    }

    // ---- Aliados ----

    public static bool ToggleAlly(out string msg)
    {
        if (!Ready(out msg)) return false;
        PlayerCharacter lp = GameManager.Instance.LocalPlayer;
        GrimmCharacter g = Aimed(lp, 22f, true);
        if (g == null)
        {
            msg = "Nenhum Grimm na mira. Olhe para um e tente de novo.";
            return false;
        }
        if (IsAlly(g))
        {
            if (g == s_mount) Dismount();
            s_allies.Remove(g.photonView.viewID);
            RestoreHealth(g);
            s_nextSync = 0f;
            msg = NameOf(g) + " voltou a ser inimigo.";
            return true;
        }
        return MakeAlly(g, out msg);
    }

    static bool MakeAlly(GrimmCharacter g, out string msg)
    {
        if (s_allies.Count >= MaxAllies)
        {
            msg = "Limite de " + MaxAllies + " Grimm aliados.";
            return false;
        }
        CountAsDefeated(g);
        g.Cancel();
        s_allies.Add(g.photonView.viewID);
        CharacterStats stats = g.Stats;
        if (stats != null)
        {
            // Golpe de Grimm e feito para a aura do jogador (500 a 1500): sem vida extra o aliado cai em um.
            s_ownHealth[g.photonView.viewID] = stats.m_stats.maxHealth;
            stats.m_stats.maxHealth = Mathf.RoundToInt(stats.m_stats.maxHealth * AllyHealth);
            stats.m_stats.curHealth = stats.m_stats.maxHealth;
        }
        s_nextSync = 0f;
        msg = NameOf(g) + " agora luta do seu lado.";
        return true;
    }

    static void RestoreHealth(GrimmCharacter g)
    {
        int own;
        if (g.Stats == null || !s_ownHealth.TryGetValue(g.photonView.viewID, out own)) return;
        s_ownHealth.Remove(g.photonView.viewID);
        float left = g.Stats.HealthPercentage;
        g.Stats.m_stats.maxHealth = own;
        g.Stats.m_stats.curHealth = Mathf.Max(1, Mathf.RoundToInt(own * left));
    }

    // A onda espera este Grimm morrer. Conta ele agora e solta os ouvintes, para a morte de verdade nao contar de novo.
    static void CountAsDefeated(GrimmCharacter g)
    {
        if (s_fiKilled == null) return;
        Delegate all = s_fiKilled.GetValue(g) as Delegate;
        if (all == null) return;
        Delegate keep = null;
        foreach (Delegate d in all.GetInvocationList())
        {
            Type owner = d.Method.DeclaringType;
            Type top = owner;
            while (top != null && top.DeclaringType != null) top = top.DeclaringType;
            bool wave = top != null && typeof(EncounterBase).IsAssignableFrom(top);
            if (!wave)
            {
                keep = Delegate.Combine(keep, d);
                continue;
            }
            try { d.DynamicInvoke(g, GameManager.Instance.LocalPlayer, new List<BaseEntity>(), null); }
            catch (Exception ex) { Debug.LogWarning("[Farewell/Grimm] Contagem da onda: " + ex.Message); }
        }
        s_fiKilled.SetValue(g, keep);
    }

    public static bool SpawnAlly(int index, out string msg)
    {
        if (!Ready(out msg)) return false;
        if (s_allies.Count >= MaxAllies)
        {
            msg = "Limite de " + MaxAllies + " Grimm aliados.";
            return false;
        }
        EnemyDefinition def = Definition(index);
        PlayerCharacter lp = GameManager.Instance.LocalPlayer;
        if (def == null)
        {
            msg = "Lista de Grimm indisponível.";
            return false;
        }
        GrimmCharacter g = Spawn(def, lp.transform.position + lp.transform.forward * 5f
            + lp.transform.right * ((s_allies.Count % 5 + 1) / 2 * (s_allies.Count % 2 == 0 ? 3f : -3f)), lp.transform.rotation);
        if (g == null)
        {
            msg = "Não deu para invocar aqui.";
            return false;
        }
        return MakeAlly(g, out msg);
    }

    internal static GrimmCharacter Spawn(EnemyDefinition def, Vector3 pos, Quaternion rot)
    {
        NavMeshHit hit;
        if (NavMesh.SamplePosition(pos, out hit, 12f, NavMesh.AllAreas)) pos = hit.position;
        s_ownSpawn = true;
        try { return GameManager.Instance.NetworkInstantiateEntity<BaseEntity>(def, pos + Vector3.up * 0.25f, rot) as GrimmCharacter; }
        finally { s_ownSpawn = false; }
    }

    static EnemyDefinition[] s_defs;

    public static EnemyDefinition Definition(int index)
    {
        if (s_defs == null || s_defs.Length == 0)
        {
            GameplayDatabase db = GameBridge.GameplayDatabase;
            if (db == null || db.Enemies == null || db.Enemies.DebugEnemies == null) return null;
            s_defs = Array.FindAll(db.Enemies.DebugEnemies, d => d != null);
        }
        int n = s_defs.Length;
        return n == 0 ? null : s_defs[((index % n) + n) % n];
    }

    public static string DefinitionName(int index)
    {
        EnemyDefinition def = Definition(index);
        return def == null ? "-" : (!string.IsNullOrEmpty(def.Name) ? def.Name : def.name);
    }

    static string NameOf(GrimmCharacter g)
    {
        return g.EnemyDefinition != null && !string.IsNullOrEmpty(g.EnemyDefinition.Name) ? g.EnemyDefinition.Name : "Grimm";
    }

    public static void ClearAllies()
    {
        Dismount();
        GameManager gm = GameBridge.GameManager;
        if (gm != null && CanUse)
            foreach (BaseEntity e in gm.Entities.ToArray())
                if (IsAlly(e) && !e.IsDead) e.Damage(e, gm.GameplayDatabase.HitInfo.KillVolumeAttack);
        s_allies.Clear();
        s_ownHealth.Clear();
        s_nextSync = 0f;
    }

    static bool Ready(out string msg)
    {
        msg = "Só durante a partida, sozinho ou como jogador 1 da dupla local.";
        GameManager gm = GameBridge.GameManager;
        ApplicationManager app = ApplicationManager.Instance;
        return CanUse && gm != null && gm.Mode != null && gm.LocalPlayer != null && !gm.LocalPlayer.IsDead && app != null && app.State is GameState_Main;
    }

    // Mais perto do centro da tela ganha; quem esta colado no jogador tambem vale.
    static GrimmCharacter Aimed(PlayerCharacter lp, float range, bool allies)
    {
        GameManager gm = GameBridge.GameManager;
        Camera cam = gm != null && gm.PlayerCamera != null ? gm.PlayerCamera.Camera : null;
        if (cam == null || lp == null || gm.Entities == null) return null;
        GrimmCharacter best = null;
        float bestScore = float.MaxValue;
        foreach (BaseEntity e in GameManager.Instance.Entities)
        {
            GrimmCharacter g = e as GrimmCharacter;
            if (g == null || g.IsDead || (!allies && IsAlly(g))) continue;
            float d = Vector3.Distance(lp.transform.position, g.transform.position);
            if (d > range) continue;
            float angle = Vector3.Angle(cam.transform.forward, g.Center() - cam.transform.position);
            if (angle > 32f && d > 5f) continue;
            float score = angle + d * 1.2f;
            if (score >= bestScore) continue;
            bestScore = score;
            best = g;
        }
        return best;
    }

    // ---- Montaria ----

    public static bool ToggleMount(out string msg)
    {
        if (s_mount != null)
        {
            Dismount();
            msg = "Você desceu.";
            return true;
        }
        if (!Ready(out msg)) return false;
        PlayerCharacter lp = GameManager.Instance.LocalPlayer;
        GrimmCharacter g = Aimed(lp, 9f, true);
        if (g == null)
        {
            msg = "Chegue perto de um Grimm para montar.";
            return false;
        }
        if (!IsAlly(g) && !MakeAlly(g, out msg)) return false;
        Mount(lp, g);
        msg = "Montado em " + NameOf(g) + ". Golpe normal ataca; K desce.";
        return true;
    }

    static void Mount(PlayerCharacter lp, GrimmCharacter g)
    {
        s_mount = g;
        s_rider = lp;
        s_saddle = null;
        s_saddleSearched = false;
        s_seat = Vector3.zero;
        g.Cancel();
        RWBYAI ai = g.GetComponent<RWBYAI>();
        if (ai != null) ai.enabled = false;
        Ignore(lp, g, true);
        lp.Cancel();
        lp.enabled = false;
        PlayerScript script = lp.GetComponent<PlayerScript>();
        if (script != null) script.enabled = false;
        PlayClip(lp, "Idle", 0.15f);
    }

    static void Ignore(PlayerCharacter lp, GrimmCharacter g, bool ignore)
    {
        Collider a = lp.GetComponent<Collider>();
        if (a == null) return;
        foreach (Collider c in g.GetComponentsInChildren<Collider>())
            if (c.enabled && a.enabled) Physics.IgnoreCollision(a, c, ignore);
    }

    static void PlayClip(BaseCharacter who, string field, float fade)
    {
        Animation anim = s_fiAnimation != null ? s_fiAnimation.GetValue(who) as Animation : null;
        object set = s_fiIdleName != null ? s_fiIdleName.GetValue(who) : null;
        FieldInfo f = set != null ? set.GetType().GetField(field, Inst) : null;
        AnimationClip clip = f != null ? f.GetValue(set) as AnimationClip : null;
        if (anim != null && clip != null) anim.CrossFade(clip.name, fade, PlayMode.StopAll);
    }

    public static void Dismount()
    {
        GrimmCharacter g = s_mount;
        PlayerCharacter lp = s_rider;
        s_mount = null;
        s_rider = null;
        s_saddle = null;
        s_saddleSearched = false;
        if (g != null)
        {
            RWBYAI ai = g.GetComponent<RWBYAI>();
            if (ai != null && !g.IsDead) ai.enabled = true;
        }
        if (lp == null) return;
        Vector3 side = g != null ? g.transform.position + lp.transform.right * 2.2f : lp.transform.position;
        NavMeshHit hit;
        if (NavMesh.SamplePosition(side, out hit, 6f, NavMesh.AllAreas)) side = hit.position + Vector3.up * 0.1f;
        lp.transform.position = side;
        lp.transform.rotation = Quaternion.Euler(0f, lp.transform.eulerAngles.y, 0f);
        if (s_fiMotion != null) s_fiMotion.SetValue(lp, Vector3.zero);
        lp.Gravity = 0f;
        lp.enabled = true;
        PlayerScript script = lp.GetComponent<PlayerScript>();
        if (script != null) script.enabled = true;
        if (g != null) Ignore(lp, g, false);
    }

    static void DriveMount()
    {
        if (s_mount == null)
        {
            if (!ReferenceEquals(s_rider, null)) Dismount();
            return;
        }
        ApplicationManager app = ApplicationManager.Instance;
        GameManager gm = GameBridge.GameManager;
        if (s_rider == null || s_rider.IsDead || s_mount.IsDead || app == null || !(app.State is GameState_Main) || !CanUse || gm == null)
        {
            Dismount();
            return;
        }
        if (Time.timeScale <= 0.01f || !gm.AllowPlayerControl) return;
        PlayerInput input = app.PlayerInput;
        Camera cam = gm.PlayerCamera != null ? gm.PlayerCamera.Camera : null;
        if (input == null || cam == null || s_mount.InAction || s_mount.IsHit) return;

        Vector3 fwd = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up).normalized;
        Vector3 right = Vector3.ProjectOnPlane(cam.transform.right, Vector3.up).normalized;
        Vector3 dir = fwd * input.Move.Y + right * input.Move.X;
        if (dir.sqrMagnitude > 0.04f)
        {
            dir = Vector3.ClampMagnitude(dir, 1f);
            s_mount.transform.rotation = Quaternion.Slerp(s_mount.transform.rotation, Quaternion.LookRotation(dir), Time.deltaTime * 6f);
            // Um pouco mais rapido que a IA, senao montar e pior do que correr.
            float speed = Mathf.Max(s_mount.MovementSpeed * s_mount.MovementSpeedModifier, s_rider.MovementSpeed) * 1.15f;
            s_mount.Move(s_mount.transform.forward * dir.magnitude * speed * Time.deltaTime);
        }
        if (input.Jump.WasPressed && s_mount.IsGrounded) s_mount.Gravity = 24f;
        if (Time.time < s_nextMountAttack || !(input.Attack.WasPressed || input.Heavy.WasPressed)) return;
        s_nextMountAttack = Time.time + 0.35f;
        GrimmCharacter target = Nearest(s_mount, s_mount.transform.position + s_mount.transform.forward * 3f, 16f);
        AbilityData ability = PickAbility(target);
        if (ability != null) s_mount.UseAbility(ability, target);
    }

    static AbilityData PickAbility(GrimmCharacter target)
    {
        RWBYAI ai = s_mount != null ? s_mount.GetComponent<RWBYAI>() : null;
        if (ai == null || s_fiDefaultAbility == null || s_fiAbilities == null) return null;
        List<AbilityData> list = new List<AbilityData>();
        AbilityData basic = s_fiDefaultAbility.GetValue(ai) as AbilityData;
        AbilityData[] all = s_fiAbilities.GetValue(ai) as AbilityData[];
        if (basic != null) list.Add(basic);
        if (all != null) list.AddRange(all);
        list.RemoveAll(a => a == null || a.PrimaryAttack == null);
        if (list.Count == 0) return basic;
        if (target == null) return basic != null && basic.PrimaryAttack != null ? basic : list[0];
        float d = Vector3.Distance(s_mount.transform.position, target.transform.position);
        List<AbilityData> fit = list.FindAll(a => d <= a.TargetingFilters.MaxRange + 1.5f && d >= a.TargetingFilters.MinRange - 1.5f);
        if (fit.Count == 0) fit = list;
        return fit[UnityEngine.Random.Range(0, fit.Count)];
    }

    static Transform FindSaddle(GrimmCharacter g)
    {
        Transform head = null;
        foreach (Transform t in g.GetComponentsInChildren<Transform>())
        {
            string n = t.name.ToLowerInvariant();
            if (n.EndsWith("neck")) return t;
            if (head == null && n.EndsWith("head")) head = t;
        }
        return head;
    }

    // Depois das animacoes: cola o jogador nas costas do Grimm.
    internal static void SeatRider()
    {
        if (s_mount == null || s_rider == null) return;
        if (!s_saddleSearched)
        {
            s_saddleSearched = true;
            s_saddle = FindSaddle(s_mount);
        }
        Vector3 seat;
        if (s_saddle != null)
            // Cintura na altura do pescoco, um pouco atras: as pernas somem no corpo, como quem vai de cavalinho.
            seat = s_saddle.position - Vector3.up * 0.62f - s_mount.transform.forward * 0.38f;
        else
        {
            Collider body = s_mount.GetComponent<Collider>();
            if (body == null) return;
            seat = new Vector3(body.bounds.center.x, body.bounds.max.y - 0.3f, body.bounds.center.z);
        }
        Vector3 local = seat - s_mount.transform.position;
        s_seat = s_seat == Vector3.zero ? local : Vector3.Lerp(s_seat, local, 1f - Mathf.Exp(-Time.deltaTime * 14f));
        seat = s_mount.transform.position + s_seat;
        s_rider.transform.position = seat;
        s_rider.transform.rotation = Quaternion.Euler(0f, s_mount.transform.eulerAngles.y, 0f);
        if (s_fiMotion != null) s_fiMotion.SetValue(s_rider, Vector3.zero);
    }

    // ---- Ciclo ----

    public static void Tick(bool enabled, bool blocked)
    {
        int scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetHashCode();
        if (scene != s_scene)
        {
            s_scene = scene;
            s_mount = null;
            s_rider = null;
            s_saddle = null;
            s_saddleSearched = false;
            s_allies.Clear();
            s_extra.Clear();
            s_ownHealth.Clear();
            s_auraOff = false;
            SlowMotion = false;
            if (s_slowApplied)
            {
                s_slowApplied = false;
                if (Time.timeScale > 0.01f) Time.timeScale = 1f;
            }
        }
        Listen(DuplaLocal.Active);
        bool can = enabled && CanUse;
        if (can && !blocked) Keys();
        if (!can && !DuplaLocal.IsSecond)
        {
            if (s_mount != null) Dismount();
            if (s_allies.Count > 0 && !PhotonNetwork.inRoom) s_allies.Clear();
        }
        DriveMount();
        TickExtra(can);
        TickSpectate(can);
        TickAura();
        TickSlow();
        Clean();
        Sync(can);
    }

    // Escrevendo no chat, letra e so letra.
    internal static bool Typing()
    {
        UnityEngine.EventSystems.EventSystem es = UnityEngine.EventSystems.EventSystem.current;
        GameObject on = es != null ? es.currentSelectedGameObject : null;
        UnityEngine.UI.InputField field = on != null ? on.GetComponent<UnityEngine.UI.InputField>() : null;
        return field != null && field.isFocused;
    }

    static void Keys()
    {
        string msg = null;
        if (Typing()) return;
        if (Input.GetKeyDown(KeyCode.J)) ToggleAlly(out msg);
        else if (Input.GetKeyDown(KeyCode.K)) ToggleMount(out msg);
        else if (Input.GetKeyDown(KeyCode.L))
        {
            SlowMotion = !SlowMotion;
            msg = SlowMotion ? "Câmera lenta ligada." : "Câmera lenta desligada.";
        }
        else PadKeys(ref msg);
        if (!string.IsNullOrEmpty(msg) && LuzBehaviourNotify != null) LuzBehaviourNotify(msg);
    }

    public static Action<string> LuzBehaviourNotify;

    // Com L3 segurado o direcional e do Farewell: sem isto, cima abria as habilidades e baixo provocava.
    static void PrefixHeldPad()
    {
        if (!CanUse) return;
        InControl.InputDevice pad = InControl.InputManager.ActiveDevice;
        if (pad == null || !pad.LeftStickButton.IsPressed) return;
        ApplicationManager app = ApplicationManager.Instance;
        PlayerInput input = app != null ? app.PlayerInput : null;
        if (input == null) return;
        input.ProgressionMenu.ClearInputState();
        input.Taunt.ClearInputState();
    }

    // No controle: segurar L3 e apertar uma direcao do direcional.
    static void PadKeys(ref string msg)
    {
        InControl.InputDevice pad = InControl.InputManager.ActiveDevice;
        if (pad == null || !pad.LeftStickButton.IsPressed) return;
        if (pad.DPadUp.WasPressed) ToggleMount(out msg);
        else if (pad.DPadLeft.WasPressed) ToggleAlly(out msg);
        else if (pad.DPadDown.WasPressed)
        {
            SlowMotion = !SlowMotion;
            msg = SlowMotion ? "Câmera lenta ligada." : "Câmera lenta desligada.";
        }
        else if (pad.DPadRight.WasPressed)
        {
            FirstPerson.Toggle();
            msg = FirstPerson.Enabled ? "Primeira pessoa." : "Terceira pessoa.";
        }
    }

    static void TickExtra(bool can)
    {
        if (s_extra.Count == 0 || Time.time < s_nextExtra) return;
        s_nextExtra = Time.time + 0.25f;
        KeyValuePair<EnemyDefinition, Vector3> next = s_extra.Dequeue();
        if (!can || CountGrimm() >= MaxGrimm) return;
        Vector2 off = UnityEngine.Random.insideUnitCircle.normalized * 3f;
        Spawn(next.Key, next.Value + new Vector3(off.x, 0f, off.y), Quaternion.Euler(0f, UnityEngine.Random.value * 360f, 0f));
    }

    internal static int CountGrimm()
    {
        int n = 0;
        GameManager gm = GameBridge.GameManager;
        if (gm == null || gm.Entities == null) return 0;
        foreach (BaseEntity e in gm.Entities)
            if (e is GrimmCharacter && !e.IsDead && !IsAlly(e)) n++;
        return n;
    }

    // Na horda quem cai vira espectador ate a onda acabar; com tempo escolhido no painel ele renasce.
    static void TickSpectate(bool can)
    {
        GameManager gm = GameBridge.GameManager;
        GameData data = gm != null ? gm.GameData : null;
        if (data == null || !can) { s_spectateOff = false; return; }
        if (RespawnSeconds > 0.5f)
        {
            if (!data.ShouldSpectateOnDeath) return;
            data.ShouldSpectateOnDeath = false;
            s_spectateOff = true;
        }
        else if (s_spectateOff)
        {
            s_spectateOff = false;
            data.ShouldSpectateOnDeath = gm.Mode != null && gm.Mode.GameChallenge != null;
        }
    }

    static void TickAura()
    {
        GameManager gm = GameBridge.GameManager;
        PlayerCharacter lp = gm != null ? gm.LocalPlayer : null;
        if (lp == null || lp.Stats == null) return;
        bool want = NoAura && Live;
        CharacterStats stats = lp.Stats;
        if (want)
        {
            Roost.CoroutineKeeper keeper = s_fiRecharge != null ? s_fiRecharge.GetValue(stats) as Roost.CoroutineKeeper : null;
            if (keeper != null && stats.m_stats.currentShield > 0) keeper.StopAllCoroutines();
            stats.m_stats.currentShield = 0;
        }
        else if (s_auraOff && stats.m_stats.maxShield > 0) stats.SetMaxShield(stats.m_stats.maxShield);
        s_auraOff = want;
    }

    // Sozinho, a velocidade passa pelo sandbox (FarewellExtras). Aqui e so a dupla, com as duas copias juntas.
    static void TickSlow()
    {
        if (!DuplaLocal.Active) return;
        ApplicationManager app = ApplicationManager.Instance;
        bool inMatch = app != null && app.State is GameState_Main;
        bool want = SlowMotion && Live && inMatch;
        if (want && Time.timeScale > 0.01f) Time.timeScale = SlowScale;
        else if (s_slowApplied && Time.timeScale > 0.01f) Time.timeScale = 1f;
        s_slowApplied = want;
    }

    public static float SoloSpeed(float wanted)
    {
        return SlowMotion ? SlowScale : wanted;
    }

    static void Clean()
    {
        if (s_allies.Count == 0 || Time.time < s_nextClean) return;
        s_nextClean = Time.time + 0.5f;
        if (DuplaLocal.IsSecond) return;
        s_allies.RemoveWhere(delegate(int id)
        {
            PhotonView v = PhotonView.Find(id);
            BaseEntity e = v != null ? v.GetComponent<BaseEntity>() : null;
            bool dead = e == null || e.IsDead;
            if (dead) s_ownHealth.Remove(id);
            return dead;
        });
    }

    public static void Shutdown()
    {
        Dismount();
        Listen(false);
        s_allies.Clear();
        s_extra.Clear();
        s_ownHealth.Clear();
        SlowMotion = false;
        if (s_slowApplied)
        {
            s_slowApplied = false;
            if (Time.timeScale > 0.01f) Time.timeScale = 1f;
        }
    }

    // ---- Dupla local: a copia 2 precisa saber quem e aliado e quais ajustes valem ----

    static void Listen(bool on)
    {
        if (on == s_listening) return;
        s_listening = on;
        if (on) PhotonNetwork.OnEventCall += Receive;
        else PhotonNetwork.OnEventCall -= Receive;
    }

    static void Sync(bool can)
    {
        if (!can || !DuplaLocal.IsHosting || !DuplaLocal.PartnerInRoom || Time.unscaledTime < s_nextSync) return;
        s_nextSync = Time.unscaledTime + 1f;
        int[] ids = new int[s_allies.Count];
        s_allies.CopyTo(ids);
        PhotonNetwork.RaiseEvent(SyncEvent, new object[]
        {
            SyncTag, ids, EnemyDamage, AllyDamage, EnemySize, RespawnSeconds, NoAura, SlowMotion && Time.timeScale > 0.01f,
            Missoes.Current, Missoes.Hud
        }, true, new RaiseEventOptions { Receivers = ReceiverGroup.Others });
    }

    static void Receive(byte code, object payload, int sender)
    {
        if (code != SyncEvent || !DuplaLocal.IsSecond || !DuplaLocal.PartnerInRoom) return;
        if (PhotonNetwork.masterClient == null || sender != PhotonNetwork.masterClient.ID) return;
        object[] p = payload as object[];
        if (p == null || p.Length != 10 || !(p[0] is string) || (string)p[0] != SyncTag) return;
        try
        {
            int[] ids = p[1] as int[];
            if (ids == null) return;
            s_allies.Clear();
            for (int i = 0; i < ids.Length && i < MaxAllies; i++) s_allies.Add(ids[i]);
            EnemyDamage = Mathf.Clamp((float)p[2], 0.1f, 10f);
            AllyDamage = Mathf.Clamp((float)p[3], 0.1f, 20f);
            EnemySize = Mathf.Clamp((float)p[4], 0.3f, 4f);
            RespawnSeconds = Mathf.Clamp((float)p[5], 0f, 120f);
            NoAura = (bool)p[6];
            SlowMotion = (bool)p[7];
            Missoes.SetRemote((int)p[8], p[9] as string);
        }
        catch (Exception) { }
    }

    public static void ResetTuning()
    {
        EnemyCount = EnemyHealth = EnemyDamage = EnemySpeed = EnemySize = 1f;
        AllyDamage = 1f;
        AllyHealth = 6f;
        NoAura = false;
        RespawnSeconds = 0f;
        SlowMotion = false;
    }

    public static bool IsTuned
    {
        get
        {
            return NoAura || RespawnSeconds > 0.5f || EnemyCount > 1.01f || Mathf.Abs(EnemyHealth - 1f) > 0.01f
                || Mathf.Abs(EnemyDamage - 1f) > 0.01f || Mathf.Abs(EnemySpeed - 1f) > 0.01f || Mathf.Abs(EnemySize - 1f) > 0.01f;
        }
    }

    // Marca verde em cima dos aliados.
    public static void Draw(Camera cam)
    {
        GameManager gm = GameBridge.GameManager;
        if (s_allies.Count == 0 || cam == null || cam.pixelWidth <= 0 || cam.pixelHeight <= 0 || gm == null || gm.Entities == null) return;
        foreach (BaseEntity e in gm.Entities)
        {
            if (!IsAlly(e) || e.IsDead || e == s_mount) continue;
            BaseCharacter bc = e as BaseCharacter;
            if (bc == null || bc.Stats == null) continue;
            Collider c = e.GetComponent<Collider>();
            if (c == null) continue;
            Vector3 p = cam.WorldToScreenPoint(new Vector3(c.bounds.center.x, c.bounds.max.y + 0.5f, c.bounds.center.z));
            if (p.z < 0.5f || p.z > 70f) continue;
            p.x *= Screen.width / (float)cam.pixelWidth;
            p.y *= Screen.height / (float)cam.pixelHeight;
            int hp = Mathf.RoundToInt(bc.Stats.HealthPercentage * 100f);
            Duo.Label(new Vector2(p.x, Screen.height - p.y), "ALIADO  " + hp + "%", new Color(0.45f, 1f, 0.55f));
        }
    }
}

// Primeira pessoa: a camera do jogo continua girando e mirando; so a posicao final muda.
public static class FirstPerson
{
    const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly FieldInfo[] s_dataFields = InitDataFields();

    static FieldInfo[] InitDataFields()
    {
        string[] names = { "m_stationaryCameraData", "m_exploreCameraData", "m_combatCameraData", "m_minorCombatCameraData", "m_lockedOnCameraData" };
        List<FieldInfo> list = new List<FieldInfo>(names.Length);
        for (int i = 0; i < names.Length; i++)
        {
            FieldInfo fi = typeof(RWBYCamera).GetField(names[i], Inst);
            if (fi != null) list.Add(fi);
        }
        return list.ToArray();
    }

    public static bool Enabled;
    static bool s_applied, s_active;
    static PlayerCharacter s_player;
    static Transform s_head;
    static Vector3 s_headScale;
    static float s_height, s_near, s_fov;
    static Vector3 s_sway;
    static Camera s_camera;
    static readonly List<KeyValuePair<RWBYCamera.CameraData, Vector2>> s_pitch = new List<KeyValuePair<RWBYCamera.CameraData, Vector2>>();

    public static bool Blocked;

    public static void Toggle() { Enabled = !Enabled; }

    public static void Apply(Harmony h)
    {
        if (s_applied || h == null) return;
        s_applied = true;
        MethodInfo late = typeof(RWBYCamera).GetMethod("LateUpdate", Inst);
        if (late == null) { Debug.LogWarning("[Farewell/1P] RWBYCamera.LateUpdate nao encontrado."); return; }
        try { h.Patch(late, new HarmonyMethod(typeof(FirstPerson), "PrefixCamera"), new HarmonyMethod(typeof(FirstPerson), "PostfixCamera"), null, null, null); }
        catch (Exception ex) { Debug.LogWarning("[Farewell/1P] " + ex.Message); }
    }

    public static void Tick(bool blocked)
    {
        Blocked = blocked;
        if (!blocked && Input.GetKeyDown(KeyCode.N) && InMatch() && !GrimmLab.Typing())
        {
            Toggle();
            if (GrimmLab.LuzBehaviourNotify != null)
                GrimmLab.LuzBehaviourNotify(Enabled ? "Primeira pessoa (N volta)." : "Terceira pessoa.");
        }
        if (s_active && (!Enabled || Blocked || !InMatch() || s_player == null || s_player.IsDead)) Leave();
    }

    static bool InMatch()
    {
        ApplicationManager app = ApplicationManager.Instance;
        return app != null && app.State is GameState_Main;
    }

    static void PrefixCamera() { GrimmLab.SeatRider(); }

    static void PostfixCamera(RWBYCamera __instance)
    {
        if (!Enabled || Blocked || !InMatch() || __instance == null) return;
        GameManager gm = GameBridge.GameManager;
        PlayerCharacter lp = gm != null ? gm.LocalPlayer : null;
        if (lp == null || lp.IsDead || __instance.Camera == null) return;
        if (!s_active || lp != s_player || s_head == null) Enter(__instance, lp);
        if (!s_active) return;

        s_head.localScale = s_headScale * 0.001f;
        // Na horizontal acompanha a cabeca de verdade: correndo o corpo inclina e a capa tampava a tela.
        // Na vertical fica no meio termo com a altura fixa, para os golpes nao darem enjoo.
        Vector3 still = lp.transform.position + Vector3.up * s_height;
        Vector3 offset = Vector3.ClampMagnitude(s_head.position - still, 1.4f);
        offset.y *= 0.45f;
        s_sway = Vector3.Lerp(s_sway, offset, 1f - Mathf.Exp(-Time.unscaledDeltaTime * 24f));
        Vector3 look = __instance.transform.forward;
        Vector3 flat = Vector3.ProjectOnPlane(look, Vector3.up).normalized;
        s_camera.transform.rotation = Quaternion.LookRotation(look, Vector3.up);
        s_camera.transform.position = still + s_sway + flat * 0.24f;
        s_camera.nearClipPlane = 0.06f;
        s_camera.fieldOfView = Mathf.Max(s_fov, 72f);
    }

    static void Enter(RWBYCamera rig, PlayerCharacter lp)
    {
        Leave();
        Transform head = null;
        foreach (Transform t in lp.GetComponentsInChildren<Transform>())
        {
            string n = t.name.ToLowerInvariant();
            if (!n.EndsWith("head")) continue;
            head = t;
            break;
        }
        if (head == null) { Enabled = false; Debug.LogWarning("[Farewell/1P] cabeca nao encontrada em " + lp.name); return; }
        s_player = lp;
        s_head = head;
        s_headScale = head.localScale;
        s_height = Mathf.Clamp(head.position.y - lp.transform.position.y, 1.2f, 2.2f) + 0.1f;
        s_camera = rig.Camera;
        s_near = s_camera.nearClipPlane;
        s_fov = s_camera.fieldOfView;
        s_sway = Vector3.zero;
        foreach (FieldInfo fi in s_dataFields)
        {
            RWBYCamera.CameraData d = fi.GetValue(rig) as RWBYCamera.CameraData;
            if (d == null) continue;
            s_pitch.Add(new KeyValuePair<RWBYCamera.CameraData, Vector2>(d, new Vector2(d.MinPitchDegrees, d.MaxPitchDegrees)));
            d.MinPitchDegrees = -70f;
            d.MaxPitchDegrees = 75f;
        }
        s_active = true;
    }

    public static void Leave()
    {
        if (!s_active) return;
        s_active = false;
        if (s_head != null) s_head.localScale = s_headScale;
        if (s_camera != null)
        {
            s_camera.nearClipPlane = s_near;
            s_camera.fieldOfView = s_fov;
        }
        foreach (KeyValuePair<RWBYCamera.CameraData, Vector2> p in s_pitch)
        {
            p.Key.MinPitchDegrees = p.Value.x;
            p.Key.MaxPitchDegrees = p.Value.y;
        }
        s_pitch.Clear();
        s_head = null;
        s_player = null;
    }
}
