// Farewell.hlsl v3 — Oclusao (SSAO/GTAO/HBAO+/SSGI), SSR, Fresnel, SSS, Triplanar,
//                      Volumetric God Rays, Tonemapping (ACES/Uncharted2/Neutral), DoF, CA e CAS.
// Compilado em runtime pelo D3DCompiler_47.dll (vs_5_0 / ps_5_0 / cs_5_0).

Texture2D    Tex0 : register(t0);
Texture2D    Auxiliary : register(t2);
Texture2D    Tex1 : register(t1);
SamplerState Samp : register(s0);

cbuffer Params : register(b0)
{
    float4 ScreenSize;      // w, h, 1/w, 1/h
    float4 CameraParams;    // near, far, time, nightFactor
    float4 SunDirIntensity; // sunDirWorld.xyz, sunIntensity
    float4 SunColorTemp;    // sunColor.rgb, sunScreenVisible
    float4 SunScreenPos;    // sunUv.xy, sunDotCam, isOutdoor
    float4 FogColorDensity; // fogColor.rgb, atmosScatter
    float4 AoParams;        // aoMode (0..4), aoIntensity, aoRadius, giBounce
    float4 ShaderParams2;   // ssrIntensity, fresnelStrength, sssStrength, triplanarStrength
    float4 GradingParams;   // exposure, contrast, saturation, tonemapMode (0..3)
    float4 EffectParams;    // bloomThreshold, bloomIntensity, shaftIntensity, sharpenStrength
    float4 CameraPos;       // camPosWorld.xyz, contactShadowStrength
    float4 CamRight;        // camRight.xyz, tanHalfFovX
    float4 CamUp;           // camUp.xyz, tanHalfFovY
    float4 CamForward;      // camForward.xyz, 0
    float4 PostParams;      // dofIntensity, dofFocusDist, chromaticAb, rayMarchSteps
    float4 Reserved1;
    float4 GlassRect;       // x, y, width, height (em pixels, origem topo-esquerdo)
    float4 GlassParams;     // enabled (0/1), cornerRadiusPx, whiteTint, refractionStrength
    float4 WeatherParams;   // emissiveBoost, volumetricFogDensity, rainIntensity, wetness
    float4 NeuralParams;    // mode, strength, history confidence, previous far plane
    float4 PrevVP0, PrevVP1, PrevVP2, PrevVP3;
};

struct VSOut
{
    float4 pos : SV_POSITION;
    float2 uv  : TEXCOORD0;
};

VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.uv = uv;
    o.pos = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0);
    return o;
}

float3 ToLinear(float3 c) { return pow(max(c, 0.0), 2.2); }
float3 ToSRGB(float3 c)   { return pow(saturate(c), 1.0 / 2.2); }
float  Luma(float3 c)     { return dot(c, float3(0.2126, 0.7152, 0.0722)); }

float DecodeFloatRG(float2 enc)
{
    return dot(enc, float2(1.0, 1.0 / 255.0));
}

float3 DecodeViewNormalStereo(float4 enc4)
{
    float kScale = 1.7777;
    float3 nn = enc4.xyz * float3(2.0 * kScale, 2.0 * kScale, 0.0) + float3(-kScale, -kScale, 1.0);
    float g = 2.0 / dot(nn.xyz, nn.xyz);
    float3 n;
    n.xy = g * nn.xy;
    n.z = g - 1.0;
    return n;
}

void DecodeDepthNormal(float2 uv, out float linear01Depth, out float3 worldNormal)
{
    float4 enc = Tex1.SampleLevel(Samp, uv, 0);
    linear01Depth = DecodeFloatRG(enc.zw);
    float3 vn = DecodeViewNormalStereo(enc);
    worldNormal = normalize(vn.x * CamRight.xyz + vn.y * CamUp.xyz - vn.z * CamForward.xyz);
}

float3 ReconstructWorldPos(float2 uv, float linear01Depth)
{
    float3 viewRay = CamForward.xyz
        + (uv.x * 2.0 - 1.0) * CamRight.w * CamRight.xyz
        + (1.0 - uv.y * 2.0) * CamUp.w * CamUp.xyz;
    return CameraPos.xyz + viewRay * (linear01Depth * CameraParams.y);
}

float Hash21(float2 p)
{
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

float ValueNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = Hash21(i);
    float b = Hash21(i + float2(1.0, 0.0));
    float c = Hash21(i + float2(0.0, 1.0));
    float d = Hash21(i + float2(1.0, 1.0));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

float TriplanarNoise(float3 wp, float3 wn)
{
    float3 w = pow(abs(wn), 4.0);
    w /= max(w.x + w.y + w.z, 1e-4);
    float nX = ValueNoise(wp.yz * 1.8) * 0.65 + ValueNoise(wp.yz * 5.6) * 0.35;
    float nY = ValueNoise(wp.xz * 1.8) * 0.65 + ValueNoise(wp.xz * 5.6) * 0.35;
    float nZ = ValueNoise(wp.xy * 1.8) * 0.65 + ValueNoise(wp.xy * 5.6) * 0.35;
    return nX * w.x + nY * w.y + nZ * w.z;
}

// Oclusao de Ambiente + SSGI real (0=Off, 1=SSAO, 2=GTAO, 3=HBAO+, 4=SSGI)
void ComputeOcclusionAndGI(float2 uv, float centerDepth, float3 worldPos, float3 worldNormal, out float ao, out float3 giBounce)
{
    ao = 1.0;
    giBounce = float3(0.0, 0.0, 0.0);

    int mode = (int)(AoParams.x + 0.5);
    float intensity = AoParams.y;
    if (mode <= 0 || intensity <= 0.001) return;

    float radiusPx = clamp((AoParams.z * 26.0) / max(centerDepth * CameraParams.y * 0.14, 1.0), 3.0, 34.0);
    float angle = Hash21(uv * ScreenSize.xy) * 6.2831853;
    float s, c;
    sincos(angle, s, c);

    float occ = 0.0;
    float3 giSum = float3(0.0, 0.0, 0.0);
    float giWeight = 0.0;

    if (mode == 1) // SSAO (8 amostras em disco)
    {
        static const float2 dirs[8] = {
            float2( 1.0,  0.0), float2(-1.0,  0.0), float2( 0.0,  1.0), float2( 0.0, -1.0),
            float2( 0.7,  0.7), float2(-0.7,  0.7), float2( 0.7, -0.7), float2(-0.7, -0.7)
        };
        [unroll]
        for (int k = 0; k < 8; k++)
        {
            float2 rot = float2(dirs[k].x * c - dirs[k].y * s, dirs[k].x * s + dirs[k].y * c);
            float2 suv = uv + rot * ScreenSize.zw * radiusPx * (0.4 + 0.1 * k);
            if (suv.x < 0.0 || suv.x > 1.0 || suv.y < 0.0 || suv.y > 1.0) continue;
            float sd = DecodeFloatRG(Tex1.SampleLevel(Samp, suv, 0).zw);
            float dz = (centerDepth - sd) * CameraParams.y;
            if (dz > 0.05 && dz < 2.8)
                occ += saturate(1.0 - dz / 2.8);
        }
        ao = 1.0 - saturate((occ / 8.0) * intensity * 1.45);
    }
    else if (mode == 2 || mode == 4) // GTAO (e SSGI)
    {
        static const float2 dirs[4] = {
            float2(1.0, 0.0), float2(0.0, 1.0), float2(0.707, 0.707), float2(-0.707, 0.707)
        };
        [unroll]
        for (int d = 0; d < 4; d++)
        {
            float2 dir = float2(dirs[d].x * c - dirs[d].y * s, dirs[d].x * s + dirs[d].y * c);
            float maxH1 = 0.0;
            float maxH2 = 0.0;
            [unroll]
            for (int step = 1; step <= 2; step++)
            {
                float fracR = (float)step * 0.5;
                float2 uv1 = uv + dir * ScreenSize.zw * radiusPx * fracR;
                float2 uv2 = uv - dir * ScreenSize.zw * radiusPx * fracR;

                if (uv1.x >= 0.0 && uv1.x <= 1.0 && uv1.y >= 0.0 && uv1.y <= 1.0)
                {
                    float sd1 = DecodeFloatRG(Tex1.SampleLevel(Samp, uv1, 0).zw);
                    float3 wp1 = ReconstructWorldPos(uv1, sd1);
                    float3 v1 = wp1 - worldPos;
                    float l1 = length(v1);
                    if (l1 > 0.04 && l1 < 3.6)
                    {
                        float h1 = saturate(dot(worldNormal, v1 / l1));
                        maxH1 = max(maxH1, h1 * (1.0 - l1 / 3.6));
                        if (mode == 4)
                        {
                            float3 col1 = ToLinear(Tex0.SampleLevel(Samp, uv1, 0).rgb);
                            float lum1 = Luma(col1);
                            if (lum1 > 0.16)
                            {
                                giSum += col1 * h1 * (1.0 - l1 / 3.6);
                                giWeight += 1.0;
                            }
                        }
                    }
                }
                if (uv2.x >= 0.0 && uv2.x <= 1.0 && uv2.y >= 0.0 && uv2.y <= 1.0)
                {
                    float sd2 = DecodeFloatRG(Tex1.SampleLevel(Samp, uv2, 0).zw);
                    float3 wp2 = ReconstructWorldPos(uv2, sd2);
                    float3 v2 = wp2 - worldPos;
                    float l2 = length(v2);
                    if (l2 > 0.04 && l2 < 3.6)
                    {
                        float h2 = saturate(dot(worldNormal, v2 / l2));
                        maxH2 = max(maxH2, h2 * (1.0 - l2 / 3.6));
                        if (mode == 4)
                        {
                            float3 col2 = ToLinear(Tex0.SampleLevel(Samp, uv2, 0).rgb);
                            float lum2 = Luma(col2);
                            if (lum2 > 0.16)
                            {
                                giSum += col2 * h2 * (1.0 - l2 / 3.6);
                                giWeight += 1.0;
                            }
                        }
                    }
                }
            }
            occ += (maxH1 + maxH2) * 0.5;
        }
        ao = 1.0 - saturate((occ / 4.0) * intensity * 1.15);
        if (mode == 4 && giWeight > 0.5)
        {
            // SSGI Ray Marching adicional no hemisferio da normal (passos configuraveis)
            int rmSteps = clamp((int)(PostParams.w + 0.5), 4, 20);
            int halfSteps = max(2, rmSteps >> 1);
            float3 tangent = normalize(abs(worldNormal.y) < 0.9 ? cross(worldNormal, float3(0, 1, 0)) : cross(worldNormal, float3(1, 0, 0)));
            float3 bitangent = cross(worldNormal, tangent);
            float3 rayDirW = normalize(worldNormal + (tangent * c + bitangent * s) * 0.75);
            float2 rayUv = float2(dot(rayDirW, CamRight.xyz) / max(CamRight.w, 0.1),
                                  -dot(rayDirW, CamUp.xyz) / max(CamUp.w, 0.1));
            float2 curUv = uv;
            float2 stepUv = rayUv * 0.018;
            [loop]
            for (int r = 1; r <= halfSteps; r++)
            {
                curUv += stepUv;
                if (curUv.x < 0.01 || curUv.x > 0.99 || curUv.y < 0.01 || curUv.y > 0.99) break;
                float rd = DecodeFloatRG(Tex1.SampleLevel(Samp, curUv, 0).zw);
                float3 rwp = ReconstructWorldPos(curUv, rd);
                float dist = length(rwp - worldPos);
                if (dist > 0.15 && dist < 8.5)
                {
                    float3 rcol = ToLinear(Tex0.SampleLevel(Samp, curUv, 0).rgb);
                    float w = (1.0 - dist / 8.5) * saturate(dot(worldNormal, normalize(rwp - worldPos)));
                    giSum += rcol * w * 1.4;
                    giWeight += w;
                }
            }
            giBounce = (giSum / giWeight) * AoParams.w * 0.78;
        }
    }
    else // HBAO+ (4 direcoes x 3 passos, contraste forte nas frestas)
    {
        static const float2 dirs[4] = {
            float2(1.0, 0.0), float2(0.0, 1.0), float2(0.707, 0.707), float2(-0.707, 0.707)
        };
        [unroll]
        for (int d = 0; d < 4; d++)
        {
            float2 dir = float2(dirs[d].x * c - dirs[d].y * s, dirs[d].x * s + dirs[d].y * c);
            float top = 0.0;
            [unroll]
            for (int step = 1; step <= 3; step++)
            {
                float2 suv = uv + dir * ScreenSize.zw * radiusPx * ((float)step / 3.0);
                if (suv.x < 0.0 || suv.x > 1.0 || suv.y < 0.0 || suv.y > 1.0) continue;
                float sd = DecodeFloatRG(Tex1.SampleLevel(Samp, suv, 0).zw);
                float3 wp = ReconstructWorldPos(suv, sd);
                float3 dv = wp - worldPos;
                float dl = length(dv);
                if (dl > 0.03 && dl < 3.0)
                {
                    float nd = saturate(dot(worldNormal, dv / dl) - 0.12);
                    float atten = 1.0 - (dl / 3.0) * (dl / 3.0);
                    top = max(top, nd * atten);
                }
            }
            occ += top;
        }
        ao = pow(saturate(1.0 - (occ / 4.0) * intensity * 1.25), 1.35);
    }
}

float ComputeContactShadow(float2 uv, float centerDepth)
{
    if (SunScreenPos.z <= 0.05 || CameraPos.w <= 0.001) return 1.0;
    float2 toSun = SunScreenPos.xy - uv;
    float len = length(toSun);
    if (len < 1e-4) return 1.0;
    float2 stepDir = (toSun / len) * ScreenSize.zw * 4.5;

    float occ = 0.0;
    [unroll]
    for (int i = 1; i <= 6; i++)
    {
        float2 suv = uv + stepDir * (float)i;
        if (suv.x < 0.0 || suv.x > 1.0 || suv.y < 0.0 || suv.y > 1.0) break;
        float sd = DecodeFloatRG(Tex1.SampleLevel(Samp, suv, 0).zw);
        float diff = centerDepth - sd;
        if (diff > 0.00035 && diff < 0.0075)
            occ += (1.0 - (float)i / 7.0);
    }
    return 1.0 - saturate(occ * 0.24 * CameraPos.w);
}

float3 ComputeSSR(float2 uv, float3 worldPos, float3 worldNormal, float3 viewRay)
{
    float ssrAmt = ShaderParams2.x;
    if (ssrAmt <= 0.001) return float3(0.0, 0.0, 0.0);

    float3 refl = reflect(viewRay, worldNormal);
    if (refl.y < -0.15) return float3(0.0, 0.0, 0.0);

    float3 viewDir = -viewRay;
    float fresnel = pow(1.0 - saturate(dot(worldNormal, viewDir)), 3.0);
    if (fresnel < 0.05) return float3(0.0, 0.0, 0.0);

    // Ray Marching em Screen-Space com refinamento de profundidade
    int steps = clamp((int)(PostParams.w + 0.5), 4, 20);
    float2 reflScreen = float2(dot(refl, CamRight.xyz) / max(CamRight.w, 0.1),
                               -dot(refl, CamUp.xyz) / max(CamUp.w, 0.1));
    float2 stepUv = reflScreen * (0.28 / (float)steps);
    float rayDist = 0.0;
    float stepDist = 22.0 / (float)steps;

    float2 cur = uv;
    [loop]
    for (int k = 1; k <= steps; k++)
    {
        cur += stepUv;
        rayDist += stepDist;
        if (cur.x < 0.02 || cur.x > 0.98 || cur.y < 0.02 || cur.y > 0.98) break;
        float sd = DecodeFloatRG(Tex1.SampleLevel(Samp, cur, 0).zw);
        if (sd > 0.994)
        {
            float3 skyHit = ToLinear(Tex0.SampleLevel(Samp, cur, 0).rgb);
            return skyHit * fresnel * ssrAmt * 0.60;
        }
        float3 hitWp = ReconstructWorldPos(cur, sd);
        float sceneDist = length(hitWp - worldPos);
        if (sceneDist < rayDist && sceneDist > 0.12 && hitWp.y > worldPos.y + 0.04)
        {
            // Refinamento binario de 2 passos para acerto fino da borda
            float2 lo = cur - stepUv;
            float2 hi = cur;
            [unroll]
            for (int b = 0; b < 2; b++)
            {
                float2 mid = (lo + hi) * 0.5;
                float md = DecodeFloatRG(Tex1.SampleLevel(Samp, mid, 0).zw);
                float3 mwp = ReconstructWorldPos(mid, md);
                if (length(mwp - worldPos) < rayDist) hi = mid; else lo = mid;
            }
            float3 hitCol = ToLinear(Tex0.SampleLevel(Samp, hi, 0).rgb);
            float edge = saturate(min(min(hi.x, 1.0 - hi.x), min(hi.y, 1.0 - hi.y)) * 8.0);
            return hitCol * fresnel * ssrAmt * edge * 1.15;
        }
    }
    return float3(0.0, 0.0, 0.0);
}

float3 ComputeSunShafts(float2 uv)
{
    float vis = SunColorTemp.w * EffectParams.z * saturate(SunScreenPos.z);
    if (vis <= 0.001) return float3(0.0, 0.0, 0.0);

    float2 delta = (SunScreenPos.xy - uv) * (1.0 / 10.0) * 0.85;
    float2 cur = uv;
    float illum = 1.0;
    float3 accum = float3(0.0, 0.0, 0.0);

    [unroll]
    for (int i = 0; i < 10; i++)
    {
        cur += delta;
        if (cur.x < 0.0 || cur.x > 1.0 || cur.y < 0.0 || cur.y > 1.0) break;
        float d = DecodeFloatRG(Tex1.SampleLevel(Samp, cur, 0).zw);
        float skyMask = smoothstep(0.96, 0.996, d);
        if (skyMask > 0.01)
            accum += ToLinear(Tex0.SampleLevel(Samp, cur, 0).rgb) * skyMask * illum;
        illum *= 0.88;
    }

    float radial = saturate(1.0 - length(uv - SunScreenPos.xy) * 0.95);
    return accum * (1.0 / 10.0) * SunColorTemp.rgb * vis * radial;
}

// ============================================================
// PASS 1 — Oclusao, Sombras, SSR, Fresnel, SSS, Triplanar, Shafts
// ============================================================
float4 PSWorldLighting(VSOut i) : SV_TARGET
{
    float3 sceneSRGB = Tex0.SampleLevel(Samp, i.uv, 0).rgb;
    float3 col = ToLinear(sceneSRGB);

    float depth;
    float3 worldNormal;
    DecodeDepthNormal(i.uv, depth, worldNormal);

    // A missing packed depth texture must not light the entire frame.
    if (depth <= 0.0 && all(Tex1.Load(int3(i.pos.xy,0)).xy == 0)) return float4(col,0);
    float night = saturate(CameraParams.w);
    float3 sunDir = normalize(SunDirIntensity.xyz);
    float3 sunCol = SunColorTemp.rgb;

    float3 viewRay = normalize(CamForward.xyz
        + (i.uv.x * 2.0 - 1.0) * CamRight.w * CamRight.xyz
        + (1.0 - i.uv.y * 2.0) * CamUp.w * CamUp.xyz);

    if (depth > 0.994)
    {
        float rainSky = saturate(WeatherParams.z);
        float flashSky = saturate(Reserved1.w);
        float sunCos = saturate(dot(viewRay, sunDir));
        // Disco solar nitido + coroa Mie de dia, disco lunar prateado a noite (encobertos na tempestade)
        float sunDisc = smoothstep(0.9955, 0.9985, sunCos);
        float sunCorona = pow(sunCos, 12.0) * 0.28 + pow(sunCos, 96.0) * 0.85;
        float3 daySkySun = sunCol * (sunDisc * 2.6 + sunCorona * max(SunDirIntensity.w, 0.5)) * (1.0 - rainSky * 0.88);
        float3 nightMoon = float3(0.75, 0.86, 1.15) * (smoothstep(0.9968, 0.9988, sunCos) * 1.45 + pow(sunCos, 48.0) * 0.25) * (1.0 - rainSky * 0.82);
        col += lerp(daySkySun, nightMoon, night);
        col += ComputeSunShafts(i.uv) * 0.6 * (1.0 - rainSky * 0.80);
        if (rainSky > 0.001)
        {
            float3 stormCloud = lerp(float3(0.11, 0.14, 0.20), float3(0.05, 0.07, 0.12), night);
            float cloudNoise = ValueNoise(viewRay.xz / max(viewRay.y + 0.35, 0.12) * 1.6 + CameraParams.z * float2(0.04, 0.02));
            stormCloud *= lerp(0.78, 1.25, cloudNoise);
            col = lerp(col, stormCloud, rainSky * 0.72);
        }
        col += float3(0.65, 0.78, 1.0) * (flashSky * 0.85);
        return float4(col, 1.0);
    }

    float3 worldPos = ReconstructWorldPos(i.uv, depth);
    float3 viewDir = -viewRay;
    float worldDist = depth * CameraParams.y;

    // Mascara para nao sujar barras de vida / elementos emissivos planos
    float maxC = max(sceneSRGB.r, max(sceneSRGB.g, sceneSRGB.b));
    float minC = min(sceneSRGB.r, min(sceneSRGB.g, sceneSRGB.b));
    float sat = maxC - minC;
    float uiMask = saturate((sat - 0.55) * 4.0) * smoothstep(0.65, 0.85, maxC);

    // Pele (protege rosto dos personagens de ruido/escurecimento)
    float skinMask = saturate((sceneSRGB.r - sceneSRGB.g) * 4.5)
                   * saturate((sceneSRGB.g - sceneSRGB.b) * 3.5)
                   * smoothstep(0.28, 0.58, sceneSRGB.r)
                   * (1.0 - smoothstep(0.58, 0.85, sat));

    // 1. Microvariacao Triplanar 3D (early exit quando desligado ou longe)
    float triFade = 1.0 - smoothstep(18.0, 90.0, worldDist);
    if (ShaderParams2.w > 0.001 && triFade > 0.001)
    {
        float n = TriplanarNoise(worldPos, worldNormal);
        col *= 1.0 + (n - 0.5) * 0.14 * ShaderParams2.w * triFade * (1.0 - skinMask * 0.92) * (1.0 - uiMask);
    }

    // 2. Oclusao de Ambiente (SSAO / GTAO / HBAO+ / SSGI)
    float ao;
    float3 giBounce;
    ComputeOcclusionAndGI(i.uv, depth, worldPos, worldNormal, ao, giBounce);
    ao = lerp(ao, 1.0, max(uiMask, skinMask * 0.45));
    col *= ao;

    // 3. Sombras de Contato
    float cs = ComputeContactShadow(i.uv, depth);
    cs = lerp(cs, 1.0, max(uiMask, skinMask * 0.6));
    col *= cs;

    // 4. SSGI bounce (apenas quando modo == 4 e sem levantar pretos puros)
    col += giBounce * smoothstep(0.02, 0.25, Luma(col));

    // 5. Subsurface Scattering (folhagem + suavizacao em pele)
    float sssAmt = ShaderParams2.z;
    if (sssAmt > 0.001)
    {
        float foliageMask = saturate((sceneSRGB.g - max(sceneSRGB.r, sceneSRGB.b) * 0.92) * 5.0)
                          * smoothstep(0.05, 0.28, sceneSRGB.g);
        float backSun = pow(saturate(dot(-viewDir, sunDir)), 3.0);
        col += foliageMask * backSun * sunCol * float3(0.75, 1.05, 0.42) * 0.55 * sssAmt * (1.0 - night * 0.7);
        col += skinMask * sunCol * float3(0.12, 0.05, 0.03) * sssAmt * saturate(dot(worldNormal, sunDir) * 0.5 + 0.5);
    }

    // 6. SSR + Fresnel fisico
    col += ComputeSSR(i.uv, worldPos, worldNormal, viewRay) * (1.0 - uiMask);

    float ndv = saturate(dot(worldNormal, viewDir));
    // Grazing reflection replaces a fraction of diffuse light. A black
    // shadow receives no constant sun-colored pedestal.
    float grazing = pow(1.0 - ndv, 5.0);
    float fresnel = grazing * ShaderParams2.y * (1.0 - skinMask * 0.75) * (1.0 - uiMask);
    float3 reflectedSky = lerp(float3(0.90, 0.96, 1.0), float3(0.38, 0.52, 0.85), night);
    col = lerp(col, reflectedSky * Luma(col), fresnel * (1.0 - smoothstep(25.0,110.0,worldDist)));

    // 6b. Piso umido: absorcao uniforme e reflexo especular suave.
    float emissiveBoost = WeatherParams.x;
    float volFog = WeatherParams.y;
    float rain = saturate(WeatherParams.z);
    float wetness = saturate(WeatherParams.w);
    float lightning = saturate(Reserved1.w);

    if (wetness > 0.001)
    {
        float floorMask = smoothstep(0.55, 0.85, worldNormal.y) * (1.0 - uiMask)
                        * (1.0 - smoothstep(45.0, 125.0, worldDist));
        float film = wetness * floorMask;
        col *= 1.0 - 0.26 * film;
        float gloss = pow(saturate(dot(reflect(viewRay, worldNormal), sunDir)), 28.0);
        float wetSheen = film * (0.04 + 0.32 * pow(saturate(1.0 - ndv), 3.4));
        float3 skyLight = lerp(float3(0.48, 0.60, 0.76), float3(0.10, 0.15, 0.25), night);
        col += wetSheen * (skyLight + float3(0.65, 0.78, 1.0) * lightning)
             + film * sunCol * gloss * 0.14 * (1.0 - rain * 0.7) * (1.0 - night);
    }

    // 6c. Emissive leve (antes do Bloom para alimentar o prefilter naturalmente, sem estourar UI/pele)
    if (emissiveBoost > 0.001)
    {
        float lumLin = Luma(col);
        float emMask = smoothstep(0.52, 0.98, max(maxC, lumLin)) * (0.35 + 0.65 * sat) * (1.0 - skinMask * 0.85) * (1.0 - uiMask * 0.65);
        col += col * (emMask * emissiveBoost * 0.55);
    }

    // 7. Atmospheric Scattering apenas em longa distancia (> 45m, sem lavar perto!)
    float atmosAmt = FogColorDensity.w;
    if (atmosAmt > 0.001)
    {
        float heightFactor = exp(-max(worldPos.y - CameraPos.y + 4.0, 0.0) * 0.045);
        float distFog = 1.0 - exp(-max(worldDist - 45.0, 0.0) * 0.0055 * atmosAmt * lerp(0.55, 1.0, heightFactor));
        float3 fogCol = ToLinear(FogColorDensity.rgb);
        float sunFog = pow(saturate(dot(viewRay, sunDir)), 6.0) * (1.0 - night * 0.8);
        fogCol += sunCol * sunFog * 0.25 * SunScreenPos.w;
        col = lerp(col, fogCol, saturate(distFog * 0.75));
    }

    // 7b. Volumetric Fog + Neblina densa de Tempestade baseada em depth real
    float effVolFog = max(volFog, rain * 0.68);
    if (effVolFog > 0.001)
    {
        float storm = smoothstep(0.25, 1.0, rain);
        float vDist = saturate((worldDist - lerp(28.0, 3.0, storm)) / lerp(150.0, 82.0, storm));
        float vHeight = exp(-max(worldPos.y - CameraPos.y + 3.0, 0.0) * 0.032);
        float fogAmt = lerp(0.50, 1.0, storm) * (1.0 - exp(-vDist * vDist * (1.1 + effVolFog * 2.8))) * saturate(effVolFog) * lerp(0.68, 1.0, vHeight);
        float3 baseFogCol = lerp(ToLinear(FogColorDensity.rgb), ToLinear(float3(0.08, 0.12, 0.20)), night * 0.75);
        float3 stormFogCol = lerp(float3(0.14, 0.18, 0.25), float3(0.06, 0.09, 0.15), night) + float3(0.45, 0.56, 0.78) * (lightning * 0.65);
        float3 vFogCol = lerp(baseFogCol, stormFogCol, rain * 0.85);

        // Cortinas de chuva distantes no fundo do vale (35m..180m, ocluidas por depth real!)
        if (rain > 0.25 && worldDist > 26.0)
        {
            float sheetFade = smoothstep(26.0, 65.0, worldDist) * (1.0 - smoothstep(160.0, 260.0, worldDist));
            float2 sheetUv = float2(viewRay.x * 28.0 + viewRay.z * 18.0 + CameraParams.z * 1.8, viewRay.y * 6.0 - CameraParams.z * 9.5);
            float sheet = ValueNoise(sheetUv) * 0.6 + ValueNoise(sheetUv * 2.3) * 0.4;
            vFogCol += float3(0.12, 0.15, 0.20) * (sheet * sheetFade * rain * 0.65);
        }

        col = lerp(col, vFogCol, saturate(fogAmt * lerp(0.45, 0.72, rain)) * (1.0 - uiMask));
    }

    // 8. Sun Shafts
    col += ComputeSunShafts(i.uv) * (1.0 - rain * 0.60);

    // 9. Circle of Confusion (DoF real por profundidade: 0.0 perto, 1.0 fundo distante)
    float focusDist = max(PostParams.y, 2.0);
    float coc = smoothstep(focusDist, focusDist * 2.8, worldDist);
    return float4(max(col, 0.0), coc);
}

// ============================================================
// PASS 2 & 3 — Bloom Prefilter e Blur (1/4 Res)
// ============================================================
float4 PSBloomPrefilter(VSOut i) : SV_TARGET
{
    float2 o = ScreenSize.zw * 2.0;
    float3 c = (
        Tex0.SampleLevel(Samp, i.uv + float2(-o.x, -o.y), 0).rgb +
        Tex0.SampleLevel(Samp, i.uv + float2( o.x, -o.y), 0).rgb +
        Tex0.SampleLevel(Samp, i.uv + float2(-o.x,  o.y), 0).rgb +
        Tex0.SampleLevel(Samp, i.uv + float2( o.x,  o.y), 0).rgb
    ) * 0.25;

    float thr = EffectParams.x;
    float knee = thr * 0.5 + 1e-4;
    float br = max(c.r, max(c.g, c.b));
    float soft = clamp(br - thr + knee, 0.0, 2.0 * knee);
    soft = soft * soft / (4.0 * knee);
    float contrib = max(soft, br - thr) / max(br, 1e-4);
    return float4(max(c * contrib, 0.0), 1.0);
}

float4 Blur9(float2 uv, float2 dir)
{
    static const float w[5] = { 0.227027, 0.1945946, 0.1216216, 0.054054, 0.016216 };
    float3 sum = Tex0.SampleLevel(Samp, uv, 0).rgb * w[0];
    [unroll]
    for (int k = 1; k < 5; k++)
    {
        float2 off = dir * (float)k * 1.5;
        sum += Tex0.SampleLevel(Samp, uv + off, 0).rgb * w[k];
        sum += Tex0.SampleLevel(Samp, uv - off, 0).rgb * w[k];
    }
    return float4(sum, 1.0);
}

float4 PSBloomBlurH(VSOut i) : SV_TARGET { return Blur9(i.uv, float2(ScreenSize.z * 4.0, 0.0)); }
float4 PSBloomBlurV(VSOut i) : SV_TARGET { return Blur9(i.uv, float2(0.0, ScreenSize.w * 4.0)); }

// ============================================================
// PASS 4 — Composite: DoF + CA + CAS + Bloom + Tonemapping + Contraste/Saturacao
// ============================================================
float3 ACESFilm(float3 x)
{
    return saturate((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14));
}

float3 Uncharted2Partial(float3 x)
{
    return ((x * (0.15 * x + 0.05) + 0.004) / (x * (0.15 * x + 0.50) + 0.06)) - 0.02 / 0.30;
}

float3 Uncharted2Film(float3 x)
{
    return saturate(Uncharted2Partial(x * 2.0) / Uncharted2Partial(11.2));
}

// Full-resolution linear HDR. Alpha carries the original circle of confusion.
float3 Scene(float2 uv) { return Tex0.SampleLevel(Samp, uv, 0).rgb; }

float DetailMask(float depth, float3 c)
{
    float high = max(c.r, max(c.g, c.b));
    float sat = (high - min(c.r, min(c.g, c.b))) / max(high, 0.001);
    float uiMask = smoothstep(0.55, 0.85, sat) * smoothstep(0.38, 0.72, high);
    float dist = depth * CameraParams.y;
    float fog = max(saturate(WeatherParams.y), WeatherParams.z * 0.68)
              * smoothstep(24.0, 115.0, dist);
    fog = max(fog, 1.0 - exp(-max(dist - 45.0, 0.0) * 0.0055 * max(FogColorDensity.w, 0.0)));
    return (1.0 - smoothstep(0.97, 0.994, depth)) * (1.0 - uiMask) * (1.0 - fog);
}

// MIT License

// Copyright (c) 2019-2021 bloc97
// All rights reserved.

// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:

// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.

// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.

#pragma warning(disable:3579)
// Neural compute pipeline. OIHW float32 offsets include bias vectors.
StructuredBuffer<float> W : register(t3);
Texture2D History : register(t4);
Texture2D HistoryDN : register(t5);
RWTexture2D<float4> Output : register(u0);
RWTexture2D<float4> NextDN : register(u1);
groupshared float4 tile[324];
groupshared float4 extra1[324], extra2[324], extra3[324];

int2 Bound(int2 p) { return clamp(p, int2(0,0), int2(ScreenSize.xy)-1); }
int2 Apron(uint2 group, uint j)
{
    return Bound(int2(group*16)+int2(j%18,j/18)-1);
}
float3 InputRGB(int2 p)
{
    float3 rgb=Tex0.Load(int3(Bound(p),0)).rgb;
    return NeuralParams.x<0 ? rgb : ToSRGB(rgb);
}

// Texture jobs retain all four phases, including the bilinear source alpha.
float4 PSTexture2x(VSOut i) : SV_TARGET
{
    uint2 p=uint2(i.pos.xy);
    float4 base=Tex0.SampleLevel(Samp,i.uv,0);
    float correction=Auxiliary.Load(int3(p/2,0))[(p.y%2)*2+p.x%2];
    return float4(saturate(base.rgb+correction),base.a);
}

// Anime4K Upscale CNN x2 S. Keep the four phases packed between dispatches.
void Upscale(uint2 p, uint2 group, uint tid, uint offset, uint channels)
{
    for(uint j=tid;j<324;j+=256)
    {
        int2 q=Apron(group,j);
        tile[j]=channels==3 ? float4(InputRGB(q),0) : Tex0.Load(int3(q,0));
    }
    GroupMemoryBarrierWithGroupSync();
    if(any(p>=uint2(ScreenSize.xy))) return;
    float4 result=0;
    uint origin=tid%16+18*(tid/16);
    [unroll] for(uint k=0;k<9;k++)
    {
        float4 a=tile[origin+k%3+18*(k/3)];
        [unroll] for(uint c=0;c<channels;c++)
        {
            float v=channels==3 ? a[c%4] : max(c<4?a[c%4]:-a[c%4],0);
            [unroll] for(uint o=0;o<4;o++)
                result[o]+=v*W[offset+(o*channels+c)*9+k];
        }
    }
    [unroll] for(uint b=0;b<4;b++) result[b]+=W[offset+4*channels*9+b];
    Output[p]=result;
}
#define KERNEL(name,base,count) [numthreads(16,16,1)] void name(uint3 p:SV_DispatchThreadID,uint3 g:SV_GroupID,uint t:SV_GroupIndex){Upscale(p.xy,g.xy,t,base,count);}
KERNEL(CSA0,0,3)
KERNEL(CSA1,112,8)
KERNEL(CSA2,404,8)
KERNEL(CSA3,696,8)

// Fused depth-to-space and exact 2x2 area integration, without a 4x allocation.
float3 Subpixel(int2 p, uint phase)
{
    int2 d=int2(phase%2,phase/2)*2-1;
    float3 base=lerp(lerp(InputRGB(p),InputRGB(p+int2(d.x,0)),0.25),
                     lerp(InputRGB(p+int2(0,d.y)),InputRGB(p+d),0.25),0.25);
    return base+Auxiliary.Load(int3(p,0))[phase];
}
[numthreads(16,16,1)]
void CSInspectGrid(uint3 p:SV_DispatchThreadID)
{
    if(all(p.xy<uint2(ScreenSize.xy)*2))
        Output[p.xy]=float4(Subpixel(p.xy/2,(p.y%2)*2+p.x%2),1);
}
float DepthAt(int2 p) { return DecodeFloatRG(Tex1.Load(int3(Bound(p),0)).zw); }

// Two-pixel apron: the outer convolution taps need their own 3x3 bounds.
groupshared float3 tileRGB[400];
void Gather(uint j,int2 q,uint2 group)
{
    float2 uv=(q+0.5)*ScreenSize.zw;
    float z; float3 n;
    DecodeDepthNormal(uv,z,n);
    float4 world=float4(ReconstructWorldPos(uv,z),1);
    float4 clip=float4(dot(PrevVP0,world),dot(PrevVP1,world),dot(PrevVP2,world),dot(PrevVP3,world));
    float2 prevUV=clip.xy/max(clip.w,1e-6)*float2(0.5,-0.5)+0.5;
    float3 hist=0;
    float confidence=0;
    if(z>0 && NeuralParams.w>0 && clip.w>0 && all(prevUV>=0) && all(prevUV<1) && z<0.994)
    {
        float4 old=HistoryDN.Load(int3(int2(prevUV*ScreenSize.xy),0));
        float err=abs(old.w*NeuralParams.w-clip.w);
        if(err<=max(0.01*clip.w,NeuralParams.w/65025.0) && dot(n,old.xyz)>0.9)
        {
            confidence=NeuralParams.z;
            hist=ToSRGB(History.SampleLevel(Samp,prevUV,0).rgb);
        }
    }
    int2 local=q-int2(group*16)+2;
    uint center=local.y*20+local.x;
    float3 rgb=tileRGB[center];
    if(confidence>0)
    {
        float3 low=rgb, high=rgb;
        [unroll] for(uint k=0;k<9;k++)
        {
            float3 sampleRGB=tileRGB[center-21+(k/3)*20+k%3];
            low=min(low,sampleRGB);
            high=max(high,sampleRGB);
        }
        hist=clamp(hist,low-1.0/255.0,high+1.0/255.0);
    }
    float3 base=rgb;
    if(NeuralParams.x>=3)
    {
        base=0;
        [unroll] for(uint phase=0;phase<4;phase++) base+=Subpixel(q,phase)*0.25;
    }
    // Compute shaders use finite differences, including across tile boundaries.
    tile[j]=float4(rgb,hist.x);
    extra1[j]=float4(hist.yz,confidence,z);
    extra2[j]=float4(DepthAt(q+int2(1,0))-z,DepthAt(q+int2(0,1))-z,n.xy);
    extra3[j]=float4(n.z,base);
}
[numthreads(16,16,1)]
void CSResolve(uint3 id:SV_DispatchThreadID,uint3 group:SV_GroupID,uint tid:SV_GroupIndex)
{
    for(uint u=tid;u<400;u+=256)
        tileRGB[u]=InputRGB(int2(group.xy*16)+int2(u%20,u/20)-2);
    GroupMemoryBarrierWithGroupSync();
    for(uint j=tid;j<324;j+=256) Gather(j,Apron(group.xy,j),group.xy);
    GroupMemoryBarrierWithGroupSync();
    uint2 p=id.xy;
    if(any(p>=uint2(ScreenSize.xy))) return;
    uint origin=tid%16+18*(tid/16);
    uint mid=origin+19;
    float3 delta=float3(W[2172],W[2173],W[2174]);
    [loop] for(uint o=0;o<8;o++)
    {
        float h=W[2140+o];
        [unroll] for(uint k=0;k<9;k++)
        {
            uint idx=origin+k%3+18*(k/3);
            float4 v[4]={tile[idx],extra1[idx],extra2[idx],extra3[idx]};
            [unroll] for(uint c=0;c<16;c++) h+=v[c/4][c%4]*W[988+(o*16+c)*9+k];
        }
        delta+=max(h,0)*float3(W[2148+o],W[2156+o],W[2164+o]);
    }
    float4 src=Tex0.Load(int3(p,0));
    float3 predicted=extra3[mid].yzw+delta*DetailMask(extra1[mid].w,src.rgb);
    float3 rgb=lerp(tile[mid].xyz,predicted,NeuralParams.y);
    Output[p]=float4(ToLinear(saturate(rgb))+max(src.rgb-1,0),src.a);
    NextDN[p]=float4(extra2[mid].zw,extra3[mid].x,extra1[mid].w);
}

float3 ApplyDirectionalRCAS(float2 uv)
{
    float2 x = float2(ScreenSize.z,0), y = float2(0,ScreenSize.w);
    float3 c = Scene(uv);
    float z = DecodeFloatRG(Auxiliary.SampleLevel(Samp,uv,0).zw);
    float gain = NeuralParams.y * DetailMask(z,c);
    if (gain <= 0.001) return c;
    float3 w = Scene(uv-x), e = Scene(uv+x), n = Scene(uv-y), s = Scene(uv+y);
    float3 lo = min(c,min(min(w,e),min(n,s)));
    float3 hi = max(c,max(max(w,e),max(n,s)));
    float2 gradient = abs(float2(Luma(e-w),Luma(s-n)));
    float2 weights = gradient.yx + 0.012 + Luma(c) * 0.04;
    float3 mean = ((w+e)*weights.x + (n+s)*weights.y) * (0.5 / (weights.x+weights.y));
    float contrast = Luma(hi-lo) / (0.04 + Luma(hi));
    float boost = gain * (NeuralParams.x < 1.5 ? 0.85 : 0.48) / (1.0 + contrast * 1.8);
    return clamp(c + boost * (c-mean),lo,hi);
}

float3 ApplyCAS(float2 uv, float amount)
{
    float2 t = ScreenSize.zw;
    float3 c = Tex0.SampleLevel(Samp, uv, 0).rgb;
    if (amount <= 0.001) return c;

    float3 n = Tex0.SampleLevel(Samp, uv + float2( 0.0, -t.y), 0).rgb;
    float3 s = Tex0.SampleLevel(Samp, uv + float2( 0.0,  t.y), 0).rgb;
    float3 w = Tex0.SampleLevel(Samp, uv + float2(-t.x,  0.0), 0).rgb;
    float3 e = Tex0.SampleLevel(Samp, uv + float2( t.x,  0.0), 0).rgb;

    float3 minRGB = min(c, min(min(n, s), min(w, e)));
    float3 maxRGB = max(c, max(max(n, s), max(w, e)));
    float3 amp = sqrt(saturate(min(minRGB, 2.0 - maxRGB) / max(maxRGB, 1e-4)));
    float3 weight = amp * (-lerp(0.0, 0.18, saturate(amount)));
    return max((c + (n + s + w + e) * weight) / (1.0 + 4.0 * weight), 0.0);
}

float3 GradeColor(float3 col)
{
    col *= GradingParams.x; // Exposure

    int tm = (int)(GradingParams.w + 0.5);
    if (tm == 1) col = ACESFilm(col);
    else if (tm == 2) col = Uncharted2Film(col);
    else if (tm == 3)
    {
        // Neutral shoulder: preserve linear midtones and RGB ratios.
        float peak = max(col.r,max(col.g,col.b));
        float shoulder = max(peak - 0.75,0.0);
        if (shoulder > 0) col *= (0.75 + shoulder / (1.0 + 4.0 * shoulder)) / peak;
    }
    else
    {
        // Natural: preserva brancos puros sem acinzentar, apenas suaviza picos extremos > 1.0
        col = col / (1.0 + max(col - 0.85, 0.0) * 0.25);
        col = saturate(col);
    }

    // Contraste em torno de 0.5 (sRGB)
    float3 srgb = ToSRGB(col);
    srgb = saturate((srgb - 0.5) * GradingParams.y + 0.5);

    // Saturacao rica
    float l = Luma(srgb);
    srgb = saturate(lerp(float3(l, l, l), srgb, GradingParams.z));

    if (tm == 3) return srgb;

    // Realce seletivo: mais verde nas arvores/grama e mais azul no ceu, preservando brancos puros
    float greenDom = saturate((srgb.g - max(srgb.r, srgb.b)) * 4.0);
    srgb = saturate(srgb + float3(-0.025, 0.055, -0.025) * greenDom);

    float blueDom = saturate((srgb.b - max(srgb.r, srgb.g)) * 3.5);
    srgb = saturate(srgb + float3(-0.020, 0.005, 0.065) * blueDom);

    return srgb;
}

// ============================================================
// Liquid Glass (Opcao B: Cristal Transparente com refracao SDF)
// ============================================================
float SdfRoundedBox(float2 p, float2 halfSize, float radius)
{
    float2 q = abs(p) - halfSize + radius;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
}

float2 SdfRoundedBoxGrad(float2 p, float2 halfSize, float radius)
{
    const float e = 1.0;
    float dx = SdfRoundedBox(p + float2(e, 0.0), halfSize, radius) - SdfRoundedBox(p - float2(e, 0.0), halfSize, radius);
    float dy = SdfRoundedBox(p + float2(0.0, e), halfSize, radius) - SdfRoundedBox(p - float2(0.0, e), halfSize, radius);
    float2 g = float2(dx, dy);
    float len = length(g);
    return len > 1e-4 ? g / len : float2(0.0, 0.0);
}

float3 SampleBlurredScene(float2 uv, float radiusPx)
{
    // 13-tap dual-ring kernel (suave e sem banding)
    static const float2 taps[12] = {
        float2( 1.000,  0.000), float2( 0.500,  0.866), float2(-0.500,  0.866),
        float2(-1.000,  0.000), float2(-0.500, -0.866), float2( 0.500, -0.866),
        float2( 0.433,  0.250), float2( 0.000,  0.500), float2(-0.433,  0.250),
        float2(-0.433, -0.250), float2( 0.000, -0.500), float2( 0.433, -0.250)
    };
    float2 stepUv = ScreenSize.zw * radiusPx;
    float3 sum = Tex0.SampleLevel(Samp, clamp(uv, 0.001, 0.999), 0).rgb * 0.16;
    [unroll]
    for (int k = 0; k < 6; k++)
        sum += Tex0.SampleLevel(Samp, clamp(uv + taps[k] * stepUv, 0.001, 0.999), 0).rgb * 0.065;
    [unroll]
    for (int j = 6; j < 12; j++)
        sum += Tex0.SampleLevel(Samp, clamp(uv + taps[j] * stepUv, 0.001, 0.999), 0).rgb * 0.075;
    return sum;
}

float3 ApplyLiquidGlass(float2 uv, float3 baseSrgb)
{
    if (GlassParams.x < 0.5 || GlassRect.z < 10.0 || GlassRect.w < 10.0)
        return baseSrgb;

    // Unity D3D11 OnRenderImage inverte o eixo Y em relacao ao OnGUI (topo-esquerdo)
    float2 px = float2(uv.x, 1.0 - uv.y) * ScreenSize.xy;
    float2 halfSize = GlassRect.zw * 0.5;
    float2 center = GlassRect.xy + halfSize;
    float2 localPos = px - center;
    float radius = min(GlassParams.y, min(halfSize.x, halfSize.y) - 2.0);

    // Early-out rapido fora da caixa + sombra projetada
    if (abs(localPos.x) > halfSize.x + 28.0 || abs(localPos.y) > halfSize.y + 28.0)
        return baseSrgb;

    float dist = SdfRoundedBox(localPos, halfSize, radius);

    // Sombra suave fora do painel para dar sensacao de vidro flutuante
    float shadowMask = saturate(1.0 - max(dist, 0.0) / 26.0);
    float dropShadow = shadowMask * shadowMask * 0.24;
    float3 bg = baseSrgb * (1.0 - dropShadow);

    if (dist > 1.5)
        return bg;

    // Curva classica de brilho/cor (mantida intacta para preservar layout, brilho e cantos)
    float bevelWidth = 56.0;
    float edgeT = saturate(1.0 + dist / bevelWidth);
    float edge = pow(edgeT, 1.55);
    float2 grad = SdfRoundedBoxGrad(localPos, halfSize, radius);
    // grad.y esta em espaco topo-baixo (px), mas uv.y da textura e invertido no D3D11 OnRenderImage
    float2 gradUv = float2(grad.x, -grad.y);
    float3 normal = normalize(float3(grad * edge * 0.96, sqrt(max(0.02, 1.0 - edge * edge * 0.90))));

    float refractStrength = GlassParams.w;
    float refractMode = Reserved1.x; // 0 = classico, 1 = forte (padrao)
    float refractMul = Reserved1.y > 0.01 ? Reserved1.y : 1.0;

    float2 lensOffset;
    float2 interiorMag;
    float2 normLocal = localPos / max(halfSize, float2(1.0, 1.0));
    float2 dispOffset;

    if (refractMode > 0.5)
    {
        // Modo Forte: curvatura de lente continua cobrindo a janela inteira + transicao suave nas bordas
        float resScale = clamp(ScreenSize.y / 1080.0, 0.65, 2.0);
        float maxPanelBand = min(halfSize.x, halfSize.y) * 0.92;
        float refrBand = min(92.0 * resScale, max(24.0, maxPanelBand));
        float refrT = saturate(1.0 + dist / refrBand);
        float midPeak = sin(refrT * 3.14159265);
        float refrCurve = smoothstep(0.0, 1.0, refrT) * (0.45 + 0.95 * midPeak);
        lensOffset = -gradUv * (refractStrength * refractMul * refrCurve) * ScreenSize.zw * (82.0 * resScale);

        // Bloco de vidro convexo + ondulacao sutil na area inteira (dobra o cenario mesmo no meio do painel)
        float2 pUv = float2(normLocal.x, -normLocal.y);
        float r2 = saturate(dot(normLocal, normLocal));
        float dome = 0.62 + 0.38 * (1.0 - r2);
        float2 wave = float2(
            sin(normLocal.y * 2.8 + normLocal.x * 1.1),
            cos(normLocal.x * 2.4 - normLocal.y * 0.9)) * 0.008;
        interiorMag = (-pUv * (0.048 * dome) + wave) * (refractStrength * refractMul);

        // Separacao RGB desacoplada do novo deslocamento (evita franjas coloridas)
        dispOffset = -gradUv * (0.28 * edge * edge) * ScreenSize.zw * (32.0 * resScale);
    }
    else
    {
        // Modo classico (A)
        lensOffset = -gradUv * (refractStrength * refractMul * edge * edge) * ScreenSize.zw * 68.0;
        interiorMag = float2(normLocal.x, -normLocal.y) * (-refractStrength * refractMul * 0.014 * (1.0 - edge * 0.5));
        dispOffset = lensOffset * (0.42 * edge);
    }

    float2 baseRefrUv = clamp(uv + lensOffset + interiorMag, 0.002, 0.998);

    // Mesmas 3 amostras de desfoque (zero custo extra por pixel)
    float blurPx = lerp(2.8, 5.4, edge);
    float3 refrLin;
    refrLin.r = SampleBlurredScene(clamp(baseRefrUv + dispOffset, 0.002, 0.998), blurPx).r;
    refrLin.g = SampleBlurredScene(baseRefrUv, blurPx).g;
    refrLin.b = SampleBlurredScene(clamp(baseRefrUv - dispOffset, 0.002, 0.998), blurPx).b;

    float3 bloomRefr = EffectParams.y > 0.001 ? Tex1.SampleLevel(Samp, clamp(baseRefrUv, 0.001, 0.999), 0).rgb : float3(0.0, 0.0, 0.0);
    float3 glassSrgb = GradeColor(refrLin + bloomRefr * EffectParams.y);

    // Acabamento Cristal Transparente (branco leitoso leve + fresnel + borda especular)
    float whiteTint = GlassParams.z;
    float readGuard = smoothstep(0.55, 0.98, Luma(glassSrgb)) * 0.14;
    glassSrgb = lerp(glassSrgb, float3(0.08, 0.11, 0.15), readGuard);

    float topLight = saturate(1.0 - (localPos.y / max(halfSize.y, 1.0)) * 0.5 - 0.5);
    float3 tintColor = float3(0.95, 0.97, 1.0);
    glassSrgb = lerp(glassSrgb, tintColor, whiteTint + topLight * 0.045);

    // Wide curved reflection across the lens, including its center.
    float2 lensXY = localPos / halfSize;
    float2 reflectedUV = float2(1.0-uv.x,uv.y) + float2(lensXY.y,lensXY.x)*0.028*GlassParams.w;
    float3 reflectedScene = GradeColor(SampleBlurredScene(clamp(reflectedUV,0.002,0.998),5.0));
    float band = lensXY.x + lensXY.y*0.54 + 0.37*sin(CameraParams.z*0.35);
    float sheen = exp2(-band*band*3.8);
    glassSrgb = lerp(glassSrgb,reflectedScene,0.21+0.13*sheen);
    glassSrgb += float3(0.70,0.86,1.0)*(0.065+0.105*sheen);

    // Brilho especular duplo (topo-esquerda + rebote canto oposto)
    float3 l1 = normalize(float3(-0.55, -0.72, 0.42));
    float3 l2 = normalize(float3( 0.55,  0.72, 0.42));
    float spec1 = pow(saturate(dot(normal, l1)), 10.0) * edge;
    float spec2 = pow(saturate(dot(normal, l2)), 14.0) * edge * 0.55;

    // Borda fina brilhante + profundidade interna sutil
    float borderLine = exp(-abs(dist + 0.8) * 0.95);
    float borderLight = lerp(0.32, 0.95, saturate(dot(-grad, float2(0.65, 0.76)) * 0.5 + 0.5));
    glassSrgb += float3(0.97, 0.99, 1.0) * (spec1 * 0.55 + spec2 * 0.35 + borderLine * borderLight * 0.58);

    float rimAO = smoothstep(-5.0, 0.0, dist);
    glassSrgb *= lerp(1.0, 0.90, rimAO);

    float alpha = smoothstep(1.2, -1.0, dist);
    return lerp(bg, saturate(glassSrgb), alpha);
}

float3 ApplyPhotoFilter(float2 uv, float3 srgb)
{
    int mode = (int)(CamForward.w + 0.5);
    if (mode <= 0) return srgb;

    if (mode == 1) // Anime Limpo
    {
        float3 c = saturate((srgb - 0.5) * 1.12 + 0.5);
        float l = Luma(c);
        c = saturate(lerp(float3(l, l, l), c, 1.24));
        return c;
    }
    if (mode == 2) // Noite Dramatica
    {
        float2 p = uv - 0.5;
        float vig = saturate(1.0 - dot(p, p) * 1.45);
        float l = Luma(srgb);
        float3 shadows = lerp(float3(0.05, 0.09, 0.18), srgb, saturate(l * 1.4));
        float3 graded = lerp(shadows * 0.85, srgb * float3(0.95, 1.0, 1.08), smoothstep(0.25, 0.85, l));
        return saturate(graded * lerp(0.55, 1.05, vig));
    }
    // mode == 3: P&B + Cor da Aura
    float packed = Reserved1.z;
    float r = floor(packed / 65536.0);
    float g = floor(fmod(packed, 65536.0) / 256.0);
    float b = fmod(packed, 256.0);
    float3 auraCol = float3(r, g, b) / 255.0;
    float3 na = normalize(max(auraCol, float3(0.001, 0.001, 0.001)));
    float3 ns = normalize(max(srgb, float3(0.001, 0.001, 0.001)));
    float hueMatch = saturate((dot(na, ns) - 0.78) * 4.5);
    float sat = max(srgb.r, max(srgb.g, srgb.b)) - min(srgb.r, min(srgb.g, srgb.b));
    float keep = hueMatch * smoothstep(0.08, 0.28, sat);
    float gray = Luma(srgb);
    return lerp(float3(gray, gray, gray), srgb, keep);
}

float3 ApplyWeatherAndEmissive(float2 uv, float3 srgb)
{
    // Aqui no Composite aplicamos apenas a atmosfera fria sutil de chuva (sem ler Tex1, que aqui é o Bloom).
    float rain = WeatherParams.z;
    if (rain <= 0.001)
        return srgb;

    float rAmt = saturate(rain);
    float l = Luma(srgb);
    float3 coolRain = lerp(float3(l, l, l), srgb, 0.90) * float3(0.88, 0.93, 1.0);
    return saturate(lerp(srgb, coolRain, rAmt * 0.28));
}

float4 PSComposite(VSOut i) : SV_TARGET
{
    // Sharpen linear scene samples before lens effects, leaving bloom and UI untouched.
    float3 col;
    [branch] if (NeuralParams.x < 0.5) col = ApplyCAS(i.uv, EffectParams.w);
    else if (NeuralParams.x < 1.5) col = ApplyDirectionalRCAS(i.uv);
    else col = Scene(i.uv);

    // DoF real baseado em profundidade (apenas fundo longe desfoca, perto fica 100% nitido)
    float3 bloom = EffectParams.y > 0.001 ? Tex1.SampleLevel(Samp, i.uv, 0).rgb : float3(0.0, 0.0, 0.0);
    float coc = Tex0.SampleLevel(Samp, i.uv, 0).a;
    if (PostParams.x > 0.001 && coc > 0.01)
    {
        static const float2 bokeh[8] = {
            float2( 1.000,  0.000), float2( 0.707,  0.707), float2( 0.000,  1.000), float2(-0.707,  0.707),
            float2(-1.000,  0.000), float2(-0.707, -0.707), float2( 0.000, -1.000), float2( 0.707, -0.707)
        };
        float radius = coc * PostParams.x * 6.5;
        float3 dofSum = col;
        float dofWeight = 1.0;
        [unroll]
        for (int b = 0; b < 8; b++)
        {
            float2 suv = clamp(i.uv + bokeh[b] * ScreenSize.zw * radius, 0.001, 0.999);
            float4 sSample = Tex0.SampleLevel(Samp, suv, 0);
            float w = smoothstep(0.05, 0.45, sSample.a);
            dofSum += sSample.rgb * w;
            dofWeight += w;
        }
        col = lerp(col, dofSum / dofWeight, saturate(coc * PostParams.x));
    }

    float ca = PostParams.z;
    if (ca > 0.001)
    {
        float2 off = (i.uv - 0.5) * ca * 0.006;
        float2 shifted = float2(Scene(i.uv + off).r, Scene(i.uv - off).b);
        col.rb = lerp(col.rb, shifted, 1.0 - saturate(coc * PostParams.x));
    }

    col += bloom * EffectParams.y;
    float3 srgb = GradeColor(col);
    srgb = ApplyWeatherAndEmissive(i.uv, srgb);
    srgb = ApplyPhotoFilter(i.uv, srgb);
    srgb = ApplyLiquidGlass(i.uv, srgb);
    return float4(srgb, 1.0);
}
