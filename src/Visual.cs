using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

internal sealed class Visual
{
    readonly Dictionary<Material, Material> variants = new Dictionary<Material, Material>();
    readonly Dictionary<Renderer, Material[]> originalMats = new Dictionary<Renderer, Material[]>();
    readonly Dictionary<Light, LightBackup> originalLights = new Dictionary<Light, LightBackup>();
    readonly HashSet<PlayerCharacter> processedPlayers = new HashSet<PlayerCharacter>();


    SSAOPro ao;
    bool oldAoEnabled;
    float oldLodBias;
    int oldMaxLod;
    float oldShadowDist;
    int oldShadowCascades;
    ShadowResolution oldShadowRes;
    float appliedShadowDist = -1f;
    int appliedShadowCascades = -1;
    int appliedShadowRes = -1;
    Color oldSky, oldEquator, oldGround;
    float oldAmbientInt;
    bool active;
    // Cena de onde a luz ambiente foi lida. Trocar de mapa nao pode levar a luz do anterior junto.
    UnityEngine.SceneManagement.Scene litScene;
    // Fator noturno ja aplicado as luzes do mapa; -1 = luz padrao. Evita reescrever todas em todo quadro.
    float mapLightFactor = -1f;
    bool mapLightsReady;
    Camera camera;
    Light mainSun;
    LuzPostFX postFx;

    struct LightBackup
    {
        public float intensity, range, shadowStrength, shadowBias, shadowNormalBias;
        public Color color;
        public LightShadows shadows;
        public Quaternion rotation;
    }

    float sunYaw;
    bool sunYawInit;

    bool timeOfDayApplied;

    public void TickSun(LuzConfig cfg)
    {
        if (!active || !mainSun || cfg == null) return;
        if (UnityEngine.SceneManagement.SceneManager.GetActiveScene() != litScene) return; // Apply refaz na cena nova

        if (cfg.DayNightCycle)
        {
            float hoursPerSec = 24f / (Mathf.Max(0.5f, cfg.DayDurationMinutes) * 60f);
            cfg.TimeOfDay = (cfg.TimeOfDay + Time.deltaTime * hoursPerSec) % 24f;
            ApplyDayNightLighting(cfg);
            return;
        }
        if (cfg.HoldTimeOfDay)
        {
            ApplyDayNightLighting(cfg);
            return;
        }
        if (timeOfDayApplied)
        {
            // Voltou para a luz do mapa: devolve o angulo original do sol.
            timeOfDayApplied = false;
            sunYawInit = false;
            LightBackup sb;
            if (originalLights.TryGetValue(mainSun, out sb)) mainSun.transform.rotation = sb.rotation;
        }

        if (cfg.DynamicSun)
        {
            if (!sunYawInit)
            {
                sunYaw = mainSun.transform.eulerAngles.y;
                sunYawInit = true;
            }
            sunYaw = (sunYaw + Time.deltaTime * cfg.SunSpeed) % 360f;
            mainSun.transform.rotation = Quaternion.Euler(cfg.SunPitch, sunYaw, 0f);
        }

        ApplyStormLightingOverlay(cfg, 1f);
    }

    void ApplyStormLightingOverlay(LuzConfig cfg, float dayFactor)
    {
        if (!mainSun) return;
        float rain = postFx ? postFx.CurrentRain : 0f;
        float flash = postFx ? postFx.LightningFlash : 0f;
        if (!cfg.UsesTimeOfDay)
        {
            // Sem ciclo ninguem devolve a luz do mapa a cada quadro: parte sempre dela,
            // senao o corte da chuva se acumula e o sol cai ate apagar.
            LightBackup b0;
            if (originalLights.TryGetValue(mainSun, out b0))
            {
                Color tempTint = Mathf.Abs(cfg.SunTempKelvin - 6500f) < 100f ? Color.white : KelvinToColor(cfg.SunTempKelvin);
                mainSun.color = tempTint == Color.white ? b0.color : b0.color * tempTint;
                mainSun.intensity = b0.intensity * cfg.SunIntensity;
                mainSun.shadowStrength = cfg.ShadowStrength;
            }
            RenderSettings.ambientSkyColor = oldSky;
            RenderSettings.ambientEquatorColor = oldEquator;
            RenderSettings.ambientGroundColor = oldGround;
            RenderSettings.ambientIntensity = oldAmbientInt;
        }
        // O shader decide dia/noite pela luz sem chuva: nuvem nao vira noite.
        if (postFx) postFx.SetDryLight(mainSun.intensity, Luminance(RenderSettings.ambientSkyColor));
        if (rain <= 0.005f && flash <= 0.005f) return;

        // Dia nublado: o sol direto cai e as sombras somem, mas a nuvem espalha a luz, entao o ambiente
        // fica cinza e quase tao claro quanto antes. De noite a tempestade nao tira mais luz que a noite.
        Color stormSunCol = Color.Lerp(new Color(0.54f, 0.63f, 0.78f), new Color(0.80f, 0.86f, 0.94f), dayFactor);
        Color flashCol = new Color(0.82f, 0.90f, 1.0f);
        mainSun.color = Color.Lerp(Color.Lerp(mainSun.color, stormSunCol, rain * 0.78f), flashCol, flash * 0.85f);
        mainSun.intensity = mainSun.intensity * Mathf.Lerp(1.0f, Mathf.Lerp(0.80f, 0.66f, dayFactor), rain) + flash * 1.45f;
        mainSun.shadowStrength = Mathf.Clamp01(Mathf.Lerp(mainSun.shadowStrength, 0.30f, rain * 0.88f) + flash * 0.35f);

        Color stormSky = Color.Lerp(new Color(0.19f, 0.25f, 0.38f), Overcast(RenderSettings.ambientSkyColor, 1.10f), dayFactor);
        Color stormEq  = Color.Lerp(new Color(0.16f, 0.21f, 0.32f), Overcast(RenderSettings.ambientEquatorColor, 1.12f), dayFactor);
        Color stormGnd = Color.Lerp(new Color(0.11f, 0.14f, 0.21f), Overcast(RenderSettings.ambientGroundColor, 1.05f), dayFactor);
        RenderSettings.ambientSkyColor = Color.Lerp(RenderSettings.ambientSkyColor, stormSky, rain * 0.82f) + flashCol * (flash * 0.28f);
        RenderSettings.ambientEquatorColor = Color.Lerp(RenderSettings.ambientEquatorColor, stormEq, rain * 0.82f) + flashCol * (flash * 0.20f);
        RenderSettings.ambientGroundColor = Color.Lerp(RenderSettings.ambientGroundColor, stormGnd, rain * 0.80f);
    }

    static float Luminance(Color c)
    {
        return c.r * 0.2126f + c.g * 0.7152f + c.b * 0.0722f;
    }

    static Color Overcast(Color c, float gain)
    {
        float l = Luminance(c) * gain;
        return new Color(l * 0.93f, l * 1.0f, l * 1.12f);
    }

    void ApplyDayNightLighting(LuzConfig cfg)
    {
        float h = cfg.TimeOfDay;
        // Sol nasce as 6h, pico ao 12h, se poe as 18h; de noite (19h..5h) vira luar
        float dayArc = Mathf.Sin(((h - 6f) / 12f) * Mathf.PI); // +1 ao meio-dia, -1 meia-noite
        float dayFactor = Mathf.Clamp01((dayArc + 0.15f) / 0.45f);
        float nightFactor = 1f - dayFactor;
        float horizon = Mathf.Clamp01(1f - Mathf.Abs(dayArc) * 2.8f); // amanhecer / por do sol

        float pitch = dayFactor > 0.05f
            ? Mathf.Lerp(8f, 48f, Mathf.Clamp01(dayArc))
            : Mathf.Lerp(14f, 44f, Mathf.Clamp01(-dayArc));
        float yaw = ((h / 24f) * 360f + 90f) % 360f;

        LightBackup sunBak;
        if (!originalLights.TryGetValue(mainSun, out sunBak)) return;

        timeOfDayApplied = true;
        mainSun.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
        mainSun.shadows = LightShadows.Soft;
        mainSun.shadowStrength = Mathf.Lerp(cfg.ShadowStrength, 0.72f, nightFactor);
        mainSun.shadowBias = 0.025f;
        mainSun.shadowNormalBias = 0.30f;

        Color dayCol = Mathf.Abs(cfg.SunTempKelvin - 6500f) < 100f ? sunBak.color : sunBak.color * KelvinToColor(cfg.SunTempKelvin);
        Color goldenCol = new Color(1.0f, 0.62f, 0.30f);
        Color moonCol = new Color(0.58f, 0.72f, 0.98f);

        Color sunCol = Color.Lerp(dayCol, goldenCol, horizon * 0.72f);
        sunCol = Color.Lerp(sunCol, moonCol, nightFactor);
        mainSun.color = sunCol;
        mainSun.intensity = sunBak.intensity * cfg.SunIntensity * Mathf.Lerp(0.62f, 1.05f, dayFactor);

        // Luz ambiente acompanha dia/noite (noite mais clara e tranquila)
        RenderSettings.ambientSkyColor = Color.Lerp(new Color(0.14f, 0.19f, 0.32f), oldSky, dayFactor);
        RenderSettings.ambientEquatorColor = Color.Lerp(new Color(0.11f, 0.15f, 0.24f), oldEquator, dayFactor);
        RenderSettings.ambientGroundColor = Color.Lerp(new Color(0.07f, 0.09f, 0.14f), oldGround, dayFactor);
        RenderSettings.ambientIntensity = Mathf.Lerp(0.88f, oldAmbientInt, dayFactor);

        // Luzes do mapa (Point/Spot) ficam mais fortes e amplas a noite ou na tempestade
        float stormBoost = postFx ? postFx.CurrentRain * 0.55f : 0f;
        float artificialFactor = Mathf.Clamp01(nightFactor + stormBoost);
        if (mapLightFactor < 0f || Mathf.Abs(artificialFactor - mapLightFactor) > 0.004f)
        {
            mapLightFactor = artificialFactor;
            foreach (var pair in originalLights)
            {
                Light l = pair.Key;
                if (!l || l == mainSun) continue;
                if (l.type == LightType.Point || l.type == LightType.Spot)
                {
                    l.range = pair.Value.range * Mathf.Lerp(1.1f, 1.55f, artificialFactor);
                    l.intensity = pair.Value.intensity * Mathf.Lerp(1.0f, 1.85f, artificialFactor);
                }
            }
        }

        ApplyStormLightingOverlay(cfg, dayFactor);
    }

    public bool IsActive { get { return active; } }

    public bool ReloadShader()
    {
        return postFx && postFx.ReloadShader();
    }

    public void TrimTexturesForMemoryPressure()
    {
        if (postFx) postFx.TrimTexturesForMemoryPressure();
    }

    public bool HasActiveGlass
    {
        get { return postFx && postFx.HasActiveGlass; }
    }

    public void SetMenuGlass(bool open, Rect rect)
    {
        if (postFx) postFx.SetMenuGlass(open, rect, 1, 1.0f);
    }

    public void SetMenuGlass(bool open, Rect rect, int style, float refraction)
    {
        if (postFx) postFx.SetMenuGlass(open, rect, style, refraction);
    }

    public void SetPhotoFilter(int mode, Color auraColor)
    {
        if (postFx) postFx.SetPhotoFilter(mode, auraColor);
    }

    public void Apply(Camera current, List<PlayerCharacter> players, LuzConfig cfg)
    {
        UnityEngine.SceneManagement.Scene scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (camera != current || (active && scene != litScene)) Restore();
        if (!active)
        {
            camera = current;
            active = true;
            litScene = scene;

            // Desliga SSAOPro antigo da Unity (evita halo em barra de vida e economiza GPU; nosso HLSL faz GTAO/HBAO+/SSAO/SSGI)
            ao = camera.GetComponent<SSAOPro>();
            if (ao)
            {
                oldAoEnabled = ao.enabled;
                ao.enabled = false;
            }

            oldLodBias = QualitySettings.lodBias;
            oldMaxLod = QualitySettings.maximumLODLevel;
            oldShadowDist = QualitySettings.shadowDistance;
            oldShadowCascades = QualitySettings.shadowCascades;
            oldShadowRes = QualitySettings.shadowResolution;
            appliedShadowDist = -1f;
            appliedShadowCascades = -1;
            appliedShadowRes = -1;
            oldSky = RenderSettings.ambientSkyColor;
            oldEquator = RenderSettings.ambientEquatorColor;
            oldGround = RenderSettings.ambientGroundColor;
            oldAmbientInt = RenderSettings.ambientIntensity;

            CaptureAndConfigureLights(cfg);

            AttachPostFx(cfg);
            Debug.Log("[Luz] Visual v3 ativo: " + current.actualRenderingPath + " sun=" + (mainSun ? mainSun.name : "nenhum"));
        }
        else
        {
            UpdateLightsLive(cfg);
            if (postFx) postFx.UpdateConfig(cfg);
            else AttachPostFx(cfg);
        }

        // Atualiza qualidade das sombras CSM conforme o menu (somente quando mudar, evitando setter 4x/s)
        if (Mathf.Abs(appliedShadowDist - cfg.ShadowDistance) > 0.01f)
        {
            appliedShadowDist = cfg.ShadowDistance;
            QualitySettings.shadowDistance = cfg.ShadowDistance;
        }
        if (appliedShadowCascades != cfg.ShadowCascades)
        {
            appliedShadowCascades = cfg.ShadowCascades;
            QualitySettings.shadowCascades = cfg.ShadowCascades;
        }
        int clampedRes = Mathf.Clamp(cfg.ShadowRes, 0, 3);
        if (appliedShadowRes != clampedRes)
        {
            appliedShadowRes = clampedRes;
            QualitySettings.shadowResolution = (ShadowResolution)clampedRes;
        }

        // Materiais dos personagens (cacheado por jogador para evitar alocacoes 4x/s)
        foreach (PlayerCharacter player in players)
        {
            if (!player || processedPlayers.Contains(player)) continue;
            processedPlayers.Add(player);
            foreach (Renderer renderer in player.GetComponentsInChildren<Renderer>())
            {
                if (!(renderer is MeshRenderer || renderer is SkinnedMeshRenderer)) continue;
                if (renderer.GetComponentInParent<Canvas>()) continue;
                if (originalMats.ContainsKey(renderer)) continue;

                Material[] source = renderer.sharedMaterials;
                Material[] output = (Material[])source.Clone();
                bool changed = false;
                for (int i = 0; i < source.Length; i++)
                {
                    Material mat = source[i];
                    if (!mat || !mat.shader) continue;
                    string name = mat.name.ToLowerInvariant();
                    string shader = mat.shader.name;
                    if (!shader.Contains("RWBYtoon") && !name.Contains("crescentrose") && !name.Contains("myrt")) continue;
                    if (!variants.ContainsKey(mat)) variants.Add(mat, CreateMaterial(mat));
                    output[i] = variants[mat];
                    changed = true;
                }
                if (changed)
                {
                    originalMats.Add(renderer, source);
                    renderer.sharedMaterials = output;
                }
            }
        }
    }

    public static string HlslPath
    {
        get { return Path.Combine(Path.Combine(Application.dataPath, "Plugins"), "Farewell.hlsl"); }
    }

    // Sempre um componente novo: o anterior, mesmo com Destroy pedido, ainda aparece no GetComponent ate o
    // fim do quadro. Reaproveita-lo fazia o visual sumir quando era desligado e religado no mesmo quadro.
    void AttachPostFx(LuzConfig cfg)
    {
        foreach (LuzPostFX old in camera.gameObject.GetComponents<LuzPostFX>())
        {
            old.Cleanup();
            UnityEngine.Object.Destroy(old);
        }
        postFx = camera.gameObject.AddComponent<LuzPostFX>();
        postFx.Setup(camera, mainSun, HlslPath, cfg);
    }

    void CaptureAndConfigureLights(LuzConfig cfg)
    {
        mainSun = null;
        mapLightFactor = -1f;
        mapLightsReady = false;
        float bestIntensity = -1f;
        Light[] lights = UnityEngine.Object.FindObjectsOfType<Light>();

        foreach (Light l in lights)
        {
            if (!l || !l.enabled) continue;
            if (l.type == LightType.Directional && l.intensity > bestIntensity)
            {
                bestIntensity = l.intensity;
                mainSun = l;
            }
        }

        foreach (Light l in lights)
        {
            if (!l || originalLights.ContainsKey(l)) continue;
            originalLights.Add(l, new LightBackup
            {
                intensity = l.intensity,
                range = l.range,
                color = l.color,
                shadows = l.shadows,
                shadowStrength = l.shadowStrength,
                shadowBias = l.shadowBias,
                shadowNormalBias = l.shadowNormalBias,
                rotation = l.transform.rotation
            });
        }
        UpdateLightsLive(cfg);
    }

    void UpdateLightsLive(LuzConfig cfg)
    {
        if (cfg.UsesTimeOfDay && mainSun)
        {
            ApplyDayNightLighting(cfg);
            return;
        }
        if (mainSun)
        {
            mainSun.shadows = LightShadows.Soft;
            mainSun.shadowBias = 0.025f;
            mainSun.shadowNormalBias = 0.30f;
            // Cor e forca do sol ja com a chuva. Escrever aqui a luz seca dava um quadro claro a cada
            // 0,25 s, uma piscada no meio da tempestade.
            ApplyStormLightingOverlay(cfg, 1f);
        }
        if (mapLightsReady && mapLightFactor < 0f) return;
        // So na entrada ou ao sair do ciclo dia/noite, que tambem mexe na intensidade delas.
        bool fromNight = mapLightFactor >= 0f;
        mapLightFactor = -1f;
        mapLightsReady = true;
        foreach (var pair in originalLights)
        {
            Light l = pair.Key;
            if (!l || l == mainSun) continue;
            if (l.type != LightType.Point && l.type != LightType.Spot) continue;
            l.range = pair.Value.range * 1.2f;
            if (fromNight) l.intensity = pair.Value.intensity;
        }
    }

    static Color KelvinToColor(float kelvin)
    {
        float t = Mathf.Clamp(kelvin, 2500f, 10000f) / 100f;
        float r, g, b;
        if (t <= 66f)
        {
            r = 1f;
            g = Mathf.Clamp01((99.4708f * Mathf.Log(t) - 161.1195f) / 255f);
            b = t <= 19f ? 0f : Mathf.Clamp01((138.5177f * Mathf.Log(t - 10f) - 305.0448f) / 255f);
        }
        else
        {
            r = Mathf.Clamp01((329.6987f * Mathf.Pow(t - 60f, -0.1332f)) / 255f);
            g = Mathf.Clamp01((288.1221f * Mathf.Pow(t - 60f, -0.0755f)) / 255f);
            b = 1f;
        }
        return new Color(r, g, b, 1f);
    }

    Material CreateMaterial(Material source)
    {
        var mat = new Material(source);
        // Preserve RWBYtoon, its outline pass, RenderType, colors and keywords.
        if (mat.shader && mat.shader.name.Contains("RWBYtoon") && mat.HasProperty("_RampSmooth"))
            mat.SetFloat("_RampSmooth", 0.30f);
        return mat;
    }

    public void Restore()
    {
        if (!active) return;

        if (postFx)
        {
            postFx.Cleanup();
            UnityEngine.Object.Destroy(postFx);
            postFx = null;
        }

        foreach (var pair in originalLights)
        {
            if (!pair.Key) continue;
            LightBackup b = pair.Value;
            pair.Key.intensity = b.intensity;
            pair.Key.range = b.range;
            pair.Key.color = b.color;
            pair.Key.shadows = b.shadows;
            pair.Key.shadowStrength = b.shadowStrength;
            pair.Key.shadowBias = b.shadowBias;
            pair.Key.shadowNormalBias = b.shadowNormalBias;
            pair.Key.transform.rotation = b.rotation;
        }
        originalLights.Clear();
        mainSun = null;
        sunYawInit = false;
        timeOfDayApplied = false;
        mapLightFactor = -1f;
        mapLightsReady = false;

        if (ao)
        {
            ao.enabled = oldAoEnabled;
            ao = null;
        }
        // lodBias e maximumLODLevel sao gerenciados exclusivamente por EngineGraphics.
        QualitySettings.shadowDistance = oldShadowDist;
        QualitySettings.shadowCascades = oldShadowCascades;
        QualitySettings.shadowResolution = oldShadowRes;
        appliedShadowDist = -1f;
        appliedShadowCascades = -1;
        appliedShadowRes = -1;
        if (UnityEngine.SceneManagement.SceneManager.GetActiveScene() == litScene)
        {
            RenderSettings.ambientSkyColor = oldSky;
            RenderSettings.ambientEquatorColor = oldEquator;
            RenderSettings.ambientGroundColor = oldGround;
            RenderSettings.ambientIntensity = oldAmbientInt;
        }

        foreach (var pair in originalMats)
            if (pair.Key) pair.Key.sharedMaterials = pair.Value;
        foreach (Material mat in variants.Values) UnityEngine.Object.Destroy(mat);

        originalMats.Clear();
        processedPlayers.Clear();
        variants.Clear();
        active = false;
        camera = null;
    }
}

internal sealed class LuzPostFX : MonoBehaviour
{
    bool dryLight;
    float drySunInt, drySkyLum;

    public void SetDryLight(float sunIntensity, float skyLuminance)
    {
        dryLight = true;
        drySunInt = sunIntensity;
        drySkyLum = skyLuminance;
    }

    Camera cam;
    Light sun;
    LuzConfig cfg;
    readonly TextureUpscaler upscaler = new TextureUpscaler();
    RenderScale renderScale;
    ShaderBridge bridge;
    CommandBuffer depthCmd;
    RenderTexture rtOutput, rtDepthNormals;
    DepthTextureMode oldDepthMode;
    bool initialized, cleaned;
    bool glassOpen;
    Rect glassRect;
    int glassStyle = 1;
    float glassRefraction = 1.0f;
    int photoFilterMode = 0;
    Color photoAuraColor = Color.white;

    public bool HasActiveGlass { get { return bridge != null && bridge.IsReady; } }

    public void SetPhotoFilter(int mode, Color auraColor)
    {
        photoFilterMode = Mathf.Clamp(mode, 0, 3);
        photoAuraColor = auraColor;
    }

    public void SetMenuGlass(bool open, Rect rect)
    {
        SetMenuGlass(open, rect, 1, 1.0f);
    }

    public void SetMenuGlass(bool open, Rect rect, int style, float refraction)
    {
        glassOpen = open;
        glassRect = rect;
        glassStyle = style == 0 ? 0 : 1;
        glassRefraction = Mathf.Clamp(refraction, 0.2f, 2.0f);
    }

    public void Setup(Camera targetCamera, Light mainSun, string hlslPath, LuzConfig config)
    {
        cam = targetCamera;
        sun = mainSun;
        cfg = config;
        if (!cam) return;

        oldDepthMode = cam.depthTextureMode;
        cam.depthTextureMode = oldDepthMode | DepthTextureMode.DepthNormals;

        bridge = new ShaderBridge(hlslPath);
        EnsureRenderTextures(Math.Max(1, cam.pixelWidth), Math.Max(1, cam.pixelHeight));
        AttachDepthCommandBuffer();
        if (renderScale) renderScale.Detach();
        renderScale = RenderScale.Attach(cam, cfg);
        initialized = true;
    }

    float currentRain;
    float currentWetness;
    float currentSnow;
    GameObject snowObj;
    ParticleSystem snowPS;
    Material snowMat;
    Texture2D snowTex;
    SnowTrail snowTrail;
    float weatherTimer;
    bool weatherTimerInit;
    float lightningTimer = 7f;
    float lightningAge = 99f;
    float lightningFlash;

    public float CurrentRain { get { return currentRain; } }
    public float LightningFlash { get { return lightningFlash; } }

    GameObject rainObj;
    ParticleSystem rainPS;
    GameObject farRainObj;
    ParticleSystem farRainPS;
    GameObject mistObj;
    ParticleSystem mistPS;
    GameObject splashObj;
    ParticleSystem splashPS;
    Material rainMat;
    Material farRainMat;
    Material mistMat;
    Material splashMat;
    Texture2D rainDropTex;
    Texture2D mistTex;
    Texture2D splashTex;

    static Texture2D CreateRainDropTex()
    {
        const int w = 16, h = 64;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;
        var pixels = new Color32[w * h];
        for (int y = 0; y < h; y++)
        {
            float v = y / (float)(h - 1);
            float vert;
            if (v < 0.25f)
            {
                float t = v / 0.25f;
                vert = t * t * (3f - 2f * t);
            }
            else
            {
                float t = 1f - (v - 0.25f) / 0.75f;
                vert = Mathf.Pow(Mathf.Clamp01(t), 1.45f);
            }
            for (int x = 0; x < w; x++)
            {
                float u = x / (float)(w - 1);
                float horiz = Mathf.Pow(Mathf.Clamp01(1f - Mathf.Abs(u - 0.5f) * 2f), 1.85f);
                byte a = (byte)Mathf.Clamp(Mathf.RoundToInt(horiz * vert * 255f), 0, 255);
                pixels[y * w + x] = new Color32(228, 240, 255, a);
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply(false, true);
        return tex;
    }

    static Texture2D CreateMistTex()
    {
        const int s = 64;
        var tex = new Texture2D(s, s, TextureFormat.RGBA32, false);
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;
        var pixels = new Color32[s * s];
        for (int y = 0; y < s; y++)
        {
            float dy = (y / (float)(s - 1)) * 2f - 1f;
            for (int x = 0; x < s; x++)
            {
                float dx = (x / (float)(s - 1)) * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float soft = Mathf.Pow(Mathf.Clamp01(1f - r), 2.2f);
                byte a = (byte)Mathf.Clamp(Mathf.RoundToInt(soft * 255f), 0, 255);
                pixels[y * s + x] = new Color32(195, 212, 235, a);
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply(false, true);
        return tex;
    }

    static Texture2D CreateSplashTex()
    {
        const int s = 32;
        var tex = new Texture2D(s, s, TextureFormat.RGBA32, false);
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;
        var pixels = new Color32[s * s];
        for (int y = 0; y < s; y++)
        {
            float dy = (y / (float)(s - 1)) * 2f - 1f;
            for (int x = 0; x < s; x++)
            {
                float dx = (x / (float)(s - 1)) * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float ring = Mathf.Exp(-Mathf.Pow((r - 0.62f) / 0.17f, 2f));
                float core = Mathf.Clamp01(1f - r / 0.36f) * 0.38f;
                float edgeFade = 1f - Mathf.Clamp01((r - 0.82f) / 0.18f);
                float alpha = Mathf.Clamp01((ring + core) * edgeFade);
                byte a = (byte)Mathf.Clamp(Mathf.RoundToInt(alpha * 255f), 0, 255);
                pixels[y * s + x] = new Color32(232, 244, 255, a);
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply(false, true);
        return tex;
    }

    static void ConfigureRainEmitter(
        GameObject go,
        ParticleSystem ps,
        Vector3 boxSize,
        float lifetime,
        float size,
        int maxPart,
        float lenScale,
        Material mat)
    {
        go.transform.rotation = Quaternion.identity; // ZERO rotacao: X=largura, Y=altura, Z=profundidade real 360 graus!
        ps.simulationSpace = ParticleSystemSimulationSpace.World;
        ps.startLifetime = lifetime;
        ps.startSpeed = 0f; // velocidade controlada 100% em World Space pelo velocityOverLifetime
        ps.startSize = size;
        ps.startColor = Color.white;
        ps.maxParticles = maxPart;
        ps.gravityModifier = 0f;

        var shape = ps.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Box;
        shape.box = boxSize;

        var vol = ps.velocityOverLifetime;
        vol.enabled = true;
        vol.space = ParticleSystemSimulationSpace.World;
        vol.x = new ParticleSystem.MinMaxCurve(-5.5f);
        vol.y = new ParticleSystem.MinMaxCurve(-36f);
        vol.z = new ParticleSystem.MinMaxCurve(-3.0f);

        var renderer = go.GetComponent<ParticleSystemRenderer>();
        renderer.renderMode = ParticleSystemRenderMode.Stretch;
        renderer.cameraVelocityScale = 0f;
        renderer.velocityScale = 0.042f;
        renderer.lengthScale = lenScale;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        if (mat) renderer.material = mat;

        var em = ps.emission;
        em.enabled = true;
        em.rate = new ParticleSystem.MinMaxCurve(0f);
    }

    static void SetTint(Material m, Color c)
    {
        if (!m) return;
        if (m.HasProperty("_TintColor")) m.SetColor("_TintColor", c);
        else if (m.HasProperty("_Color")) m.SetColor("_Color", c);
    }

    void EnsureRain3D()
    {
        if (rainPS || !cam) return;

        Shader sh = Shader.Find("Particles/Alpha Blended");
        if (!sh) sh = Shader.Find("Sprites/Default");

        if (!rainDropTex) rainDropTex = CreateRainDropTex();
        if (!mistTex) mistTex = CreateMistTex();
        if (!splashTex) splashTex = CreateSplashTex();

        if (sh)
        {
            rainMat = new Material(sh) { mainTexture = rainDropTex };
            SetTint(rainMat, new Color(0.56f, 0.62f, 0.72f, 0.52f));

            farRainMat = new Material(sh) { mainTexture = rainDropTex };
            SetTint(farRainMat, new Color(0.52f, 0.58f, 0.68f, 0.38f));

            mistMat = new Material(sh) { mainTexture = mistTex };
            SetTint(mistMat, new Color(0.46f, 0.52f, 0.62f, 0.14f));

            splashMat = new Material(sh) { mainTexture = splashTex };
            SetTint(splashMat, new Color(0.60f, 0.68f, 0.78f, 0.56f));
        }

        // 1. Camada Proxima/Media 360 graus ao redor do jogador e camera (76m x 10m x 76m)
        rainObj = new GameObject("Farewell_RainNear");
        rainPS = rainObj.AddComponent<ParticleSystem>();
        ConfigureRainEmitter(rainObj, rainPS, new Vector3(76f, 10f, 76f), 0.95f, 0.028f, 5500, 6.2f, rainMat);

        // 2. Camada Mapa Inteiro / Vale Distante (220m x 22m x 220m cobrindo o cenario todo!)
        farRainObj = new GameObject("Farewell_RainFar");
        farRainPS = farRainObj.AddComponent<ParticleSystem>();
        ConfigureRainEmitter(farRainObj, farRainPS, new Vector3(220f, 22f, 220f), 1.45f, 0.072f, 5000, 8.8f, farRainMat);

        // 3. Rajadas de nevoa/cortina de tempestade 3D varrendo o mapa com o vento
        mistObj = new GameObject("Farewell_StormMist");
        mistPS = mistObj.AddComponent<ParticleSystem>();
        mistObj.transform.rotation = Quaternion.identity;
        mistPS.simulationSpace = ParticleSystemSimulationSpace.World;
        mistPS.startLifetime = 3.4f;
        mistPS.startSpeed = 0f;
        mistPS.startSize = 24f;
        mistPS.startColor = new Color(0.75f, 0.82f, 0.92f, 0.65f);
        mistPS.maxParticles = 110;
        mistPS.gravityModifier = 0f;
        var mShape = mistPS.shape;
        mShape.enabled = true;
        mShape.shapeType = ParticleSystemShapeType.Box;
        mShape.box = new Vector3(150f, 16f, 150f);
        var mVol = mistPS.velocityOverLifetime;
        mVol.enabled = true;
        mVol.space = ParticleSystemSimulationSpace.World;
        mVol.x = new ParticleSystem.MinMaxCurve(-15f);
        mVol.y = new ParticleSystem.MinMaxCurve(-1.6f);
        mVol.z = new ParticleSystem.MinMaxCurve(-8.5f);
        var mCol = mistPS.colorOverLifetime;
        mCol.enabled = true;
        var mGrad = new Gradient();
        mGrad.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.85f, 0.3f), new GradientAlphaKey(0.85f, 0.7f), new GradientAlphaKey(0f, 1f) }
        );
        mCol.color = new ParticleSystem.MinMaxGradient(mGrad);
        var mRen = mistObj.GetComponent<ParticleSystemRenderer>();
        mRen.renderMode = ParticleSystemRenderMode.Billboard;
        mRen.shadowCastingMode = ShadowCastingMode.Off;
        mRen.receiveShadows = false;
        if (mistMat) mRen.material = mistMat;
        var mEm = mistPS.emission;
        mEm.enabled = true;
        mEm.rate = new ParticleSystem.MinMaxCurve(0f);

        // 4. Splashes densos no chao ao redor de toda a area (44m x 44m)
        splashObj = new GameObject("Farewell_RainSplash");
        splashPS = splashObj.AddComponent<ParticleSystem>();
        splashObj.transform.rotation = Quaternion.identity;
        splashPS.simulationSpace = ParticleSystemSimulationSpace.World;
        splashPS.startLifetime = 0.24f;
        splashPS.startSpeed = 0f;
        splashPS.startSize = 0.30f;
        splashPS.startColor = new Color(0.82f, 0.90f, 1.0f, 0.52f);
        splashPS.maxParticles = 1100;
        splashPS.gravityModifier = 0f;

        var sShape = splashPS.shape;
        sShape.enabled = true;
        sShape.shapeType = ParticleSystemShapeType.Box;
        sShape.box = new Vector3(44f, 0.35f, 44f);

        var sol = splashPS.sizeOverLifetime;
        sol.enabled = true;
        sol.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.30f, 1f, 1.35f));

        var col = splashPS.colorOverLifetime;
        col.enabled = true;
        var grad = new Gradient();
        grad.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.65f, 0.45f), new GradientAlphaKey(0f, 1f) }
        );
        col.color = new ParticleSystem.MinMaxGradient(grad);

        var sRenderer = splashObj.GetComponent<ParticleSystemRenderer>();
        sRenderer.renderMode = ParticleSystemRenderMode.HorizontalBillboard;
        sRenderer.shadowCastingMode = ShadowCastingMode.Off;
        sRenderer.receiveShadows = false;
        if (splashMat) sRenderer.material = splashMat;

        var sEm = splashPS.emission;
        sEm.enabled = true;
        sEm.rate = new ParticleSystem.MinMaxCurve(0f);
    }

    static void SetEmissionRate(ParticleSystem ps, float rate)
    {
        if (!ps) return;
        var em = ps.emission;
        em.rate = new ParticleSystem.MinMaxCurve(rate);
    }

    static void SetFallVelocity(ParticleSystem ps, float vx, float vy, float vz)
    {
        if (!ps) return;
        var vol = ps.velocityOverLifetime;
        vol.x = new ParticleSystem.MinMaxCurve(vx);
        vol.y = new ParticleSystem.MinMaxCurve(vy);
        vol.z = new ParticleSystem.MinMaxCurve(vz);
    }

    // Neve da missao: flocos lentos em volta da camera; o acumulo no chao e feito no shader.
    void UpdateSnow3D()
    {
        if (currentSnow <= 0.01f || !cam)
        {
            SetEmissionRate(snowPS, 0f);
            return;
        }
        if (!snowPS)
        {
            Shader sh = Shader.Find("Particles/Alpha Blended");
            if (!sh) sh = Shader.Find("Sprites/Default");
            if (!sh) return;
            if (!snowTex) snowTex = CreateMistTex();
            if (!snowMat)
            {
                snowMat = new Material(sh) { mainTexture = snowTex };
                SetTint(snowMat, new Color(0.62f, 0.66f, 0.72f, 0.75f));
            }
            snowObj = new GameObject("Farewell_Snow");
            snowPS = snowObj.AddComponent<ParticleSystem>();
            ConfigureRainEmitter(snowObj, snowPS, new Vector3(46f, 12f, 46f), 7f, 0.085f, 6000, 1f, snowMat);
            snowObj.GetComponent<ParticleSystemRenderer>().renderMode = ParticleSystemRenderMode.Billboard;
            var vol = snowPS.velocityOverLifetime;
            vol.x = new ParticleSystem.MinMaxCurve(-1.6f, 0.4f);
            vol.y = new ParticleSystem.MinMaxCurve(-2.6f, -1.5f);
            vol.z = new ParticleSystem.MinMaxCurve(-1.1f, 0.6f);
        }
        snowObj.transform.position = cam.transform.position + Vector3.up * 7f;
        SetEmissionRate(snowPS, currentSnow * 850f);
        if (!snowPS.isPlaying) snowPS.Play();
    }

    void UpdateRain3D()
    {
        if (currentRain <= 0.01f || cfg == null || !cfg.RainParticles)
        {
            SetEmissionRate(rainPS, 0f);
            SetEmissionRate(farRainPS, 0f);
            SetEmissionRate(mistPS, 0f);
            SetEmissionRate(splashPS, 0f);
            return;
        }
        EnsureRain3D();
        if (!rainPS || !cam) return;

        Transform ct = cam.transform;
        Vector3 flatFwd = ct.forward;
        flatFwd.y = 0f;
        if (flatFwd.sqrMagnitude > 0.001f) flatFwd.Normalize();
        else flatFwd = Vector3.forward;

        // Vento aumenta conforme a intensidade (Chuva Fraca = quase vertical, Tempestade = vento forte inclinado)
        float windScale = Mathf.Lerp(0.25f, 1.35f, currentRain);
        float fallSpeed = Mathf.Lerp(-28f, -40f, currentRain);
        SetFallVelocity(rainPS, -6.5f * windScale, fallSpeed, -3.6f * windScale);
        SetFallVelocity(farRainPS, -7.5f * windScale, fallSpeed * 1.08f, -4.2f * windScale);

        // Cobertura 360 graus perto + cobertura gigante no mapa inteiro
        rainObj.transform.position = ct.position + flatFwd * 12f + Vector3.up * 17f;
        SetEmissionRate(rainPS, currentRain * 4200f);
        if (!rainPS.isPlaying) rainPS.Play();

        if (farRainPS && farRainObj)
        {
            farRainObj.transform.position = ct.position + flatFwd * 52f + Vector3.up * 30f;
            SetEmissionRate(farRainPS, currentRain * 3600f);
            if (!farRainPS.isPlaying) farRainPS.Play();
        }

        if (mistPS && mistObj)
        {
            mistObj.transform.position = ct.position + flatFwd * 38f + Vector3.up * 7f;
            float mistFactor = Mathf.Clamp01((currentRain - 0.42f) / 0.58f);
            SetEmissionRate(mistPS, mistFactor * 30f);
            if (mistFactor > 0.01f && !mistPS.isPlaying) mistPS.Play();
        }

        if (splashPS && splashObj)
        {
            Vector3 probeOrigin = ct.position + flatFwd * 10f + Vector3.up * 4.0f;
            RaycastHit hit;
            float groundY = Physics.Raycast(probeOrigin, Vector3.down, out hit, 25f)
                ? hit.point.y + 0.05f
                : ct.position.y - 1.5f;
            splashObj.transform.position = new Vector3(probeOrigin.x, groundY, probeOrigin.z);
            SetEmissionRate(splashPS, currentRain * 780f);
            if (!splashPS.isPlaying) splashPS.Play();
        }
    }

    void UpdateWeather()
    {
        if (cfg == null) return;
        float dt = Time.deltaTime;
        if (cfg.WeatherAuto)
        {
            if (!weatherTimerInit)
            {
                weatherTimer = UnityEngine.Random.Range(Mathf.Max(0.5f, cfg.RainMinMinutes), Mathf.Max(cfg.RainMinMinutes + 0.5f, cfg.RainMaxMinutes)) * 60f;
                weatherTimerInit = true;
            }
            weatherTimer -= dt;
            if (weatherTimer <= 0f)
            {
                cfg.WeatherMode = cfg.WeatherMode == 0 ? UnityEngine.Random.Range(1, 4) : 0;
                weatherTimer = UnityEngine.Random.Range(Mathf.Max(0.5f, cfg.RainMinMinutes), Mathf.Max(cfg.RainMinMinutes + 0.5f, cfg.RainMaxMinutes)) * 60f;
            }
        }

        float targetRain = cfg.WeatherMode == 1 ? 0.36f : (cfg.WeatherMode == 2 ? 0.76f : (cfg.WeatherMode == 3 ? 1.0f : 0f));

        // A chuva engrossa em ~3 s. O chao molha antes e as pocas enchem aos poucos ate completar:
        // chuva fraca ~70 s, forte ~40 s, tempestade ~25 s. Depois da chuva, secam em ate ~2 min.
        bool snowing = Missoes.Snow;
        currentSnow = Mathf.MoveTowards(currentSnow, snowing ? 1f : 0f, dt * 0.2f);
        if (snowing && dt <= 0f) currentSnow = 1f; // religar o visual com o jogo parado (modo foto) nao pode apagar a neve
        if (snowing) targetRain = 0f;
        currentRain = Mathf.MoveTowards(currentRain, targetRain, dt * 0.35f);
        float targetWet = targetRain > 0.05f ? Mathf.Clamp01(0.32f + targetRain * 0.68f) : 0f;
        float wetRate = targetWet > currentWetness ? (cfg.WeatherMode == 3 ? 0.040f : (cfg.WeatherMode == 2 ? 0.021f : 0.008f)) : 0.0083f;
        currentWetness = Mathf.MoveTowards(currentWetness, targetWet, dt * wetRate);

        // Relampagos ocasionais no modo Tempestade (modo 3)
        if (cfg.WeatherMode == 3 && currentRain > 0.75f)
        {
            lightningTimer -= dt;
            if (lightningTimer <= 0f)
            {
                lightningAge = 0f;
                lightningTimer = UnityEngine.Random.Range(6.5f, 15.0f);
            }
        }
        if (lightningAge < 1.2f)
        {
            lightningAge += dt;
            // Pulso duplo realista de relampago
            float p1 = Mathf.Exp(-Mathf.Pow((lightningAge - 0.05f) / 0.045f, 2f));
            float p2 = Mathf.Exp(-Mathf.Pow((lightningAge - 0.19f) / 0.075f, 2f)) * 0.72f;
            lightningFlash = Mathf.Clamp01(p1 + p2);
        }
        else
        {
            lightningFlash = 0f;
        }

        UpdateRain3D();
        UpdateSnow3D();
    }

    public void UpdateConfig(LuzConfig config)
    {
        cfg = config;
        if (renderScale) renderScale.UpdateConfig(config);
    }

    public bool ReloadShader()
    {
        return bridge != null && bridge.RequestReload();
    }

    public void TrimTexturesForMemoryPressure()
    {
        upscaler.TrimForMemoryPressure();
    }

    void EnsureRenderTextures(int w, int h)
    {
        if (rtOutput && rtOutput.width == w && rtOutput.height == h)
        {
            // Ao entrar ou sair da tela cheia a Unity pode soltar as texturas sem destruir os objetos.
            if (!rtOutput.IsCreated()) rtOutput.Create();
            if (rtDepthNormals && !rtDepthNormals.IsCreated()) rtDepthNormals.Create();
            return;
        }
        ReleaseRenderTextures();

        rtOutput = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
        rtOutput.filterMode = FilterMode.Bilinear;
        rtOutput.Create();

        rtDepthNormals = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        rtDepthNormals.filterMode = FilterMode.Point;
        rtDepthNormals.Create();

        if (depthCmd != null) AttachDepthCommandBuffer();
    }

    void AttachDepthCommandBuffer()
    {
        if (!cam || !rtDepthNormals) return;
        if (depthCmd != null)
        {
            cam.RemoveCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, depthCmd);
            depthCmd.Dispose();
        }
        depthCmd = new CommandBuffer { name = "Farewell_DepthNormals" };
        // DeferredShading may skip AfterDepthNormalsTexture. Copy the packed
        // global while it is still bound for this camera, before post effects.
        depthCmd.Blit(BuiltinRenderTextureType.DepthNormals, rtDepthNormals);
        depthCmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
        cam.AddCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, depthCmd);
    }

    void OnPreCull()
    {
        if (initialized && cam)
            cam.depthTextureMode |= DepthTextureMode.DepthNormals;
        if (snowTrail != null) snowTrail.BuildMask();
    }

    void OnRenderImage(RenderTexture src, RenderTexture dest)
    {
        if (!initialized || bridge == null || !cam || cfg == null)
        {
            Graphics.Blit(src, dest);
            return;
        }

        EnsureRenderTextures(src.width, src.height);

        if (bridge.IsReady) upscaler.Tick(cfg, cam, bridge);
        ShaderParams p = BuildParams(src.width, src.height);
        Matrix4x4 viewProj = cam.projectionMatrix * cam.worldToCameraMatrix;
        UpdateSnowTrail(src.width, src.height);
        bridge.PrepareFrame(src, rtOutput, rtDepthNormals, ref p, viewProj);
        bridge.IssueRenderEvent();

        if (bridge.IsReady)
            Graphics.Blit(rtOutput, dest);
        else
            Graphics.Blit(src, dest);
    }

    void UpdateSnowTrail(int w, int h)
    {
        if (currentSnow <= 0.001f)
        {
            if (snowTrail == null) return;
            snowTrail.Dispose();
            snowTrail = null;
            bridge.SetSnowTextures(null, null);
            return;
        }
        if (snowTrail == null) snowTrail = new SnowTrail();
        snowTrail.Update(cam, w, h, Time.deltaTime);
        bridge.SetSnowTextures(snowTrail.Mask, snowTrail.Trail);
    }

    ShaderParams BuildParams(int w, int h)
    {
        UpdateWeather();
        Transform ct = cam.transform;
        Vector3 sunDir = sun ? -sun.transform.forward : new Vector3(0.35f, 0.72f, 0.48f).normalized;
        Color sunCol = sun ? sun.color : new Color(1f, 0.94f, 0.84f);
        float sunInt = sun ? sun.intensity : 0.9f;

        Color sky = RenderSettings.ambientSkyColor;
        float skyLum = sky.r * 0.2126f + sky.g * 0.7152f + sky.b * 0.0722f;
        float nightFactor = dryLight ? Mathf.Clamp01(1f - (drySkyLum * 1.6f + drySunInt * 0.45f))
            : Mathf.Clamp01(1f - (skyLum * 1.6f + sunInt * 0.45f));

        Vector3 sunWorldFar = ct.position + sunDir * 500f;
        Vector3 sunVp = cam.WorldToViewportPoint(sunWorldFar);
        float sunDotCam = Vector3.Dot(ct.forward, sunDir);
        float sunVis = (sunVp.z > 0f && sunVp.x > -0.25f && sunVp.x < 1.25f && sunVp.y > -0.25f && sunVp.y < 1.25f) ? 1f : 0f;

        float tanHalfY = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
        float tanHalfX = tanHalfY * cam.aspect;

        Color fogCol = RenderSettings.fog ? RenderSettings.fogColor : Color.Lerp(sky * 0.85f, new Color(0.05f, 0.08f, 0.16f), nightFactor);
        Vector3 sunLinear = new Vector3(
            Mathf.Pow(Mathf.Max(sunCol.r, 0f), 2.2f),
            Mathf.Pow(Mathf.Max(sunCol.g, 0f), 2.2f),
            Mathf.Pow(Mathf.Max(sunCol.b, 0f), 2.2f));
        Vector3 nightTint = new Vector3(0.38f, 0.52f, 0.85f);
        Vector3 effSun = Vector3.Lerp(sunLinear, nightTint, nightFactor * 0.75f);

        return new ShaderParams
        {
            ScreenSize = new Vector4(w, h, 1f / w, 1f / h),
            CameraParams = new Vector4(cam.nearClipPlane, cam.farClipPlane, Time.time, nightFactor),
            SunDirIntensity = new Vector4(sunDir.x, sunDir.y, sunDir.z, sunInt),
            SunColorTemp = new Vector4(effSun.x, effSun.y, effSun.z, sunVis),
            SunScreenPos = new Vector4(sunVp.x, sunVp.y, sunDotCam, sun != null ? 1f : 0.4f),
            FogColorDensity = new Vector4(fogCol.r * 0.7f, fogCol.g * 0.7f, fogCol.b * 0.7f, cfg.EnableAtmos ? cfg.AtmosScatter : 0f),
            AoParams = new Vector4(cfg.EnableAo ? cfg.AoMode : 0, cfg.AoIntensity, cfg.AoRadius, cfg.GiBounce),
            ShaderParams2 = new Vector4(cfg.EnableSsr ? cfg.SsrIntensity : 0f, cfg.EnableFresnel ? cfg.FresnelStrength : 0f, cfg.EnableSss ? cfg.SssStrength : 0f, cfg.EnableTriplanar ? cfg.TriplanarStrength : 0f),
            GradingParams = new Vector4(cfg.Exposure, cfg.Contrast, cfg.Saturation, cfg.TonemapMode),
            EffectParams = new Vector4(cfg.BloomThreshold, cfg.EnableBloom ? cfg.BloomIntensity : 0f, cfg.EnableGodRays ? cfg.GodRays : 0f, cfg.EnableSharpen ? cfg.Sharpen : 0f),
            CameraPos = new Vector4(ct.position.x, ct.position.y, ct.position.z, cfg.EnableContactShadows ? cfg.ContactShadows : 0f),
            CamRight = new Vector4(ct.right.x, ct.right.y, ct.right.z, tanHalfX),
            CamUp = new Vector4(ct.up.x, ct.up.y, ct.up.z, tanHalfY),
            CamForward = new Vector4(ct.forward.x, ct.forward.y, ct.forward.z, photoFilterMode),
            PostParams = new Vector4(cfg.EnableDof ? cfg.DofIntensity : 0f, cfg.DofFocusDist, cfg.EnableChromaticAb ? cfg.ChromaticAb : 0f, cfg.RayMarchSteps),
            Reserved1 = new Vector4(
                glassOpen ? glassStyle : 0f,
                glassOpen ? glassRefraction : 1f,
                photoFilterMode > 0 ? PackRgb24(photoAuraColor) : 0f,
                lightningFlash),
            GlassRect = glassOpen
                ? new Vector4(
                    glassRect.x * (w / (float)Mathf.Max(1, Screen.width)),
                    glassRect.y * (h / (float)Mathf.Max(1, Screen.height)),
                    glassRect.width * (w / (float)Mathf.Max(1, Screen.width)),
                    glassRect.height * (h / (float)Mathf.Max(1, Screen.height)))
                : Vector4.zero,
            GlassParams = glassOpen
                ? new Vector4(1f, 24f * Mathf.Clamp(h / 1080f, 0.7f, 1.5f), 0.17f, 1.35f)
                : Vector4.zero,
            NeuralParams = new Vector4(h > Screen.height * 1.6f ? Mathf.Min(cfg.NeuralRenderMode, 2) : cfg.NeuralRenderMode, cfg.NeuralRenderMode >= 2 || cfg.EnableSharpen ? cfg.NeuralStrength : 0f, cfg.NeuralAntiAlias, 0f),
            WeatherParams = new Vector4(
                cfg.EnableEmissive ? cfg.EmissiveBoost : 0f,
                cfg.EnableVolumetricFog ? cfg.VolumetricFogDensity : 0f,
                cfg.RainParticles ? currentRain : 0f,
                currentSnow > 0.001f ? -currentSnow : cfg.EnableWetReflection ? Mathf.Max(cfg.Wetness, currentWetness) : 0f)
        };
    }

    static float PackRgb24(Color c)
    {
        int r = Mathf.Clamp(Mathf.RoundToInt(c.r * 255f), 0, 255);
        int g = Mathf.Clamp(Mathf.RoundToInt(c.g * 255f), 0, 255);
        int b = Mathf.Clamp(Mathf.RoundToInt(c.b * 255f), 0, 255);
        return (r * 65536) + (g * 256) + b;
    }

    void ReleaseRenderTextures()
    {
        if (rtOutput) { rtOutput.Release(); UnityEngine.Object.Destroy(rtOutput); rtOutput = null; }
        if (rtDepthNormals) { rtDepthNormals.Release(); UnityEngine.Object.Destroy(rtDepthNormals); rtDepthNormals = null; }
    }

    public void Cleanup()
    {
        // OnDestroy chama de novo no fim do quadro, quando a camera ja pode ter um componente novo.
        if (cleaned) return;
        cleaned = true;
        enabled = false;
        upscaler.Clear();
        if (renderScale) renderScale.Detach();
        renderScale = null;
        initialized = false;
        if (rainObj) { UnityEngine.Object.Destroy(rainObj); rainObj = null; rainPS = null; }
        if (farRainObj) { UnityEngine.Object.Destroy(farRainObj); farRainObj = null; farRainPS = null; }
        if (mistObj) { UnityEngine.Object.Destroy(mistObj); mistObj = null; mistPS = null; }
        if (splashObj) { UnityEngine.Object.Destroy(splashObj); splashObj = null; splashPS = null; }
        if (snowTrail != null) { snowTrail.Dispose(); snowTrail = null; }
        if (snowObj) { UnityEngine.Object.Destroy(snowObj); snowObj = null; snowPS = null; }
        if (snowMat) { UnityEngine.Object.Destroy(snowMat); snowMat = null; }
        if (snowTex) { UnityEngine.Object.Destroy(snowTex); snowTex = null; }
        if (rainMat) { UnityEngine.Object.Destroy(rainMat); rainMat = null; }
        if (farRainMat) { UnityEngine.Object.Destroy(farRainMat); farRainMat = null; }
        if (mistMat) { UnityEngine.Object.Destroy(mistMat); mistMat = null; }
        if (splashMat) { UnityEngine.Object.Destroy(splashMat); splashMat = null; }
        if (rainDropTex) { UnityEngine.Object.Destroy(rainDropTex); rainDropTex = null; }
        if (mistTex) { UnityEngine.Object.Destroy(mistTex); mistTex = null; }
        if (splashTex) { UnityEngine.Object.Destroy(splashTex); splashTex = null; }
        if (cam)
        {
            if (depthCmd != null)
            {
                cam.RemoveCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, depthCmd);
                depthCmd.Dispose();
                depthCmd = null;
            }
            cam.depthTextureMode = oldDepthMode;
        }
        if (bridge != null)
        {
            bridge.Dispose();
            bridge = null;
        }
        ReleaseRenderTextures();
    }

    void OnDestroy()
    {
        Cleanup();
    }
}
