using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using VoxStride.Core.Avatar;
using AlphaMode = VoxStride.Core.Avatar.AlphaMode;

namespace VoxStride.Render3D;

/// <summary>A decoded texture: straight (non-premultiplied) BGRA, rows top to bottom.</summary>
public sealed record DecodedImage(int Width, int Height, byte[] Bgra);

/// <summary>What the graphics device can do (shown in the Studio and diagnostics).</summary>
public sealed record RendererInfo(string Adapter, bool Software, string FeatureLevel, int Msaa, long DedicatedVideoMemoryMb);

/// <summary>Camera and lighting for one frame. Units are metres in the character's space (+Y up, +Z toward the viewer).</summary>
public sealed record AvatarView(Vector3 Eye, Vector3 Target, float FovDegrees, Vector3 LightDir, Vector3 LightColor, Vector3 Ambient, Vector3 RimLight, float RimStrength = 0.6f, float Exposure = 1f)
{
    public static AvatarView Portrait(Vector3 head, float distance = 1.25f, float yawDegrees = 0) =>
        new(head + new Vector3(MathF.Sin(yawDegrees * MathF.PI / 180) * distance, -0.05f, MathF.Cos(yawDegrees * MathF.PI / 180) * distance), head + new Vector3(0, -0.18f, 0), 30,
            Vector3.Normalize(new Vector3(-0.35f, 0.55f, 0.9f)), new Vector3(1.0f, 0.98f, 1.0f), new Vector3(0.08f, 0.07f, 0.1f), new Vector3(0.62f, 0.52f, 1.0f));
}

/// <summary>
/// Direct3D 11 character renderer. GPU skinning (up to 256 joints per skin), CPU face shapes, toon shading with outlines,
/// 4× MSAA where supported, and premultiplied-alpha output read back for a transparent WPF window.
/// Falls back to WARP (software) when there is no usable GPU. Device loss is reported to the caller, which recreates it.
/// </summary>
public sealed unsafe class D3DAvatarRenderer : IDisposable
{
    private static readonly FeatureLevel[] Levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _ctx;
    private readonly ID3D11VertexShader _vs;
    private readonly ID3D11PixelShader _ps, _psShadow;
    private readonly ID3D11SamplerState _shadowSampler;
    private readonly ID3D11RasterizerState _shadowRaster;
    private ID3D11Texture2D? _shadowTex; private ID3D11DepthStencilView? _shadowDsv; private ID3D11ShaderResourceView? _shadowSrv; private int _shadowSize;
    /// <summary>Key-light shadow map size in texels (0 = no shadows). Set by the quality preset.</summary>
    public int ShadowMapSize { get; set; } = 1024;
    private readonly ID3D11InputLayout _layout;
    private readonly ID3D11Buffer _frameCb, _materialCb, _skinCb;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11RasterizerState _cullNone, _cullBack, _cullFront;
    private readonly ID3D11BlendState _opaque, _premultiplied;
    private readonly ID3D11DepthStencilState _depthWrite, _depthRead;
    private ID3D11Texture2D? _color, _resolve, _staging, _depth;
    private ID3D11RenderTargetView? _rtv; private ID3D11DepthStencilView? _dsv;
    private int _w, _h;
    private Mesh[] _meshes = [];
    private ID3D11ShaderResourceView?[] _textures = [];
    private ID3D11ShaderResourceView?[] _images = [];
    private ID3D11ShaderResourceView _white = null!;
    private AvatarModel? _model;
    public RendererInfo Info { get; }
    /// <summary>Per-material colour multipliers (customisation: hair, eyes, outfit). Same order as the model's materials.</summary>
    public Vector3[] MaterialTints { get; private set; } = [];
    public int Msaa { get; }

    private sealed class Mesh
    {
        public required AvatarPrimitive Prim;
        public required ID3D11Buffer Stream0, Stream1, Index;
        public required bool Dynamic;
        public float[] LastWeights = [];
        public float[] Scratch = [];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameData { public Matrix4x4 ViewProj; public Vector3 LightDir; public float OutlineScale; public Vector3 Eye; public float Exposure; public Vector3 LightColor; public float RimStrength; public Vector3 Ambient; public float Pad0; public Vector3 RimLight; public float Pad1; public Matrix4x4 LightViewProj; public float ShadowOn, ShadowTexel; public Vector2 Pad2; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MaterialData { public Vector4 BaseColor; public Vector3 Shade; public float ShadingShift; public float Toony, AlphaCutoff, OutlineWidth, IsOutline; public Vector3 OutlineColor; public float RimPower; public Vector3 Rim; public float Unlit; public Vector3 Emissive; public float AlphaMode; public float Metallic, Roughness, Pbr, HairCard; public float Role, NormalScale, HasNormal, Pad3; public Vector4 UvST; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Stream1Vertex { public Vector2 UV; public uint Joints; public Vector4 Weights; }

    public D3DAvatarRenderer(bool forceSoftware = false, int maxMsaa = 4)
    {
        var flags = DeviceCreationFlags.BgraSupport;
        ID3D11Device? device = null; ID3D11DeviceContext? ctx = null; FeatureLevel level = default;
        var software = forceSoftware;
        if (forceSoftware || D3D11.D3D11CreateDevice(null, DriverType.Hardware, flags, Levels, out device, out level, out ctx).Failure)
        {
            software = true;
            D3D11.D3D11CreateDevice(null, DriverType.Warp, flags, Levels, out device, out level, out ctx).CheckError();
        }
        _device = device!; _ctx = ctx!;
        string adapterName = software ? "Microsoft Basic Render Driver (software)" : "GPU"; long vram = 0;
        try
        {
            using var dxgi = _device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgi.GetAdapter();
            var d = adapter.Description;
            adapterName = d.Description; vram = (long)(d.DedicatedVideoMemory / (1024 * 1024));
            if (d.VendorId == 0x1414 && d.DeviceId == 0x8c) software = true; // Basic Render Driver
        }
        catch (Exception) { }
        Msaa = maxMsaa >= 4 && _device.CheckMultisampleQualityLevels(Format.B8G8R8A8_UNorm, 4) > 0 ? 4 : maxMsaa >= 2 && _device.CheckMultisampleQualityLevels(Format.B8G8R8A8_UNorm, 2) > 0 ? 2 : 1;
        Info = new RendererInfo(adapterName, software, level.ToString(), Msaa, vram);

        var vsCode = Compiler.Compile(AvatarShaders.Source, "VSMain", "avatar.hlsl", "vs_4_0", ShaderFlags.OptimizationLevel3);
        var psCode = Compiler.Compile(AvatarShaders.Source, "PSMain", "avatar.hlsl", "ps_4_0", ShaderFlags.OptimizationLevel3);
        _vs = _device.CreateVertexShader(vsCode.Span);
        _ps = _device.CreatePixelShader(psCode.Span);
        var shCode = Compiler.Compile(AvatarShaders.Source, "PSShadow", "avatar.hlsl", "ps_4_0", ShaderFlags.OptimizationLevel3);
        _psShadow = _device.CreatePixelShader(shCode.Span);
        _shadowSampler = _device.CreateSamplerState(new SamplerDescription(Filter.ComparisonMinMagLinearMipPoint, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp, 0, 1, ComparisonFunction.LessEqual, new Color4(1, 1, 1, 1), 0, 0));
        _shadowRaster = _device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid) { DepthBias = 800, SlopeScaledDepthBias = 2.0f, DepthBiasClamp = 0.02f });
        _layout = _device.CreateInputLayout(
        [
            new InputElementDescription("POSITION", 0, Format.R32G32B32_Float, 0, 0),
            new InputElementDescription("NORMAL", 0, Format.R32G32B32_Float, 12, 0),
            new InputElementDescription("TEXCOORD", 0, Format.R32G32_Float, 0, 1),
            new InputElementDescription("BLENDINDICES", 0, Format.R8G8B8A8_UInt, 8, 1),
            new InputElementDescription("BLENDWEIGHT", 0, Format.R32G32B32A32_Float, 12, 1),
        ], vsCode.Span);
        _frameCb = _device.CreateBuffer((uint)Marshal.SizeOf<FrameData>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write);
        _materialCb = _device.CreateBuffer((uint)Marshal.SizeOf<MaterialData>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write);
        _skinCb = _device.CreateBuffer(256 * 64, BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write);
        _sampler = _device.CreateSamplerState(SamplerDescription.AnisotropicWrap);
        _cullNone = _device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid) { MultisampleEnable = true });
        _cullBack = _device.CreateRasterizerState(new RasterizerDescription(CullMode.Back, FillMode.Solid) { FrontCounterClockwise = true, MultisampleEnable = true });
        _cullFront = _device.CreateRasterizerState(new RasterizerDescription(CullMode.Front, FillMode.Solid) { FrontCounterClockwise = true, MultisampleEnable = true });
        _opaque = _device.CreateBlendState(BlendDescription.Opaque);
        _premultiplied = _device.CreateBlendState(BlendDescription.AlphaBlend);
        _depthWrite = _device.CreateDepthStencilState(DepthStencilDescription.Default);
        _depthRead = _device.CreateDepthStencilState(DepthStencilDescription.DepthRead);
        _white = MakeTexture(new DecodedImage(1, 1, [255, 255, 255, 255]), mips: false);
    }

    /// <summary>Uploads a character. Textures are decoded by the caller (WIC/WPF), so this assembly stays UI-free.</summary>
    public void Load(AvatarModel model, Func<AvatarImage, DecodedImage?> decode)
    {
        UnloadModel();
        _model = model;
        MaterialTints = [.. model.Materials.Select(_ => Vector3.One)];
        var used = model.TextureSource.ToHashSet();
        var images = model.Images.Select((img, i) => { if (!used.Contains(i)) return null; try { return decode(img) is { } d ? MakeTexture(d, mips: true) : null; } catch (Exception) { return null; } }).ToArray();
        _images = images;
        _textures = [.. model.TextureSource.Select(src => (uint)src < images.Length ? images[src] : null)];
        _meshes = [.. model.Primitives.Select(p =>
        {
            var vc = p.VertexCount;
            var s0 = new float[vc * 6];
            for (var v = 0; v < vc; v++) { Array.Copy(p.Positions, v * 3, s0, v * 6, 3); Array.Copy(p.Normals, v * 3, s0, v * 6 + 3, 3); }
            var s1 = new Stream1Vertex[vc];
            for (var v = 0; v < vc; v++)
            {
                s1[v].UV = new Vector2(p.UVs[v * 2], p.UVs[v * 2 + 1]);
                if (p.Joints is not null)
                {
                    s1[v].Joints = (uint)p.Joints[v * 4] | ((uint)p.Joints[v * 4 + 1] << 8) | ((uint)p.Joints[v * 4 + 2] << 16) | ((uint)p.Joints[v * 4 + 3] << 24);
                    s1[v].Weights = new Vector4(p.Weights![v * 4], p.Weights[v * 4 + 1], p.Weights[v * 4 + 2], p.Weights[v * 4 + 3]);
                }
                else s1[v].Weights = new Vector4(1, 0, 0, 0);
            }
            var dyn = p.Targets.Length > 0;
            return new Mesh
            {
                Prim = p, Dynamic = dyn,
                Stream0 = dyn ? _device.CreateBuffer(s0, BindFlags.VertexBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write) : _device.CreateBuffer(s0, BindFlags.VertexBuffer, ResourceUsage.Immutable),
                Stream1 = _device.CreateBuffer(s1, BindFlags.VertexBuffer, ResourceUsage.Immutable),
                Index = _device.CreateBuffer(p.Indices, BindFlags.IndexBuffer, ResourceUsage.Immutable),
                LastWeights = new float[p.Targets.Length], Scratch = dyn ? s0 : [],
            };
        })];
    }

    private ID3D11ShaderResourceView MakeTexture(DecodedImage img, bool mips)
    {
        if (img.Width <= 0 || img.Height <= 0 || img.Bgra.Length < img.Width * img.Height * 4) throw new ArgumentException("bad image");
        var desc = new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)img.Width, (uint)img.Height, 1, mips ? 0u : 1u,
            mips ? BindFlags.ShaderResource | BindFlags.RenderTarget : BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, 1, 0,
            mips ? ResourceOptionFlags.GenerateMips : ResourceOptionFlags.None);
        using var tex = _device.CreateTexture2D(desc);
        fixed (byte* p = img.Bgra) _ctx.UpdateSubresource(new MappedSubresource((IntPtr)p, (uint)img.Width * 4, 0), tex, 0);
        var srv = _device.CreateShaderResourceView(tex);
        if (mips) _ctx.GenerateMips(srv);
        return srv;
    }

    private void EnsureTargets(int w, int h)
    {
        if (w == _w && h == _h && _color is not null) return;
        ReleaseTargets();
        _w = w; _h = h;
        _color = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)w, (uint)h, 1, 1, BindFlags.RenderTarget, ResourceUsage.Default, CpuAccessFlags.None, (uint)Msaa, 0));
        _depth = _device.CreateTexture2D(new Texture2DDescription(Format.D24_UNorm_S8_UInt, (uint)w, (uint)h, 1, 1, BindFlags.DepthStencil, ResourceUsage.Default, CpuAccessFlags.None, (uint)Msaa, 0));
        _resolve = Msaa > 1 ? _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)w, (uint)h, 1, 1, BindFlags.None, ResourceUsage.Default)) : null;
        _staging = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)w, (uint)h, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        _rtv = _device.CreateRenderTargetView(_color);
        _dsv = _device.CreateDepthStencilView(_depth, new DepthStencilViewDescription(_depth, Msaa > 1 ? DepthStencilViewDimension.Texture2DMultisampled : DepthStencilViewDimension.Texture2D));
    }

    private void ReleaseTargets()
    {
        _rtv?.Dispose(); _dsv?.Dispose(); _color?.Dispose(); _resolve?.Dispose(); _staging?.Dispose(); _depth?.Dispose();
        _rtv = null; _dsv = null; _color = _resolve = _staging = _depth = null;
    }

    private void Write<T>(ID3D11Buffer buffer, in T value) where T : unmanaged
    {
        var m = _ctx.Map(buffer, MapMode.WriteDiscard);
        *(T*)m.DataPointer = value;
        _ctx.Unmap(buffer);
    }

    /// <summary>Draws the posed character into a premultiplied BGRA buffer (stride = width × 4). Returns the GPU+readback time.</summary>
    public TimeSpan Render(AvatarPoser pose, AvatarView view, int width, int height, Span<byte> output)
    {
        if (output.Length < width * height * 4) throw new ArgumentException("Output buffer too small.");
        var sw = Stopwatch.StartNew();
        Draw(pose, view, width, height);
        // resolve and read back
        if (Msaa > 1) { _ctx.ResolveSubresource(_resolve!, 0, _color!, 0, Format.B8G8R8A8_UNorm); _ctx.CopyResource(_staging!, _resolve!); }
        else _ctx.CopyResource(_staging!, _color!);
        var map = _ctx.Map(_staging!, 0, MapMode.Read);
        try
        {
            var src = (byte*)map.DataPointer; var row = width * 4;
            for (var y = 0; y < height; y++) new ReadOnlySpan<byte>(src + y * map.RowPitch, row).CopyTo(output.Slice(y * row, row));
        }
        finally { _ctx.Unmap(_staging!, 0); }
        return sw.Elapsed;
    }

    /// <summary>The Direct3D device (for a composition swap chain: prototype B).</summary>
    public ID3D11Device Device => _device;

    /// <summary>Draws straight into a GPU texture (e.g. a DirectComposition swap-chain buffer), with no read-back.</summary>
    public TimeSpan RenderTo(AvatarPoser pose, AvatarView view, ID3D11Texture2D target)
    {
        var sw = Stopwatch.StartNew();
        var d = target.Description;
        Draw(pose, view, (int)d.Width, (int)d.Height);
        if (Msaa > 1) _ctx.ResolveSubresource(target, 0, _color!, 0, Format.B8G8R8A8_UNorm);
        else _ctx.CopyResource(target, _color!);
        return sw.Elapsed;
    }

    private void Draw(AvatarPoser pose, AvatarView view, int width, int height)
    {
        if (_model is null) throw new InvalidOperationException("No character loaded.");
        EnsureTargets(width, height);
        _ctx.ClearRenderTargetView(_rtv!, new Color4(0, 0, 0, 0));
        _ctx.ClearDepthStencilView(_dsv!, DepthStencilClearFlags.Depth, 1, 0);
        _ctx.OMSetRenderTargets(_rtv!, _dsv);
        _ctx.RSSetViewport(new Viewport(width, height));
        _ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _ctx.IASetInputLayout(_layout);
        _ctx.VSSetShader(_vs); _ctx.PSSetShader(_ps);
        _ctx.VSSetConstantBuffers(0, [_frameCb, _materialCb, _skinCb]);
        _ctx.PSSetConstantBuffers(0, [_frameCb, _materialCb, _skinCb]);
        _ctx.PSSetSampler(0, _sampler);

        var viewM = Matrix4x4.CreateLookAt(view.Eye, view.Target, Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(view.FovDegrees * MathF.PI / 180, width / (float)height, 0.05f, 20f);
        // key-light shadow map: orthographic, around the framed part of the character
        var ld = Vector3.Normalize(view.LightDir);
        var lightVp = Matrix4x4.CreateLookAt(view.Target + ld * 3f, view.Target, MathF.Abs(ld.Y) > 0.95f ? Vector3.UnitZ : Vector3.UnitY) * Matrix4x4.CreateOrthographic(1.6f, 1.6f, 0.5f, 6f);
        var shadows = ShadowMapSize > 0;
        var frame = new FrameData
        {
            ViewProj = viewM * proj, LightDir = ld, OutlineScale = 1, Eye = view.Eye, Exposure = view.Exposure,
            LightColor = view.LightColor, RimStrength = view.RimStrength, Ambient = view.Ambient, RimLight = view.RimLight,
            LightViewProj = lightVp, ShadowOn = shadows ? 1 : 0, ShadowTexel = shadows ? 1f / ShadowMapSize : 0,
        };
        _ctx.PSSetShaderResource(3, null!);
        if (shadows) ShadowPass(pose, frame, lightVp, width, height);
        Write(_frameCb, frame);
        _ctx.PSSetShaderResource(3, shadows ? _shadowSrv! : _white);
        _ctx.PSSetSampler(1, _shadowSampler);

        // order: opaque/mask first, then blended parts by render queue
        var order = Enumerable.Range(0, _meshes.Length).OrderBy(i => Mat(i)?.Alpha == AlphaMode.Blend ? 1 : 0).ThenBy(i => Mat(i)?.RenderQueueOffset ?? 0).ToArray();
        Span<Matrix4x4> joints = stackalloc Matrix4x4[256];
        int lastSkin = -2, lastNode = -2;
        foreach (var i in order)
        {
            var mesh = _meshes[i]; var p = mesh.Prim; var mat = Mat(i);
            BindMesh(i, pose, joints, ref lastSkin, ref lastNode);
            var tex = mat is not null && (uint)mat.BaseTexture < _textures.Length ? _textures[mat.BaseTexture] : null;
            _ctx.PSSetShaderResource(0, tex ?? _white);
            var em = mat is not null && (uint)mat.EmissiveTexture < _textures.Length ? _textures[mat.EmissiveTexture] : null;
            _ctx.PSSetShaderResource(1, em ?? _white);
            var nt = mat is not null && (uint)mat.NormalTexture < _textures.Length ? _textures[mat.NormalTexture] : null;
            _ctx.PSSetShaderResource(2, nt ?? _white);
            var blend = mat?.Alpha == AlphaMode.Blend;
            _ctx.OMSetBlendState(blend ? _premultiplied : _opaque);
            _ctx.OMSetDepthStencilState(blend ? _depthRead : _depthWrite, 0);
            _ctx.RSSetState(mat?.DoubleSided != false ? _cullNone : _cullBack);
            var tint = (uint)p.Material < MaterialTints.Length ? MaterialTints[p.Material] : Vector3.One;
            Write(_materialCb, MaterialFor(mat, outline: false, tint, State(pose, p.Material)));
            _ctx.DrawIndexed((uint)p.Indices.Length, 0, 0);
            if (mat is { OutlineWidth: > 0 } && !blend)
            {
                _ctx.RSSetState(_cullFront);
                Write(_materialCb, MaterialFor(mat, outline: true, tint, State(pose, p.Material)));
                _ctx.DrawIndexed((uint)p.Indices.Length, 0, 0);
            }
        }

    }

    private void BindMesh(int i, AvatarPoser pose, Span<Matrix4x4> joints, ref int lastSkin, ref int lastNode)
    {
        var mesh = _meshes[i]; var p = mesh.Prim;
        if (mesh.Dynamic) UpdateMorphs(mesh, pose.MorphWeights[i]);
        if (p.Skin >= 0 ? p.Skin != lastSkin : p.Node != lastNode)
        {
            if (p.Skin >= 0) { var n = _model!.Skins[p.Skin].Joints.Length; pose.JointMatrices(p.Skin, joints[..n]); WriteJoints(joints[..n]); }
            else { joints[0] = pose.World[p.Node]; WriteJoints(joints[..1]); }
            lastSkin = p.Skin; lastNode = p.Node;
        }
        _ctx.IASetVertexBuffers(0, [mesh.Stream0, mesh.Stream1], [24u, 28u], [0u, 0u]);
        _ctx.IASetIndexBuffer(mesh.Index, Format.R32_UInt, 0);
    }

    /// <summary>Depth from the key light (opaque and alpha-tested parts; hair cards cast through their alpha).</summary>
    private void ShadowPass(AvatarPoser pose, FrameData frame, Matrix4x4 lightVp, int width, int height)
    {
        EnsureShadowMap(ShadowMapSize);
        _ctx.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>(), _shadowDsv);
        _ctx.ClearDepthStencilView(_shadowDsv!, DepthStencilClearFlags.Depth, 1, 0);
        _ctx.RSSetViewport(new Viewport(_shadowSize, _shadowSize));
        _ctx.RSSetState(_shadowRaster); _ctx.OMSetDepthStencilState(_depthWrite, 0); _ctx.OMSetBlendState(_opaque);
        _ctx.PSSetShader(_psShadow);
        var f = frame; f.ViewProj = lightVp; Write(_frameCb, f);
        Span<Matrix4x4> joints = stackalloc Matrix4x4[256];
        int lastSkin = -2, lastNode = -2;
        for (var i = 0; i < _meshes.Length; i++)
        {
            var mat = Mat(i);
            if (mat?.Alpha == AlphaMode.Blend) continue;
            BindMesh(i, pose, joints, ref lastSkin, ref lastNode);
            var tex = mat is not null && (uint)mat.BaseTexture < _textures.Length ? _textures[mat.BaseTexture] : null;
            _ctx.PSSetShaderResource(0, tex ?? _white);
            Write(_materialCb, MaterialFor(mat, outline: false, Vector3.One, State(pose, _meshes[i].Prim.Material)));
            _ctx.DrawIndexed((uint)_meshes[i].Prim.Indices.Length, 0, 0);
        }
        _ctx.PSSetShader(_ps);
        _ctx.OMSetRenderTargets(_rtv!, _dsv);
        _ctx.RSSetViewport(new Viewport(width, height));
    }

    private void EnsureShadowMap(int size)
    {
        if (_shadowTex is not null && _shadowSize == size) return;
        _shadowSrv?.Dispose(); _shadowDsv?.Dispose(); _shadowTex?.Dispose();
        _shadowTex = _device.CreateTexture2D(new Texture2DDescription(Format.R32_Typeless, (uint)size, (uint)size, 1, 1, BindFlags.DepthStencil | BindFlags.ShaderResource));
        _shadowDsv = _device.CreateDepthStencilView(_shadowTex, new DepthStencilViewDescription(DepthStencilViewDimension.Texture2D, Format.D32_Float));
        _shadowSrv = _device.CreateShaderResourceView(_shadowTex, new ShaderResourceViewDescription(_shadowTex, ShaderResourceViewDimension.Texture2D, Format.R32_Float));
        _shadowSize = size;
    }

    private AvatarMaterial? Mat(int mesh) => _model is { } m && (uint)_meshes[mesh].Prim.Material < m.Materials.Length ? m.Materials[_meshes[mesh].Prim.Material] : null;

    private static AvatarMaterialState? State(AvatarPoser pose, int material) => (uint)material < pose.MaterialStates.Length ? pose.MaterialStates[material] : null;

    // `s` carries the VRM material colour / texture transform binds of the current expressions (null = the material's own values)
    internal static MaterialData MaterialFor(AvatarMaterial? m, bool outline, Vector3 tint, AvatarMaterialState? s = null)
    {
        if (m is null) return new MaterialData { BaseColor = Vector4.One, Shade = new Vector3(0.8f), Toony = 0.9f, AlphaCutoff = 0.5f, RimPower = 5, UvST = new Vector4(1, 1, 0, 0) };
        var st = s ?? new AvatarMaterialState { BaseColor = m.BaseColor, Emissive = m.Emissive, Shade = m.ShadeColor, Rim = m.RimColor, Outline = m.OutlineColor, UvST = new Vector4(1, 1, 0, 0) };
        return new MaterialData
        {
            // glTF colour factors are linear; this renderer shades in display (sRGB-like) space, so PBR materials convert them
            BaseColor = (m.HasPbr ? ToDisplay(st.BaseColor) : st.BaseColor) * new Vector4(tint, 1),
            // plain glTF materials carry no shade colour (white = no diffuse shading at all); give them a lit/shadow ramp
            Shade = m.HasPbr ? (m.Shading == "skin" ? new Vector3(0.84f, 0.68f, 0.70f) : new Vector3(0.52f, 0.48f, 0.64f)) : st.Shade, ShadingShift = m.ShadingShift, Toony = m.IsMToon ? m.ShadingToony : 0.5f, AlphaCutoff = m.AlphaCutoff,
            OutlineWidth = m.OutlineWidth, IsOutline = outline ? 1 : 0, OutlineColor = st.Outline, RimPower = Math.Max(1, m.RimPower), Rim = st.Rim,
            Unlit = m.Unlit ? 1 : 0, Emissive = m.HasPbr ? ToDisplay(st.Emissive) : st.Emissive, AlphaMode = (float)(int)m.Alpha,
            Metallic = m.Metallic, Roughness = m.Roughness, Pbr = m.HasPbr && !outline ? 1 : 0,
            HairCard = m.HasPbr && (m.Shading == "hair" || (m.Shading == "" && m.Alpha == AlphaMode.Mask && m.DoubleSided)) ? 1 : 0,
            Role = m.Shading switch { "skin" => 1, "eye" => 2, "hair" => 3, _ => 0 }, NormalScale = m.NormalScale,
            HasNormal = m.NormalTexture >= 0 && !outline ? 1 : 0,
            UvST = st.UvST,
        };
    }

    /// <summary>Linear → display (gamma 2.2) for colour factors.</summary>
    internal static Vector4 ToDisplay(Vector4 c) => new(MathF.Pow(Math.Max(c.X, 0), 1 / 2.2f), MathF.Pow(Math.Max(c.Y, 0), 1 / 2.2f), MathF.Pow(Math.Max(c.Z, 0), 1 / 2.2f), c.W);
    internal static Vector3 ToDisplay(Vector3 c) => new(MathF.Pow(Math.Max(c.X, 0), 1 / 2.2f), MathF.Pow(Math.Max(c.Y, 0), 1 / 2.2f), MathF.Pow(Math.Max(c.Z, 0), 1 / 2.2f));

    private void WriteJoints(ReadOnlySpan<Matrix4x4> joints)
    {
        var m = _ctx.Map(_skinCb, MapMode.WriteDiscard);
        joints.CopyTo(new Span<Matrix4x4>((void*)m.DataPointer, 256));
        _ctx.Unmap(_skinCb);
    }

    private void UpdateMorphs(Mesh mesh, float[] weights)
    {
        if (weights.AsSpan().SequenceEqual(mesh.LastWeights)) return;
        weights.CopyTo(mesh.LastWeights, 0);
        var p = mesh.Prim; var s = mesh.Scratch; var vc = p.VertexCount;
        for (var v = 0; v < vc; v++)
        {
            s[v * 6] = p.Positions[v * 3]; s[v * 6 + 1] = p.Positions[v * 3 + 1]; s[v * 6 + 2] = p.Positions[v * 3 + 2];
            s[v * 6 + 3] = p.Normals[v * 3]; s[v * 6 + 4] = p.Normals[v * 3 + 1]; s[v * 6 + 5] = p.Normals[v * 3 + 2];
        }
        for (var t = 0; t < weights.Length; t++)
        {
            var w = weights[t]; if (w == 0) continue;
            var tp = p.Targets[t].Positions; var tn = p.Targets[t].Normals;
            for (var v = 0; v < vc; v++)
            {
                s[v * 6] += tp[v * 3] * w; s[v * 6 + 1] += tp[v * 3 + 1] * w; s[v * 6 + 2] += tp[v * 3 + 2] * w;
                if (tn is not null) { s[v * 6 + 3] += tn[v * 3] * w; s[v * 6 + 4] += tn[v * 3 + 1] * w; s[v * 6 + 5] += tn[v * 3 + 2] * w; }
            }
        }
        var m = _ctx.Map(mesh.Stream0, MapMode.WriteDiscard);
        s.AsSpan().CopyTo(new Span<float>((void*)m.DataPointer, s.Length));
        _ctx.Unmap(mesh.Stream0);
    }

    /// <summary>True when the GPU was removed or reset (driver update, sleep, remote desktop); the caller recreates the renderer.</summary>
    public bool DeviceLost => _device.DeviceRemovedReason.Failure;

    private void UnloadModel()
    {
        foreach (var m in _meshes) { m.Stream0.Dispose(); m.Stream1.Dispose(); m.Index.Dispose(); }
        foreach (var t in _images) t?.Dispose();
        _meshes = []; _textures = []; _images = []; _model = null;
    }

    public void Dispose()
    {
        UnloadModel(); ReleaseTargets();
        _shadowSrv?.Dispose(); _shadowDsv?.Dispose(); _shadowTex?.Dispose(); _shadowSampler.Dispose(); _shadowRaster.Dispose(); _psShadow.Dispose();
        _white.Dispose(); _sampler.Dispose(); _cullNone.Dispose(); _cullBack.Dispose(); _cullFront.Dispose(); _opaque.Dispose(); _premultiplied.Dispose(); _depthWrite.Dispose(); _depthRead.Dispose();
        _frameCb.Dispose(); _materialCb.Dispose(); _skinCb.Dispose(); _layout.Dispose(); _vs.Dispose(); _ps.Dispose();
        _ctx.ClearState(); _ctx.Flush(); _ctx.Dispose();
        _device.AddRef(); LastDeviceRefsAtDispose = _device.Release() - 1;   // 0 means nothing else still holds the device
        _device.Dispose();
    }

    /// <summary>Diagnostics: references to the device still held by other objects when it was disposed (should be 0).</summary>
    public static long LastDeviceRefsAtDispose { get; private set; } = -1;
}
