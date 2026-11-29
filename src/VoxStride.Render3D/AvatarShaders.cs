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
};
cbuffer Skin : register(b2)
{
    row_major float4x4 Joints[256];
};
Texture2D BaseTex : register(t0);
Texture2D EmissiveTex : register(t1);
SamplerState Samp : register(s0);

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
    o.wpos = wp.xyz; o.nrm = n; o.uv = i.uv;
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
float3 PbrLite(float3 base, float3 diffuse, float3 N, float3 V, float3 L)
{
    float3 H = normalize(L + V);
    float nl = saturate(dot(N, L)), nh = saturate(dot(N, H)), nv = max(dot(N, V), 1e-3), vh = saturate(dot(V, H));
    float a = max(Roughness * Roughness, 0.002), a2 = a * a, d = nh * nh * (a2 - 1) + 1;
    float D = a2 / (3.14159 * d * d);
    float3 F0 = lerp(float3(0.04, 0.04, 0.04), base, Metallic);
    float3 F = F0 + (1 - F0) * pow(1 - vh, 5);
    float3 spec = min(D * F * nl * 0.25, 4.0) * LightColor;
    float3 Fe = F0 + (max(float3(1, 1, 1) * (1 - Roughness), F0) - F0) * pow(1 - nv, 5);
    float3 env = lerp(Studio(reflect(-V, N)), float3(0.45, 0.42, 0.55), Roughness * Roughness);
    float gloss = (1 - Roughness) * (1 - Roughness);
    return diffuse * (1 - Metallic) + spec + env * Fe * (Metallic > 0.5 ? 1.0 : 0.5 * gloss);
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
    float s = dot(N, normalize(LightDir)) + ShadingShift;
    s = saturate((s - (-1 + ShadingToony)) / max((1 - ShadingToony) - (-1 + ShadingToony), 1e-3));
    float3 c = lerp(b.rgb * Shade, b.rgb, s) * LightColor + b.rgb * Ambient;
    if (Pbr > 0.5) c = PbrLite(b.rgb, c, N, V, normalize(LightDir));
    if (HairCard > 0.5)
    {
        // Kajiya-Kay highlight along the strand (direction of increasing v, from screen-space derivatives)
        float3 T = ddx(i.wpos) * ddy(i.uv.y) - ddy(i.wpos) * ddx(i.uv.y);
        if (dot(T, T) > 1e-12)
        {
            T = normalize(T); float3 H = normalize(normalize(LightDir) + V);
            float th = dot(T, H); float sinTH = sqrt(saturate(1 - th * th));
            c += (pow(sinTH, 70) * 0.30 * lerp(float3(1, 1, 1), b.rgb, 0.3) + pow(sinTH, 12) * 0.08 * b.rgb) * LightColor;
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
