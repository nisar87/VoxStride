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
    float f = pow(1 - saturate(dot(N, V)), RimPower);
    c += (Rim + RimLight * RimStrength) * f;
    c += Emissive * EmissiveTex.Sample(Samp, i.uv).rgb;
    c *= Exposure;
    return float4(c * b.a, b.a);
}
""";
}
