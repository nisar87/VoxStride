using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace VoxStride.Core.Creative;

/// <summary>An RGBA image in memory (8 bits per channel, straight alpha).</summary>
public sealed class RgbaImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }
    public RgbaImage(int width, int height, byte[]? pixels = null)
    {
        if (width <= 0 || height <= 0 || (long)width * height > RasterLimits.MaxPixels) throw new CreativeRejectedException("too_large", "The image is too large.");
        Width = width; Height = height; Pixels = pixels ?? new byte[width * height * 4];
    }
    public (byte R, byte G, byte B, byte A) Get(int x, int y) { var i = (y * Width + x) * 4; return (Pixels[i], Pixels[i + 1], Pixels[i + 2], Pixels[i + 3]); }
}

public static class RasterLimits
{
    /// <summary>At most 25 megapixels per image (100 MB of RGBA).</summary>
    public const long MaxPixels = 25_000_000;
    public const int MaxSide = 10_000;
    public const int MaxFileBytes = 40 << 20;
    /// <summary>All images decoded for one composition together (the canvas included).</summary>
    public const long MaxPixelsPerCall = 60_000_000;
}

/// <summary>
/// Minimal, bounded PNG codec in the base library (no packages): decodes non-interlaced 8-bit greyscale, RGB, palette,
/// grey+alpha and RGBA (and 16-bit, reduced to 8); encodes RGBA with filter 0. Decompressed size is capped by the
/// declared dimensions; anything else (interlaced, other bit depths, APNG) is refused, never guessed.
/// </summary>
public static class Png
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = MakeCrcTable();

    private static uint[] MakeCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    public static uint Crc(ReadOnlySpan<byte> data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    public static bool IsPng(ReadOnlySpan<byte> b) => b.Length >= 8 && b[..8].SequenceEqual(Signature);

    public static byte[] Encode(RgbaImage img, IReadOnlyDictionary<string, string>? text = null)
    {
        using var ms = new MemoryStream();
        ms.Write(Signature);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, img.Width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), img.Height);
        ihdr[8] = 8; ihdr[9] = 6; // 8-bit RGBA
        Chunk(ms, "IHDR", ihdr);
        foreach (var (k, v) in text ?? new Dictionary<string, string>())
        {
            var key = Encoding.Latin1.GetBytes(k.Length > 79 ? k[..79] : k);
            var val = Encoding.Latin1.GetBytes(new string(v.Select(c => c < 256 && (c >= 32 || c == '\n') ? c : '?').ToArray()));
            Chunk(ms, "tEXt", [.. key, 0, .. val]);
        }
        using (var raw = new MemoryStream())
        {
            using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
            {
                var stride = img.Width * 4;
                for (var y = 0; y < img.Height; y++) { z.WriteByte(0); z.Write(img.Pixels, y * stride, stride); }
            }
            Chunk(ms, "IDAT", raw.ToArray());
        }
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var td = new byte[4 + data.Length];
        Encoding.ASCII.GetBytes(type, td);
        data.CopyTo(td, 4);
        s.Write(td);
        BinaryPrimitives.WriteUInt32BigEndian(len, Crc(td));
        s.Write(len);
    }

    public static (int Width, int Height) ReadSize(ReadOnlySpan<byte> b)
    {
        if (!IsPng(b) || b.Length < 33) throw new CreativeRejectedException("invalid_image", "That isn't a PNG image.");
        return (BinaryPrimitives.ReadInt32BigEndian(b[16..]), BinaryPrimitives.ReadInt32BigEndian(b[20..]));
    }

    public static RgbaImage Decode(byte[] b) => Decode(b, CancellationToken.None);

    /// <summary>Decodes with cancellation checked per row and an optional pixel budget (callers decoding several images
    /// pass what is left of their total, so many large images can't add up to a decompression bomb).</summary>
    public static RgbaImage Decode(byte[] b, CancellationToken ct, long maxPixels = RasterLimits.MaxPixels)
    {
        if (!IsPng(b)) throw new CreativeRejectedException("invalid_image", "That isn't a PNG image.");
        int width = 0, height = 0, depth = 0, colorType = -1;
        byte[]? palette = null, trns = null;
        using var idat = new MemoryStream();
        var pos = 8;
        var sawEnd = false;
        while (pos + 12 <= b.Length)
        {
            var len = BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(pos));
            if (len < 0 || pos + 12L + len > b.Length) throw new CreativeRejectedException("invalid_image", "The PNG is damaged (chunk length).");
            var type = Encoding.ASCII.GetString(b, pos + 4, 4);
            var data = b.AsSpan(pos + 8, len);
            if (Crc(b.AsSpan(pos + 4, 4 + len)) != BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(pos + 8 + len))) throw new CreativeRejectedException("invalid_image", "The PNG is damaged (checksum).");
            switch (type)
            {
                case "IHDR":
                    if (len != 13) throw new CreativeRejectedException("invalid_image", "The PNG is damaged (header).");
                    width = BinaryPrimitives.ReadInt32BigEndian(data); height = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                    depth = data[8]; colorType = data[9];
                    if (data[12] != 0) throw new CreativeRejectedException("unsupported_image", "Interlaced PNGs aren't supported; save it again without interlacing.");
                    if (width <= 0 || height <= 0 || width > RasterLimits.MaxSide || height > RasterLimits.MaxSide || (long)width * height > Math.Min(maxPixels, RasterLimits.MaxPixels))
                        throw new CreativeRejectedException("too_large", "That image is too large.");
                    if (depth is not (8 or 16) || colorType is not (0 or 2 or 3 or 4 or 6) || colorType == 3 && depth != 8)
                        throw new CreativeRejectedException("unsupported_image", "That PNG uses a pixel format I don't read (8 or 16 bits per channel only).");
                    break;
                case "PLTE": palette = data.ToArray(); break;
                case "tRNS": trns = data.ToArray(); break;
                case "acTL": throw new CreativeRejectedException("unsupported_image", "Animated PNGs aren't supported.");
                case "IDAT":
                    if (idat.Length + len > RasterLimits.MaxFileBytes) throw new CreativeRejectedException("too_large", "That image is too large.");
                    idat.Write(data); break;
                case "IEND": sawEnd = true; break;
            }
            pos += 12 + len;
            if (sawEnd) break;
        }
        if (width == 0 || !sawEnd) throw new CreativeRejectedException("invalid_image", "The PNG is incomplete.");
        var channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, _ => 4 };
        var bpp = channels * depth / 8;
        var stride = width * bpp;
        var expected = (long)(stride + 1) * height;
        var raw = new byte[expected];
        idat.Position = 0;
        using (var z = new ZLibStream(idat, CompressionMode.Decompress))
        {
            var read = 0;
            while (read < raw.Length) { ct.ThrowIfCancellationRequested(); var n = z.Read(raw, read, Math.Min(raw.Length - read, 1 << 20)); if (n == 0) break; read += n; }
            if (read != raw.Length) throw new CreativeRejectedException("invalid_image", "The PNG's image data is incomplete.");
        }
        var prev = new byte[stride];
        var cur = new byte[stride];
        var img = new RgbaImage(width, height);
        for (var y = 0; y < height; y++)
        {
            if ((y & 63) == 0) ct.ThrowIfCancellationRequested();
            var off = y * (stride + 1);
            var filter = raw[off];
            Array.Copy(raw, off + 1, cur, 0, stride);
            for (var i = 0; i < stride; i++)
            {
                int a = i >= bpp ? cur[i - bpp] : 0, up = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                cur[i] = filter switch
                {
                    0 => cur[i],
                    1 => (byte)(cur[i] + a),
                    2 => (byte)(cur[i] + up),
                    3 => (byte)(cur[i] + (a + up) / 2),
                    4 => (byte)(cur[i] + Paeth(a, up, c)),
                    _ => throw new CreativeRejectedException("invalid_image", "The PNG is damaged (filter)."),
                };
            }
            for (var x = 0; x < width; x++)
            {
                byte S(int ch) => depth == 8 ? cur[x * bpp + ch] : cur[x * bpp + ch * 2];
                byte r, g, bl, al = 255;
                switch (colorType)
                {
                    case 0: r = g = bl = S(0); if (trns is { Length: >= 2 } && depth == 8 && S(0) == trns[1]) al = 0; break;
                    case 2: r = S(0); g = S(1); bl = S(2); break;
                    case 3:
                        var idx = cur[x];
                        if (palette is null || idx * 3 + 2 >= palette.Length) throw new CreativeRejectedException("invalid_image", "The PNG's palette is damaged.");
                        r = palette[idx * 3]; g = palette[idx * 3 + 1]; bl = palette[idx * 3 + 2];
                        if (trns is not null && idx < trns.Length) al = trns[idx];
                        break;
                    case 4: r = g = bl = S(0); al = S(1); break;
                    default: r = S(0); g = S(1); bl = S(2); al = S(3); break;
                }
                var o = (y * width + x) * 4;
                img.Pixels[o] = r; img.Pixels[o + 1] = g; img.Pixels[o + 2] = bl; img.Pixels[o + 3] = al;
            }
            (prev, cur) = (cur, prev);
        }
        return img;
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}

/// <summary>Uncompressed 24/32-bit BMP reader (bounded).</summary>
public static class Bmp
{
    public static bool IsBmp(ReadOnlySpan<byte> b) => b.Length >= 54 && b[0] == (byte)'B' && b[1] == (byte)'M';

    public static RgbaImage Decode(byte[] b, CancellationToken ct = default, long maxPixels = RasterLimits.MaxPixels)
    {
        if (!IsBmp(b)) throw new CreativeRejectedException("invalid_image", "That isn't a BMP image.");
        var dataOffset = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(10));
        var width = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(18));
        var rawHeight = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(22));
        var bits = BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(28));
        var compression = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(30));
        if (bits is not (24 or 32) || compression is not (0 or 3)) throw new CreativeRejectedException("unsupported_image", "Only uncompressed 24- or 32-bit BMP images are supported.");
        var height = Math.Abs(rawHeight);
        if (width <= 0 || height <= 0 || width > RasterLimits.MaxSide || height > RasterLimits.MaxSide || (long)width * height > Math.Min(maxPixels, RasterLimits.MaxPixels)) throw new CreativeRejectedException("too_large", "That image is too large or damaged.");
        var bpp = bits / 8;
        var stride = (width * bpp + 3) & ~3;
        if (dataOffset < 54 || dataOffset + (long)stride * height > b.Length) throw new CreativeRejectedException("invalid_image", "The BMP is damaged.");
        var img = new RgbaImage(width, height);
        for (var y = 0; y < height; y++)
        {
            if ((y & 63) == 0) ct.ThrowIfCancellationRequested();
            var srcRow = dataOffset + (rawHeight > 0 ? height - 1 - y : y) * stride;
            for (var x = 0; x < width; x++)
            {
                var s = srcRow + x * bpp; var o = (y * width + x) * 4;
                img.Pixels[o] = b[s + 2]; img.Pixels[o + 1] = b[s + 1]; img.Pixels[o + 2] = b[s];
                img.Pixels[o + 3] = bpp == 4 && compression == 3 ? b[s + 3] : (byte)255;
            }
        }
        return img;
    }
}

/// <summary>A layer of a composition: an image placed in a box (fit contain/cover/stretch), a filled/outlined rectangle,
/// a filled ellipse or a filled five-pointed star in its box (Rotate: degrees clockwise), or text.</summary>
public sealed record CompositionLayer(string Type, int X, int Y, int W, int H, RgbaImage? Image = null, string Fit = "contain", (byte R, byte G, byte B, byte A)? Fill = null,
    (byte R, byte G, byte B, byte A)? Stroke = null, int StrokeWidth = 0, double Opacity = 1, string? Text = null, double FontSize = 0, double Rotate = 0);

/// <summary>Deterministic compositor: background, then each layer in order with alpha blending and bilinear scaling.</summary>
public static class ImageComposer
{
    public static (byte, byte, byte, byte) ParseColor(string? c, (byte, byte, byte, byte) fallback)
    {
        if (c is null) return fallback;
        var named = c.ToLowerInvariant() switch
        {
            "white" => "#ffffff", "black" => "#000000", "gray" => "#808080", "lightgray" => "#d3d3d3", "red" => "#ff0000", "green" => "#008000", "blue" => "#0000ff",
            "orange" => "#ffa500", "yellow" => "#ffff00", "purple" => "#800080", "teal" => "#008080", "navy" => "#000080", "transparent" => "#00000000",
            "lightblue" => "#add8e6", "lightyellow" => "#ffffe0", "lightgreen" => "#90ee90", "pink" => "#ffc0cb",
            _ => c,
        };
        if (System.Text.RegularExpressions.Regex.IsMatch(named, "^#[0-9a-fA-F]{6}([0-9a-fA-F]{2})?$"))
        {
            var v = Convert.FromHexString(named[1..]);
            return (v[0], v[1], v[2], v.Length == 4 ? v[3] : (byte)255);
        }
        throw new CreativeRejectedException("invalid_color", $"'{c}' isn't a colour I accept (use #RRGGBB, #RRGGBBAA or a basic colour name).");
    }

    public static RgbaImage Compose(int width, int height, (byte R, byte G, byte B, byte A) background, IReadOnlyList<CompositionLayer> layers, CancellationToken ct)
    {
        if (width is < 1 or > RasterLimits.MaxSide || height is < 1 or > RasterLimits.MaxSide) throw new CreativeRejectedException("invalid_size", $"Width and height must be between 1 and {RasterLimits.MaxSide}.");
        var img = new RgbaImage(width, height);
        var budget = new RasterBudget();          // U11-D review: rect/image/text layers share one bounded work budget
        for (var i = 0; i < img.Pixels.Length; i += 4) { img.Pixels[i] = background.R; img.Pixels[i + 1] = background.G; img.Pixels[i + 2] = background.B; img.Pixels[i + 3] = background.A; }
        foreach (var l in layers)
        {
            ct.ThrowIfCancellationRequested();
            if (l.Type != "text" && (l.W <= 0 || l.H <= 0)) throw new CreativeRejectedException("invalid_layer", "Every layer needs a positive width and height.");
            if (l.Type == "rect")
            {
                budget.Charge((long)Math.Max(0, Math.Min(width, (long)l.X + l.W) - Math.Max(0, l.X)) * Math.Max(0, Math.Min(height, (long)l.Y + l.H) - Math.Max(0, l.Y)));
                int rx0 = Math.Max(0, l.X), rx1 = (int)Math.Min(width, (long)l.X + l.W), ry0 = Math.Max(0, l.Y), ry1 = (int)Math.Min(height, (long)l.Y + l.H);
                if (l.Fill is { } f)
                    for (var y = ry0; y < ry1; y++) { if ((y & 255) == 0) ct.ThrowIfCancellationRequested(); for (var x = rx0; x < rx1; x++) Blend(img, x, y, f, l.Opacity); }
                if (l.Stroke is { } s && l.StrokeWidth > 0)
                    for (var y = ry0; y < ry1; y++)
                        for (var x = rx0; x < rx1; x++)
                            if (x - l.X < l.StrokeWidth || l.X + l.W - 1 - x < l.StrokeWidth || y - l.Y < l.StrokeWidth || l.Y + l.H - 1 - y < l.StrokeWidth) Blend(img, x, y, s, l.Opacity);
            }
            else if (l.Type == "image" && l.Image is { } src)
            {
                // placement box after fitting
                double sx = (double)l.W / src.Width, sy = (double)l.H / src.Height;
                double scaleX = sx, scaleY = sy;
                if (l.Fit == "contain") scaleX = scaleY = Math.Min(sx, sy);
                else if (l.Fit == "cover") scaleX = scaleY = Math.Max(sx, sy);
                var dw = src.Width * scaleX; var dh = src.Height * scaleY;
                var ox = l.X + (l.W - dw) / 2; var oy = l.Y + (l.H - dh) / 2;
                int x0 = Math.Max(0, Math.Max(l.X, (int)Math.Floor(ox))), x1 = Math.Min(width, Math.Min(l.X + l.W, (int)Math.Ceiling(ox + dw)));
                int y0 = Math.Max(0, Math.Max(l.Y, (int)Math.Floor(oy))), y1 = Math.Min(height, Math.Min(l.Y + l.H, (int)Math.Ceiling(oy + dh)));
                for (var y = y0; y < y1; y++)
                {
                    if ((y & 255) == 0) ct.ThrowIfCancellationRequested();
                    for (var x = x0; x < x1; x++)
                    {
                        var u = (x + 0.5 - ox) / scaleX - 0.5; var v = (y + 0.5 - oy) / scaleY - 0.5;
                        if (u < -0.5 || v < -0.5 || u > src.Width - 0.5 || v > src.Height - 0.5) continue;
                        Blend(img, x, y, Sample(src, u, v), l.Opacity);
                    }
                }
            }
            else if (l.Type == "text" && l.Text is { Length: > 0 } text)
            {
                // U11-D (G-1): labels drawn with the bundled font; the top of the text box is at (X, Y)
                var color = l.Fill ?? (0, 0, 0, 255);
                var canvas = new RasterCanvas(img, budget, ct);
                var size = l.FontSize > 0 ? l.FontSize : 16;
                if (l.Stroke is { } plate)
                {
                    var (w, h) = TextRaster.Measure(text, size);
                    canvas.FillRect(l.X - 4, l.Y - 2, w + 8, h + 4, plate, l.Opacity);
                }
                canvas.DrawText(text, l.X, l.Y + TextRaster.AscentPx(size), size, color, "start", l.Opacity);
            }
            else if (l.Type is "ellipse" or "star")
            {
                // owner report 2026-12-02 (a flag without its crescent and star): round shapes and stars, anti-aliased
                var f = l.Fill ?? throw new CreativeRejectedException("invalid_layer", $"An {l.Type} layer needs a fill colour.");
                double cx = l.X + l.W / 2.0, cy = l.Y + l.H / 2.0;
                var path = l.Type == "ellipse" ? RasterCanvas.EllipsePath(cx, cy, l.W / 2.0, l.H / 2.0) : StarPath(cx, cy, l.W / 2.0, l.H / 2.0, l.Rotate);
                new RasterCanvas(img, budget, ct).Fill([path], f, l.Opacity);
            }
            else throw new CreativeRejectedException("invalid_layer", "Layers are 'image', 'rect', 'ellipse', 'star' or 'text'.");
        }
        return img;
    }

    /// <summary>A regular five-pointed star: outer points on the ellipse (rx, ry) around (cx, cy), the first pointing up,
    /// turned <paramref name="rotateDeg"/> degrees clockwise; inner points at the regular pentagram ratio.</summary>
    internal static List<(double, double)> StarPath(double cx, double cy, double rx, double ry, double rotateDeg)
    {
        const double inner = 0.38196601125;          // (3 − √5) / 2: the inner vertices of a regular pentagram
        var pts = new List<(double, double)>(10);
        for (var k = 0; k < 10; k++)
        {
            var a = (-90 + rotateDeg + k * 36) * Math.PI / 180;
            var r = k % 2 == 0 ? 1 : inner;
            pts.Add((cx + rx * r * Math.Cos(a), cy + ry * r * Math.Sin(a)));
        }
        return pts;
    }

    private static (byte, byte, byte, byte) Sample(RgbaImage s, double u, double v)
    {
        int x0 = Math.Clamp((int)Math.Floor(u), 0, s.Width - 1), y0 = Math.Clamp((int)Math.Floor(v), 0, s.Height - 1);
        int x1 = Math.Min(x0 + 1, s.Width - 1), y1 = Math.Min(y0 + 1, s.Height - 1);
        double fx = Math.Clamp(u - x0, 0, 1), fy = Math.Clamp(v - y0, 0, 1);
        byte Ch(int ch)
        {
            double a = s.Pixels[(y0 * s.Width + x0) * 4 + ch], b = s.Pixels[(y0 * s.Width + x1) * 4 + ch];
            double c = s.Pixels[(y1 * s.Width + x0) * 4 + ch], d = s.Pixels[(y1 * s.Width + x1) * 4 + ch];
            return (byte)Math.Round(a * (1 - fx) * (1 - fy) + b * fx * (1 - fy) + c * (1 - fx) * fy + d * fx * fy);
        }
        return (Ch(0), Ch(1), Ch(2), Ch(3));
    }

    internal static void Blend(RgbaImage img, int x, int y, (byte R, byte G, byte B, byte A) c, double opacity)
    {
        if (x < 0 || y < 0 || x >= img.Width || y >= img.Height) return;
        var i = (y * img.Width + x) * 4;
        var sa = c.A / 255.0 * Math.Clamp(opacity, 0, 1);
        if (sa <= 0) return;
        var da = img.Pixels[i + 3] / 255.0;
        var oa = sa + da * (1 - sa);
        byte Mix(byte s, byte d) => (byte)Math.Round((s * sa + d * da * (1 - sa)) / oa);
        img.Pixels[i] = Mix(c.R, img.Pixels[i]); img.Pixels[i + 1] = Mix(c.G, img.Pixels[i + 1]); img.Pixels[i + 2] = Mix(c.B, img.Pixels[i + 2]);
        img.Pixels[i + 3] = (byte)Math.Round(oa * 255);
    }
}
