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
    readonly List<Texture2D> textures = new List<Texture2D>();

    SSAOPro ao;
    bool oldAoEnabled;
    float oldLodBias;
    int oldMaxLod;
    Color oldSky, oldEquator, oldGround;
    float oldAmbientInt;
    bool active;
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

    public void TickSun(LuzConfig cfg)
    {
        if (!active || !mainSun || cfg == null) return;

        if (cfg.DayNightCycle)
        {
            float hoursPerSec = 24f / (Mathf.Max(0.5f, cfg.DayDurationMinutes) * 60f);
            cfg.TimeOfDay = (cfg.TimeOfDay + Time.deltaTime * hoursPerSec) % 24f;
            ApplyDayNightLighting(cfg);
            return;
        }

        if (!cfg.DynamicSun) return;
        if (!sunYawInit)
        {
            sunYaw = mainSun.transform.eulerAngles.y;
            sunYawInit = true;
        }
        sunYaw = (sunYaw + Time.deltaTime * cfg.SunSpeed) % 360f;
        mainSun.transform.rotation = Quaternion.Euler(cfg.SunPitch, sunYaw, 0f);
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

        mainSun.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
        mainSun.shadows = LightShadows.Soft;
        mainSun.shadowStrength = Mathf.Lerp(cfg.ShadowStrength, 0.85f, nightFactor);
        mainSun.shadowBias = 0.025f;
        mainSun.shadowNormalBias = 0.30f;

        Color dayCol = Mathf.Abs(cfg.SunTempKelvin - 6500f) < 100f ? sunBak.color : sunBak.color * KelvinToColor(cfg.SunTempKelvin);
        Color goldenCol = new Color(1.0f, 0.62f, 0.30f);
        Color moonCol = new Color(0.45f, 0.62f, 0.98f);

        Color sunCol = Color.Lerp(dayCol, goldenCol, horizon * 0.72f);
        sunCol = Color.Lerp(sunCol, moonCol, nightFactor);
        mainSun.color = sunCol;
        mainSun.intensity = sunBak.intensity * cfg.SunIntensity * Mathf.Lerp(0.38f, 1.05f, dayFactor);

        // Luz ambiente acompanha dia/noite
        RenderSettings.ambientSkyColor = Color.Lerp(new Color(0.06f, 0.09f, 0.18f), oldSky, dayFactor);
        RenderSettings.ambientEquatorColor = Color.Lerp(new Color(0.05f, 0.07f, 0.13f), oldEquator, dayFactor);
        RenderSettings.ambientGroundColor = Color.Lerp(new Color(0.03f, 0.04f, 0.07f), oldGround, dayFactor);
        RenderSettings.ambientIntensity = Mathf.Lerp(0.55f, oldAmbientInt, dayFactor);

        // Luzes do mapa (Point/Spot) ficam mais fortes e amplas a noite
        foreach (var pair in originalLights)
        {
            Light l = pair.Key;
            if (!l || l == mainSun) continue;
            if (l.type == LightType.Point || l.type == LightType.Spot)
            {
                l.range = pair.Value.range * Mathf.Lerp(1.1f, 1.55f, nightFactor);
                l.intensity = pair.Value.intensity * Mathf.Lerp(1.0f, 1.85f, nightFactor);
            }
        }
    }

    public bool ReloadShader()
    {
        return postFx && postFx.ReloadShader();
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
        if (camera != current) Restore();
        if (!active)
        {
            camera = current;
            active = true;

            // Desliga SSAOPro antigo da Unity (evita halo em barra de vida e economiza GPU; nosso HLSL faz GTAO/HBAO+/SSAO/SSGI)
            ao = camera.GetComponent<SSAOPro>();
            if (ao)
            {
                oldAoEnabled = ao.enabled;
                ao.enabled = false;
            }

            oldLodBias = QualitySettings.lodBias;
            oldMaxLod = QualitySettings.maximumLODLevel;
            oldSky = RenderSettings.ambientSkyColor;
            oldEquator = RenderSettings.ambientEquatorColor;
            oldGround = RenderSettings.ambientGroundColor;
            oldAmbientInt = RenderSettings.ambientIntensity;

            CaptureAndConfigureLights(cfg);

            string hlslPath = Path.Combine(Path.Combine(Application.dataPath, "Plugins"), "LuzDaDupla.hlsl");
            postFx = camera.gameObject.GetComponent<LuzPostFX>();
            if (!postFx) postFx = camera.gameObject.AddComponent<LuzPostFX>();
            postFx.Setup(camera, mainSun, hlslPath, cfg);

            Debug.Log("[Luz] Visual v3 ativo: " + current.actualRenderingPath + " sun=" + (mainSun ? mainSun.name : "nenhum"));
        }
        else
        {
            UpdateLightsLive(cfg);
            if (postFx) postFx.UpdateConfig(cfg);
        }

        // Atualiza qualidade das sombras CSM conforme o menu (sem forcar lodBias=4 silenciosamente)
        QualitySettings.shadowDistance = cfg.ShadowDistance;
        QualitySettings.shadowCascades = cfg.ShadowCascades;
        QualitySettings.shadowResolution = (ShadowResolution)Mathf.Clamp(cfg.ShadowRes, 0, 3);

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
                    if (!variants.ContainsKey(mat)) variants.Add(mat, CreateMaterial(mat, name));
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

    void CaptureAndConfigureLights(LuzConfig cfg)
    {
        mainSun = null;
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
        if (cfg.DayNightCycle && mainSun)
        {
            ApplyDayNightLighting(cfg);
            return;
        }
        Color tempTint = Mathf.Abs(cfg.SunTempKelvin - 6500f) < 100f ? Color.white : KelvinToColor(cfg.SunTempKelvin);
        foreach (var pair in originalLights)
        {
            Light l = pair.Key;
            if (!l) continue;
            LightBackup b = pair.Value;

            if (l == mainSun)
            {
                l.shadows = LightShadows.Soft;
                l.shadowStrength = cfg.ShadowStrength;
                l.shadowBias = 0.025f;
                l.shadowNormalBias = 0.30f;
                l.intensity = b.intensity * cfg.SunIntensity;
                l.color = tempTint == Color.white ? b.color : b.color * tempTint;
            }
            else if (l.type == LightType.Point || l.type == LightType.Spot)
            {
                l.range = b.range * 1.2f;
            }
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

    Material CreateMaterial(Material source, string name)
    {
        var mat = new Material(source);
        bool metal = name.Contains("crescentrose") || name.Contains("weapon") || name == "myrt";
        Shader standard = Shader.Find("Standard");

        if (metal && standard && standard.isSupported && source.mainTexture)
        {
            mat.shader = standard;
            mat.shaderKeywords = new[] { "_ALPHATEST_ON", "_NORMALMAP" };
            mat.SetFloat("_Mode", 1);
            mat.SetFloat("_Cutoff", 0.32f);
            mat.SetFloat("_Metallic", 0.55f);
            mat.SetFloat("_Glossiness", 0.72f);
            mat.SetColor("_Color", new Color(0.95f, 0.95f, 0.96f, 1f));
            mat.renderQueue = 2450;
        }
        else
        {
            if (mat.HasProperty("_RampSmooth")) mat.SetFloat("_RampSmooth", 0.30f);
            if (mat.HasProperty("_RampThreshold")) mat.SetFloat("_RampThreshold", 0.40f);
            if (mat.HasProperty("_SColor"))
                mat.SetColor("_SColor", new Color(0.52f, 0.49f, 0.56f, 1f));
            if (mat.HasProperty("_HColor"))
                mat.SetColor("_HColor", new Color(1.00f, 0.99f, 0.97f, 1f));
            if (mat.HasProperty("_Color"))
                mat.SetColor("_Color", new Color(0.98f, 0.97f, 0.96f, 1f));
        }

        if (mat.HasProperty("_BumpMap") && mat.mainTexture && (name.Contains("ruby") || metal))
        {
            try
            {
                float t0 = Time.realtimeSinceStartup;
                var bump = Detail(mat.mainTexture, metal);
                textures.Add(bump);
                mat.SetTexture("_BumpMap", bump);
                if (!metal && mat.HasProperty("_Mask1"))
                {
                    var mask = HairLight(mat.mainTexture);
                    textures.Add(mask);
                    mat.SetTexture("_Mask1", mask);
                    mat.SetColor("_IllumColor", new Color(0.11f, 0.08f, 0.07f));
                }
                mat.EnableKeyword("TCP2_BUMP");
                float ms = (Time.realtimeSinceStartup - t0) * 1000f;
                if (ms > 2f) Debug.Log("[Luz] CreateMaterial " + name + " (" + ms.ToString("F1") + " ms)");
            }
            catch (Exception e) { Debug.LogWarning("[Luz] normal " + e.Message); }
        }
        return mat;
    }

    static Texture2D HairLight(Texture source)
    {
        var mask = Read(source, 512);
        var pixels = mask.GetPixels32();
        for (int i = 0; i < pixels.Length; i++)
        {
            Color32 c = pixels[i];
            float tint = c.r > c.g * 1.6f && c.g < 60 && c.r < 135 ? 0.32f : 0.02f;
            byte value = (byte)(255 * tint * Mathf.Clamp01(1 - Mathf.Abs(c.r - 60) / 90f));
            pixels[i] = new Color32(value, value, value, value);
        }
        mask.SetPixels32(pixels);
        mask.Apply(true, true);
        return mask;
    }

    static Texture2D Detail(Texture source, bool metal)
    {
        const int size = 512;
        var result = Read(source, size);
        var pixels = result.GetPixels32();
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int i = y * size + x;
                Color32 c = pixels[i];
                bool fabric = c.r < 85 || (c.r > c.g * 1.8f && c.g < 75);
                float strength = metal ? 6 : fabric ? 9 : 0;
                float dx = Mathf.Sin(x * 1.57f + 0.3f * Mathf.Sin(y * 0.11f));
                float dy = Mathf.Sin(y * 1.57f + 0.35f * Mathf.Sin(x * 0.1f));
                if (metal) dx = Mathf.Sin(x * 0.2f);
                byte nx = (byte)(128 + strength * dx);
                byte ny = (byte)(128 + strength * dy);
                pixels[i] = new Color32(nx, ny, 254, nx);
            }
        result.SetPixels32(pixels);
        result.Apply(true, true);
        return result;
    }

    static Texture2D Read(Texture source, int size)
    {
        var previous = RenderTexture.active;
        var temp = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32);
        var result = new Texture2D(size, size, TextureFormat.RGBA32, true, true);
        try
        {
            Graphics.Blit(source, temp);
            RenderTexture.active = temp;
            result.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            return result;
        }
        catch
        {
            UnityEngine.Object.Destroy(result);
            throw;
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(temp);
        }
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

        if (ao)
        {
            ao.enabled = oldAoEnabled;
            ao = null;
        }
        QualitySettings.lodBias = oldLodBias;
        QualitySettings.maximumLODLevel = oldMaxLod;
        RenderSettings.ambientSkyColor = oldSky;
        RenderSettings.ambientEquatorColor = oldEquator;
        RenderSettings.ambientGroundColor = oldGround;
        RenderSettings.ambientIntensity = oldAmbientInt;

        foreach (var pair in originalMats)
            if (pair.Key) pair.Key.sharedMaterials = pair.Value;
        foreach (Material mat in variants.Values) UnityEngine.Object.Destroy(mat);
        foreach (Texture2D tex in textures) UnityEngine.Object.Destroy(tex);
        textures.Clear();
        originalMats.Clear();
        processedPlayers.Clear();
        variants.Clear();
        active = false;
        camera = null;
    }
}

internal sealed class LuzPostFX : MonoBehaviour
{
    Camera cam;
    Light sun;
    LuzConfig cfg;
    ShaderBridge bridge;
    CommandBuffer depthCmd;
    RenderTexture rtOutput, rtDepthNormals;
    DepthTextureMode oldDepthMode;
    bool initialized;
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
        initialized = true;
    }

    public void UpdateConfig(LuzConfig config)
    {
        cfg = config;
    }

    public bool ReloadShader()
    {
        return bridge != null && bridge.RequestReload();
    }

    void EnsureRenderTextures(int w, int h)
    {
        if (rtOutput && rtOutput.width == w && rtOutput.height == h) return;
        ReleaseRenderTextures();

        rtOutput = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
        rtOutput.filterMode = FilterMode.Bilinear;
        rtOutput.Create();

        rtDepthNormals = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
        rtDepthNormals.filterMode = FilterMode.Point;
        rtDepthNormals.Create();

        if (depthCmd != null) AttachDepthCommandBuffer();
    }

    void AttachDepthCommandBuffer()
    {
        if (!cam || !rtDepthNormals) return;
        if (depthCmd != null)
        {
            cam.RemoveCommandBuffer(CameraEvent.AfterDepthNormalsTexture, depthCmd);
            depthCmd.Dispose();
        }
        depthCmd = new CommandBuffer { name = "LuzDaDupla_DepthNormals" };
        depthCmd.Blit(BuiltinRenderTextureType.DepthNormals, rtDepthNormals);
        cam.AddCommandBuffer(CameraEvent.AfterDepthNormalsTexture, depthCmd);
    }

    void OnRenderImage(RenderTexture src, RenderTexture dest)
    {
        if (!initialized || bridge == null || !cam || cfg == null)
        {
            Graphics.Blit(src, dest);
            return;
        }

        EnsureRenderTextures(src.width, src.height);

        ShaderParams p = BuildParams(src.width, src.height);
        bridge.PrepareFrame(src, rtOutput, rtDepthNormals, ref p);
        GL.IssuePluginEvent(bridge.CallbackPtr, 1);

        if (bridge.IsReady)
            Graphics.Blit(rtOutput, dest);
        else
            Graphics.Blit(src, dest);
    }

    ShaderParams BuildParams(int w, int h)
    {
        Transform ct = cam.transform;
        Vector3 sunDir = sun ? -sun.transform.forward : new Vector3(0.35f, 0.72f, 0.48f).normalized;
        Color sunCol = sun ? sun.color : new Color(1f, 0.94f, 0.84f);
        float sunInt = sun ? sun.intensity : 0.9f;

        Color sky = RenderSettings.ambientSkyColor;
        float skyLum = sky.r * 0.2126f + sky.g * 0.7152f + sky.b * 0.0722f;
        float nightFactor = Mathf.Clamp01(1f - (skyLum * 1.6f + sunInt * 0.45f));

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
            SunScreenPos = new Vector4(sunVp.x, 1f - sunVp.y, sunDotCam, sun != null ? 1f : 0.4f),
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
                0f),
            GlassRect = glassOpen
                ? new Vector4(
                    glassRect.x * (w / (float)Mathf.Max(1, Screen.width)),
                    glassRect.y * (h / (float)Mathf.Max(1, Screen.height)),
                    glassRect.width * (w / (float)Mathf.Max(1, Screen.width)),
                    glassRect.height * (h / (float)Mathf.Max(1, Screen.height)))
                : Vector4.zero,
            GlassParams = glassOpen
                ? new Vector4(1f, 24f * Mathf.Clamp(h / 1080f, 0.7f, 1.5f), 0.17f, 1.35f)
                : Vector4.zero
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
        initialized = false;
        if (cam)
        {
            if (depthCmd != null)
            {
                cam.RemoveCommandBuffer(CameraEvent.AfterDepthNormalsTexture, depthCmd);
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
