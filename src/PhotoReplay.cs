using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using InControl;
using UnityEngine;

internal sealed class PhotoReplayManager
{
    const float BufferDurationSeconds = 5.0f;
    const int RingCapacity = 360; // ~5s a 72 FPS (ou 6s a 60 FPS), pre-alocado sem GC por frame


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
    public bool ReplayBufferEnabled = true;
    public bool ShadersOn = true;             // espelho de cfg.VisualEnabled, so para a barra
    public VoidCallback OnToggleShaders = null;
    public bool DodgeTrailEnabled = true;
    public float DodgeTrailIntensity = 0.65f; // 0.1..1.0
    public float DodgeTrailDuration = 0.34f;  // 0.15..0.80s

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

    static readonly FieldInfo fiCanDodge = typeof(PlayerCharacter).GetField("m_canDodge", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo fiPlayerAnims = typeof(PlayerCharacter).GetField("m_playerAnimations", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldBox<PlayerCharacter, bool> fbCanDodge = new FieldBox<PlayerCharacter, bool>(fiCanDodge);
    PlayerCharacter dodgeClipPlayer;
    string dodgeLandName, dodgeAirName;
    float nextDodgeClipRead;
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
    float recordClock;      // so anda enquanto grava: pausa e menu nao entram no replay
    bool uiOpen;
    bool replayPlaying;
    float replayClock;
    bool pendingMaterialRefresh;

    // Estado do Modo Foto / Provador 360 (partida solo)
    bool photoActive;
    bool fittingRoomMode;
    bool autoRotate360;
    bool autoRotatePausedByDrag;
    bool pendingSkinCompareRefresh;
    bool hideHud = true;
    bool confirmOverwriteCover;

    // Navegacao da barra pelo controle
    const int OptStart = 0, OptPlay = 1, OptShader = 2,
              OptRotate = 3, OptDay = 4, OptNight = 5, OptSkin = 6, OptFilter = 7,
              OptHud = 8, OptVfx = 9, OptSave = 10, OptCover = 11, OptFolder = 12, OptExit = 13, OptCount = 14;
    int padFocus = OptSave;
    bool padArmed;       // so aceita botoes depois que todos foram soltos ao entrar
    bool padExitHeld;    // sai ao soltar o Circulo, para o jogo nao ler como contra-ataque
    bool padInUse;
    float padRepeatAt;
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
        LastStatus = "Pronto.";
    }

    // Os vetores do replay sao fixos: zerar os contadores nao devolvia memoria, so apagava a gravacao.
    public void TrimForMemoryPressure()
    {
        nearbyParticleSystems.Clear();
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
        return GameBridge.IsSoloMatchFast();
    }

    // Chamado no Update() do Luz.cs
    public void HandleInput(PlayerCharacter local, Camera gameCam, SkinManager skins, bool modMenuOpen)
    {
        uiOpen = modMenuOpen;
        bool padToggle = PadToggleWasPressed();
        if (photoActive)
        {
            bool externalSkinChanged = skins != null && skins.AppliedRevision != trackedSkinRevision && !pendingSkinCompareRefresh;
            if (!local || local != trackedPlayer || local.IsDead || !gameCam || !IsSoloMatch() || externalSkinChanged)
            {
                ExitPhotoMode(restoreNotice: "Modo Foto encerrado automaticamente.");
                return;
            }

            if (padToggle || (ToggleKey != KeyCode.None && Input.GetKeyDown(ToggleKey)) || Input.GetKeyDown(KeyCode.Escape))
            {
                ExitPhotoMode(restoreNotice: fittingRoomMode ? "Provador 360° fechado." : "Modo Foto fechado.");
                return;
            }

            if (UpdatePadActions(skins)) return;
            UpdatePhotoModeControls(skins);
            return;
        }

        if (modMenuOpen) return;

        if (padToggle || (ToggleKey != KeyCode.None && Input.GetKeyDown(ToggleKey)))
        {
            TogglePhotoMode(local, gameCam, skins);
        }
    }

    // Create/Share: o jogo nao usa esse botao para nada.
    static bool PadToggleWasPressed()
    {
        InputDevice pad = InputManager.ActiveDevice;
        if (pad == null) return false;
        InputControl share = pad.GetControl(InputControlType.Share);
        return share != null && share.WasPressed;
    }

    public bool TogglePhotoMode(PlayerCharacter local, Camera gameCam, SkinManager skins)
    {
        if (photoActive)
        {
            ExitPhotoMode(fittingRoomMode ? "Provador 360° fechado." : "Modo Foto fechado.");
            return false;
        }

        // Partida Online (2+ jogadores): NUNCA pausa nem trava camera/controles! Salva foto instantanea limpa.
        if (skins!=null) skins.ClearCrossfadeImmediate();
        if (!IsSoloMatch())
        {
            ClearRibbons();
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
            ClearTrackingAndRibbons();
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
            if (pendingMaterialRefresh) RefreshPuppetMaterials();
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

        if (ReplayBufferEnabled && GameBridge.IsSoloMatchFast())
        {
            // Pausado ou com painel aberto, guarda a acao anterior em vez de gravar o personagem parado.
            if (!uiOpen && Time.deltaTime > 0f)
            {
                recordClock += Time.deltaTime;
                UpdateLiveTrailHistories();
                RecordCurrentFrame(local);
            }
        }
        else if (ringCount > 0 || nearbyParticleSystems.Count > 0)
        {
            ringHead = 0;
            ringCount = 0;
            nearbyParticleSystems.Clear();
        }
        UpdateDodgeTrail(local);
    }

    // ---- Construcao do Mapa de Esqueleto/Malhas/VFX (Zero Copia de Malha!) ----

    void RebuildRigBinding(PlayerCharacter player, int skinRev, string skinName)
    {
        ClearRibbons();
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

        Transform custom = player.transform.Find("LuzCustomSkinModel");
        List<Renderer> originals=null, accessories;
        if (custom && custom.gameObject.activeInHierarchy)
            SkinManager.ClassifyActorRenderers(player.transform,out originals,out accessories);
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

            if (SkinManager.HasAncestorNamed(r.transform,"LuzOutgoingFadeModel")) continue;
            if (originals!=null && (originals.Contains(r) ||
                (r is SkinnedMeshRenderer && !r.transform.IsChildOf(custom) && !r.enabled))) continue;
            if (!IsTransientCombatEffectMesh(r) && (!r.enabled || !r.gameObject.activeInHierarchy)) continue;
            if (!SupportedMaterials(r.sharedMaterials)) continue;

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

        foreach (SkinnedPartRigMap pm in skinnedParts)
        {
            SkinnedMeshRenderer smr = pm.SourceSmr;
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

        nearbyParticleSystems.Clear();
        ParticleSystem[] allPs = UnityEngine.Object.FindObjectsOfType<ParticleSystem>();
        // Mapa pesado: espaca a varredura para ela custar no maximo ~0,3% do tempo.
        float cost = Time.realtimeSinceStartup - now;
        nextNearbyVfxScanTime = now + Mathf.Clamp(cost * 300f, 1f, 5f);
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

        float now = recordClock;
        if (ringCount > 0 && now - lastRecordTime < (1f / 65f))
            return;
        lastRecordTime = now;
        // So reserva os alguns MB do replay quando vai gravar: online ou com o replay desligado nao gasta nada.
        EnsureRingBuffersAllocated(sourceBones.Length, staticWeapons.Count);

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

        Shader addSh = FindSupportedShader("Particles/Additive", "Legacy Shaders/Particles/Additive", "Sprites/Default", "Unlit/Transparent", "Unlit/Texture");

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

    VisualCloneActor CreateVisualCloneActor(string actorName, bool includeWeapons, bool includeVfxReplay)
    {
        if (!trackedPlayer || sourceBones == null) return null;

        var root = new GameObject(actorName);
        SnowTrail.PhotoActor = root; // o boneco nao esta em gm.Entities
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

            Material[] live = pm.SourceSmr ? pm.SourceSmr.sharedMaterials : pm.SharedMaterials;
            if (SupportedMaterials(live)) smr.sharedMaterials=live;
            else smr.enabled=false;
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
                Material[] live = wm.SourceRenderer ? wm.SourceRenderer.sharedMaterials : wm.SharedMaterials;
                if (SupportedMaterials(live)) mr.sharedMaterials=live;
                else mf.sharedMesh=null;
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
            if (!vfxParticleMat || !vfxTrailMat) includeVfxReplay=false;
        }
        if (includeVfxReplay)
        {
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
                    if (SupportedMaterials(sm.SharedMaterials)) mr.sharedMaterials=sm.SharedMaterials;
                    else mr.GetComponent<MeshFilter>().sharedMesh=null;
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
        if (skins!=null) skins.ClearCrossfadeImmediate();
        if (!IsSoloMatch())
        {
            ClearRibbons();
            TriggerOnlineInstantPhoto(local, gameCam);
            return false;
        }

        ClearRibbons();
        if (local != trackedPlayer || sourceBones == null || ringCount == 0 ||
            (skins!=null && skins.AppliedRevision!=trackedSkinRevision))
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



        photoPuppet = CreateVisualCloneActor("LuzPhoto_Puppet", includeWeapons: true, includeVfxReplay: true);
        if (photoPuppet == null)
        {
            ShowToast("Falha ao criar cópia visual do personagem.");
            return false;
        }

        HideLivePlayerAndVfxRenderers(local);

        savedTimeScale = Time.timeScale;
        Time.timeScale = 0f;

        Behaviour ps = local.GetComponent("PlayerScript") as Behaviour;
        if (ps != null && ps.enabled)
        {
            disabledPlayerScript = ps;
            ps.enabled = false;
        }

        activeCamera = gameCam;
        savedCamPos = gameCam.transform.position;
        savedCamRot = gameCam.transform.rotation;
        savedCamFov = gameCam.fieldOfView;

        var gm = GameBridge.GameManager;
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
        padArmed = false;
        padExitHeld = false;
        padFocus = ringCount > 1 && !startFittingRoom ? OptPlay : OptSave;
        replayPlaying = false;
        pendingMaterialRefresh = false;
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

        if (skins!=null) skins.ClearCrossfadeImmediate();
        RebuildRigBinding(local, rev, sName);
        lastRecordTime = -999f;
        UpdateLiveTrailHistories();
        RecordCurrentFrame(local);

        photoPuppet = CreateVisualCloneActor("LuzPhoto_Puppet", includeWeapons: true, includeVfxReplay: true);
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

        try
        {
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
        }
        finally
        {
            if (disabledPlayerScript != null)
            {
                disabledPlayerScript.enabled = true;
                disabledPlayerScript = null;
            }
            Time.timeScale = savedTimeScale;
        }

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
        if (Input.GetKeyDown(KeyCode.H)) ActivateOption(OptHud, skins);
        if (Input.GetKeyDown(KeyCode.V)) ActivateOption(OptVfx, skins);
        if (Input.GetKeyDown(KeyCode.F)) ActivateOption(OptFilter, skins);
        if (Input.GetKeyDown(KeyCode.G)) ActivateOption(OptRotate, skins);
        if (Input.GetKeyDown(KeyCode.F4)) ActivateOption(OptShader, skins);
        if (Input.GetKeyDown(KeyCode.Space)) ActivateOption(OptPlay, skins);

        int frameStep = PadBumperStep(pad != null ? pad.RightBumper : null) - PadBumperStep(pad != null ? pad.LeftBumper : null);
        if (Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.LeftBracket)) frameStep = -1;
        else if (Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.RightBracket)) frameStep = +1;

        if (frameStep != 0) StepTimeline(frameStep);
        else if (replayPlaying) TickReplay(dt);

        float barHeight = 184f;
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
            float trigDelta = pad.RightTrigger.Value - pad.LeftTrigger.Value;
            if (Mathf.Abs(trigDelta) > 0.08f) moveY += trigDelta;
            if (pad.DPadUp.IsPressed) orbitFov = Mathf.Clamp(orbitFov - 25f * dt, 18f, 90f);
            if (pad.DPadDown.IsPressed) orbitFov = Mathf.Clamp(orbitFov + 25f * dt, 18f, 90f);
        }

        orbitYaw += yawIn * 95f * dt;
        orbitPitch = Mathf.Clamp(orbitPitch + pitchIn * 75f * dt, -75f, 80f);
        orbitDist = Mathf.Clamp(orbitDist + zoomIn * 3.0f * dt, 0.65f, 12f);
        orbitFocusOffset.y = Mathf.Clamp(orbitFocusOffset.y + moveY * 1.2f * dt, -0.5f, 2.5f);

        if (Input.GetKeyDown(KeyCode.R)) ResetOrbit();
    }

    void ResetOrbit()
    {
        orbitFocusOffset = new Vector3(0f, 1.02f, 0f);
        orbitDist = 3.0f;
        orbitFov = 50f;
        orbitPitch = 14f;
    }

    // L1/R1: um quadro por toque; segurando, atravessa os 5 s em cerca de 2 s.
    int PadBumperStep(InputControl bumper)
    {
        if (bumper == null) return 0;
        float now = Time.realtimeSinceStartup;
        if (bumper.WasPressed) { padRepeatAt = now + 0.30f; return 1; }
        if (!bumper.IsPressed || now < padRepeatAt) return 0;
        padRepeatAt = now + 0.03f;
        return 4;
    }

    void StepTimeline(int frames)
    {
        replayPlaying = false;
        if (HasReplay()) SetTimelineIndex(selectedChronoIndex + frames);
    }

    bool HasReplay()
    {
        if (ringCount > 1) return true;
        ShowToast(ReplayBufferEnabled
            ? "Sem replay ainda: jogue alguns segundos e abra a foto de novo."
            : "Replay desligado: ative \"Gravar replay 5s\" no painel, aba Skins.");
        return false;
    }

    void ToggleReplay()
    {
        if (replayPlaying) { replayPlaying = false; return; }
        if (!HasReplay()) return;
        if (selectedChronoIndex >= ringCount - 1) SetTimelineIndex(0);
        replayClock = ring[GetRingSlotFromChrono(selectedChronoIndex)].Timestamp;
        replayPlaying = true;
    }

    void TickReplay(float dt)
    {
        replayClock += dt;
        int idx = selectedChronoIndex;
        while (idx < ringCount - 1 && ring[GetRingSlotFromChrono(idx + 1)].Timestamp <= replayClock) idx++;
        if (idx != selectedChronoIndex) SetTimelineIndex(idx);
        if (idx >= ringCount - 1) replayPlaying = false;
    }

    // Ligar/desligar os shaders troca e destroi materiais do personagem: a copia da foto pega os atuais.
    void RefreshPuppetMaterials()
    {
        pendingMaterialRefresh = false;
        if (photoPuppet == null) return;
        for (int i = 0; i < skinnedParts.Count && i < photoPuppet.CloneSmrs.Length; i++)
        {
            SkinnedMeshRenderer src = skinnedParts[i].SourceSmr;
            if (src && photoPuppet.CloneSmrs[i] && SupportedMaterials(src.sharedMaterials))
                photoPuppet.CloneSmrs[i].sharedMaterials = src.sharedMaterials;
        }
        if (photoPuppet.CloneWeaponRenderers == null) return;
        for (int i = 0; i < staticWeapons.Count && i < photoPuppet.CloneWeaponRenderers.Length; i++)
        {
            Renderer src = staticWeapons[i].SourceRenderer;
            if (src && photoPuppet.CloneWeaponRenderers[i] && SupportedMaterials(src.sharedMaterials))
                photoPuppet.CloneWeaponRenderers[i].sharedMaterials = src.sharedMaterials;
        }
    }

    // Devolve true quando o Modo Foto foi fechado pelo controle.
    bool UpdatePadActions(SkinManager skins)
    {
        InputDevice pad = InputManager.ActiveDevice;
        if (pad == null) return false;
        if (!padArmed)
        {
            padArmed = !(pad.Action1.IsPressed || pad.Action2.IsPressed || pad.Action3.IsPressed || pad.Action4.IsPressed);
            return false;
        }

        if (pad.AnyButton.IsPressed || pad.LeftStick.Vector.sqrMagnitude > 0.05f || pad.RightStick.Vector.sqrMagnitude > 0.05f)
            padInUse = true;
        else if (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1))
            padInUse = false;

        if (pad.Action2.WasPressed)
        {
            if (confirmOverwriteCover) confirmOverwriteCover = false;
            else padExitHeld = true;
        }
        if (padExitHeld)
        {
            if (pad.Action2.IsPressed) return false;
            ActivateOption(OptExit, skins);
            return true;
        }

        if (pad.DPadLeft.WasPressed) MovePadFocus(-1, skins);
        if (pad.DPadRight.WasPressed) MovePadFocus(+1, skins);
        if (pad.Action3.WasPressed) ActivateOption(OptFilter, skins);
        if (pad.Action4.WasPressed) ActivateOption(OptHud, skins);
        if (pad.LeftStickButton.WasPressed) ActivateOption(OptRotate, skins);
        if (pad.RightStickButton.WasPressed) ResetOrbit();
        if (pad.Action1.WasPressed)
        {
            if (padFocus == OptExit) padExitHeld = true;
            else ActivateOption(padFocus, skins);
        }
        return !photoActive;
    }

    void MovePadFocus(int dir, SkinManager skins)
    {
        confirmOverwriteCover = false;
        padFocus = (padFocus + dir + OptCount) % OptCount;
        if (padFocus == OptCover && GetActiveSkinId(skins) == null)
            padFocus = (padFocus + dir + OptCount) % OptCount;
    }

    static string GetActiveSkinId(SkinManager skins)
    {
        return skins != null && skins.IsApplied && !string.IsNullOrEmpty(skins.AppliedSkin) ? skins.AppliedSkin : null;
    }

    // Unica porta das acoes da barra: teclado, mouse e controle passam por aqui.
    void ActivateOption(int option, SkinManager skins)
    {
        switch (option)
        {
            case OptStart:
                replayPlaying = false;
                if (HasReplay()) SetTimelineIndex(0);
                break;
            case OptPlay:
                ToggleReplay();
                break;
            case OptShader:
                if (OnToggleShaders == null) break;
                OnToggleShaders();
                pendingMaterialRefresh = true;
                ShowToast(ShadersOn ? "Shaders: ligados" : "Shaders: desligados");
                break;
            case OptRotate:
                autoRotate360 = !autoRotate360;
                autoRotatePausedByDrag = false;
                break;
            case OptDay:
                if (OnSetTimeOfDay != null) OnSetTimeOfDay(12f);
                ShowToast("Iluminação: Dia (12:00)");
                break;
            case OptNight:
                if (OnSetTimeOfDay != null) OnSetTimeOfDay(23f);
                ShowToast("Iluminação: Noite (23:00)");
                break;
            case OptSkin:
                TriggerLiveSkinCompare(skins);
                break;
            case OptFilter:
                CyclePhotoFilter();
                break;
            case OptHud:
                hideHud = !hideHud;
                SetGameCanvasesHidden(hideHud);
                break;
            case OptVfx:
                ReplayEffectsInPhoto = !ReplayEffectsInPhoto;
                SetTimelineIndex(selectedChronoIndex);
                break;
            case OptSave:
                pendingCaptureKind = 1;
                confirmOverwriteCover = false;
                break;
            case OptCover:
                string skinId = GetActiveSkinId(skins);
                if (skinId == null) break;
                if (!confirmOverwriteCover && skins.HasCustomPreviewFile(skinId))
                {
                    confirmOverwriteCover = true;
                    break;
                }
                pendingCaptureKind = 2;
                pendingCaptureSkinId = skinId;
                confirmOverwriteCover = false;
                break;
            case OptFolder:
                try
                {
                    if (!string.IsNullOrEmpty(PhotosDir))
                        System.Diagnostics.Process.Start("explorer.exe", PhotosDir);
                }
                catch { }
                break;
            case OptExit:
                ExitPhotoMode(fittingRoomMode ? "Provador 360° fechado." : "Modo Foto fechado.");
                break;
        }
    }

    void BarOption(int option, string text, GUIStyle style, float width, float height, SkinManager skins)
    {
        bool clicked = GUILayout.Button(text, style, GUILayout.Width(width), GUILayout.Height(height));
        if (padInUse && padFocus == option && Event.current.type == EventType.Repaint)
        {
            Rect r = GUILayoutUtility.GetLastRect();
            Color old = GUI.color;
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 2f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.x, r.yMax - 2f, r.width, 2f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.x, r.y, 2f, r.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.xMax - 2f, r.y, 2f, r.height), Texture2D.whiteTexture);
            GUI.color = old;
        }
        if (clicked) ActivateOption(option, skins);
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

        RenderTexture rt = null, rtThumb = null;
        Texture2D shot = null, crop = null, cover = null;
        RenderTexture prevActive = RenderTexture.active;
        try
        {
            int w = Mathf.Max(64, Screen.width);
            int h = Mathf.Max(64, Screen.height);

            rt = RenderTexture.GetTemporary(w, h, 24, RenderTextureFormat.ARGB32);
            RenderTexture prevTarget = cam.targetTexture;
            try
            {
                cam.targetTexture = rt;
                cam.Render();
            }
            finally { cam.targetTexture = prevTarget; } // senao uma falha aqui deixava a tela do jogo preta

            if (kind == 1 || kind == 3)
            {
                if (!string.IsNullOrEmpty(PhotosDir))
                    Directory.CreateDirectory(PhotosDir);

                RenderTexture.active = rt;
                shot = new Texture2D(w, h, TextureFormat.RGB24, false);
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
                    crop = new Texture2D(sq, sq, TextureFormat.RGB24, false);
                    crop.ReadPixels(new Rect(sx, sy, sq, sq), 0, 0);
                    crop.Apply();

                    const int CoverSize = 256;
                    rtThumb = RenderTexture.GetTemporary(CoverSize, CoverSize, 0, RenderTextureFormat.ARGB32);
                    Graphics.Blit(crop, rtThumb);
                    RenderTexture.active = rtThumb;

                    cover = new Texture2D(CoverSize, CoverSize, TextureFormat.RGB24, false);
                    cover.ReadPixels(new Rect(0, 0, CoverSize, CoverSize), 0, 0);
                    cover.Apply();
                    RenderTexture.active = prevActive;

                    string previewPath = Path.Combine(folder, "preview.png");
                    File.WriteAllBytes(previewPath, cover.EncodeToPNG());

                    skins.ReloadEntryThumbnail(targetSkinId);
                    LastStatus = "Capa atualizada para '" + targetSkinId + "' (preview.png).";
                    ShowToast("Capa da skin '" + targetSkinId + "' atualizada!");
                }
            }

        }
        catch (Exception ex)
        {
            ShowToast("Erro ao salvar imagem: " + ex.Message);
            Debug.LogWarning("[Luz/Photo] Erro de captura: " + ex);
        }
        finally
        {
            RenderTexture.active = prevActive;
            if (rtThumb != null) RenderTexture.ReleaseTemporary(rtThumb);
            if (rt != null) RenderTexture.ReleaseTemporary(rt);
            if (shot != null) UnityEngine.Object.Destroy(shot);
            if (crop != null) UnityEngine.Object.Destroy(crop);
            if (cover != null) UnityEngine.Object.Destroy(cover);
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

        if (fittingRoomMode && skins!=null)
            GUI.Label(new Rect(18f,48f,Screen.width-36f,28f),skins.MotionStatus,badgeFrozenStyle);
        Rect topBanner = new Rect(18f, 16f, 680f, 28f);
        GUI.Label(topBanner,
            modeTitle + "  |  Replay Pose + VFX (" + GetRecordedSpanSeconds().ToString("F1", CultureInfo.InvariantCulture) + "s | " + curVfxCount + " fx)" + filterTag,
            badgeFrozenStyle);

        float bw = Mathf.Min(980f, Screen.width - 32f);
        float bh = 176f;
        Rect barRect = new Rect((Screen.width - bw) * 0.5f, Screen.height - bh - 14f, bw, bh);

        GUILayout.BeginArea(barRect, barBgStyle);

        // Linha 1: Scrub na linha do tempo + avancar/voltar 1 quadro
        GUILayout.BeginHorizontal();
        string timeLabel = string.Format(CultureInfo.InvariantCulture, "Pose {0}/{1} ({2:+0.00;-0.00;0.00}s)",
            selectedChronoIndex + 1, Mathf.Max(1, ringCount), GetSelectedOffsetSeconds());
        GUILayout.Label(timeLabel, titleStyle, GUILayout.Width(175f), GUILayout.Height(24f));

        BarOption(OptStart, "Início", btnStyle, 62f, 24f, skins);
        BarOption(OptPlay, replayPlaying ? "Pausar" : "Reproduzir", replayPlaying ? activeBtnStyle : btnStyle, 92f, 24f, skins);
        if (GUILayout.Button("◀ -1", btnStyle, GUILayout.Width(48f), GUILayout.Height(24f)))
            StepTimeline(-1);

        float nextNorm = GUILayout.HorizontalSlider(scrubNormalized, 0f, 1f, GUILayout.ExpandWidth(true), GUILayout.Height(22f));
        if (Mathf.Abs(nextNorm - scrubNormalized) > 0.0005f && ringCount > 1)
        {
            replayPlaying = false;
            scrubNormalized = nextNorm;
            SetTimelineIndex(Mathf.RoundToInt(scrubNormalized * (ringCount - 1)), updateNorm: false);
        }

        if (GUILayout.Button("+1 ▶", btnStyle, GUILayout.Width(48f), GUILayout.Height(24f)))
            StepTimeline(+1);
        BarOption(OptShader, ShadersOn ? "Shaders: ON (F4)" : "Shaders: OFF (F4)", ShadersOn ? activeBtnStyle : btnStyle, 126f, 24f, skins);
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
        BarOption(OptRotate, rotLabel, autoRotate360 ? activeBtnStyle : btnStyle, 122f, 24f, skins);
        BarOption(OptDay, "Dia (12h)", btnStyle, 76f, 24f, skins);
        BarOption(OptNight, "Noite (23h)", btnStyle, 84f, 24f, skins);
        BarOption(OptSkin, skins != null && skins.IsApplied ? "Ver: Original" : "Ver: Skin", btnStyle, 96f, 24f, skins);
        GUILayout.FlexibleSpace();
        BarOption(OptFilter, "Filtro: " + PhotoFilterNames[ActivePhotoFilter] + " (F)",
            ActivePhotoFilter > 0 ? activeBtnStyle : btnStyle, 154f, 24f, skins);
        GUILayout.EndHorizontal();

        GUILayout.Space(5f);

        // Linha 3: HUD, efeitos, salvar, capa da skin, pasta e sair
        GUILayout.BeginHorizontal();
        BarOption(OptHud, hideHud ? "HUD: Oculto (H)" : "HUD: Visível (H)", btnStyle, 128f, 26f, skins);
        BarOption(OptVfx, ReplayEffectsInPhoto ? "Efeitos VFX: ON (V)" : "Efeitos VFX: OFF (V)",
            ReplayEffectsInPhoto ? activeBtnStyle : btnStyle, 142f, 26f, skins);
        BarOption(OptSave, "Salvar Foto (PNG)", btnStyle, 136f, 26f, skins);

        if (GetActiveSkinId(skins) == null)
        {
            GUI.enabled = false;
            GUILayout.Button("Capa (ative uma skin)", btnStyle, GUILayout.Width(152f), GUILayout.Height(26f));
            GUI.enabled = true;
        }
        else if (!confirmOverwriteCover)
        {
            BarOption(OptCover, "Usar como capa da skin", btnStyle, 168f, 26f, skins);
        }
        else
        {
            BarOption(OptCover, "Sobrescrever preview.png?", warnBtnStyle, 178f, 26f, skins);
            if (GUILayout.Button("Cancelar", btnStyle, GUILayout.Width(74f), GUILayout.Height(26f)))
                confirmOverwriteCover = false;
        }

        BarOption(OptFolder, "Abrir Fotos", btnStyle, 92f, 26f, skins);
        GUILayout.FlexibleSpace();
        BarOption(OptExit, "Sair [" + ToggleKey + "/Esc]", btnStyle, 116f, 26f, skins);
        GUILayout.EndHorizontal();

        GUILayout.Space(4f);
        GUILayout.Label("Controle:  Direcional ◀ ▶ escolhe  |  X confirma  |  Círculo ou Create sai  |  Quadrado filtro  |  Triângulo HUD  |  L3 girar  |  R3 centralizar\n" +
            "Analógico dir. gira a câmera  |  esq. zoom e lado  |  L2/R2 altura  |  Direcional ▲ ▼ FOV  |  L1/R1 volta e avança o replay (segure)", labelStyle, GUILayout.Height(32f));

        GUILayout.EndArea();
    }

    sealed class Ribbon
    {
        public Transform Source;
        public LineRenderer Line;
        public readonly Vector3[] Points=new Vector3[24];
        public readonly float[] Times=new float[24];
        public int Count;
    }
    readonly List<Ribbon> ribbons=new List<Ribbon>();

    void ClearRibbons()
    {
        foreach (Ribbon r in ribbons)
            if (r.Line) { r.Line.enabled=false; UnityEngine.Object.Destroy(r.Line.gameObject); }
        ribbons.Clear();
    }

    void UpdateDodgeTrail(PlayerCharacter player)
    {
        if (!DodgeTrailEnabled) { if (ribbons.Count>0) ClearRibbons(); return; }
        float now=Time.time;
        bool dodge=DetectPlayerDodge(player,Time.realtimeSinceStartup);
        if (!dodge && ribbons.Count==0) return;
        if (ribbons.Count==0)
        {
            EnsureVfxMaterials();
            if (!vfxTrailMat) return;
            Transform custom=player.transform.Find("LuzCustomSkinModel");
            Transform root=custom ? custom : player.transform;
            Transform blade=null;
            Transform[] anchors=new Transform[3];
            foreach (Transform bone in root.GetComponentsInChildren<Transform>(true))
            {
                if (bone.name.EndsWith(" L UpperArm")) anchors[0]=bone;
                if (bone.name.EndsWith(" R UpperArm")) anchors[1]=bone;
                if (bone.name.EndsWith(" R Hand")) anchors[2]=bone;
                if (bone.name=="FarewellBlade") blade=bone;
            }
            if (blade) anchors[2]=blade;
            foreach (Transform bone in anchors)
            {
                if (!bone) continue;
                LineRenderer line=new GameObject("FarewellRibbon").AddComponent<LineRenderer>();
                line.sharedMaterial=vfxTrailMat;
                line.useWorldSpace=true;
                line.SetWidth(.006f,.055f);
                line.enabled=false;
                ribbons.Add(new Ribbon {Source=bone,Line=line});
            }
        }
        SkinThemesManager tm=SkinThemesManager.ActiveInstance;
        Color c=tm!=null && !string.IsNullOrEmpty(trackedSkinName) ? tm.GetPreset(trackedSkinName).AuraColor : GetCharacterAuraColor(player);
        foreach (Ribbon r in ribbons)
        {
            if (!r.Source || !r.Line) continue;
            int n=0;
            for (int i=0;i<r.Count;i++)
                if (now-r.Times[i]<DodgeTrailDuration && !(i==0 && dodge && r.Count==24))
                { r.Points[n]=r.Points[i]; r.Times[n++]=r.Times[i]; }
            if (dodge && (n==0 || now-r.Times[n-1]>=.009f))
            { r.Points[n]=r.Source.position; r.Times[n++]=now; }
            r.Count=n;
            r.Line.enabled=n>=2;
            if (n<2) continue;
            c.a=DodgeTrailIntensity*Mathf.Clamp01(1-(now-r.Times[n-1])/DodgeTrailDuration);
            r.Line.SetColors(new Color(c.r,c.g,c.b,0),c);
            r.Line.SetVertexCount(n);
            for (int j=0;j<n;j++) r.Line.SetPosition(j,r.Points[j]);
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
                // Os dois nomes so mudam com o personagem; ler por reflexao e copiar o nome a cada quadro gerava lixo.
                if (!ReferenceEquals(player, dodgeClipPlayer) || now >= nextDodgeClipRead)
                {
                    dodgeClipPlayer = player;
                    nextDodgeClipRead = now + 1f;
                    object pa = fiPlayerAnims.GetValue(player);
                    var clipLand = pa != null && fiDodgeLand != null ? fiDodgeLand.GetValue(pa) as AnimationClip : null;
                    var clipAir = pa != null && fiDodgeAir != null ? fiDodgeAir.GetValue(pa) as AnimationClip : null;
                    dodgeLandName = clipLand != null ? clipLand.name : null;
                    dodgeAirName = clipAir != null ? clipAir.name : null;
                }
                if (dodgeLandName != null && anim.IsPlaying(dodgeLandName)) return true;
                if (dodgeAirName != null && anim.IsPlaying(dodgeAirName)) return true;
            }

            if (fiCanDodge != null)
            {
                bool canDodge = fbCanDodge.Get(player);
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

    static bool SupportedMaterials(Material[] mats)
    {
        if (mats==null || mats.Length==0) return false;
        foreach (Material m in mats)
            if (!m || !m.shader || !m.shader.isSupported || m.shader.name=="Hidden/InternalErrorShader" ||
                !FindSupportedShader(m.shader.name)) return false;
        return true;
    }

    internal static Shader FindSupportedShader(params string[] names)
    {
        for (int i = 0; i < names.Length; i++)
        {
            Shader sh = Shader.Find(names[i]);
            if (sh != null && sh.isSupported) return sh;
        }
        return null;
    }

    static PlayerCharacter auraKeyPlayer;
    static string auraKey;

    public static Color GetCharacterAuraColor(PlayerCharacter player)
    {
        if (player != null && player.PlayableCharacterDefinition != null)
        {
            Color cc = player.PlayableCharacterDefinition.ControllerColor;
            if (cc.r + cc.g + cc.b > 0.1f)
                return new Color(cc.r, cc.g, cc.b, 1f);
        }

        // Chamado por quadro durante a gravacao: guarda a chave do ultimo personagem.
        if (!ReferenceEquals(player, auraKeyPlayer) || auraKey == null)
        {
            auraKey = (SkinManager.DetectCharacterKey(player) ?? "").ToLowerInvariant();
            auraKeyPlayer = player;
        }
        switch (auraKey)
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

    void ClearTrackingAndRibbons()
    {
        if (trackedPlayer == null && ringCount == 0) return;
        ClearRibbons();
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
        ClearTrackingAndRibbons();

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
