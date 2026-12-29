using System;
using System.Reflection;
using UnityEngine;

// Recurso #7: Opcoes Extras de Graficos da Engine (inspirado no ModGraphicsSettings.txt / /gfx),
// com presets rapidos, backup completo dos valores originais do jogo e restauracao 1-clique.
internal sealed class EngineGraphics
{
    struct TerrainBackup
    {
        public Terrain Target;
        public float TreeDistance;
        public float DetailDistance;
        public float DetailDensity;
        public float PixelError;
        public float WavingAmount;
        public float WavingSpeed;
        public float WavingStrength;
    }

    static readonly FieldInfo s_fiShakeKeeper = typeof(RWBYCamera).GetField("m_shakeCoroutineKeeper", BindingFlags.Instance | BindingFlags.NonPublic);
    static MethodInfo s_miStopAllKeeper;
    static bool s_shakeReflChecked;

    bool m_captured;
    float m_origFov = 50f;
    float m_origFarClip = 500f;
    float m_origLodBias = 1f;
    int m_origMaxLod = 0;
    int m_origTexLimit = 0;
    AnisotropicFiltering m_origAniso = AnisotropicFiltering.ForceEnable;
    int m_origMsaa = 0;
    int m_origPixelLights = 4;
    BlendWeights m_origBlendWeights = BlendWeights.FourBones;
    bool m_origSoftVeg = true;

    Camera m_trackedCam;
    TerrainBackup[] m_terrains = new TerrainBackup[0];
    int m_trackedSceneHash = -1;

    // Cache dos ultimos valores aplicados para evitar setters redundantes por quadro
    float m_appLodBias = -999f;
    int m_appMaxLod = -999;
    int m_appTexLimit = -999;
    int m_appAniso = -999;
    int m_appMsaa = -999;
    int m_appPixelLights = -999;
    int m_appBlendWeights = -999;
    int m_appSoftVeg = -999;
    float m_appTreeDist = -999f;
    float m_appDetailDist = -999f;
    float m_appGrassWind = -999f;

    public bool IsCaptured { get { return m_captured; } }

    public void CaptureDefaultsIfNeeded(Camera cam)
    {
        if (!m_captured)
        {
            m_captured = true;
            m_origLodBias = QualitySettings.lodBias;
            m_origMaxLod = QualitySettings.maximumLODLevel;
            m_origTexLimit = QualitySettings.masterTextureLimit;
            m_origAniso = QualitySettings.anisotropicFiltering;
            m_origMsaa = QualitySettings.antiAliasing;
            m_origPixelLights = QualitySettings.pixelLightCount;
            m_origBlendWeights = QualitySettings.blendWeights;
            m_origSoftVeg = QualitySettings.softVegetation;
        }
        if (cam != null && cam != m_trackedCam)
        {
            m_trackedCam = cam;
            m_origFov = Mathf.Clamp(cam.fieldOfView, 30f, 110f);
            m_origFarClip = Mathf.Clamp(cam.farClipPlane, 100f, 5000f);
        }

        int sceneHash = UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetHashCode();
        if (sceneHash != m_trackedSceneHash)
        {
            m_trackedSceneHash = sceneHash;
            CaptureSceneTerrains();
            m_appTreeDist = -999f;
            m_appDetailDist = -999f;
            m_appGrassWind = -999f;
        }
    }

    void CaptureSceneTerrains()
    {
        Terrain[] active = Terrain.activeTerrains;
        if (active == null || active.Length == 0)
        {
            m_terrains = new TerrainBackup[0];
            return;
        }
        m_terrains = new TerrainBackup[active.Length];
        for (int i = 0; i < active.Length; i++)
        {
            Terrain t = active[i];
            if (!t) continue;
            TerrainData td = t.terrainData;
            m_terrains[i] = new TerrainBackup
            {
                Target = t,
                TreeDistance = t.treeDistance,
                DetailDistance = t.detailObjectDistance,
                DetailDensity = t.detailObjectDensity,
                PixelError = t.heightmapPixelError,
                WavingAmount = td != null ? td.wavingGrassAmount : 0.48f,
                WavingSpeed = td != null ? td.wavingGrassSpeed : 0.18f,
                WavingStrength = td != null ? td.wavingGrassStrength : 0.28f
            };
        }
    }

    public static void ApplyPresetToConfig(LuzConfig cfg, int presetIndex)
    {
        if (cfg == null) return;
        cfg.EnginePreset = Mathf.Clamp(presetIndex, 0, 3);
        switch (cfg.EnginePreset)
        {
            case 0: // Padrao Original
                cfg.EngineCustomEnabled = false;
                cfg.EngineFov = 50f;
                cfg.EngineFarClip = 500f;
                cfg.EngineLodBias = 1.0f;
                cfg.EngineMaxLod = 0;
                cfg.EngineTextureLimit = 0;
                cfg.EngineAnisoMode = 2;
                cfg.EngineMsaa = 0;
                cfg.EnginePixelLights = 4;
                cfg.EngineBlendWeights = 4;
                cfg.EngineSoftVegetation = true;
                cfg.EngineTreeDistance = 2000f;
                cfg.EngineDetailDistance = 80f;
                cfg.EngineGrassWind = 1.0f;
                cfg.EngineCameraShake = true;
                break;

            case 1: // Ultra+ Engine
                cfg.EngineCustomEnabled = true;
                cfg.EngineFov = 56f;
                cfg.EngineFarClip = 1200f;
                cfg.EngineLodBias = 2.5f;
                cfg.EngineMaxLod = 0;
                cfg.EngineTextureLimit = 0;
                cfg.EngineAnisoMode = 2;
                cfg.EngineMsaa = 0;
                cfg.EnginePixelLights = 8;
                cfg.EngineBlendWeights = 4;
                cfg.EngineSoftVegetation = true;
                cfg.EngineTreeDistance = 3200f;
                cfg.EngineDetailDistance = 180f;
                cfg.EngineGrassWind = 1.15f;
                cfg.EngineCameraShake = true;
                cfg.ShadowDistance = 300f;
                cfg.ShadowCascades = 4;
                cfg.ShadowRes = 3;
                break;

            case 2: // FPS Boost Leve (Ideal para 32-bit estavel)
                cfg.EngineCustomEnabled = true;
                cfg.EngineFov = 54f;
                cfg.EngineFarClip = 450f;
                cfg.EngineLodBias = 1.0f;
                cfg.EngineMaxLod = 0;
                cfg.EngineTextureLimit = 0;
                cfg.EngineAnisoMode = 1;
                cfg.EngineMsaa = 0;
                cfg.EnginePixelLights = 2;
                cfg.EngineBlendWeights = 2;
                cfg.EngineSoftVegetation = false;
                cfg.EngineTreeDistance = 1100f;
                cfg.EngineDetailDistance = 55f;
                cfg.EngineGrassWind = 0.65f;
                cfg.EngineCameraShake = true;
                cfg.ShadowDistance = 160f;
                cfg.ShadowCascades = 2;
                cfg.ShadowRes = 2;
                break;

            case 3: // Batata / Max FPS
                cfg.EngineCustomEnabled = true;
                cfg.EngineFov = 55f;
                cfg.EngineFarClip = 280f;
                cfg.EngineLodBias = 0.60f;
                cfg.EngineMaxLod = 1;
                cfg.EngineTextureLimit = 1; // 1/2 resolucao (economiza muita RAM 32-bit!)
                cfg.EngineAnisoMode = 0;
                cfg.EngineMsaa = 0;
                cfg.EnginePixelLights = 1;
                cfg.EngineBlendWeights = 1;
                cfg.EngineSoftVegetation = false;
                cfg.EngineTreeDistance = 550f;
                cfg.EngineDetailDistance = 25f;
                cfg.EngineGrassWind = 0.0f;
                cfg.EngineCameraShake = false;
                cfg.ShadowDistance = 85f;
                cfg.ShadowCascades = 2;
                cfg.ShadowRes = 1;
                break;
        }
    }

    public void Tick(LuzConfig cfg, Camera gameCam, bool photoModeActive)
    {
        if (cfg == null) return;
        CaptureDefaultsIfNeeded(gameCam);

        if (!cfg.EngineCustomEnabled)
            return;

        // 1. QualitySettings (somente quando valores mudarem)
        float wantLod = Mathf.Clamp(cfg.EngineLodBias, 0.3f, 4.0f);
        if (Mathf.Abs(m_appLodBias - wantLod) > 0.01f)
        {
            m_appLodBias = wantLod;
            QualitySettings.lodBias = wantLod;
        }

        int wantMaxLod = Mathf.Clamp(cfg.EngineMaxLod, 0, 2);
        if (m_appMaxLod != wantMaxLod)
        {
            m_appMaxLod = wantMaxLod;
            QualitySettings.maximumLODLevel = wantMaxLod;
        }

        int wantTexLim = Mathf.Clamp(cfg.EngineTextureLimit, 0, 2);
        if (m_appTexLimit != wantTexLim)
        {
            m_appTexLimit = wantTexLim;
            QualitySettings.masterTextureLimit = wantTexLim;
        }

        int wantAniso = Mathf.Clamp(cfg.EngineAnisoMode, 0, 2);
        if (m_appAniso != wantAniso)
        {
            m_appAniso = wantAniso;
            QualitySettings.anisotropicFiltering = wantAniso == 0
                ? AnisotropicFiltering.Disable
                : (wantAniso == 1 ? AnisotropicFiltering.Enable : AnisotropicFiltering.ForceEnable);
        }

        int wantMsaa = cfg.EngineMsaa >= 8 ? 8 : (cfg.EngineMsaa >= 4 ? 4 : (cfg.EngineMsaa >= 2 ? 2 : 0));
        if (cfg.VisualEnabled || (gameCam != null && gameCam.actualRenderingPath == RenderingPath.DeferredShading))
            wantMsaa = 0;
        if (m_appMsaa != wantMsaa)
        {
            m_appMsaa = wantMsaa;
            QualitySettings.antiAliasing = wantMsaa;
        }

        int wantLights = Mathf.Clamp(cfg.EnginePixelLights, 0, 8);
        if (m_appPixelLights != wantLights)
        {
            m_appPixelLights = wantLights;
            QualitySettings.pixelLightCount = wantLights;
        }

        int wantBw = cfg.EngineBlendWeights >= 4 ? 4 : (cfg.EngineBlendWeights >= 2 ? 2 : 1);
        if (m_appBlendWeights != wantBw)
        {
            m_appBlendWeights = wantBw;
            QualitySettings.blendWeights = wantBw == 4 ? BlendWeights.FourBones : (wantBw == 2 ? BlendWeights.TwoBones : BlendWeights.OneBone);
        }

        int wantVeg = cfg.EngineSoftVegetation ? 1 : 0;
        if (m_appSoftVeg != wantVeg)
        {
            m_appSoftVeg = wantVeg;
            QualitySettings.softVegetation = cfg.EngineSoftVegetation;
        }

        // 2. Camera FOV & Far Clip (sem conflitar com o Photo Mode orbital!)
        if (gameCam != null && !photoModeActive)
        {
            float wantFov = Mathf.Clamp(cfg.EngineFov, 38f, 95f);
            if (Mathf.Abs(gameCam.fieldOfView - wantFov) > 0.05f)
                gameCam.fieldOfView = wantFov;

            float wantFar = Mathf.Clamp(cfg.EngineFarClip, 180f, 2500f);
            if (Mathf.Abs(gameCam.farClipPlane - wantFar) > 0.5f)
                gameCam.farClipPlane = wantFar;
        }

        // 3. Camera Shake Toggle (cancela coroutines de shake na RWBYCamera quando desligado)
        if (!cfg.EngineCameraShake)
        {
            GameManager gm = GameBridge.GameManager;
            RWBYCamera rwbyCam = gm != null ? gm.PlayerCamera : null;
            if (rwbyCam != null && s_fiShakeKeeper != null)
            {
                try
                {
                    object keeper = s_fiShakeKeeper.GetValue(rwbyCam);
                    if (keeper != null)
                    {
                        if (!s_shakeReflChecked)
                        {
                            s_shakeReflChecked = true;
                            s_miStopAllKeeper = keeper.GetType().GetMethod("StopAll", BindingFlags.Instance | BindingFlags.Public);
                        }
                        if (s_miStopAllKeeper != null)
                            s_miStopAllKeeper.Invoke(keeper, null);
                    }
                }
                catch { }
            }
        }

        // 4. Terrains da Cena
        if (m_terrains.Length > 0)
        {
            float wantTree = Mathf.Clamp(cfg.EngineTreeDistance, 250f, 3500f);
            float wantDet = Mathf.Clamp(cfg.EngineDetailDistance, 0f, 220f);
            float wantWind = Mathf.Clamp(cfg.EngineGrassWind, 0f, 2.0f);

            if (Mathf.Abs(m_appTreeDist - wantTree) > 1f ||
                Mathf.Abs(m_appDetailDist - wantDet) > 0.5f ||
                Mathf.Abs(m_appGrassWind - wantWind) > 0.02f)
            {
                m_appTreeDist = wantTree;
                m_appDetailDist = wantDet;
                m_appGrassWind = wantWind;

                for (int i = 0; i < m_terrains.Length; i++)
                {
                    TerrainBackup tb = m_terrains[i];
                    if (!tb.Target) continue;
                    tb.Target.treeDistance = wantTree;
                    tb.Target.detailObjectDistance = wantDet;
                    TerrainData td = tb.Target.terrainData;
                    if (td != null)
                    {
                        td.wavingGrassAmount = tb.WavingAmount * wantWind;
                        td.wavingGrassStrength = tb.WavingStrength * wantWind;
                    }
                }
            }
        }
    }

    public void RestoreOriginalGraphics(LuzConfig cfg, Camera gameCam)
    {
        if (cfg != null)
        {
            cfg.EngineCustomEnabled = false;
            cfg.EnginePreset = 0;
        }
        if (!m_captured) return;

        QualitySettings.lodBias = m_origLodBias;
        QualitySettings.maximumLODLevel = m_origMaxLod;
        QualitySettings.masterTextureLimit = m_origTexLimit;
        QualitySettings.anisotropicFiltering = m_origAniso;
        QualitySettings.antiAliasing = m_origMsaa;
        QualitySettings.pixelLightCount = m_origPixelLights;
        QualitySettings.blendWeights = m_origBlendWeights;
        QualitySettings.softVegetation = m_origSoftVeg;

        Camera targetCam = gameCam != null ? gameCam : m_trackedCam;
        if (targetCam != null)
        {
            targetCam.fieldOfView = m_origFov;
            targetCam.farClipPlane = m_origFarClip;
        }

        for (int i = 0; i < m_terrains.Length; i++)
        {
            TerrainBackup tb = m_terrains[i];
            if (!tb.Target) continue;
            tb.Target.treeDistance = tb.TreeDistance;
            tb.Target.detailObjectDistance = tb.DetailDistance;
            tb.Target.detailObjectDensity = tb.DetailDensity;
            tb.Target.heightmapPixelError = tb.PixelError;
            TerrainData td = tb.Target.terrainData;
            if (td != null)
            {
                td.wavingGrassAmount = tb.WavingAmount;
                td.wavingGrassSpeed = tb.WavingSpeed;
                td.wavingGrassStrength = tb.WavingStrength;
            }
        }

        m_appLodBias = -999f;
        m_appMaxLod = -999;
        m_appTexLimit = -999;
        m_appAniso = -999;
        m_appMsaa = -999;
        m_appPixelLights = -999;
        m_appBlendWeights = -999;
        m_appSoftVeg = -999;
        m_appTreeDist = -999f;
        m_appDetailDist = -999f;
        m_appGrassWind = -999f;
    }
}
