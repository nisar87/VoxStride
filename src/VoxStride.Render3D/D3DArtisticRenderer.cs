using System;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using VoxStride.Core.Artistic;

namespace VoxStride.Render3D;

/// <summary>
/// Renderer for artwork-driven 2.5D characters (VoxStride.Core.Artistic): painted layers as textured triangle meshes,
/// drawn back to front with premultiplied alpha in an orthographic canvas space. Masks (e.g. irises inside the eye
/// opening) use the stencil buffer. No lighting or shadows: the shading is part of the artwork.
/// Output is premultiplied BGRA for the existing transparent companion window, like <see cref="D3DAvatarRenderer"/>.
/// </summary>
public sealed unsafe class D3DArtisticRenderer : IDisposable
{
    private const string Hlsl = """
cbuffer Frame : register(b0) { float2 Scale; float2 Offset; float Opacity; float Clip; float2 Pad; };
Texture2D Atlas : register(t0); SamplerState Samp : register(s0);
struct VSIn { float2 pos : POSITION; float2 uv : TEXCOORD0; };
struct PSIn { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
PSIn VSMain(VSIn i) { PSIn o; float2 p = i.pos * Scale + Offset; o.pos = float4(p.x, p.y, 0, 1); o.uv = i.uv; return o; }
float4 PSMain(PSIn i) : SV_TARGET
{
    float4 c = Atlas.Sample(Samp, i.uv) * Opacity;   // atlas is premultiplied at upload
    if (Clip > 0 && c.a < Clip) discard;               // stencil mask pass: only covered pixels count
    return c;
}
""";

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameData { public Vector2 Scale, Offset; public float Opacity, Clip; public Vector2 Pad; }

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _ctx;
    private readonly ID3D11VertexShader _vs;
    private readonly ID3D11PixelShader _ps;
    private readonly ID3D11InputLayout _layout;
    private readonly ID3D11Buffer _frameCb;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11RasterizerState _raster;
    private readonly ID3D11BlendState _premultiplied, _noColor;
    private readonly ID3D11DepthStencilState _plain, _writeMask, _testMask;
    private ID3D11Texture2D? _color, _resolve, _staging, _depth;
    private ID3D11RenderTargetView? _rtv; private ID3D11DepthStencilView? _dsv;
    private int _w, _h;
    private ID3D11ShaderResourceView? _atlas;
    private ID3D11Buffer[] _pos = [], _uv = [], _idx = [];
    private ArtisticRig? _rig;
    private int[] _maskOf = [];
    public RendererInfo Info { get; }
    public int Msaa { get; }

    public D3DArtisticRenderer(bool forceSoftware = false, int maxMsaa = 4)
    {
        FeatureLevel[] levels = [FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];
        ID3D11Device? device = null; ID3D11DeviceContext? ctx = null; FeatureLevel level = default;
        var software = forceSoftware;
        if (forceSoftware || D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, levels, out device, out level, out ctx).Failure)
        {
            software = true;
            D3D11.D3D11CreateDevice(null, DriverType.Warp, DeviceCreationFlags.BgraSupport, levels, out device, out level, out ctx).CheckError();
        }
        _device = device!; _ctx = ctx!;
        var name = software ? "Microsoft Basic Render Driver (software)" : "GPU"; long vram = 0;
        try
        {
            using var dxgi = _device.QueryInterface<IDXGIDevice>(); using var adapter = dxgi.GetAdapter();
            var d = adapter.Description; name = d.Description; vram = (long)(d.DedicatedVideoMemory / (1024 * 1024));
            if (d.VendorId == 0x1414 && d.DeviceId == 0x8c) software = true;
        }
        catch (Exception) { }
        Msaa = maxMsaa >= 4 && _device.CheckMultisampleQualityLevels(Format.B8G8R8A8_UNorm, 4) > 0 ? 4 : maxMsaa >= 2 && _device.CheckMultisampleQualityLevels(Format.B8G8R8A8_UNorm, 2) > 0 ? 2 : 1;
        Info = new RendererInfo(name, software, level.ToString(), Msaa, vram);
        var vsCode = Compiler.Compile(Hlsl, "VSMain", "artistic.hlsl", "vs_4_0", ShaderFlags.OptimizationLevel3);
        var psCode = Compiler.Compile(Hlsl, "PSMain", "artistic.hlsl", "ps_4_0", ShaderFlags.OptimizationLevel3);
        _vs = _device.CreateVertexShader(vsCode.Span); _ps = _device.CreatePixelShader(psCode.Span);
        _layout = _device.CreateInputLayout([new InputElementDescription("POSITION", 0, Format.R32G32_Float, 0, 0), new InputElementDescription("TEXCOORD", 0, Format.R32G32_Float, 0, 1)], vsCode.Span);
        _frameCb = _device.CreateBuffer((uint)Marshal.SizeOf<FrameData>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write);
        _sampler = _device.CreateSamplerState(SamplerDescription.LinearClamp);
        _raster = _device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid) { MultisampleEnable = true, ScissorEnable = false });
        var pre = new BlendDescription(Blend.One, Blend.InverseSourceAlpha, Blend.One, Blend.InverseSourceAlpha);
        _premultiplied = _device.CreateBlendState(pre);
        var none = new BlendDescription(Blend.One, Blend.Zero); none.RenderTarget[0].RenderTargetWriteMask = ColorWriteEnable.None;
        _noColor = _device.CreateBlendState(none);
        _plain = _device.CreateDepthStencilState(new DepthStencilDescription(false, DepthWriteMask.Zero, ComparisonFunction.Always));
        _writeMask = _device.CreateDepthStencilState(new DepthStencilDescription(false, DepthWriteMask.Zero, ComparisonFunction.Always)
        {
            StencilEnable = true, StencilReadMask = 0xFF, StencilWriteMask = 0xFF,
            FrontFace = new DepthStencilOperationDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Replace, ComparisonFunction.Always),
            BackFace = new DepthStencilOperationDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Replace, ComparisonFunction.Always),
        });
        _testMask = _device.CreateDepthStencilState(new DepthStencilDescription(false, DepthWriteMask.Zero, ComparisonFunction.Always)
        {
            StencilEnable = true, StencilReadMask = 0xFF, StencilWriteMask = 0,
            FrontFace = new DepthStencilOperationDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Keep, ComparisonFunction.Equal),
            BackFace = new DepthStencilOperationDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Keep, ComparisonFunction.Equal),
        });
    }

    /// <summary>Uploads a rig. The atlas is decoded by the caller (WIC/WPF) into straight BGRA; it is premultiplied here.</summary>
    public void Load(ArtisticRig rig, DecodedImage atlas)
    {
        Unload();
        if (atlas.Width != rig.AtlasWidth || atlas.Height != rig.AtlasHeight || atlas.Bgra.Length < atlas.Width * atlas.Height * 4) throw new ArgumentException("Atlas size mismatch.");
        var pm = (byte[])atlas.Bgra.Clone();
        for (var i = 0; i < pm.Length; i += 4) { var a = pm[i + 3]; if (a == 255) continue; pm[i] = (byte)((pm[i] * a + 127) / 255); pm[i + 1] = (byte)((pm[i + 1] * a + 127) / 255); pm[i + 2] = (byte)((pm[i + 2] * a + 127) / 255); }
        var desc = new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)atlas.Width, (uint)atlas.Height, 1, 0, BindFlags.ShaderResource | BindFlags.RenderTarget, ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.GenerateMips);
        using (var tex = _device.CreateTexture2D(desc))
        {
            fixed (byte* p = pm) _ctx.UpdateSubresource(new MappedSubresource((IntPtr)p, (uint)atlas.Width * 4, 0), tex, 0);
            _atlas = _device.CreateShaderResourceView(tex);
        }
        _ctx.GenerateMips(_atlas);
        _pos = new ID3D11Buffer[rig.Parts.Length]; _uv = new ID3D11Buffer[rig.Parts.Length]; _idx = new ID3D11Buffer[rig.Parts.Length];
        for (var i = 0; i < rig.Parts.Length; i++)
        {
            var p = rig.Parts[i];
            _pos[i] = _device.CreateBuffer((uint)(p.Vertices.Length * 4), BindFlags.VertexBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write);
            _uv[i] = _device.CreateBuffer(p.Uvs, BindFlags.VertexBuffer, ResourceUsage.Immutable);
            _idx[i] = _device.CreateBuffer(p.Indices, BindFlags.IndexBuffer, ResourceUsage.Immutable);
        }
        _maskOf = rig.Parts.Select(p => p.Mask is null ? -1 : Array.FindIndex(rig.Parts, q => q.Id == p.Mask)).ToArray();
        _rig = rig;
    }

    /// <summary>
    /// Draws the evaluated pose into a premultiplied BGRA buffer. <paramref name="fit"/> maps canvas px to output px:
    /// output = canvas × scale + offset (offset in output px).
    /// </summary>
    public TimeSpan Render(ArtisticPose pose, int width, int height, float scale, Vector2 offset, Span<byte> output)
    {
        if (_rig is null) throw new InvalidOperationException("No character loaded.");
        if (output.Length < width * height * 4) throw new ArgumentException("Output buffer too small.");
        var sw = Stopwatch.StartNew();
        EnsureTargets(width, height);
        _ctx.ClearRenderTargetView(_rtv!, new Color4(0, 0, 0, 0));
        _ctx.OMSetRenderTargets(_rtv!, _dsv);
        _ctx.RSSetViewport(new Viewport(width, height)); _ctx.RSSetState(_raster);
        _ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList); _ctx.IASetInputLayout(_layout);
        _ctx.VSSetShader(_vs); _ctx.PSSetShader(_ps);
        _ctx.VSSetConstantBuffers(0, [_frameCb]); _ctx.PSSetConstantBuffers(0, [_frameCb]);
        _ctx.PSSetSampler(0, _sampler); _ctx.PSSetShaderResource(0, _atlas!);
        // canvas px -> NDC
        var s = new Vector2(scale * 2f / width, -scale * 2f / height);
        var o = new Vector2(offset.X * 2f / width - 1, 1 - offset.Y * 2f / height);
        for (var i = 0; i < _rig.Parts.Length; i++)
        {
            var op = pose.Opacity[i]; if (op <= 0.001f) continue;
            var m = _maskOf[i];
            if (m >= 0)
            {
                _ctx.ClearDepthStencilView(_dsv!, DepthStencilClearFlags.Stencil, 1, 0);
                _ctx.OMSetBlendState(_noColor); _ctx.OMSetDepthStencilState(_writeMask, 1);
                DrawPart(m, pose, s, o, 1, 0.5f);
                _ctx.OMSetDepthStencilState(_testMask, 1);
            }
            else _ctx.OMSetDepthStencilState(_plain, 0);
            _ctx.OMSetBlendState(_premultiplied);
            DrawPart(i, pose, s, o, op, 0);
        }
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

    private void DrawPart(int i, ArtisticPose pose, Vector2 s, Vector2 o, float opacity, float clip)
    {
        var pos = pose.Positions[i];
        var mapped = _ctx.Map(_pos[i], MapMode.WriteDiscard);
        fixed (float* p = pos) Buffer.MemoryCopy(p, (void*)mapped.DataPointer, pos.Length * 4, pos.Length * 4);
        _ctx.Unmap(_pos[i]);
        var f = new FrameData { Scale = s, Offset = o, Opacity = opacity, Clip = clip };
        var cb = _ctx.Map(_frameCb, MapMode.WriteDiscard); *(FrameData*)cb.DataPointer = f; _ctx.Unmap(_frameCb);
        _ctx.IASetVertexBuffers(0, [_pos[i], _uv[i]], [8u, 8u], [0u, 0u]);
        _ctx.IASetIndexBuffer(_idx[i], Format.R32_UInt, 0);
        _ctx.DrawIndexed((uint)_rig!.Parts[i].Indices.Length, 0, 0);
    }

    private void EnsureTargets(int w, int h)
    {
        if (w == _w && h == _h && _color is not null) return;
        ReleaseTargets(); _w = w; _h = h;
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

    private void Unload()
    {
        foreach (var b in _pos) b.Dispose(); foreach (var b in _uv) b.Dispose(); foreach (var b in _idx) b.Dispose();
        _pos = []; _uv = []; _idx = []; _atlas?.Dispose(); _atlas = null; _rig = null;
    }

    public bool DeviceLost => _device.DeviceRemovedReason.Failure;
    public int LastDeviceRefsAtDispose { get; private set; } = -1;

    public void Dispose()
    {
        Unload(); ReleaseTargets();
        _sampler.Dispose(); _raster.Dispose(); _premultiplied.Dispose(); _noColor.Dispose(); _plain.Dispose(); _writeMask.Dispose(); _testMask.Dispose();
        _frameCb.Dispose(); _layout.Dispose(); _vs.Dispose(); _ps.Dispose();
        _ctx.ClearState(); _ctx.Flush(); _ctx.Dispose();
        _device.AddRef(); LastDeviceRefsAtDispose = (int)_device.Release() - 1;
        _device.Dispose();
    }
}
