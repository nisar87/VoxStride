namespace VoxStride.Render3D;

/// <summary>HLSL for the character: GPU skinning and a toon (MToon-style) shading model with soft rim light and outlines.</summary>
internal static class AvatarShaders
{
    public const string Source = """
cbuffer Frame : register(b0)
{
    row_major float4x4 ViewProj;
    float3 LightDir;  float OutlineScale;
    float3 Eye;       float Exposure;
    float3 LightColor; float RimStrength;
    float3 Ambient;   float Pad0;
    float3 RimLight;  float Pad1;
    row_major float4x4 LightViewProj;
    float ShadowOn; float ShadowTexel; float2 Pad2;
};
cbuffer Material : register(b1)
{
    float4 BaseColor;
    float3 Shade;     float ShadingShift;
    float ShadingToony; float AlphaCutoff; float OutlineWidth; float IsOutline;
    float3 OutlineColor; float RimPower;
    float3 Rim;       float Unlit;
    float3 Emissive;  float AlphaMode;   // 0 opaque, 1 mask, 2 blend
    float Metallic; float Roughness; float Pbr; float HairCard;
    float Role; float NormalScale; float HasNormal; float Pad3;   // Role: 0 generic, 1 skin, 2 eye, 3 hair
    float4 UvST;      // VRM texture transform binds: uv * xy + zw
};
cbuffer Skin : register(b2)
{
    row_major float4x4 Joints[256];
};
Texture2D BaseTex : register(t0);
Texture2D EmissiveTex : register(t1);
Texture2D NormalTex : register(t2);
Texture2D<float> ShadowMap : register(t3);
SamplerState Samp : register(s0);
SamplerComparisonState ShadowSamp : register(s1);

struct VSIn { float3 pos : POSITION; float3 nrm : NORMAL; float2 uv : TEXCOORD0; uint4 j : BLENDINDICES; float4 w : BLENDWEIGHT; };
struct PSIn { float4 pos : SV_POSITION; float3 wpos : TEXCOORD1; float3 nrm : NORMAL; float2 uv : TEXCOORD0; };

PSIn VSMain(VSIn i)
{
    float4x4 m = Joints[i.j.x] * i.w.x + Joints[i.j.y] * i.w.y + Joints[i.j.z] * i.w.z + Joints[i.j.w] * i.w.w;
    float4 wp = mul(float4(i.pos, 1), m);
    float3 n = normalize(mul(i.nrm, (float3x3)m));
    if (IsOutline > 0.5) wp.xyz += n * OutlineWidth * OutlineScale;
    PSIn o;
    o.pos = mul(wp, ViewProj);
    o.wpos = wp.xyz; o.nrm = n; o.uv = i.uv * UvST.xy + UvST.zw;
    return o;
}

// Procedural studio environment (Y up): lavender sky, dark floor, a bright horizontal softbox and a violet side box.
float3 Studio(float3 R)
{
    float y = R.y;
    float3 c = lerp(float3(0.10, 0.08, 0.16), float3(0.75, 0.70, 0.95), smoothstep(-0.3, 0.7, y));
    c += float3(1.0, 0.97, 1.0) * 1.6 * exp(-pow((y - 0.25) / 0.10, 2)) * smoothstep(0.0, 0.6, abs(R.x) + 0.2);
    c += float3(0.8, 0.6, 1.0) * 0.8 * exp(-pow((R.x + 0.7) / 0.25, 2) - pow((y - 0.1) / 0.4, 2));
    return c;
}

// Stylised PBR-lite: GGX specular from the key light, Fresnel-weighted studio reflection; metals tint their reflections.
float3 PbrLite(float3 base, float3 diffuse, float3 N, float3 V, float3 L, float shadow, float roughness)
{
    float3 H = normalize(L + V);
    float nl = saturate(dot(N, L)), nh = saturate(dot(N, H)), nv = max(dot(N, V), 1e-3), vh = saturate(dot(V, H));
    float a = max(roughness * roughness, 0.002), a2 = a * a, d = nh * nh * (a2 - 1) + 1;
    float D = a2 / (3.14159 * d * d);
    float3 F0 = lerp(float3(0.04, 0.04, 0.04), base, Metallic);
    float3 F = F0 + (1 - F0) * pow(1 - vh, 5);
    float3 spec = min(D * F * nl * 0.25, 4.0) * LightColor * shadow;
    float3 Fe = F0 + (max(float3(1, 1, 1) * (1 - roughness), F0) - F0) * pow(1 - nv, 5);
    float3 env = lerp(Studio(reflect(-V, N)), float3(0.45, 0.42, 0.55), roughness * roughness);
    float gloss = (1 - roughness) * (1 - roughness);
    return diffuse * (1 - Metallic) + spec + env * Fe * (Metallic > 0.5 ? 1.0 : 0.5 * gloss);
}

// Shadow from the key light: 3x3 PCF on a depth map rendered from the light (1 = lit).
float Shadow(float3 wpos, float3 N)
{
    if (ShadowOn < 0.5) return 1;
    float4 lp = mul(float4(wpos + N * 0.004, 1), LightViewProj);
    float3 p = lp.xyz / lp.w; float2 uv = float2(p.x * 0.5 + 0.5, -p.y * 0.5 + 0.5);
    if (any(uv < 0) || any(uv > 1) || p.z > 1) return 1;
    float sum = 0;
    [unroll] for (int y = -1; y <= 1; y++) [unroll] for (int x = -1; x <= 1; x++)
        sum += ShadowMap.SampleCmpLevelZero(ShadowSamp, uv + float2(x, y) * ShadowTexel, p.z - 0.0015);
    return sum / 9;
}

// Normal mapping without tangents: tangent frame from screen-space derivatives (glTF +Y up convention).
float3 PerturbNormal(float3 N, float3 wpos, float2 uv)
{
    float3 dp1 = ddx(wpos), dp2 = ddy(wpos); float2 duv1 = ddx(uv), duv2 = ddy(uv);
    float3 dp2perp = cross(dp2, N), dp1perp = cross(N, dp1);
    float3 T = dp2perp * duv1.x + dp1perp * duv2.x, B = dp2perp * duv1.y + dp1perp * duv2.y;
    float invmax = rsqrt(max(max(dot(T, T), dot(B, B)), 1e-20));
    float3 n = NormalTex.Sample(Samp, uv).xyz * 2 - 1; n.xy *= NormalScale;
    return normalize(T * invmax * n.x - B * invmax * n.y + N * n.z);
}

// Shadow pass: depth only; alpha-tested cards (hair) cast shadows through their alpha.
float4 PSShadow(PSIn i) : SV_TARGET
{
    float4 b = BaseTex.Sample(Samp, i.uv) * BaseColor;
    if (AlphaMode == 1 && b.a < AlphaCutoff) discard;
    if (AlphaMode == 2 && b.a < 0.5) discard;
    return 0;
}

float4 PSMain(PSIn i, bool front : SV_IsFrontFace) : SV_TARGET
{
    float4 b = BaseTex.Sample(Samp, i.uv) * BaseColor;
    if (AlphaMode == 1 && b.a < AlphaCutoff) discard;
    if (AlphaMode == 0) { if (b.a < 0.5) discard; b.a = 1; }
    if (IsOutline > 0.5) return float4(OutlineColor * lerp(float3(1, 1, 1), b.rgb, 0.5) * b.a, b.a);
    if (Unlit > 0.5) return float4(b.rgb * b.a, b.a);
    float3 N = normalize(i.nrm);
    float3 V = normalize(Eye - i.wpos);
    if (dot(N, V) < 0) N = -N;
    if (HasNormal > 0.5) N = PerturbNormal(N, i.wpos, i.uv);
    float3 Ld = normalize(LightDir);
    float sh = Shadow(i.wpos, N);
    float ndl = dot(N, Ld);
    float s = (Role == 1 ? (ndl + 0.45) / 1.45 : ndl) + ShadingShift;      // skin: wrap lighting
    s = saturate((s - (-1 + ShadingToony)) / max((1 - ShadingToony) - (-1 + ShadingToony), 1e-3));
    s *= lerp(0.45, 1.0, sh);
    float3 amb = Pbr > 0.5 ? Ambient * lerp(0.65, 1.25, N.y * 0.5 + 0.5) : Ambient;   // sky/ground hemisphere
    float3 c = lerp(b.rgb * Shade, b.rgb, s) * LightColor + b.rgb * amb;
    if (Role == 1)   // subsurface: warm tint where light turns to shadow (terminator), and in cast shadows
        c += b.rgb * float3(0.95, 0.35, 0.25) * 0.12 * smoothstep(-0.35, 0.1, ndl) * (1 - smoothstep(0.1, 0.65, ndl * sh)) * LightColor;
    if (Pbr > 0.5) c = PbrLite(b.rgb, c, N, V, Ld, sh, Role == 2 ? 0.06 : Roughness);   // eyes: a sharp, moving glint
    if (HairCard > 0.5)
    {
        // Kajiya-Kay highlight along the strand (direction of increasing v, from screen-space derivatives)
        float3 T = ddx(i.wpos) * ddy(i.uv.y) - ddy(i.wpos) * ddx(i.uv.y);
        if (dot(T, T) > 1e-12)
        {
            T = normalize(T); float3 H = normalize(normalize(LightDir) + V);
            float th = dot(T, H); float sinTH = sqrt(saturate(1 - th * th));
            c += (pow(sinTH, 70) * 0.30 * lerp(float3(1, 1, 1), b.rgb, 0.3) + pow(sinTH, 12) * 0.08 * b.rgb) * LightColor * sh;
        }
    }
    float f = pow(1 - saturate(dot(N, V)), RimPower);
    c += (Rim + RimLight * RimStrength) * f;
    c += Emissive * EmissiveTex.Sample(Samp, i.uv).rgb;
    c *= Exposure;
    return float4(c * b.a, b.a);
}
""";
}
