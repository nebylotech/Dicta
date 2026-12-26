float4 P0 : register(c0);
float4 P1 : register(c1);
float4 P2 : register(c2);
float4 P3 : register(c3);
float4 P4 : register(c4);
float4 P5 : register(c5);
float4 P6 : register(c6);
float4 P7 : register(c7);
float4 P8 : register(c8);

static const float StripFraction = 0.42f;

static const float PI = 3.14159265359f;

static const float CfgHeight     = 1.06f;
static const float CfgCorners    = 0.56f;
static const float CfgCornerRad  = 0.125f;
static const float CfgWavy       = 1.7f;
static const float CfgWaveFreq   = 2.2f;
static const float CfgIntensity  = 0.35f;
static const float CfgCoreSharp  = 1.34f;
static const float CfgSoftness   = 1.2f;
static const float CfgFrameStr   = 2.0f;
static const float CfgShadowStr  = 0.6f;

static float SmoothHashWave(float x, float y)
{
    return 0.5f + 0.28f * sin(x * 1.7f + y * 0.9f)
               + 0.16f * sin(x * 3.1f - y * 1.4f)
               + 0.06f * cos(x * 5.3f + y * 2.1f);
}

static float PowPos(float f, float e) { return pow(abs(f), e); }
static float ExpSq(float v) { return exp(-(v * v)); }
static float Fract(float v) { return v - floor(v); }
static float SStep(float e0, float e1, float x)
{
    float t = saturate((x - e0) / max(e1 - e0, 1e-6f));
    return t * t * (3.0f - 2.0f * t);
}

float4 GlowPS(float2 uv : TEXCOORD0) : COLOR
{
    float timePhase  = P0.x;
    float presence   = P0.y;
    float level      = P1.x;
    float shimmerMix = P1.y;

    float warnMix = P2.x;
    float b0 = P3.x, b1 = P3.y, b2 = P4.x, b3 = P4.y;
    float b4 = P5.x, b5 = P5.y;
    float tr = P6.x, tg = P6.y, tb = P2.y;

    float stripFraction = StripFraction;
    float actualH = max(1.0f, P7.y / stripFraction);
    float aspect = max(1.0f, P7.x) / actualH;
    float pixelSize = 1.0f / max(1.0f, P7.y);
    float2 ditherRes = max(1.0f, P7.xy * P8.xy);
    float energy = (0.48f + level * 0.78f) * presence;

    float x = uv.x;
    float y = (1.0f - uv.y) * stripFraction;
    float dx = min(x, 1.0f - x);
    float dxPx = dx * aspect;

    float sharp = CfgCoreSharp;
    float soft = CfgSoftness;
    float wavy = CfgWavy;
    float freq = CfgWaveFreq;
    float height = CfgHeight;
    float corners = CfgCorners;
    float intensity = CfgIntensity;

    tr += (1.0f - tr) * (warnMix * 0.82f);
    tg += (0.42f - tg) * (warnMix * 0.82f);
    tb += (0.34f - tb) * (warnMix * 0.82f);

    float cornerRad = clamp(CfgCornerRad + 0.025f * corners + 0.020f * level, 0.03f, 0.28f);
    float sideRiseBase = (0.115f + 0.075f * level + 0.035f * b2) * corners * (0.75f + 0.25f * height);
    float sweepPos = Fract(timePhase * 0.55f);

    float dA = SmoothHashWave(x * 3.4f * min(aspect, 1.8f) + timePhase * 0.20f, timePhase * 0.12f);
    float dB = SmoothHashWave(x * 6.2f - timePhase * 0.26f, 3.1f + timePhase * 0.15f);

    float hA = 0.5f + 0.5f * sin(x * 7.2f * freq + timePhase * 1.35f + dA * 2.4f);
    float hB = 0.5f + 0.5f * sin(x * 13.5f * freq - timePhase * 1.85f + dB * 2.1f);
    float hC = 0.5f + 0.5f * sin(x * 21.0f * freq + timePhase * 2.35f + x * 2.0f);

    float rawWave = hA * 0.52f + hB * 0.30f + hC * 0.18f;
    float waveProfile = lerp(0.65f, 0.28f + 0.92f * rawWave, saturate(wavy / 2.0f) * 0.85f);

    float aw =
        b0 * ExpSq((x - 0.5f) / 0.28f) * 0.44f +
        b1 * (ExpSq((x - 0.34f) / 0.16f) + ExpSq((x - 0.66f) / 0.16f)) * 0.36f +
        b2 * (ExpSq((x - 0.20f) / 0.14f) + ExpSq((x - 0.80f) / 0.14f)) * 0.30f +
        b3 * (ExpSq((x - 0.09f) / 0.10f) + ExpSq((x - 0.91f) / 0.10f)) * 0.28f +
        b4 * ExpSq((x - 0.5f + 0.20f * sin(timePhase * 0.72f)) / 0.19f) * 0.24f +
        b5 * ExpSq((x - 0.5f - 0.24f * cos(timePhase * 0.55f)) / 0.18f) * 0.20f;

    float valleyDip = 0.72f + 0.28f * sin(x * PI);
    float lowH = 0.008f + 0.032f * waveProfile * valleyDip + 0.012f * dA * min(1.5f, wavy);
    float dynH = (0.010f + 0.056f * aw) * (0.42f + level * 0.85f)
                 * lerp(1.0f, 0.55f + 0.85f * hA, saturate(wavy / 1.5f));
    float rH = max(0.004f, min(0.16f, (lowH + dynH) * height) * (0.55f + 0.45f * presence));
    float coreH = max(0.0022f, rH * (0.34f / sqrt(sharp) + 0.16f * hB * min(1.4f, wavy)));

    float sweep = shimmerMix * (
        ExpSq((x - sweepPos) / 0.15f) +
        ExpSq((x - sweepPos + 1.0f) / 0.15f) +
        ExpSq((x - sweepPos - 1.0f) / 0.15f));

    float maxBottom = min(0.42f, 0.36f * max(height, 0.6f));
    float maxWingX = max(0.24f, CfgCornerRad + 0.16f);
    float frameLineWidth = max(pixelSize * 2.2f, 0.0024f);
    float mistExp = 1.8f + 0.75f * sharp;
    float coreExp = 1.15f + 0.45f * sharp;
    float flankExp = 1.35f + 0.40f * sharp;
    float ditherPhase = Fract(timePhase) * 13.7f;

    float wingTaper = exp(-PowPos(y / max(sideRiseBase, 0.001f), 1.55f));
    float widthShrink = lerp(1.0f, 0.16f, SStep(0.0f, max(sideRiseBase * 2.1f, 0.01f), y));
    float flankTight = (0.0075f + 0.012f * soft + 0.006f * level) * widthShrink;
    float frameFade = lerp(1.0f, exp(-PowPos(y / max(sideRiseBase * 1.15f, 0.001f), 1.9f)), SStep(0.0f, 0.03f, y));
    float bottomEnv = 1.0f - SStep(maxBottom * 0.65f, maxBottom * 0.98f, y);
    float wingEnv = 1.0f - SStep(0.32f, stripFraction * 0.98f, y);
    float hairline = exp(-y * actualH * 0.18f) * (0.56f + 0.34f * level);

    float xWingFade = 1.0f - SStep(maxWingX * 0.68f, maxWingX * 0.98f, dxPx);
    float safeEnv = max(bottomEnv, wingEnv * xWingFade);

    if (safeEnv <= 0.001f || (y > maxBottom && dxPx > maxWingX))
        return float4(0, 0, 0, 0);

    float mistY = y / max(rH * (0.72f + 0.22f * soft), 0.001f);
    float bottomMist = exp(-PowPos(mistY, mistExp)) * (0.34f + 0.38f * level + 0.16f * hA * wavy);
    float bottomRim = exp(-PowPos(y / coreH, coreExp)) * (0.82f + 0.40f * (0.28f + aw * 0.9f));

    float crestLine = ExpSq((y - rH * 0.52f) / max(0.0036f + 0.0030f * soft, 0.0020f)) *
                      (0.20f + 0.28f * level) * min(1.4f, wavy) * SStep(0.0f, 0.06f, dxPx);

    float qx = max(cornerRad - dxPx, 0.0f);
    float qy = max(cornerRad - y, 0.0f);
    float innerArc = sqrt(qx * qx + qy * qy);
    float arcBand = max(0.0f, innerArc - cornerRad * (0.58f - 0.08f * soft));
    float cornerWall = SStep(0.0f, 0.010f + 0.024f * soft, arcBand) *
                       exp(-PowPos(dxPx / max(cornerRad * 0.92f * widthShrink, 0.008f), 2.0f + 0.4f * sharp)) *
                       wingTaper;

    float flankHoriz = exp(-PowPos(dxPx / max(flankTight, 0.002f), flankExp));
    float flankWide = exp(-PowPos(dxPx / max(flankTight * 2.3f, 0.004f), 1.85f));
    float sideWings = (flankHoriz * 0.88f + flankWide * 0.30f) * wingTaper * (0.68f + 0.50f * level);

    float borderDist = min(y, dxPx);
    float frameLineDist = (dxPx <= cornerRad && y <= cornerRad)
        ? abs(innerArc - cornerRad)
        : borderDist;
    float frameBorder = exp(-PowPos(frameLineDist / frameLineWidth, 2.0f))
                        * frameFade * (0.58f + 0.28f * level) * CfgFrameStr;

    float shimmerRibbon = sweep * ExpSq(y / max(rH * 0.95f, 0.012f)) * 0.72f;
    float total = (bottomMist + bottomRim * 0.88f + crestLine + cornerWall * 0.72f
                   + sideWings + frameBorder + hairline * 0.58f * (0.75f + 0.25f * waveProfile)
                   + shimmerRibbon) * energy * intensity;

    float mapped = clamp(1.0f - exp(-total * 1.38f), 0.0f, 0.96f) * safeEnv;
    if (mapped <= 0.002f && frameBorder <= 0.002f)
        return float4(0, 0, 0, 0);

    float lift = SStep(0.62f, 0.95f, mapped);
    float cr = lerp(tr * 0.94f, min(1.0f, tr * 1.18f + 0.08f), lift);
    float cg = lerp(tg * 0.94f, min(1.0f, tg * 1.18f + 0.08f), lift);
    float cb = lerp(tb * 0.94f, min(1.0f, tb * 1.18f + 0.08f), lift);

    float shadowY = exp(-PowPos(y / max(rH * 0.85f + 0.006f, 0.010f), 2.1f));
    float shadowWing = exp(-PowPos(dxPx / max(flankTight * 2.8f, 0.008f), 1.9f)) * wingTaper;
    float shadowField = clamp((shadowY * 0.38f + shadowWing * 0.32f + frameBorder * 0.36f)
                              * (0.60f + 0.32f * level) * presence * CfgShadowStr, 0.0f, 0.28f) * safeEnv;

    float glowA = clamp(PowPos(mapped, 0.82f) * 1.04f, 0.0f, 0.96f);
    float px = x * ditherRes.x;
    float py = (1.0f - uv.y) * ditherRes.y;
    float ign = Fract(52.9829189f * Fract((px + ditherPhase) * 0.06711056f + py * 0.00583715f)) - 0.5f;
    glowA = clamp(glowA + (ign / 255.0f) * SStep(0.01f, 0.06f, glowA), 0.0f, 0.96f);

    float invG = 1.0f - glowA;
    float outA = glowA + shadowField * invG;
    float outR = cr * glowA + cr * 0.35f * shadowField * invG;
    float outG = cg * glowA + cg * 0.35f * shadowField * invG;
    float outB = cb * glowA + cb * 0.35f * shadowField * invG;

    return float4(outR, outG, outB, outA);
}
