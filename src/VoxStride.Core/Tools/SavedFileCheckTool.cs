using System.IO.Compression;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;

namespace VoxStride.Core.Tools;

/// <summary>What a saved file really is, read from its bytes (never from its name).</summary>
public sealed record SavedFileFacts(string Format, long Bytes, DateTime ModifiedUtc, int? Width, int? Height, bool? Blank, bool ContentChecked);

/// <summary>
/// §9 (Production Intelligence, 2026-12-04): when VoxStride works inside another app through the screen (Paint: draw, then
/// Save As PNG), nothing confirmed that the file really exists. The UI steps could all "succeed" while the save dialog went
/// to another folder, kept the old format or saved an empty canvas. This read-only check looks at the file itself: it
/// exists inside the allowed folders, was written recently (in this task), its bytes are the requested format, and an image
/// is not a single flat colour. The task ledger counts a file confirmed here as a delivered output.
/// </summary>
public sealed class SavedFileCheckTool(FileScope scope, TimeProvider? time = null) : FileOpsToolBase(scope)
{
    public const string Name = "files_check_saved";
    public static readonly string[] Formats = ["png", "jpg", "bmp", "gif", "pdf", "docx", "xlsx", "pptx", "txt", "csv"];
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public override ToolDefinition Definition { get; } = new(
        Name,
        "Confirm that a file another app saved (for example a picture saved from Paint, a document saved from Notepad or Word) really exists, " +
        "was saved just now, is really in the requested format (read from its contents, not its name) and, for a picture, is not blank. " +
        "Call it after any save you did through an app's own window, before telling the user the file is saved. No changes.",
        Schema.Object(
            ("path", Schema.Str("The saved file, e.g. 'Pictures\\\\sun.png' or a full path", null, 400), true),
            ("format", Schema.Str("The format the user asked for", null, 5, Formats), false),
            ("savedWithinMinutes", Schema.Int("How recent the save must be (default 30)", 1, 1440), false)),
        RiskTier.Read, false);

    /// <summary>
    /// Apps such as Paint finish writing a moment AFTER their Save dialog closes (CI 2026-12-08: the check read the new
    /// PNG while it was still 0 bytes and reported a failure although the file was complete a moment later). So a file that
    /// doesn't exist yet, is empty, or is still being written (changed in the last moments, or locked) is given a short
    /// time to settle before it is judged. A file that stays empty or missing after that is still reported as such.
    /// </summary>
    internal static async Task SettleAsync(string path, TimeSpan missingWait, TimeSpan writeWait, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        long lastLen = -1; DateTime lastWrite = default;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var waited = DateTime.UtcNow - started;
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists) { if (waited >= missingWait) return; }
                else
                {
                    var stable = fi.Length > 0 && fi.Length == lastLen && fi.LastWriteTimeUtc == lastWrite;
                    var old = fi.Length > 0 && DateTime.UtcNow - fi.LastWriteTimeUtc > TimeSpan.FromSeconds(2);
                    if (stable || old || waited >= writeWait) return;
                    lastLen = fi.Length; lastWrite = fi.LastWriteTimeUtc;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { if (waited >= writeWait) return; }
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (Scope.TryResolve(Str(args, "path"), out var settlePath, out _)) await SettleAsync(settlePath, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        return await CheckAsync(args).ConfigureAwait(false);
    }

    private ValueTask<ToolResult> CheckAsync(JsonObject args)
    {
        if (!Scope.TryResolve(Str(args, "path"), out var path, out var err)) return Done(ToolResult.Fail("path_not_allowed", err));
        if (!File.Exists(path)) return Done(ToolResult.Fail("not_found", $"There is no file {Path.GetFileName(path)} in {Path.GetFileName(Path.GetDirectoryName(path))}. The save may have gone to another folder or not happened."));
        SavedFileFacts f;
        try { f = Inspect(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Done(ToolResult.Fail("read_failed", $"I couldn't read {Path.GetFileName(path)}: {ex.Message}")); }
        var name = Path.GetFileName(path);
        var state = new JsonObject
        {
            ["path"] = path, ["format"] = f.Format, ["sizeBytes"] = f.Bytes,
            ["modified"] = f.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
            ["width"] = f.Width, ["height"] = f.Height, ["blank"] = f.Blank, ["contentChecked"] = f.ContentChecked,
        };
        ToolResult Fail(string code, string message) => new(ToolOutcome.Failure, state, code, message, false, false, [], null, TimeSpan.Zero);

        if (f.Bytes == 0) return Done(Fail("verify_empty_file", $"{name} exists but is empty (0 bytes)."));
        var want = Normalize(Str(args, "format"));
        if (want.Length > 0 && f.Format != want)
            return Done(Fail("wrong_format", $"{name} is really a {Describe(f.Format)}, not a {Describe(want)}. Save it again choosing {want.ToUpperInvariant()} as the type."));
        var minutes = Int(args, "savedWithinMinutes", 30);
        var age = _time.GetUtcNow().UtcDateTime - f.ModifiedUtc;
        if (age > TimeSpan.FromMinutes(minutes))
            return Done(Fail("verify_not_new", $"{name} was last saved {(int)age.TotalMinutes} minutes ago, so it isn't the file just saved. The new save may have gone elsewhere."));
        if (f.Blank == true) return Done(Fail("verify_blank_image", $"{name} is saved but the picture is completely blank (one flat colour), so the drawing isn't in it."));
        var size = f.Width is { } w && f.Height is { } h ? $", {w}×{h}" : "";
        var content = f.ContentChecked ? (f.Blank == false ? ", with something drawn in it" : "") : "";
        return Done(ToolResult.Ok(state, $"Confirmed: {name} is saved as a {Describe(f.Format)}{size}{content}.", true));
    }

    private static ValueTask<ToolResult> Done(ToolResult r) => ValueTask.FromResult(r);

    public static string Normalize(string format) => format.Trim().TrimStart('.').ToLowerInvariant() switch { "jpeg" => "jpg", var x => x };

    public static string Describe(string format) => format switch
    {
        "png" or "jpg" or "bmp" or "gif" => format.ToUpperInvariant() + " picture",
        "unknown" => "file of an unknown type",
        _ => TaskRequirementsNames.Name(format),
    };

    /// <summary>Reads the file's real type from its first bytes and, for PNG and BMP pictures, whether it is a single flat colour.</summary>
    public static SavedFileFacts Inspect(string path)
    {
        var info = new FileInfo(path);
        var head = new byte[Math.Min(4096, (int)Math.Min(info.Length, 4096))];
        using (var fs = File.OpenRead(path)) fs.ReadExactly(head);
        var format = Sniff(head, path);
        int? w = null, h = null; bool? blank = null; var checkedContent = false;
        if (format == "png" && info.Length <= 64L * 1024 * 1024 && Png.TryRead(File.ReadAllBytes(path), out var pw, out var ph, out var pb, out var pc)) { w = pw; h = ph; blank = pb; checkedContent = pc; }
        else if (format == "bmp" && info.Length <= 256L * 1024 * 1024 && Bmp.TryRead(File.ReadAllBytes(path), out var bw, out var bh, out var bb, out var bc)) { w = bw; h = bh; blank = bb; checkedContent = bc; }
        return new SavedFileFacts(format, info.Length, info.LastWriteTimeUtc, w, h, checkedContent ? blank : null, checkedContent);
    }

    private static string Sniff(byte[] b, string path)
    {
        bool Starts(params byte[] sig) => b.Length >= sig.Length && sig.Select((x, i) => b[i] == x).All(x => x);
        if (Starts(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A)) return "png";
        if (Starts(0xFF, 0xD8, 0xFF)) return "jpg";
        if (Starts(0x42, 0x4D) && b.Length >= 26) return "bmp";
        if (Starts(0x47, 0x49, 0x46, 0x38)) return "gif";
        if (Starts(0x25, 0x50, 0x44, 0x46)) return "pdf";
        if (Starts(0x50, 0x4B, 0x03, 0x04))
        {
            try
            {
                using var zip = ZipFile.OpenRead(path);
                var names = zip.Entries.Select(e => e.FullName).ToList();
                if (names.Any(n => n.StartsWith("word/", StringComparison.Ordinal))) return "docx";
                if (names.Any(n => n.StartsWith("xl/", StringComparison.Ordinal))) return "xlsx";
                if (names.Any(n => n.StartsWith("ppt/", StringComparison.Ordinal))) return "pptx";
            }
            catch (InvalidDataException) { }
            return "zip";
        }
        if (b.All(x => x != 0))
            return Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase) ? "csv" : "txt";
        return "unknown";
    }

    /// <summary>Minimal PNG reader: non-interlaced, 8-bit grey/RGB/palette/grey+alpha/RGBA (what Paint and most apps write).</summary>
    internal static class Png
    {
        public static bool TryRead(byte[] d, out int width, out int height, out bool blank, out bool contentChecked)
        {
            width = height = 0; blank = false; contentChecked = false;
            if (d.Length < 33) return false;
            int pos = 8, depth = 0, colour = 0, interlace = 0;
            using var idat = new MemoryStream();
            while (pos + 8 <= d.Length)
            {
                var len = (int)BE(d, pos); var type = System.Text.Encoding.ASCII.GetString(d, pos + 4, 4);
                if (len < 0 || pos + 12 + len > d.Length) return width > 0;
                if (type == "IHDR") { width = (int)BE(d, pos + 8); height = (int)BE(d, pos + 12); depth = d[pos + 16]; colour = d[pos + 17]; interlace = d[pos + 20]; }
                else if (type == "IDAT") idat.Write(d, pos + 8, len);
                else if (type == "IEND") break;
                pos += 12 + len;
            }
            if (width <= 0 || height <= 0) return false;
            var channels = colour switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
            if (depth != 8 || channels == 0 || interlace != 0 || (long)width * height > 40_000_000) return true;   // size known, content not checked
            var stride = width * channels;
            var raw = new byte[(long)(stride + 1) * height];
            try
            {
                idat.Position = 0;
                using var z = new ZLibStream(idat, CompressionMode.Decompress);
                var read = 0; int n;
                while (read < raw.Length && (n = z.Read(raw, read, raw.Length - read)) > 0) read += n;
                if (read < raw.Length) return true;
            }
            catch (InvalidDataException) { return true; }
            var prev = new byte[stride]; var cur = new byte[stride]; byte[]? first = null; var differs = false;
            for (var y = 0; y < height && !differs; y++)
            {
                var row = y * (stride + 1); var filter = raw[row];
                for (var x = 0; x < stride; x++)
                {
                    int a = x >= channels ? cur[x - channels] : 0, b = prev[x], c = x >= channels ? prev[x - channels] : 0, v = raw[row + 1 + x];
                    cur[x] = (byte)(filter switch { 1 => v + a, 2 => v + b, 3 => v + ((a + b) >> 1), 4 => v + Paeth(a, b, c), _ => v });
                }
                first ??= cur[..channels];
                for (var x = 0; x < stride && !differs; x++) differs = cur[x] != first[x % channels];
                (prev, cur) = (cur, prev);
            }
            blank = !differs; contentChecked = true;
            return true;
        }

        private static int Paeth(int a, int b, int c) { var p = a + b - c; int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c); return pa <= pb && pa <= pc ? a : pb <= pc ? b : c; }
        private static uint BE(byte[] d, int i) => (uint)(d[i] << 24 | d[i + 1] << 16 | d[i + 2] << 8 | d[i + 3]);
    }

    /// <summary>Minimal BMP reader: uncompressed 24/32-bit (Paint's BMP output).</summary>
    internal static class Bmp
    {
        public static bool TryRead(byte[] d, out int width, out int height, out bool blank, out bool contentChecked)
        {
            width = height = 0; blank = false; contentChecked = false;
            if (d.Length < 54) return false;
            var offset = BitConverter.ToInt32(d, 10); width = BitConverter.ToInt32(d, 18); height = Math.Abs(BitConverter.ToInt32(d, 22));
            int bpp = BitConverter.ToInt16(d, 28), compression = BitConverter.ToInt32(d, 30);
            if (width <= 0 || height <= 0) return false;
            if (bpp is not (24 or 32) || compression is not (0 or 3)) return true;
            var bytesPer = bpp / 8; var stride = (width * bytesPer + 3) & ~3;
            if (offset + (long)stride * height > d.Length) return true;
            var first = d.AsSpan(offset, 3).ToArray(); var differs = false;
            for (var y = 0; y < height && !differs; y++)
                for (var x = 0; x < width && !differs; x++)
                {
                    var p = offset + y * stride + x * bytesPer;
                    differs = d[p] != first[0] || d[p + 1] != first[1] || d[p + 2] != first[2];
                }
            blank = !differs; contentChecked = true;
            return true;
        }
    }
}

/// <summary>Format names shared with <see cref="VoxStride.Core.Agent.TaskRequirements"/> (kept in one place).</summary>
internal static class TaskRequirementsNames
{
    public static string Name(string f) => VoxStride.Core.Agent.TaskRequirements.FormatName(f);
}
