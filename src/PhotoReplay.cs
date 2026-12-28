using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using InControl;
using UnityEngine;
using UnityEngine.EventSystems;

internal sealed class PhotoReplayManager
{
    const float BufferDurationSeconds = 5.0f;
    const int RingCapacity = 360; // ~5s a 72 FPS (ou 6s a 60 FPS), pre-alocado sem GC por frame
    const int MaxGhostPool = 3;

    // Limites pre-alocados para Replay com Efeitos (VFX: particulas + trilhas + swipes de golpe)
    const int MaxVfxParticlesPerFrame = 96;
    const int MaxParticleReadScratch = 128;
    const int MaxSwipeClones = 12;
    const int MaxTrackedTrails = 4;
    const int TrailHistoryNodes = 16;
    const float NearbyVfxRadiusSqr = 64.0f; // 8m de raio ao redor do jogador

    // Callbacks para integracao com Luz.cs (Iluminacao Dia/Noite e Comparacao Original/Skin no Provador)
    public delegate void TimeCallback(float hour);
    public delegate void VoidCallback();
    public TimeCallback OnSetTimeOfDay = null;
    public VoidCallback OnToggleSkinCompare = null;

    // Configuracoes sincronizaveis com LuzConfig / Menu.cs
    public KeyCode ToggleKey = KeyCode.F12;
    public bool DodgeTrailEnabled = true;
    public float DodgeTrailIntensity = 0.65f; // 0.1..1.0
    public float DodgeTrailDuration = 0.34f;  // 0.15..0.80s
    public int DodgeTrailMaxGhosts = 3;       // 2 ou 3 silhuetas
    public bool ReplayEffectsInPhoto = true;  // Mostrar efeitos/particulas/golpes gravados no Modo Foto

    static readonly string[] PhotoFilterNames = { "Normal", "Anime Limpo", "Noite Dramática", "P&B + Aura" };

    public bool IsPhotoModeActive { get { return photoActive; } }
    public bool IsFittingRoomActive { get { return photoActive && fittingRoomMode; } }
    public bool HideHudInPhotoMode { get { return photoActive && hideHud; } }
    public int ActivePhotoFilter { get; private set; }
    public Color ActiveAuraColor { get; private set; }
    public string LastStatus { get; private set; }
    public string PhotosDir { get; private set; }

    struct VfxParticleSnap
    {
        public Vector3 Position;
        public Color32 Color;
        public float Size;
        public float Rotation;
    }

    struct PoseFrame
    {
        public float Timestamp;
        public Vector3 PlayerPos;
        public Quaternion PlayerRot;
        public Vector3 PlayerScale;
        public Vector3[] BoneLocalPos;
        public Quaternion[] BoneLocalRot;
        public Vector3[] WeaponPos;
        public Quaternion[] WeaponRot;
        public Vector3[] WeaponScale;
        public bool[] WeaponVisible;

        // VFX Snapshot (zero GC: arrays pre-alocados por slot do anel)
        public int ParticleCount;
        public VfxParticleSnap[] Particles;

        public int SwipeCount;
        public Vector3[] SwipePos;
        public Quaternion[] SwipeRot;
        public Vector3[] SwipeScale;
        public bool[] SwipeActive;

        public int TrailCount;
        public int[] TrailPointCounts;
        public Vector3[] TrailPointsFlat; // MaxTrackedTrails * TrailHistoryNodes
        public Color32[] TrailColors;
        public float[] TrailWidths;
    }

    sealed class SkinnedPartRigMap
    {
        public SkinnedMeshRenderer SourceSmr;
        public Mesh SharedMesh;
        public Material[] SharedMaterials;
        public int[] BoneIndicesInRig;
        public int RootBoneIdxInRig;
    }

    sealed class StaticWeaponMap
    {
        public Transform SourceTf;
        public Renderer SourceRenderer;
        public Mesh SharedMesh;
        public Material[] SharedMaterials;
    }

    sealed class SwipeEffectMap
    {
        public Transform SourceTf;
        public Renderer SourceRenderer;
        public Mesh SharedMesh;
        public Material[] SharedMaterials;
    }

    sealed class TrackedTrailSource
    {
        public TrailRenderer Trail;
        public Transform EmitterTf;
        public readonly Vector3[] NodePos = new Vector3[TrailHistoryNodes];
        public readonly float[] NodeTime = new float[TrailHistoryNodes];
        public int Head;
        public int Count;
        public Vector3 LastPos;
        public bool HasLast;
    }

    sealed class VisualCloneActor
    {
        public GameObject Root;
        public Transform[] CloneBones;
        public SkinnedMeshRenderer[] CloneSmrs;
        public Transform[] CloneWeapons;
        public MeshRenderer[] CloneWeaponRenderers;

        // VFX Replay components acoplados ao ator do Modo Foto
        public ParticleSystem ReplayPs;
        public ParticleSystemRenderer ReplayPsRenderer;
        public Transform[] CloneSwipes;
        public MeshRenderer[] CloneSwipeRenderers;
        public LineRenderer[] CloneTrails;
    }

    sealed class ActiveGhost
    {
        public VisualCloneActor Actor;
        public Material GhostMat;
        public float SpawnTime;
        public float Duration;
        public float PeakAlpha;
        public Color BaseColor;
        public bool Active;
    }

    static readonly FieldInfo fiCanDodge = typeof(PlayerCharacter).GetField("m_canDodge", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo fiPlayerAnims = typeof(PlayerCharacter).GetField("m_playerAnimations", BindingFlags.Instance | BindingFlags.NonPublic);
    static FieldInfo fiDodgeLand;
    static FieldInfo fiDodgeAir;
    static bool dodgeFieldsResolved;

    // Estado do rig rastreado (reaproveita sharedMesh e sharedMaterials sem duplicar geometria!)
    PlayerCharacter trackedPlayer;
    int trackedSkinRevision = -1;
    string trackedSkinName;
    Transform[] sourceBones;
    readonly List<SkinnedPartRigMap> skinnedParts = new List<SkinnedPartRigMap>();
    readonly List<StaticWeaponMap> staticWeapons = new List<StaticWeaponMap>();
    readonly List<SwipeEffectMap> swipeEffects = new List<SwipeEffectMap>();
    readonly List<TrackedTrailSource> trailSources = new List<TrackedTrailSource>();

    // Cache de ParticleSystems (filhos do jogador + próximos no mundo escaneados a cada 0.5s)
    ParticleSystem[] playerParticleSystems = new ParticleSystem[0];
    readonly List<ParticleSystem> nearbyParticleSystems = new List<ParticleSystem>(24);
    float nextNearbyVfxScanTime;
    readonly ParticleSystem.Particle[] psScratchRead = new ParticleSystem.Particle[MaxParticleReadScratch];
    readonly ParticleSystem.Particle[] psReplayWrite = new ParticleSystem.Particle[MaxVfxParticlesPerFrame];
    readonly Vector3[] lineScratchPts = new Vector3[TrailHistoryNodes];

    // Textura radial suave e material aditivo compartilhado para particulas/trilhas do replay
    Texture2D softGlowTex;
    Material vfxParticleMat;
    Material vfxTrailMat;

    // Buffer circular de 5 segundos pre-alocado
    readonly PoseFrame[] ring = new PoseFrame[RingCapacity];
    int ringHead;   // proximo indice de escrita
    int ringCount;  // quadros validos (0..RingCapacity)
    int allocatedBoneSlots;
    int allocatedWeaponSlots;
    bool vfxBuffersAllocated;
    float lastRecordTime = -999f;

    // Estado do Modo Foto / Provador 360 (partida solo)
    bool photoActive;
    bool fittingRoomMode;
    bool autoRotate360;
    bool autoRotatePausedByDrag;
    bool pendingSkinCompareRefresh;
    bool hideHud = true;
    bool confirmOverwriteCover;
    int selectedChronoIndex; // 0 = mais antigo, ringCount - 1 = instante congelado atual
    float scrubNormalized = 1f;
    VisualCloneActor photoPuppet;
    readonly List<Renderer> hiddenLivePlayerRenderers = new List<Renderer>();
    readonly List<Renderer> hiddenLiveVfxRenderers = new List<Renderer>();
    readonly List<Canvas> hiddenCanvases = new List<Canvas>();

    // Backup de estado do jogo durante o Modo Foto
    float savedTimeScale = 1f;
    Camera activeCamera;
    RWBYCamera savedRwbyCamera;
    bool savedRwbyCamEnabled;
    Vector3 savedCamPos;
    Quaternion savedCamRot;
    float savedCamFov;
    Behaviour disabledPlayerScript;
    EventSystem disabledEventSystem;
    CursorLockMode savedCursorLock;
    bool savedCursorVisible;

    // Camera orbital livre
    float orbitYaw;
    float orbitPitch = 14f;
    float orbitDist = 3.2f;
    float orbitFov = 50f;
    Vector3 orbitFocusOffset = new Vector3(0f, 1.02f, 0f);
    Vector3 lastDragMouse;
    bool isDraggingOrbit;
    bool isDraggingPan;

    // Captura limpa (0=nenhuma, 1=foto Modo Foto solo, 2=capa preview.png, 3=foto online instantanea sem pausar)
    int pendingCaptureKind;
    string pendingCaptureSkinId;
    float toastUntil;
    string toastMessage;

    // Rastro de Esquiva (pool de 3 silhuetas translucidas)
    readonly ActiveGhost[] ghosts = new ActiveGhost[MaxGhostPool];
    Shader ghostShader;
    bool wasDodging;
    int dodgeBurstsRemaining;
    float nextGhostSpawnTime;
    float dodgeCooldownUntil;
    Vector3 prevPlayerPos;
    bool hasPrevPos;

    // Estilos leves da barra do Modo Foto
    GUIStyle barBgStyle;
    GUIStyle titleStyle;
    GUIStyle labelStyle;
    GUIStyle btnStyle;
    GUIStyle activeBtnStyle;
    GUIStyle warnBtnStyle;
    GUIStyle badgeFrozenStyle;
    Texture2D texBarBg;
    Texture2D texBtn;
    Texture2D texBtnHover;
    Texture2D texBtnActive;
    Texture2D texWarn;
    Texture2D texFrozenBadge;

    public PhotoReplayManager()
    {
        ActiveAuraColor = new Color(0.65f, 0.82f, 1.00f, 1f);
        LastStatus = "Pronto (buffer 5s inativo fora de partida).";
    }

    public void Initialize(string baseDirectory)
    {
        PhotosDir = Path.Combine(baseDirectory, "Photos");
        try
        {
            if (!Directory.Exists(PhotosDir))
                Directory.CreateDirectory(PhotosDir);
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Luz/Photo] Falha ao criar pasta Photos: " + ex.Message);
        }
    }

    public static bool IsSoloMatch()
    {
        var players = gvkModAPI.AllPlayerCharacter;
        if (players != null && players.Count > 1) return false;
        if (PhotonNetwork.inRoom && !PhotonNetwork.offlineMode && PhotonNetwork.room != null && PhotonNetwork.room.playerCount > 1)
            return false;
        return true;
    }

    // Chamado no Update() do Luz.cs
    public void HandleInput(PlayerCharacter local, Camera gameCam, SkinManager skins, bool modMenuOpen)
    {
        if (photoActive)
        {
            bool externalSkinChanged = skins != null && skins.AppliedRevision != trackedSkinRevision && !pendingSkinCompareRefresh;
            if (!local || local != trackedPlayer || local.IsDead || !gameCam || !IsSoloMatch() || externalSkinChanged)
            {
                ExitPhotoMode(restoreNotice: "Modo Foto encerrado automaticamente.");
                return;
            }

            if ((ToggleKey != KeyCode.None && Input.GetKeyDown(ToggleKey)) || Input.GetKeyDown(KeyCode.Escape))
            {
                ExitPhotoMode(restoreNotice: fittingRoomMode ? "Provador 360° fechado." : "Modo Foto fechado.");
                return;
            }

            UpdatePhotoModeControls(skins);
            return;
        }

        if (modMenuOpen) return;

        if (ToggleKey != KeyCode.None && Input.GetKeyDown(ToggleKey))
        {
            TogglePhotoMode(local, gameCam, skins);
        }
    }

    public bool TogglePhotoMode(PlayerCharacter local, Camera gameCam, SkinManager skins)
    {
        if (photoActive)
        {
            ExitPhotoMode(fittingRoomMode ? "Provador 360° fechado." : "Modo Foto fechado.");
            return false;
        }

        // Partida Online (2+ jogadores): NUNCA pausa nem trava camera/controles! Salva foto instantanea limpa.
        if (!IsSoloMatch())
        {
            TriggerOnlineInstantPhoto(local, gameCam);
            return false;
        }

        return EnterPhotoMode(local, gameCam, skins, startFittingRoom: false);
    }

    public void ToggleFittingRoom(PlayerCharacter local, Camera cam, SkinManager skins)
    {
        if (photoActive)
        {
            if (fittingRoomMode)
            {
                ExitPhotoMode("Provador 360° fechado.");
                return;
            }
            // Ja estava no Modo Foto normal: ativa modo Provador 360 ao vivo
            fittingRoomMode = true;
            autoRotate360 = true;
            autoRotatePausedByDrag = false;
            LastStatus = "Provador 360° ativo.";
            ShowToast("Provador 360° ativado!");
            return;
        }

        if (!IsSoloMatch())
        {
            ShowToast("Provador 360° disponível apenas em partida solo.");
            return;
        }

        EnterPhotoMode(local, cam, skins, startFittingRoom: true);
    }

    void TriggerOnlineInstantPhoto(PlayerCharacter local, Camera gameCam)
    {
        if (!gameCam)
        {
            ShowToast("Câmera indisponível para foto.");
            return;
        }
        // Agenda captura limpa da camera no final do LateTick deste mesmo quadro (mantem HLSL PostFX, zero UI, zero pausa!)
        pendingCaptureKind = 3;
    }

    // Chamado no LateUpdate() do Luz.cs APOS skins.Tick() para capturar os ossos/proxies e VFX na pose final do quadro
    public void LateTick(PlayerCharacter local, Camera gameCam, SkinManager skins)
    {
        if (!local || local.IsDead || !gameCam)
        {
            if (photoActive) ExitPhotoMode();
            pendingCaptureKind = 0;
            ClearTrackingAndGhosts();
            return;
        }

        int skinRev = skins != null ? skins.AppliedRevision : 0;
        string skinName = skins != null ? skins.AppliedSkin : null;
        if (local != trackedPlayer || skinRev != trackedSkinRevision || skinName != trackedSkinName)
        {
            if (photoActive && local == trackedPlayer && pendingSkinCompareRefresh)
            {
                RefreshPhotoPuppetAfterSkinCompare(local, skins);
            }
            else
            {
                if (photoActive) ExitPhotoMode();
                RebuildRigBinding(local, skinRev, skinName);
            }
        }

        if (photoActive)
        {
            ActiveAuraColor = GetCharacterAuraColor(local);
            ApplyOrbitCamera();
            if (pendingCaptureKind != 0)
                ExecuteImmediateRenderCapture(gameCam, skins);
            return;
        }

        // Captura online instantanea agendada sem pausar nem travar o loop
        if (pendingCaptureKind == 3)
        {
            ExecuteImmediateRenderCapture(gameCam, skins);
        }

        UpdateLiveTrailHistories();
        RecordCurrentFrame(local);
        UpdateDodgeTrail(local);
    }

    // ---- Construcao do Mapa de Esqueleto/Malhas/VFX (Zero Copia de Malha!) ----

    void RebuildRigBinding(PlayerCharacter player, int skinRev, string skinName)
    {
        DestroyGhosts();
        DestroyActor(ref photoPuppet);
        skinnedParts.Clear();
        staticWeapons.Clear();
        swipeEffects.Clear();
        trailSources.Clear();
        nearbyParticleSystems.Clear();
        playerParticleSystems = new ParticleSystem[0];
        sourceBones = null;
        ringHead = 0;
        ringCount = 0;
        hasPrevPos = false;
        wasDodging = false;
        dodgeBurstsRemaining = 0;

        trackedPlayer = player;
        trackedSkinRevision = skinRev;
        trackedSkinName = skinName;

        if (!player) return;

        var boneSet = new List<Transform>(80);
        var boneIndexLookup = new Dictionary<Transform, int>(80);

        // Coleta ParticleSystems e TrailRenderers do proprio jogador (incluindo os desativados que ligam durante ataques/especiais)
        playerParticleSystems = player.GetComponentsInChildren<ParticleSystem>(true);
        TrailRenderer[] trs = player.GetComponentsInChildren<TrailRenderer>(true);
        for (int i = 0; i < trs.Length && trailSources.Count < MaxTrackedTrails; i++)
        {
            if (trs[i] != null)
                trailSources.Add(new TrackedTrailSource { Trail = trs[i], EmitterTf = trs[i].transform });
        }

        Renderer[] allRenderers = player.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < allRenderers.Length; i++)
        {
            Renderer r = allRenderers[i];
            if (!r) continue;
            if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
            if (r.GetComponentInParent<Canvas>() != null) continue;
            if (r.transform.name.StartsWith("LuzPhoto_", StringComparison.Ordinal) ||
                r.transform.name.StartsWith("LuzGhost_", StringComparison.Ordinal))
                continue;

            // Malhas temporarias de arco de golpe / muzzle flash / shadow lines (normalmente começam inativas e ligam durante o ataque!)
            if (!r.enabled || IsTransientCombatEffectMesh(r))
            {
                if (r is MeshRenderer && swipeEffects.Count < MaxSwipeClones && !IsHiddenOriginalBodyOrWeapon(r))
                {
                    MeshFilter mf = r.GetComponent<MeshFilter>();
                    if (mf != null && mf.sharedMesh != null)
                    {
                        swipeEffects.Add(new SwipeEffectMap
                        {
                            SourceTf = r.transform,
                            SourceRenderer = r,
                            SharedMesh = mf.sharedMesh,
                            SharedMaterials = r.sharedMaterials
                        });
                    }
                }
                if (!r.enabled) continue;
            }

            if (IsTransientCombatEffectMesh(r)) continue;

            var smr = r as SkinnedMeshRenderer;
            if (smr != null && smr.sharedMesh != null)
            {
                Transform[] bArr = smr.bones;
                if (bArr != null && bArr.Length > 0)
                {
                    for (int b = 0; b < bArr.Length; b++)
                        RegisterBoneChain(bArr[b], player.transform, boneSet, boneIndexLookup);
                    if (smr.rootBone != null)
                        RegisterBoneChain(smr.rootBone, player.transform, boneSet, boneIndexLookup);

                    var mapIndices = new int[bArr.Length];
                    for (int b = 0; b < bArr.Length; b++)
                    {
                        int idx;
                        mapIndices[b] = (bArr[b] != null && boneIndexLookup.TryGetValue(bArr[b], out idx)) ? idx : 0;
                    }
                    int rootIdx = 0;
                    if (smr.rootBone != null) boneIndexLookup.TryGetValue(smr.rootBone, out rootIdx);

                    skinnedParts.Add(new SkinnedPartRigMap
                    {
                        SourceSmr = smr,
                        SharedMesh = smr.sharedMesh,
                        SharedMaterials = smr.sharedMaterials,
                        BoneIndicesInRig = mapIndices,
                        RootBoneIdxInRig = rootIdx
                    });
                }
                else
                {
                    staticWeapons.Add(new StaticWeaponMap
                    {
                        SourceTf = smr.transform,
                        SourceRenderer = smr,
                        SharedMesh = smr.sharedMesh,
                        SharedMaterials = smr.sharedMaterials
                    });
                }
            }
            else if (r is MeshRenderer)
            {
                MeshFilter mf = r.GetComponent<MeshFilter>();
                if (mf != null && mf.sharedMesh != null)
                {
                    staticWeapons.Add(new StaticWeaponMap
                    {
                        SourceTf = r.transform,
                        SourceRenderer = r,
                        SharedMesh = mf.sharedMesh,
                        SharedMaterials = r.sharedMaterials
                    });
                }
            }
        }

        // Se a personagem nao tiver TrailRenderer nativo mas tiver arma, adiciona rastreador leve na ponta/origem da arma para capturar arcos rapidos
        if (trailSources.Count == 0 && staticWeapons.Count > 0)
        {
            for (int i = 0; i < staticWeapons.Count && trailSources.Count < 2; i++)
            {
                if (staticWeapons[i].SourceTf != null)
                    trailSources.Add(new TrackedTrailSource { Trail = null, EmitterTf = staticWeapons[i].SourceTf });
            }
        }

        boneSet.Sort((a, b) => GetDepth(a, player.transform).CompareTo(GetDepth(b, player.transform)));
        boneIndexLookup.Clear();
        for (int i = 0; i < boneSet.Count; i++)
            boneIndexLookup[boneSet[i]] = i;

        int partCursor = 0;
        for (int i = 0; i < allRenderers.Length; i++)
        {
            var smr = allRenderers[i] as SkinnedMeshRenderer;
            if (smr == null || !smr.enabled || IsTransientCombatEffectMesh(smr) || smr.sharedMesh == null || smr.bones == null || smr.bones.Length == 0) continue;
            if (smr.GetComponentInParent<Canvas>() != null) continue;
            if (partCursor >= skinnedParts.Count) break;

            SkinnedPartRigMap pm = skinnedParts[partCursor++];
            Transform[] bArr = smr.bones;
            for (int b = 0; b < bArr.Length; b++)
            {
                int idx;
                pm.BoneIndicesInRig[b] = (bArr[b] != null && boneIndexLookup.TryGetValue(bArr[b], out idx)) ? idx : 0;
            }
            int rIdx = 0;
            if (smr.rootBone != null) boneIndexLookup.TryGetValue(smr.rootBone, out rIdx);
            pm.RootBoneIdxInRig = rIdx;
        }

        sourceBones = boneSet.ToArray();
        EnsureRingBuffersAllocated(sourceBones.Length, staticWeapons.Count);
        nextNearbyVfxScanTime = 0f;
        LastStatus = "Buffer 5s pronto (" + sourceBones.Length + " ossos, " + skinnedParts.Count + " malha(s), " + staticWeapons.Count + " arma(s), VFX ativo).";
    }

    static bool IsTransientCombatEffectMesh(Renderer r)
    {
        string n = (r.name ?? "").ToLowerInvariant();
        return n.Contains("swipe") || n.Contains("slash") || n.Contains("muzzle") ||
               n.Contains("flash") || n.Contains("spark") || n.Contains("fx") ||
               n.Contains("effect") || n.Contains("shadowline") || n.Contains("blast") ||
               n.Contains("glow") || n.Contains("trail");
    }

    static bool IsHiddenOriginalBodyOrWeapon(Renderer r)
    {
        if (r is SkinnedMeshRenderer) return true;
        string n = (r.name ?? "").ToLowerInvariant();
        return n.Contains("crescentrose") || n.Contains("myrtenaster") || n.Contains("gambol") ||
               n.Contains("magnhild") || n.Contains("launcher") || n.Contains("stormflower") ||
               n.Contains("sword") || n.Contains("shield") || n.Contains("rifle") || n.Contains("spear");
    }

    static void RegisterBoneChain(Transform t, Transform stopRoot, List<Transform> list, Dictionary<Transform, int> map)
    {
        if (t == null || t == stopRoot) return;
        var stack = new Stack<Transform>();
        Transform cur = t;
        int guard = 0;
        while (cur != null && cur != stopRoot && guard++ < 64)
        {
            if (!map.ContainsKey(cur))
                stack.Push(cur);
            cur = cur.parent;
        }
        while (stack.Count > 0)
        {
            Transform node = stack.Pop();
            if (!map.ContainsKey(node))
            {
                map[node] = list.Count;
                list.Add(node);
            }
        }
    }

    static int GetDepth(Transform t, Transform root)
    {
        int d = 0;
        Transform cur = t;
        while (cur != null && cur != root && d < 64)
        {
            d++;
            cur = cur.parent;
        }
        return d;
    }

    void EnsureRingBuffersAllocated(int boneCount, int weaponCount)
    {
        bool needPose = boneCount > allocatedBoneSlots || weaponCount > allocatedWeaponSlots || ring[0].BoneLocalRot == null;
        if (!needPose && vfxBuffersAllocated)
            return;

        allocatedBoneSlots = Mathf.Max(allocatedBoneSlots, Mathf.Max(1, boneCount));
        allocatedWeaponSlots = Mathf.Max(allocatedWeaponSlots, Mathf.Max(1, weaponCount));

        for (int i = 0; i < RingCapacity; i++)
        {
            if (needPose)
            {
                ring[i].BoneLocalPos = new Vector3[allocatedBoneSlots];
                ring[i].BoneLocalRot = new Quaternion[allocatedBoneSlots];
                ring[i].WeaponPos = new Vector3[allocatedWeaponSlots];
                ring[i].WeaponRot = new Quaternion[allocatedWeaponSlots];
                ring[i].WeaponScale = new Vector3[allocatedWeaponSlots];
                ring[i].WeaponVisible = new bool[allocatedWeaponSlots];
            }
            if (!vfxBuffersAllocated)
            {
                ring[i].Particles = new VfxParticleSnap[MaxVfxParticlesPerFrame];
                ring[i].SwipePos = new Vector3[MaxSwipeClones];
                ring[i].SwipeRot = new Quaternion[MaxSwipeClones];
                ring[i].SwipeScale = new Vector3[MaxSwipeClones];
                ring[i].SwipeActive = new bool[MaxSwipeClones];
                ring[i].TrailPointCounts = new int[MaxTrackedTrails];
                ring[i].TrailPointsFlat = new Vector3[MaxTrackedTrails * TrailHistoryNodes];
                ring[i].TrailColors = new Color32[MaxTrackedTrails];
                ring[i].TrailWidths = new float[MaxTrackedTrails];
            }
        }
        vfxBuffersAllocated = true;
    }

    // ---- Rastreio Leve de Trilhas e Particulas (Zero GC) ----

    void UpdateLiveTrailHistories()
    {
        float now = Time.realtimeSinceStartup;
        for (int i = 0; i < trailSources.Count; i++)
        {
            TrackedTrailSource ts = trailSources[i];
            if (ts.EmitterTf == null)
            {
                ts.Count = 0;
                ts.HasLast = false;
                continue;
            }

            bool emitting;
            float maxAge;
            if (ts.Trail != null)
            {
                emitting = ts.Trail.enabled && ts.Trail.gameObject.activeInHierarchy && ts.Trail.time > 0.01f;
                maxAge = Mathf.Clamp(ts.Trail.time, 0.05f, 0.55f);
            }
            else
            {
                // Trilha cinematica leve da arma: grava apenas quando a ponta da arma se move rapido (golpe/corte!)
                Vector3 cur = ts.EmitterTf.position;
                float speed = (ts.HasLast && Time.deltaTime > 1e-4f) ? (cur - ts.LastPos).magnitude / Time.deltaTime : 0f;
                ts.LastPos = cur;
                ts.HasLast = true;
                emitting = speed > 8.5f && ts.EmitterTf.gameObject.activeInHierarchy;
                maxAge = 0.18f;
            }

            if (emitting)
            {
                Vector3 p = ts.EmitterTf.position;
                bool shouldPush = ts.Count == 0;
                if (!shouldPush)
                {
                    int prevIdx = (ts.Head - 1 + TrailHistoryNodes) % TrailHistoryNodes;
                    if ((p - ts.NodePos[prevIdx]).sqrMagnitude > 0.0016f) // >= 4 cm
                        shouldPush = true;
                }
                if (shouldPush)
                {
                    ts.NodePos[ts.Head] = p;
                    ts.NodeTime[ts.Head] = now;
                    ts.Head = (ts.Head + 1) % TrailHistoryNodes;
                    if (ts.Count < TrailHistoryNodes) ts.Count++;
                }
            }

            // Expira nos antigos
            while (ts.Count > 0)
            {
                int oldest = (ts.Head - ts.Count + TrailHistoryNodes) % TrailHistoryNodes;
                if (now - ts.NodeTime[oldest] > maxAge)
                    ts.Count--;
                else
                    break;
            }
        }
    }

    void RefreshNearbyWorldParticleSystems(Vector3 playerPos)
    {
        float now = Time.realtimeSinceStartup;
        if (now < nextNearbyVfxScanTime) return;
        nextNearbyVfxScanTime = now + 0.45f;

        nearbyParticleSystems.Clear();
        ParticleSystem[] allPs = UnityEngine.Object.FindObjectsOfType<ParticleSystem>();
        for (int i = 0; i < allPs.Length; i++)
        {
            ParticleSystem ps = allPs[i];
            if (!ps || !ps.gameObject.activeInHierarchy) continue;
            if (trackedPlayer != null && ps.transform.IsChildOf(trackedPlayer.transform)) continue;
            if (ps.gameObject.name.StartsWith("LuzPhoto_", StringComparison.Ordinal)) continue;
            if ((ps.transform.position - playerPos).sqrMagnitude <= NearbyVfxRadiusSqr)
            {
                nearbyParticleSystems.Add(ps);
                if (nearbyParticleSystems.Count >= 24) break;
            }
        }
    }

    // ---- Gravacao do Buffer Circular de 5s (Pose + Armas + VFX) ----

    void RecordCurrentFrame(PlayerCharacter player)
    {
        if (sourceBones == null || (skinnedParts.Count == 0 && staticWeapons.Count == 0))
            return;

        float now = Time.realtimeSinceStartup;
        if (ringCount > 0 && now - lastRecordTime < (1f / 65f))
            return;
        lastRecordTime = now;

        Vector3 playerPos = player.transform.position;
        RefreshNearbyWorldParticleSystems(playerPos);

        int slot = ringHead;
        ring[slot].Timestamp = now;
        ring[slot].PlayerPos = playerPos;
        ring[slot].PlayerRot = player.transform.rotation;
        ring[slot].PlayerScale = player.transform.lossyScale;

        int bLen = sourceBones.Length;
        for (int i = 0; i < bLen; i++)
        {
            Transform b = sourceBones[i];
            if (b != null)
            {
                ring[slot].BoneLocalPos[i] = b.localPosition;
                ring[slot].BoneLocalRot[i] = b.localRotation;
            }
            else
            {
                ring[slot].BoneLocalPos[i] = Vector3.zero;
                ring[slot].BoneLocalRot[i] = Quaternion.identity;
            }
        }

        int wLen = staticWeapons.Count;
        for (int i = 0; i < wLen; i++)
        {
            StaticWeaponMap wm = staticWeapons[i];
            if (wm.SourceTf != null)
            {
                ring[slot].WeaponPos[i] = wm.SourceTf.position;
                ring[slot].WeaponRot[i] = wm.SourceTf.rotation;
                ring[slot].WeaponScale[i] = wm.SourceTf.lossyScale;
                ring[slot].WeaponVisible[i] = wm.SourceRenderer != null && wm.SourceRenderer.enabled && wm.SourceTf.gameObject.activeInHierarchy;
            }
            else
            {
                ring[slot].WeaponVisible[i] = false;
            }
        }

        // 1) Snapshot de Swipes / MuzzleFlashes / Arcos de Golpe do jogador
        int swCount = Mathf.Min(swipeEffects.Count, MaxSwipeClones);
        ring[slot].SwipeCount = swCount;
        for (int i = 0; i < swCount; i++)
        {
            SwipeEffectMap sm = swipeEffects[i];
            bool act = sm.SourceTf != null && sm.SourceRenderer != null && sm.SourceRenderer.enabled && sm.SourceTf.gameObject.activeInHierarchy;
            ring[slot].SwipeActive[i] = act;
            if (act)
            {
                ring[slot].SwipePos[i] = sm.SourceTf.position;
                ring[slot].SwipeRot[i] = sm.SourceTf.rotation;
                ring[slot].SwipeScale[i] = sm.SourceTf.lossyScale;
            }
        }

        // 2) Snapshot de Particulas Ativas (do jogador primeiro, depois mundo ate <= 8m, limite 96 particulas zero GC)
        int pWritten = 0;
        VfxParticleSnap[] pDst = ring[slot].Particles;
        if (playerParticleSystems != null)
        {
            for (int i = 0; i < playerParticleSystems.Length && pWritten < MaxVfxParticlesPerFrame; i++)
                pWritten = CaptureParticlesFromSystem(playerParticleSystems[i], playerPos, pDst, pWritten);
        }
        for (int i = 0; i < nearbyParticleSystems.Count && pWritten < MaxVfxParticlesPerFrame; i++)
            pWritten = CaptureParticlesFromSystem(nearbyParticleSystems[i], playerPos, pDst, pWritten);
        ring[slot].ParticleCount = pWritten;

        // 3) Snapshot de Trilhas (TrailRenderer ou trilha rapida da arma)
        Color32 auraCol32 = GetCharacterAuraColor(player);
        int trCount = Mathf.Min(trailSources.Count, MaxTrackedTrails);
        ring[slot].TrailCount = trCount;
        for (int i = 0; i < trCount; i++)
        {
            TrackedTrailSource ts = trailSources[i];
            int cnt = ts.Count;
            ring[slot].TrailPointCounts[i] = cnt;
            if (cnt >= 2)
            {
                int baseOffset = i * TrailHistoryNodes;
                int oldest = (ts.Head - cnt + TrailHistoryNodes) % TrailHistoryNodes;
                for (int k = 0; k < cnt; k++)
                {
                    int nIdx = (oldest + k) % TrailHistoryNodes;
                    ring[slot].TrailPointsFlat[baseOffset + k] = ts.NodePos[nIdx];
                }
                Color32 tc = auraCol32;
                float tw = 0.14f;
                if (ts.Trail != null)
                {
                    tw = Mathf.Clamp(ts.Trail.startWidth, 0.03f, 0.65f);
                    Material tm = ts.Trail.sharedMaterial;
                    if (tm != null)
                    {
                        if (tm.HasProperty("_TintColor")) tc = tm.GetColor("_TintColor");
                        else if (tm.HasProperty("_Color")) tc = tm.GetColor("_Color");
                    }
                }
                ring[slot].TrailColors[i] = tc;
                ring[slot].TrailWidths[i] = tw;
            }
        }

        ringHead = (ringHead + 1) % RingCapacity;
        if (ringCount < RingCapacity) ringCount++;

        while (ringCount > 2)
        {
            int oldestSlot = GetRingSlotFromChrono(0);
            if (now - ring[oldestSlot].Timestamp > BufferDurationSeconds + 0.05f)
                ringCount--;
            else
                break;
        }
    }

    int CaptureParticlesFromSystem(ParticleSystem ps, Vector3 playerPos, VfxParticleSnap[] dst, int dstCount)
    {
        if (!ps || dstCount >= MaxVfxParticlesPerFrame) return dstCount;
        if (!ps.gameObject.activeInHierarchy) return dstCount;
        int alive = ps.particleCount;
        if (alive <= 0) return dstCount;

        int read = ps.GetParticles(psScratchRead);
        if (read <= 0) return dstCount;

        bool worldSpace = ps.simulationSpace == ParticleSystemSimulationSpace.World;
        Transform psTf = ps.transform;
        int step = read > 32 ? Mathf.Max(1, read / 24) : 1; // Amostragem uniforme se um unico sistema tiver centenas de particulas

        for (int i = 0; i < read && dstCount < MaxVfxParticlesPerFrame; i += step)
        {
            ParticleSystem.Particle p = psScratchRead[i];
            Vector3 wPos = worldSpace ? p.position : psTf.TransformPoint(p.position);
            if ((wPos - playerPos).sqrMagnitude > NearbyVfxRadiusSqr)
                continue;

            Color32 col = p.GetCurrentColor(ps);
            if (col.a < 8) continue;
            float sz = p.GetCurrentSize(ps);
            if (sz <= 0.005f) continue;

            dst[dstCount++] = new VfxParticleSnap
            {
                Position = wPos,
                Color = col,
                Size = Mathf.Clamp(sz, 0.02f, 2.8f),
                Rotation = p.rotation
            };
        }
        return dstCount;
    }

    int GetRingSlotFromChrono(int chronoIdx)
    {
        int clamped = Mathf.Clamp(chronoIdx, 0, Mathf.Max(0, ringCount - 1));
        int oldest = (ringHead - ringCount + RingCapacity) % RingCapacity;
        return (oldest + clamped) % RingCapacity;
    }

    // ---- Criacao e Aplicacao de Copia Visual Isolada + Efeitos VFX ----

    void EnsureVfxMaterials()
    {
        if (softGlowTex == null)
        {
            const int S = 32;
            softGlowTex = new Texture2D(S, S, TextureFormat.ARGB32, false);
            softGlowTex.wrapMode = TextureWrapMode.Clamp;
            softGlowTex.filterMode = FilterMode.Bilinear;
            float c = (S - 1) * 0.5f;
            for (int y = 0; y < S; y++)
            {
                for (int x = 0; x < S; x++)
                {
                    float dx = (x - c) / c;
                    float dy = (y - c) / c;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(1f - r);
                    a = a * a * (3f - 2f * a);
                    softGlowTex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            }
            softGlowTex.Apply();
            softGlowTex.hideFlags = HideFlags.HideAndDontSave;
        }

        Shader addSh = Shader.Find("Particles/Additive");
        if (addSh == null) addSh = Shader.Find("Legacy Shaders/Particles/Additive");
        if (addSh == null) addSh = Shader.Find("Sprites/Default");

        if (vfxParticleMat == null && addSh != null)
        {
            vfxParticleMat = new Material(addSh);
            if (vfxParticleMat.HasProperty("_MainTex")) vfxParticleMat.mainTexture = softGlowTex;
            if (vfxParticleMat.HasProperty("_TintColor")) vfxParticleMat.SetColor("_TintColor", new Color(0.65f, 0.65f, 0.65f, 0.9f));
            vfxParticleMat.hideFlags = HideFlags.HideAndDontSave;
        }

        if (vfxTrailMat == null && addSh != null)
        {
            vfxTrailMat = new Material(addSh);
            if (vfxTrailMat.HasProperty("_MainTex")) vfxTrailMat.mainTexture = softGlowTex;
            if (vfxTrailMat.HasProperty("_TintColor")) vfxTrailMat.SetColor("_TintColor", new Color(0.8f, 0.8f, 0.8f, 0.85f));
            vfxTrailMat.hideFlags = HideFlags.HideAndDontSave;
        }
    }

    VisualCloneActor CreateVisualCloneActor(string actorName, Material overrideMaterial, bool includeWeapons, bool includeVfxReplay)
    {
        if (!trackedPlayer || sourceBones == null) return null;

        var root = new GameObject(actorName);
        root.transform.position = trackedPlayer.transform.position;
        root.transform.rotation = trackedPlayer.transform.rotation;
        root.transform.localScale = trackedPlayer.transform.lossyScale;

        int bLen = sourceBones.Length;
        var cloneBones = new Transform[bLen];
        var srcToClone = new Dictionary<Transform, Transform>(bLen);

        for (int i = 0; i < bLen; i++)
        {
            Transform src = sourceBones[i];
            var bgo = new GameObject(src != null ? src.name : ("Bone_" + i));
            Transform parentClone = root.transform;
            if (src != null && src.parent != null && src.parent != trackedPlayer.transform)
            {
                Transform mappedParent;
                if (srcToClone.TryGetValue(src.parent, out mappedParent))
                    parentClone = mappedParent;
            }
            bgo.transform.SetParent(parentClone, false);
            if (src != null)
            {
                bgo.transform.localPosition = src.localPosition;
                bgo.transform.localRotation = src.localRotation;
                bgo.transform.localScale = src.localScale;
                srcToClone[src] = bgo.transform;
            }
            cloneBones[i] = bgo.transform;
        }

        var cloneSmrs = new SkinnedMeshRenderer[skinnedParts.Count];
        for (int i = 0; i < skinnedParts.Count; i++)
        {
            SkinnedPartRigMap pm = skinnedParts[i];
            var pgo = new GameObject("ClonePart_" + i);
            pgo.transform.SetParent(root.transform, false);

            var smr = pgo.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = pm.SharedMesh;
            var mappedBones = new Transform[pm.BoneIndicesInRig.Length];
            for (int b = 0; b < mappedBones.Length; b++)
                mappedBones[b] = cloneBones[Mathf.Clamp(pm.BoneIndicesInRig[b], 0, bLen - 1)];
            smr.bones = mappedBones;
            if (bLen > 0)
                smr.rootBone = cloneBones[Mathf.Clamp(pm.RootBoneIdxInRig, 0, bLen - 1)];

            if (overrideMaterial != null)
            {
                int mCount = Mathf.Max(1, pm.SharedMaterials != null ? pm.SharedMaterials.Length : 1);
                var mats = new Material[mCount];
                for (int m = 0; m < mCount; m++) mats[m] = overrideMaterial;
                smr.sharedMaterials = mats;
                smr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                smr.receiveShadows = false;
            }
            else
            {
                // Atualiza materiais vivos do SkinnedMeshRenderer para evitar material destruido (rosa magenta) apos crossfade
                Material[] liveMats = (pm.SourceSmr != null && pm.SourceSmr.sharedMaterials != null && pm.SourceSmr.sharedMaterials.Length > 0)
                    ? pm.SourceSmr.sharedMaterials
                    : pm.SharedMaterials;
                smr.sharedMaterials = liveMats;
            }
            smr.updateWhenOffscreen = true;
            cloneSmrs[i] = smr;
        }

        Transform[] cloneWeps = null;
        MeshRenderer[] cloneWepMrs = null;
        if (includeWeapons && staticWeapons.Count > 0)
        {
            cloneWeps = new Transform[staticWeapons.Count];
            cloneWepMrs = new MeshRenderer[staticWeapons.Count];
            for (int i = 0; i < staticWeapons.Count; i++)
            {
                StaticWeaponMap wm = staticWeapons[i];
                var wgo = new GameObject("CloneWeapon_" + i);
                wgo.transform.SetParent(root.transform, true);
                MeshFilter mf = wgo.AddComponent<MeshFilter>();
                mf.sharedMesh = wm.SharedMesh;
                MeshRenderer mr = wgo.AddComponent<MeshRenderer>();
                if (overrideMaterial != null)
                {
                    int mCount = Mathf.Max(1, wm.SharedMaterials != null ? wm.SharedMaterials.Length : 1);
                    var mats = new Material[mCount];
                    for (int m = 0; m < mCount; m++) mats[m] = overrideMaterial;
                    mr.sharedMaterials = mats;
                    mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    mr.receiveShadows = false;
                }
                else
                {
                    Material[] liveWMats = (wm.SourceRenderer != null && wm.SourceRenderer.sharedMaterials != null && wm.SourceRenderer.sharedMaterials.Length > 0)
                        ? wm.SourceRenderer.sharedMaterials
                        : wm.SharedMaterials;
                    mr.sharedMaterials = liveWMats;
                }
                cloneWeps[i] = wgo.transform;
                cloneWepMrs[i] = mr;
            }
        }

        ParticleSystem replayPs = null;
        ParticleSystemRenderer replayPsRenderer = null;
        Transform[] cloneSwipes = null;
        MeshRenderer[] cloneSwipeMrs = null;
        LineRenderer[] cloneTrails = null;

        if (includeVfxReplay)
        {
            EnsureVfxMaterials();

            // 1) ParticleSystem dedicado usando SetParticles em World Space
            var vfxGo = new GameObject("LuzPhoto_VFXParticles");
            vfxGo.transform.SetParent(root.transform, false);
            replayPs = vfxGo.AddComponent<ParticleSystem>();
            replayPs.playOnAwake = false;
            var em = replayPs.emission;
            em.enabled = false;
            replayPs.simulationSpace = ParticleSystemSimulationSpace.World;
            replayPs.maxParticles = MaxVfxParticlesPerFrame;
            replayPs.Pause();
            replayPsRenderer = vfxGo.GetComponent<ParticleSystemRenderer>();
            if (replayPsRenderer != null && vfxParticleMat != null)
            {
                replayPsRenderer.sharedMaterial = vfxParticleMat;
                replayPsRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                replayPsRenderer.receiveShadows = false;
            }

            // 2) Clones visuais dos arcos de golpe (SwipeEffects / MuzzleFlash)
            if (swipeEffects.Count > 0)
            {
                int swLen = Mathf.Min(swipeEffects.Count, MaxSwipeClones);
                cloneSwipes = new Transform[swLen];
                cloneSwipeMrs = new MeshRenderer[swLen];
                for (int i = 0; i < swLen; i++)
                {
                    SwipeEffectMap sm = swipeEffects[i];
                    var sgo = new GameObject("LuzPhoto_Swipe_" + i);
                    sgo.transform.SetParent(root.transform, true);
                    MeshFilter mf = sgo.AddComponent<MeshFilter>();
                    mf.sharedMesh = sm.SharedMesh;
                    MeshRenderer mr = sgo.AddComponent<MeshRenderer>();
                    mr.sharedMaterials = sm.SharedMaterials;
                    mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    mr.receiveShadows = false;
                    mr.enabled = false;
                    cloneSwipes[i] = sgo.transform;
                    cloneSwipeMrs[i] = mr;
                }
            }

            // 3) LineRenderers aditivos para trilhas gravadas
            cloneTrails = new LineRenderer[MaxTrackedTrails];
            for (int i = 0; i < MaxTrackedTrails; i++)
            {
                var tgo = new GameObject("LuzPhoto_Trail_" + i);
                tgo.transform.SetParent(root.transform, false);
                LineRenderer lr = tgo.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                if (vfxTrailMat != null) lr.sharedMaterial = vfxTrailMat;
                lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                lr.receiveShadows = false;
                lr.enabled = false;
                cloneTrails[i] = lr;
            }
        }

        return new VisualCloneActor
        {
            Root = root,
            CloneBones = cloneBones,
            CloneSmrs = cloneSmrs,
            CloneWeapons = cloneWeps,
            CloneWeaponRenderers = cloneWepMrs,
            ReplayPs = replayPs,
            ReplayPsRenderer = replayPsRenderer,
            CloneSwipes = cloneSwipes,
            CloneSwipeRenderers = cloneSwipeMrs,
            CloneTrails = cloneTrails
        };
    }

    void ApplyPoseToActor(VisualCloneActor actor, int ringSlot)
    {
        if (actor == null || actor.Root == null) return;
        PoseFrame f = ring[ringSlot];

        actor.Root.transform.position = f.PlayerPos;
        actor.Root.transform.rotation = f.PlayerRot;
        actor.Root.transform.localScale = f.PlayerScale;

        int bLen = Mathf.Min(actor.CloneBones.Length, sourceBones != null ? sourceBones.Length : 0);
        for (int i = 0; i < bLen; i++)
        {
            Transform cb = actor.CloneBones[i];
            if (cb == null) continue;
            cb.localPosition = f.BoneLocalPos[i];
            cb.localRotation = f.BoneLocalRot[i];
        }

        Vector3 parentLossy = actor.Root.transform.lossyScale;

        if (actor.CloneWeapons != null)
        {
            int wLen = Mathf.Min(actor.CloneWeapons.Length, staticWeapons.Count);
            for (int i = 0; i < wLen; i++)
            {
                Transform wt = actor.CloneWeapons[i];
                MeshRenderer wr = actor.CloneWeaponRenderers[i];
                if (wt == null || wr == null) continue;
                wr.enabled = f.WeaponVisible[i];
                if (f.WeaponVisible[i])
                {
                    wt.position = f.WeaponPos[i];
                    wt.rotation = f.WeaponRot[i];
                    wt.localScale = SafeInverseScale(f.WeaponScale[i], parentLossy);
                }
            }
        }

        // Aplica VFX gravados daquele quadro exato (particulas + swipes + trilhas de arma)
        ApplyVfxSnapshotToActor(actor, ref f, parentLossy);
    }

    void ApplyVfxSnapshotToActor(VisualCloneActor actor, ref PoseFrame f, Vector3 parentLossy)
    {
        bool showVfx = ReplayEffectsInPhoto;

        // 1) Particulas
        if (actor.ReplayPs != null)
        {
            int pCount = (showVfx && f.Particles != null) ? Mathf.Clamp(f.Particles != null ? f.ParticleCount : 0, 0, MaxVfxParticlesPerFrame) : 0;
            if (pCount > 0)
            {
                for (int i = 0; i < pCount; i++)
                {
                    VfxParticleSnap s = f.Particles[i];
                    var p = new ParticleSystem.Particle();
                    p.position = s.Position;
                    p.startColor = s.Color;
                    p.startSize = s.Size;
                    p.rotation = s.Rotation;
                    p.startLifetime = 10f;
                    p.lifetime = 10f;
                    psReplayWrite[i] = p;
                }
                actor.ReplayPs.SetParticles(psReplayWrite, pCount);
                if (actor.ReplayPsRenderer != null) actor.ReplayPsRenderer.enabled = true;
            }
            else
            {
                actor.ReplayPs.Clear();
                if (actor.ReplayPsRenderer != null) actor.ReplayPsRenderer.enabled = false;
            }
        }

        // 2) Swipes / Arcos de ataque
        if (actor.CloneSwipes != null)
        {
            int swLen = actor.CloneSwipes.Length;
            for (int i = 0; i < swLen; i++)
            {
                MeshRenderer mr = actor.CloneSwipeRenderers[i];
                Transform st = actor.CloneSwipes[i];
                if (mr == null || st == null) continue;
                bool vis = showVfx && i < f.SwipeCount && f.SwipeActive != null && f.SwipeActive[i];
                mr.enabled = vis;
                if (vis)
                {
                    st.position = f.SwipePos[i];
                    st.rotation = f.SwipeRot[i];
                    st.localScale = SafeInverseScale(f.SwipeScale[i], parentLossy);
                }
            }
        }

        // 3) Trilhas de arma / ataque
        if (actor.CloneTrails != null)
        {
            for (int i = 0; i < actor.CloneTrails.Length; i++)
            {
                LineRenderer lr = actor.CloneTrails[i];
                if (lr == null) continue;
                int ptCount = (showVfx && i < f.TrailCount && f.TrailPointCounts != null) ? f.TrailPointCounts[i] : 0;
                if (ptCount >= 2 && f.TrailPointsFlat != null)
                {
                    lr.enabled = true;
                    lr.SetVertexCount(ptCount);
                    int baseOffset = i * TrailHistoryNodes;
                    for (int k = 0; k < ptCount; k++)
                        lineScratchPts[k] = f.TrailPointsFlat[baseOffset + k];
                    lr.SetPositions(lineScratchPts);

                    Color endCol = f.TrailColors[i];
                    Color startCol = new Color(endCol.r, endCol.g, endCol.b, 0.0f);
                    endCol.a = Mathf.Min(0.92f, endCol.a > 0.05f ? endCol.a : 0.85f);
                    lr.SetColors(startCol, endCol);

                    float w = f.TrailWidths[i] > 0.01f ? f.TrailWidths[i] : 0.14f;
                    lr.SetWidth(w * 0.2f, w);
                }
                else
                {
                    lr.enabled = false;
                }
            }
        }
    }

    static Vector3 SafeInverseScale(Vector3 worldScale, Vector3 parentLossy)
    {
        return new Vector3(
            Mathf.Abs(parentLossy.x) > 1e-4f ? worldScale.x / parentLossy.x : 1f,
            Mathf.Abs(parentLossy.y) > 1e-4f ? worldScale.y / parentLossy.y : 1f,
            Mathf.Abs(parentLossy.z) > 1e-4f ? worldScale.z / parentLossy.z : 1f);
    }

    static void DestroyActor(ref VisualCloneActor actor)
    {
        if (actor != null && actor.Root != null)
            UnityEngine.Object.Destroy(actor.Root);
        actor = null;
    }

    // ---- Modo Foto / Provador 360 (Partida Solo) ----

    bool EnterPhotoMode(PlayerCharacter local, Camera gameCam, SkinManager skins, bool startFittingRoom)
    {
        if (!local || local.IsDead || !gameCam)
        {
            ShowToast("Entre em uma partida viva para abrir o Modo Foto.");
            return false;
        }
        if (!IsSoloMatch())
        {
            TriggerOnlineInstantPhoto(local, gameCam);
            return false;
        }

        if (local != trackedPlayer || sourceBones == null || ringCount == 0)
        {
            RebuildRigBinding(local, skins != null ? skins.AppliedRevision : 0, skins != null ? skins.AppliedSkin : null);
            UpdateLiveTrailHistories();
            RecordCurrentFrame(local);
        }
        if (ringCount == 0)
        {
            ShowToast("Sem quadros gravados ainda.");
            return false;
        }

        HideActiveGhosts();

        photoPuppet = CreateVisualCloneActor("LuzPhoto_Puppet", overrideMaterial: null, includeWeapons: true, includeVfxReplay: true);
        if (photoPuppet == null)
        {
            ShowToast("Falha ao criar cópia visual do personagem.");
            return false;
        }

        HideLivePlayerAndVfxRenderers(local);

        savedTimeScale = Time.timeScale > 0f ? Time.timeScale : 1f;
        Time.timeScale = 0f;

        Behaviour ps = local.GetComponent("PlayerScript") as Behaviour;
        if (ps != null && ps.enabled)
        {
            disabledPlayerScript = ps;
            ps.enabled = false;
        }

        savedCursorVisible = Cursor.visible;
        savedCursorLock = Cursor.lockState;
        Cursor.visible = true;
        Cursor.lockState = CursorLockMode.None;

        EventSystem es = EventSystem.current;
        if (es != null && es.enabled)
        {
            disabledEventSystem = es;
            es.enabled = false;
        }

        activeCamera = gameCam;
        savedCamPos = gameCam.transform.position;
        savedCamRot = gameCam.transform.rotation;
        savedCamFov = gameCam.fieldOfView;

        var gm = gvkModAPI.GameManager;
        savedRwbyCamera = gm != null ? gm.PlayerCamera : null;
        if (savedRwbyCamera != null)
        {
            savedRwbyCamEnabled = savedRwbyCamera.enabled;
            savedRwbyCamera.enabled = false;
        }

        selectedChronoIndex = ringCount - 1;
        scrubNormalized = 1f;
        ApplyPoseToActor(photoPuppet, GetRingSlotFromChrono(selectedChronoIndex));

        orbitFocusOffset = new Vector3(0f, 1.02f, 0f);
        Vector3 focus = photoPuppet.Root.transform.position + orbitFocusOffset;
        Vector3 toCam = savedCamPos - focus;
        orbitDist = startFittingRoom ? 2.65f : Mathf.Clamp(toCam.magnitude, 0.85f, 10f);
        if (toCam.sqrMagnitude > 1e-4f)
        {
            orbitYaw = Mathf.Atan2(toCam.x, toCam.z) * Mathf.Rad2Deg;
            orbitPitch = startFittingRoom ? 10f : Mathf.Asin(Mathf.Clamp(toCam.y / orbitDist, -0.95f, 0.95f)) * Mathf.Rad2Deg;
        }
        orbitFov = startFittingRoom ? 44f : Mathf.Clamp(savedCamFov, 22f, 85f);

        fittingRoomMode = startFittingRoom;
        autoRotate360 = startFittingRoom;
        autoRotatePausedByDrag = false;
        pendingSkinCompareRefresh = false;
        ActivePhotoFilter = 0;
        ActiveAuraColor = GetCharacterAuraColor(local);

        hideHud = true;
        SetGameCanvasesHidden(true);
        confirmOverwriteCover = false;
        pendingCaptureKind = 0;
        photoActive = true;
        ApplyOrbitCamera();

        LastStatus = startFittingRoom
            ? "Provador 360° ativo (girando ao redor do personagem)."
            : "Modo Foto ativo (" + ringCount + " quadros / " + GetRecordedSpanSeconds().ToString("F1", CultureInfo.InvariantCulture) + "s com VFX).";
        return true;
    }

    void HideLivePlayerAndVfxRenderers(PlayerCharacter local)
    {
        hiddenLivePlayerRenderers.Clear();
        hiddenLiveVfxRenderers.Clear();
        if (!local) return;

        Renderer[] liveR = local.GetComponentsInChildren<Renderer>(false);
        for (int i = 0; i < liveR.Length; i++)
        {
            Renderer r = liveR[i];
            if (!r || !r.enabled) continue;
            if (photoPuppet != null && photoPuppet.Root != null && r.transform.IsChildOf(photoPuppet.Root.transform)) continue;
            r.enabled = false;
            hiddenLivePlayerRenderers.Add(r);
        }
        for (int i = 0; i < nearbyParticleSystems.Count; i++)
        {
            ParticleSystem nps = nearbyParticleSystems[i];
            if (!nps) continue;
            var psr = nps.GetComponent<Renderer>();
            if (psr != null && psr.enabled)
            {
                psr.enabled = false;
                hiddenLiveVfxRenderers.Add(psr);
            }
        }
    }

    void TriggerLiveSkinCompare(SkinManager skins)
    {
        if (!trackedPlayer) return;

        // Restaura temporariamente a visibilidade do jogador vivo para o SkinManager capturar os renderers habilitados reais
        for (int i = 0; i < hiddenLivePlayerRenderers.Count; i++)
        {
            if (hiddenLivePlayerRenderers[i] != null)
                hiddenLivePlayerRenderers[i].enabled = true;
        }
        hiddenLivePlayerRenderers.Clear();
        for (int i = 0; i < hiddenLiveVfxRenderers.Count; i++)
        {
            if (hiddenLiveVfxRenderers[i] != null)
                hiddenLiveVfxRenderers[i].enabled = true;
        }
        hiddenLiveVfxRenderers.Clear();

        pendingSkinCompareRefresh = true;

        if (OnToggleSkinCompare != null)
        {
            OnToggleSkinCompare();
        }
        else if (skins != null)
        {
            if (skins.IsApplied) skins.Restore();
            else skins.ForceReload();
        }

        if (skins != null) skins.Tick();
        RefreshPhotoPuppetAfterSkinCompare(trackedPlayer, skins);
    }

    void RefreshPhotoPuppetAfterSkinCompare(PlayerCharacter local, SkinManager skins)
    {
        pendingSkinCompareRefresh = false;
        if (!local) return;

        DestroyActor(ref photoPuppet);
        int rev = skins != null ? skins.AppliedRevision : 0;
        string sName = skins != null ? skins.AppliedSkin : null;

        RebuildRigBinding(local, rev, sName);
        lastRecordTime = -999f;
        UpdateLiveTrailHistories();
        RecordCurrentFrame(local);

        photoPuppet = CreateVisualCloneActor("LuzPhoto_Puppet", overrideMaterial: null, includeWeapons: true, includeVfxReplay: true);
        if (photoPuppet != null && ringCount > 0)
        {
            selectedChronoIndex = ringCount - 1;
            scrubNormalized = 1f;
            ApplyPoseToActor(photoPuppet, GetRingSlotFromChrono(selectedChronoIndex));
        }
        HideLivePlayerAndVfxRenderers(local);
        ShowToast(skins != null && skins.IsApplied ? ("Visual: Skin '" + skins.AppliedSkin + "'") : "Visual: Original do Jogo");
    }

    public void CyclePhotoFilter()
    {
        ActivePhotoFilter = (ActivePhotoFilter + 1) % PhotoFilterNames.Length;
        ShowToast("Filtro de câmera: " + PhotoFilterNames[ActivePhotoFilter]);
    }

    public void ExitPhotoMode(string restoreNotice = null)
    {
        ActivePhotoFilter = 0;
        fittingRoomMode = false;
        autoRotate360 = false;
        autoRotatePausedByDrag = false;
        pendingSkinCompareRefresh = false;

        if (!photoActive) return;
        photoActive = false;
        confirmOverwriteCover = false;
        pendingCaptureKind = 0;

        SetGameCanvasesHidden(false);

        for (int i = 0; i < hiddenLivePlayerRenderers.Count; i++)
        {
            if (hiddenLivePlayerRenderers[i] != null)
                hiddenLivePlayerRenderers[i].enabled = true;
        }
        hiddenLivePlayerRenderers.Clear();

        for (int i = 0; i < hiddenLiveVfxRenderers.Count; i++)
        {
            if (hiddenLiveVfxRenderers[i] != null)
                hiddenLiveVfxRenderers[i].enabled = true;
        }
        hiddenLiveVfxRenderers.Clear();

        DestroyActor(ref photoPuppet);

        if (activeCamera != null)
        {
            activeCamera.transform.position = savedCamPos;
            activeCamera.transform.rotation = savedCamRot;
            activeCamera.fieldOfView = savedCamFov;
        }
        if (savedRwbyCamera != null)
        {
            savedRwbyCamera.enabled = savedRwbyCamEnabled;
            savedRwbyCamera = null;
        }
        activeCamera = null;

        if (disabledPlayerScript != null)
        {
            disabledPlayerScript.enabled = true;
            disabledPlayerScript = null;
        }
        if (disabledEventSystem != null)
        {
            disabledEventSystem.enabled = true;
            disabledEventSystem = null;
        }

        Time.timeScale = savedTimeScale > 0f ? savedTimeScale : 1f;
        Cursor.visible = savedCursorVisible;
        Cursor.lockState = savedCursorLock;

        if (!string.IsNullOrEmpty(restoreNotice))
        {
            LastStatus = restoreNotice;
            ShowToast(restoreNotice);
        }
    }

    void SetGameCanvasesHidden(bool hide)
    {
        if (hide)
        {
            hiddenCanvases.Clear();
            Canvas[] all = UnityEngine.Object.FindObjectsOfType<Canvas>();
            for (int i = 0; i < all.Length; i++)
            {
                Canvas c = all[i];
                if (c != null && c.enabled)
                {
                    c.enabled = false;
                    hiddenCanvases.Add(c);
                }
            }
        }
        else
        {
            for (int i = 0; i < hiddenCanvases.Count; i++)
            {
                if (hiddenCanvases[i] != null)
                    hiddenCanvases[i].enabled = true;
            }
            hiddenCanvases.Clear();
        }
    }

    void UpdatePhotoModeControls(SkinManager skins)
    {
        float dt = Mathf.Min(0.05f, Time.unscaledDeltaTime > 0f ? Time.unscaledDeltaTime : 0.016f);

        InputDevice pad = InputManager.ActiveDevice;
        bool padToggleHud = pad != null && pad.Action4.WasPressed;
        if (Input.GetKeyDown(KeyCode.H) || padToggleHud)
        {
            hideHud = !hideHud;
            SetGameCanvasesHidden(hideHud);
        }

        if (Input.GetKeyDown(KeyCode.V))
        {
            ReplayEffectsInPhoto = !ReplayEffectsInPhoto;
            SetTimelineIndex(selectedChronoIndex);
        }

        if (Input.GetKeyDown(KeyCode.F))
        {
            CyclePhotoFilter();
        }

        if (Input.GetKeyDown(KeyCode.G))
        {
            autoRotate360 = !autoRotate360;
            autoRotatePausedByDrag = false;
        }

        int frameStep = 0;
        if (Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.LeftBracket) ||
            (pad != null && (pad.DPadLeft.WasPressed || pad.LeftBumper.WasPressed)))
            frameStep = -1;
        else if (Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.RightBracket) ||
                 (pad != null && (pad.DPadRight.WasPressed || pad.RightBumper.WasPressed)))
            frameStep = +1;

        if (frameStep != 0 && ringCount > 0)
        {
            SetTimelineIndex(Mathf.Clamp(selectedChronoIndex + frameStep, 0, ringCount - 1));
        }

        if (pad != null && ringCount > 1)
        {
            float trigDelta = (pad.RightTrigger.Value - pad.LeftTrigger.Value);
            if (Mathf.Abs(trigDelta) > 0.08f)
            {
                scrubNormalized = Mathf.Clamp01(scrubNormalized + trigDelta * dt * 0.45f);
                SetTimelineIndex(Mathf.RoundToInt(scrubNormalized * (ringCount - 1)), updateNorm: false);
            }
        }

        float barHeight = 154f;
        Vector3 mp = Input.mousePosition;
        float guiY = Screen.height - mp.y;
        bool overBottomBar = guiY >= Screen.height - barHeight;

        if (Input.GetMouseButtonDown(0) && !overBottomBar)
        {
            isDraggingOrbit = true;
            lastDragMouse = mp;
        }
        if (Input.GetMouseButtonUp(0)) isDraggingOrbit = false;

        if (Input.GetMouseButtonDown(1) && !overBottomBar)
        {
            isDraggingPan = true;
            lastDragMouse = mp;
        }
        if (Input.GetMouseButtonUp(1)) isDraggingPan = false;

        if (isDraggingOrbit)
        {
            Vector3 delta = mp - lastDragMouse;
            lastDragMouse = mp;
            if (delta.sqrMagnitude > 0.5f && autoRotate360)
            {
                autoRotate360 = false;
                autoRotatePausedByDrag = true;
            }
            orbitYaw += delta.x * 0.28f;
            orbitPitch = Mathf.Clamp(orbitPitch - delta.y * 0.22f, -75f, 80f);
        }
        else if (isDraggingPan && activeCamera != null)
        {
            Vector3 delta = mp - lastDragMouse;
            lastDragMouse = mp;
            Vector3 pan = (-activeCamera.transform.right * delta.x - activeCamera.transform.up * delta.y) * (0.0025f * orbitDist);
            orbitFocusOffset += pan;
            orbitFocusOffset.y = Mathf.Clamp(orbitFocusOffset.y, -0.5f, 2.5f);
        }

        if (autoRotate360 && !isDraggingOrbit)
        {
            orbitYaw = (orbitYaw + 26f * dt) % 360f;
        }

        if (!overBottomBar)
        {
            float wheel = Input.GetAxis("Mouse ScrollWheel");
            if (Mathf.Abs(wheel) > 0.0001f)
            {
                if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                    orbitFov = Mathf.Clamp(orbitFov - wheel * 28f, 18f, 90f);
                else
                    orbitDist = Mathf.Clamp(orbitDist - wheel * 2.4f, 0.65f, 12f);
            }
        }

        float yawIn = 0f, pitchIn = 0f, moveY = 0f, zoomIn = 0f;
        if (Input.GetKey(KeyCode.A)) yawIn -= 1f;
        if (Input.GetKey(KeyCode.D)) yawIn += 1f;
        if (Input.GetKey(KeyCode.W)) zoomIn -= 1f;
        if (Input.GetKey(KeyCode.S)) zoomIn += 1f;
        if (Input.GetKey(KeyCode.E)) moveY += 1f;
        if (Input.GetKey(KeyCode.Q)) moveY -= 1f;

        if (pad != null)
        {
            if (Mathf.Abs(pad.RightStickX.Value) > 0.12f) yawIn += pad.RightStickX.Value * 1.4f;
            if (Mathf.Abs(pad.RightStickY.Value) > 0.12f) pitchIn -= pad.RightStickY.Value * 1.2f;
            if (Mathf.Abs(pad.LeftStickY.Value) > 0.12f) zoomIn -= pad.LeftStickY.Value * 1.2f;
            if (Mathf.Abs(pad.LeftStickX.Value) > 0.12f && activeCamera != null)
                orbitFocusOffset += activeCamera.transform.right * (pad.LeftStickX.Value * dt * 1.2f);
            if (pad.DPadUp.IsPressed) orbitFov = Mathf.Clamp(orbitFov - 25f * dt, 18f, 90f);
            if (pad.DPadDown.IsPressed) orbitFov = Mathf.Clamp(orbitFov + 25f * dt, 18f, 90f);
        }

        orbitYaw += yawIn * 95f * dt;
        orbitPitch = Mathf.Clamp(orbitPitch + pitchIn * 75f * dt, -75f, 80f);
        orbitDist = Mathf.Clamp(orbitDist + zoomIn * 3.0f * dt, 0.65f, 12f);
        orbitFocusOffset.y = Mathf.Clamp(orbitFocusOffset.y + moveY * 1.2f * dt, -0.5f, 2.5f);

        if (Input.GetKeyDown(KeyCode.R))
        {
            orbitFocusOffset = new Vector3(0f, 1.02f, 0f);
            orbitDist = 3.0f;
            orbitFov = 50f;
            orbitPitch = 14f;
        }
    }

    void SetTimelineIndex(int chronoIdx, bool updateNorm = true)
    {
        if (ringCount <= 0) return;
        selectedChronoIndex = Mathf.Clamp(chronoIdx, 0, ringCount - 1);
        if (updateNorm)
            scrubNormalized = ringCount > 1 ? selectedChronoIndex / (float)(ringCount - 1) : 1f;
        ApplyPoseToActor(photoPuppet, GetRingSlotFromChrono(selectedChronoIndex));
    }

    void ApplyOrbitCamera()
    {
        if (!activeCamera || photoPuppet == null || photoPuppet.Root == null) return;
        Vector3 focus = photoPuppet.Root.transform.position + orbitFocusOffset;
        Quaternion rot = Quaternion.Euler(orbitPitch, orbitYaw, 0f);
        Vector3 desiredPos = focus - (rot * Vector3.forward) * orbitDist;

        activeCamera.transform.position = desiredPos;
        activeCamera.transform.rotation = Quaternion.LookRotation(focus - desiredPos, Vector3.up);
        activeCamera.fieldOfView = orbitFov;
    }

    float GetRecordedSpanSeconds()
    {
        if (ringCount < 2) return 0f;
        int oldest = GetRingSlotFromChrono(0);
        int newest = GetRingSlotFromChrono(ringCount - 1);
        return Mathf.Max(0f, ring[newest].Timestamp - ring[oldest].Timestamp);
    }

    float GetSelectedOffsetSeconds()
    {
        if (ringCount < 2) return 0f;
        int sel = GetRingSlotFromChrono(selectedChronoIndex);
        int newest = GetRingSlotFromChrono(ringCount - 1);
        return ring[sel].Timestamp - ring[newest].Timestamp;
    }

    // ---- Captura Limpa da Camera (Solo, Capa preview.png e Foto Online sem pausar) ----

    void ExecuteImmediateRenderCapture(Camera renderCam, SkinManager skins)
    {
        int kind = pendingCaptureKind;
        string targetSkinId = pendingCaptureSkinId;
        pendingCaptureKind = 0;
        pendingCaptureSkinId = null;

        Camera cam = activeCamera != null ? activeCamera : renderCam;
        if (!cam) return;

        try
        {
            int w = Mathf.Max(64, Screen.width);
            int h = Mathf.Max(64, Screen.height);

            RenderTexture rt = RenderTexture.GetTemporary(w, h, 24, RenderTextureFormat.ARGB32);
            RenderTexture prevTarget = cam.targetTexture;
            RenderTexture prevActive = RenderTexture.active;

            cam.targetTexture = rt;
            cam.Render();
            cam.targetTexture = prevTarget;

            if (kind == 1 || kind == 3)
            {
                if (!string.IsNullOrEmpty(PhotosDir))
                    Directory.CreateDirectory(PhotosDir);

                RenderTexture.active = rt;
                var shot = new Texture2D(w, h, TextureFormat.RGB24, false);
                shot.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                shot.Apply();
                RenderTexture.active = prevActive;

                string fileName;
                if (kind == 3)
                {
                    fileName = "online-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png";
                }
                else
                {
                    string charTag = SkinManager.DetectCharacterKey(trackedPlayer);
                    fileName = "Foto_" + (string.IsNullOrEmpty(charTag) ? "RWBY" : charTag) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png";
                }

                string fullPath = Path.Combine(PhotosDir ?? Application.dataPath, fileName);
                File.WriteAllBytes(fullPath, shot.EncodeToPNG());
                UnityEngine.Object.Destroy(shot);

                if (kind == 3)
                {
                    LastStatus = "Foto online salva: " + fileName;
                    ShowToast("Foto online salva (" + fileName + ")");
                }
                else
                {
                    LastStatus = "Foto salva: " + fileName;
                    ShowToast("Foto salva em Photos\\" + fileName);
                }
            }
            else if (kind == 2 && skins != null && !string.IsNullOrEmpty(targetSkinId))
            {
                string folder = skins.GetSkinFolderPath(targetSkinId);
                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                {
                    int sq = Mathf.Min(w, h);
                    int sx = (w - sq) / 2;
                    int sy = (h - sq) / 2;

                    RenderTexture.active = rt;
                    var crop = new Texture2D(sq, sq, TextureFormat.RGB24, false);
                    crop.ReadPixels(new Rect(sx, sy, sq, sq), 0, 0);
                    crop.Apply();

                    const int CoverSize = 256;
                    RenderTexture rtThumb = RenderTexture.GetTemporary(CoverSize, CoverSize, 0, RenderTextureFormat.ARGB32);
                    Graphics.Blit(crop, rtThumb);
                    RenderTexture.active = rtThumb;

                    var cover = new Texture2D(CoverSize, CoverSize, TextureFormat.RGB24, false);
                    cover.ReadPixels(new Rect(0, 0, CoverSize, CoverSize), 0, 0);
                    cover.Apply();
                    RenderTexture.active = prevActive;

                    string previewPath = Path.Combine(folder, "preview.png");
                    File.WriteAllBytes(previewPath, cover.EncodeToPNG());

                    RenderTexture.ReleaseTemporary(rtThumb);
                    UnityEngine.Object.Destroy(crop);
                    UnityEngine.Object.Destroy(cover);

                    skins.ReloadEntryThumbnail(targetSkinId);
                    LastStatus = "Capa atualizada para '" + targetSkinId + "' (preview.png).";
                    ShowToast("Capa da skin '" + targetSkinId + "' atualizada!");
                }
            }

            RenderTexture.active = prevActive;
            RenderTexture.ReleaseTemporary(rt);
        }
        catch (Exception ex)
        {
            RenderTexture.active = null;
            ShowToast("Erro ao salvar imagem: " + ex.Message);
            Debug.LogWarning("[Luz/Photo] Erro de captura: " + ex);
        }
    }

    // ---- UI do Modo Foto (OnGUI) ----

    void EnsureGuiStyles()
    {
        if (barBgStyle != null && texBarBg != null) return;

        texBarBg = MakeSolidTex(new Color(0.06f, 0.08f, 0.12f, 0.86f));
        texBtn = MakeSolidTex(new Color(1f, 1f, 1f, 0.14f));
        texBtnHover = MakeSolidTex(new Color(1f, 1f, 1f, 0.28f));
        texBtnActive = MakeSolidTex(new Color(0.18f, 0.68f, 0.42f, 0.82f));
        texWarn = MakeSolidTex(new Color(0.85f, 0.36f, 0.14f, 0.90f));
        texFrozenBadge = MakeSolidTex(new Color(0.14f, 0.55f, 0.88f, 0.88f));

        barBgStyle = new GUIStyle(GUI.skin.box);
        barBgStyle.normal.background = texBarBg;
        barBgStyle.padding = new RectOffset(14, 14, 10, 10);

        titleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 14,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleLeft
        };
        titleStyle.normal.textColor = Color.white;

        labelStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            alignment = TextAnchor.MiddleLeft
        };
        labelStyle.normal.textColor = new Color(0.90f, 0.94f, 1f, 0.95f);

        badgeFrozenStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter,
            padding = new RectOffset(10, 10, 3, 3)
        };
        badgeFrozenStyle.normal.background = texFrozenBadge;
        badgeFrozenStyle.normal.textColor = Color.white;

        btnStyle = new GUIStyle(GUI.skin.button)
        {
            fontSize = 12,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter,
            padding = new RectOffset(10, 10, 4, 4)
        };
        btnStyle.normal.background = texBtn;
        btnStyle.normal.textColor = Color.white;
        btnStyle.hover.background = texBtnHover;
        btnStyle.hover.textColor = Color.white;

        activeBtnStyle = new GUIStyle(btnStyle);
        activeBtnStyle.normal.background = texBtnActive;
        activeBtnStyle.hover.background = texBtnActive;

        warnBtnStyle = new GUIStyle(btnStyle);
        warnBtnStyle.normal.background = texWarn;
        warnBtnStyle.hover.background = texWarn;
    }

    public void DrawGUI(SkinManager skins)
    {
        if (toastUntil > Time.realtimeSinceStartup && !string.IsNullOrEmpty(toastMessage))
        {
            EnsureGuiStyles();
            Rect tr = new Rect(Screen.width * 0.5f - 210f, 38f, 420f, 28f);
            GUI.Box(tr, "", barBgStyle);
            GUI.Label(tr, toastMessage, badgeFrozenStyle);
        }

        if (!photoActive) return;
        EnsureGuiStyles();

        int curSlot = GetRingSlotFromChrono(selectedChronoIndex);
        int curVfxCount = ring[curSlot].ParticleCount;
        string modeTitle = fittingRoomMode ? "● PROVADOR DE SKINS 360°" : "● CENÁRIO CONGELADO NO INSTANTE ATUAL";
        string filterTag = ActivePhotoFilter > 0 ? ("  |  Filtro: " + PhotoFilterNames[ActivePhotoFilter]) : "";

        Rect topBanner = new Rect(18f, 16f, 680f, 28f);
        GUI.Label(topBanner,
            modeTitle + "  |  Replay Pose + VFX (" + GetRecordedSpanSeconds().ToString("F1", CultureInfo.InvariantCulture) + "s | " + curVfxCount + " fx)" + filterTag,
            badgeFrozenStyle);

        float bw = Mathf.Min(980f, Screen.width - 32f);
        float bh = 148f;
        Rect barRect = new Rect((Screen.width - bw) * 0.5f, Screen.height - bh - 14f, bw, bh);

        GUILayout.BeginArea(barRect, barBgStyle);

        // Linha 1: Scrub na linha do tempo + avancar/voltar 1 quadro
        GUILayout.BeginHorizontal();
        string timeLabel = string.Format(CultureInfo.InvariantCulture, "Pose {0}/{1} ({2:+0.00;-0.00;0.00}s)",
            selectedChronoIndex + 1, Mathf.Max(1, ringCount), GetSelectedOffsetSeconds());
        GUILayout.Label(timeLabel, titleStyle, GUILayout.Width(175f), GUILayout.Height(24f));

        if (GUILayout.Button("◀ -1 Quadro", btnStyle, GUILayout.Width(96f), GUILayout.Height(24f)))
            SetTimelineIndex(selectedChronoIndex - 1);

        float nextNorm = GUILayout.HorizontalSlider(scrubNormalized, 0f, 1f, GUILayout.ExpandWidth(true), GUILayout.Height(22f));
        if (Mathf.Abs(nextNorm - scrubNormalized) > 0.0005f && ringCount > 1)
        {
            scrubNormalized = nextNorm;
            SetTimelineIndex(Mathf.RoundToInt(scrubNormalized * (ringCount - 1)), updateNorm: false);
        }

        if (GUILayout.Button("+1 Quadro ▶", btnStyle, GUILayout.Width(96f), GUILayout.Height(24f)))
            SetTimelineIndex(selectedChronoIndex + 1);
        GUILayout.EndHorizontal();

        GUILayout.Space(5f);

        // Linha 2: Controles de camera + Provador 360 (Girar 360, Dia 12h, Noite 23h, Original/Skin, Filtro)
        GUILayout.BeginHorizontal();
        GUILayout.Label("Dist: " + orbitDist.ToString("F1") + "m", labelStyle, GUILayout.Width(68f));
        orbitDist = GUILayout.HorizontalSlider(orbitDist, 0.65f, 12f, GUILayout.Width(86f));
        GUILayout.Space(6f);

        GUILayout.Label("FOV: " + orbitFov.ToString("F0") + "°", labelStyle, GUILayout.Width(60f));
        orbitFov = GUILayout.HorizontalSlider(orbitFov, 18f, 90f, GUILayout.Width(82f));
        GUILayout.Space(6f);

        GUILayout.Label("Foco Y:", labelStyle, GUILayout.Width(48f));
        orbitFocusOffset.y = GUILayout.HorizontalSlider(orbitFocusOffset.y, -0.5f, 2.5f, GUILayout.Width(76f));
        GUILayout.Space(8f);

        string rotLabel = autoRotate360 ? "Girar 360°: ON" : (autoRotatePausedByDrag ? "Girar 360°: PAUSA" : "Girar 360°: OFF");
        if (GUILayout.Button(rotLabel, autoRotate360 ? activeBtnStyle : btnStyle, GUILayout.Width(122f), GUILayout.Height(24f)))
        {
            autoRotate360 = !autoRotate360;
            autoRotatePausedByDrag = false;
        }

        if (GUILayout.Button("Dia (12h)", btnStyle, GUILayout.Width(76f), GUILayout.Height(24f)))
        {
            if (OnSetTimeOfDay != null) OnSetTimeOfDay(12f);
            ShowToast("Iluminação: Dia (12:00)");
        }
        if (GUILayout.Button("Noite (23h)", btnStyle, GUILayout.Width(84f), GUILayout.Height(24f)))
        {
            if (OnSetTimeOfDay != null) OnSetTimeOfDay(23f);
            ShowToast("Iluminação: Noite (23:00)");
        }

        bool skinCurrentlyOn = skins != null && skins.IsApplied;
        if (GUILayout.Button(skinCurrentlyOn ? "Ver: Original" : "Ver: Skin", btnStyle, GUILayout.Width(96f), GUILayout.Height(24f)))
        {
            TriggerLiveSkinCompare(skins);
        }

        GUILayout.FlexibleSpace();
        if (GUILayout.Button("Filtro: " + PhotoFilterNames[ActivePhotoFilter] + " (F)",
            ActivePhotoFilter > 0 ? activeBtnStyle : btnStyle, GUILayout.Width(154f), GUILayout.Height(24f)))
        {
            CyclePhotoFilter();
        }
        GUILayout.EndHorizontal();

        GUILayout.Space(5f);

        // Linha 3: Botoes de acao (HUD, Efeitos VFX, Salvar Foto, Usar como Capa da Skin, Fechar)
        GUILayout.BeginHorizontal();
        if (GUILayout.Button(hideHud ? "HUD: Oculto (H)" : "HUD: Visível (H)", btnStyle, GUILayout.Width(128f), GUILayout.Height(26f)))
        {
            hideHud = !hideHud;
            SetGameCanvasesHidden(hideHud);
        }

        if (GUILayout.Button(ReplayEffectsInPhoto ? "Efeitos VFX: ON (V)" : "Efeitos VFX: OFF (V)",
            ReplayEffectsInPhoto ? activeBtnStyle : btnStyle, GUILayout.Width(142f), GUILayout.Height(26f)))
        {
            ReplayEffectsInPhoto = !ReplayEffectsInPhoto;
            SetTimelineIndex(selectedChronoIndex);
        }

        if (GUILayout.Button("Salvar Foto (PNG)", btnStyle, GUILayout.Width(136f), GUILayout.Height(26f)))
        {
            pendingCaptureKind = 1;
            confirmOverwriteCover = false;
        }

        string activeSkinId = (skins != null && skins.IsApplied && !string.IsNullOrEmpty(skins.AppliedSkin)) ? skins.AppliedSkin : null;
        if (!string.IsNullOrEmpty(activeSkinId))
        {
            if (!confirmOverwriteCover)
            {
                if (GUILayout.Button("Usar como capa da skin", btnStyle, GUILayout.Width(168f), GUILayout.Height(26f)))
                {
                    if (skins.HasCustomPreviewFile(activeSkinId))
                    {
                        confirmOverwriteCover = true;
                    }
                    else
                    {
                        pendingCaptureKind = 2;
                        pendingCaptureSkinId = activeSkinId;
                    }
                }
            }
            else
            {
                if (GUILayout.Button("Sobrescrever preview.png?", warnBtnStyle, GUILayout.Width(178f), GUILayout.Height(26f)))
                {
                    pendingCaptureKind = 2;
                    pendingCaptureSkinId = activeSkinId;
                    confirmOverwriteCover = false;
                }
                if (GUILayout.Button("Cancelar", btnStyle, GUILayout.Width(74f), GUILayout.Height(26f)))
                {
                    confirmOverwriteCover = false;
                }
            }
        }
        else
        {
            GUI.enabled = false;
            GUILayout.Button("Capa (ative uma skin)", btnStyle, GUILayout.Width(152f), GUILayout.Height(26f));
            GUI.enabled = true;
        }

        if (GUILayout.Button("Abrir Fotos", btnStyle, GUILayout.Width(92f), GUILayout.Height(26f)))
        {
            try
            {
                if (!string.IsNullOrEmpty(PhotosDir))
                    System.Diagnostics.Process.Start("explorer.exe", PhotosDir);
            }
            catch { }
        }

        GUILayout.FlexibleSpace();
        if (GUILayout.Button("Sair [" + ToggleKey + "/Esc]", btnStyle, GUILayout.Width(116f), GUILayout.Height(26f)))
        {
            ExitPhotoMode("Modo Foto fechado.");
        }
        GUILayout.EndHorizontal();

        GUILayout.EndArea();
    }

    // ---- Rastro de Esquiva (2 ou 3 Silhuetas Translucidas com Cor da Aura) ----

    void UpdateDodgeTrail(PlayerCharacter player)
    {
        float now = Time.realtimeSinceStartup;

        for (int i = 0; i < MaxGhostPool; i++)
        {
            ActiveGhost g = ghosts[i];
            if (g == null || !g.Active) continue;
            float age = now - g.SpawnTime;
            if (age >= g.Duration || !DodgeTrailEnabled)
            {
                g.Active = false;
                if (g.Actor != null && g.Actor.Root != null)
                    g.Actor.Root.SetActive(false);
                continue;
            }
            float t = 1f - Mathf.Clamp01(age / Mathf.Max(0.05f, g.Duration));
            float alpha = g.PeakAlpha * (t * t);
            if (g.GhostMat != null)
            {
                Color c = g.BaseColor;
                c.a = alpha;
                if (g.GhostMat.HasProperty("_Color")) g.GhostMat.SetColor("_Color", c);
                if (g.GhostMat.HasProperty("_TintColor")) g.GhostMat.SetColor("_TintColor", c);
            }
        }

        if (!DodgeTrailEnabled || ringCount < 3)
        {
            wasDodging = false;
            dodgeBurstsRemaining = 0;
            return;
        }

        bool isDodgingNow = DetectPlayerDodge(player, now);
        if (isDodgingNow && !wasDodging && now >= dodgeCooldownUntil)
        {
            dodgeCooldownUntil = now + 0.24f;
            dodgeBurstsRemaining = Mathf.Clamp(DodgeTrailMaxGhosts, 2, MaxGhostPool);
            nextGhostSpawnTime = now;
        }
        wasDodging = isDodgingNow;

        if (dodgeBurstsRemaining > 0 && now >= nextGhostSpawnTime)
        {
            int poseChrono = Mathf.Max(0, ringCount - 2);
            SpawnDodgeGhost(player, GetRingSlotFromChrono(poseChrono), now);
            dodgeBurstsRemaining--;
            nextGhostSpawnTime = now + 0.055f;
        }
    }

    bool DetectPlayerDodge(PlayerCharacter player, float now)
    {
        if (!player) return false;

        EnsureDodgeFieldsResolved();
        try
        {
            Animation anim = player.Animation;
            if (anim != null && fiPlayerAnims != null)
            {
                object pa = fiPlayerAnims.GetValue(player);
                if (pa != null)
                {
                    var clipLand = fiDodgeLand != null ? fiDodgeLand.GetValue(pa) as AnimationClip : null;
                    var clipAir = fiDodgeAir != null ? fiDodgeAir.GetValue(pa) as AnimationClip : null;
                    if (clipLand != null && anim.IsPlaying(clipLand.name)) return true;
                    if (clipAir != null && anim.IsPlaying(clipAir.name)) return true;
                }
            }

            if (fiCanDodge != null)
            {
                bool canDodge = (bool)fiCanDodge.GetValue(player);
                if (!canDodge)
                {
                    Vector3 curPos = player.transform.position;
                    float horizSpeed = 0f;
                    if (hasPrevPos && Time.deltaTime > 1e-4f)
                    {
                        Vector3 d = curPos - prevPlayerPos;
                        d.y = 0f;
                        horizSpeed = d.magnitude / Time.deltaTime;
                    }
                    prevPlayerPos = curPos;
                    hasPrevPos = true;
                    if (horizSpeed > 7.5f) return true;
                }
            }
        }
        catch { }

        prevPlayerPos = player.transform.position;
        hasPrevPos = true;
        return false;
    }

    static void EnsureDodgeFieldsResolved()
    {
        if (dodgeFieldsResolved) return;
        dodgeFieldsResolved = true;
        if (fiPlayerAnims != null)
        {
            Type paType = fiPlayerAnims.FieldType;
            fiDodgeLand = paType.GetField("DodgeLand", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            fiDodgeAir = paType.GetField("DodgeAir", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        }
    }

    void SpawnDodgeGhost(PlayerCharacter player, int ringSlot, float now)
    {
        int bestIdx = 0;
        float oldestTime = float.MaxValue;
        for (int i = 0; i < MaxGhostPool; i++)
        {
            if (ghosts[i] == null || !ghosts[i].Active)
            {
                bestIdx = i;
                break;
            }
            if (ghosts[i].SpawnTime < oldestTime)
            {
                oldestTime = ghosts[i].SpawnTime;
                bestIdx = i;
            }
        }

        ActiveGhost g = ghosts[bestIdx];
        if (g == null)
        {
            Material mat = CreateTranslucentAuraMaterial();
            VisualCloneActor actor = CreateVisualCloneActor("LuzGhost_" + bestIdx, mat, includeWeapons: false, includeVfxReplay: false);
            if (actor == null)
            {
                if (mat != null) UnityEngine.Object.Destroy(mat);
                return;
            }
            UnityEngine.Object.DontDestroyOnLoad(actor.Root);
            g = new ActiveGhost
            {
                Actor = actor,
                GhostMat = mat
            };
            ghosts[bestIdx] = g;
        }

        Color auraCol = GetCharacterAuraColor(player);
        g.BaseColor = auraCol;
        g.PeakAlpha = Mathf.Clamp(DodgeTrailIntensity, 0.08f, 0.95f) * 0.55f;
        g.Duration = Mathf.Clamp(DodgeTrailDuration, 0.12f, 0.85f);
        g.SpawnTime = now;
        g.Active = true;

        if (g.GhostMat != null)
        {
            Color c = auraCol;
            c.a = g.PeakAlpha;
            if (g.GhostMat.HasProperty("_Color")) g.GhostMat.SetColor("_Color", c);
            if (g.GhostMat.HasProperty("_TintColor")) g.GhostMat.SetColor("_TintColor", c);
            if (g.GhostMat.HasProperty("_EmissionColor"))
            {
                g.GhostMat.EnableKeyword("_EMISSION");
                g.GhostMat.SetColor("_EmissionColor", auraCol * 0.65f);
            }
        }

        if (g.Actor != null && g.Actor.Root != null)
        {
            g.Actor.Root.SetActive(true);
            ApplyPoseToActor(g.Actor, ringSlot);
        }
    }

    Material CreateTranslucentAuraMaterial()
    {
        if (ghostShader == null)
        {
            ghostShader = Shader.Find("Particles/Additive");
            if (ghostShader == null) ghostShader = Shader.Find("Legacy Shaders/Particles/Additive");
            if (ghostShader == null) ghostShader = Shader.Find("Sprites/Default");
            if (ghostShader == null) ghostShader = Shader.Find("Standard");
        }

        var m = new Material(ghostShader);
        if (m.shader.name == "Standard")
        {
            m.SetFloat("_Mode", 3f);
            m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.One);
            m.SetInt("_ZWrite", 0);
            m.DisableKeyword("_ALPHATEST_ON");
            m.DisableKeyword("_ALPHABLEND_ON");
            m.EnableKeyword("_ALPHAPREMULTIPLY_ON");
            m.renderQueue = 3000;
        }
        return m;
    }

    public static Color GetCharacterAuraColor(PlayerCharacter player)
    {
        if (player != null && player.PlayableCharacterDefinition != null)
        {
            Color cc = player.PlayableCharacterDefinition.ControllerColor;
            if (cc.r + cc.g + cc.b > 0.1f)
                return new Color(cc.r, cc.g, cc.b, 1f);
        }

        string key = SkinManager.DetectCharacterKey(player).ToLowerInvariant();
        switch (key)
        {
            case "ruby": return new Color(0.95f, 0.14f, 0.22f, 1f);
            case "weiss": return new Color(0.52f, 0.86f, 1.00f, 1f);
            case "blake": return new Color(0.64f, 0.28f, 0.94f, 1f);
            case "yang": return new Color(1.00f, 0.76f, 0.14f, 1f);
            case "jaune": return new Color(0.98f, 0.88f, 0.42f, 1f);
            case "nora": return new Color(1.00f, 0.36f, 0.72f, 1f);
            case "pyrrha": return new Color(0.86f, 0.24f, 0.16f, 1f);
            case "ren": return new Color(0.24f, 0.88f, 0.56f, 1f);
            default: return new Color(0.65f, 0.82f, 1.00f, 1f);
        }
    }

    void HideActiveGhosts()
    {
        for (int i = 0; i < MaxGhostPool; i++)
        {
            if (ghosts[i] != null)
            {
                ghosts[i].Active = false;
                if (ghosts[i].Actor != null && ghosts[i].Actor.Root != null)
                    ghosts[i].Actor.Root.SetActive(false);
            }
        }
    }

    void DestroyGhosts()
    {
        for (int i = 0; i < MaxGhostPool; i++)
        {
            ActiveGhost g = ghosts[i];
            if (g == null) continue;
            DestroyActor(ref g.Actor);
            if (g.GhostMat != null) UnityEngine.Object.Destroy(g.GhostMat);
            ghosts[i] = null;
        }
    }

    void ClearTrackingAndGhosts()
    {
        if (trackedPlayer == null && ringCount == 0) return;
        DestroyGhosts();
        DestroyActor(ref photoPuppet);
        skinnedParts.Clear();
        staticWeapons.Clear();
        swipeEffects.Clear();
        trailSources.Clear();
        nearbyParticleSystems.Clear();
        playerParticleSystems = new ParticleSystem[0];
        sourceBones = null;
        trackedPlayer = null;
        ringHead = 0;
        ringCount = 0;
        hasPrevPos = false;
    }

    void ShowToast(string msg)
    {
        toastMessage = msg;
        toastUntil = Time.realtimeSinceStartup + 2.8f;
    }

    static Texture2D MakeSolidTex(Color c)
    {
        var t = new Texture2D(1, 1, TextureFormat.ARGB32, false);
        t.SetPixel(0, 0, c);
        t.Apply();
        t.hideFlags = HideFlags.HideAndDontSave;
        return t;
    }

    public void Dispose()
    {
        ActivePhotoFilter = 0;
        if (photoActive) ExitPhotoMode();
        ClearTrackingAndGhosts();

        if (softGlowTex) { UnityEngine.Object.Destroy(softGlowTex); softGlowTex = null; }
        if (vfxParticleMat) { UnityEngine.Object.Destroy(vfxParticleMat); vfxParticleMat = null; }
        if (vfxTrailMat) { UnityEngine.Object.Destroy(vfxTrailMat); vfxTrailMat = null; }

        if (texBarBg) { UnityEngine.Object.Destroy(texBarBg); texBarBg = null; }
        if (texBtn) { UnityEngine.Object.Destroy(texBtn); texBtn = null; }
        if (texBtnHover) { UnityEngine.Object.Destroy(texBtnHover); texBtnHover = null; }
        if (texBtnActive) { UnityEngine.Object.Destroy(texBtnActive); texBtnActive = null; }
        if (texWarn) { UnityEngine.Object.Destroy(texWarn); texWarn = null; }
        if (texFrozenBadge) { UnityEngine.Object.Destroy(texFrozenBadge); texFrozenBadge = null; }
        barBgStyle = null;
    }
}
