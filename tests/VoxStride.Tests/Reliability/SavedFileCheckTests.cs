using System.IO.Compression;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Agent;
using VoxStride.Core.Execution;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Reliability;

/// <summary>§9: a file saved through another app's window (Paint: draw, Save as PNG) is confirmed from its own bytes, and
/// the task ledger counts only a confirmed file as the delivered output. Synthetic pictures in a temp "Desktop" only.</summary>
public sealed class SavedFileCheckTests : IDisposable
{
    private readonly string _desk = Path.Combine(Path.GetTempPath(), "vx-saved-" + Guid.NewGuid().ToString("N"));
    private readonly SavedFileCheckTool _tool;

    public SavedFileCheckTests()
    {
        Directory.CreateDirectory(_desk);
        _tool = new SavedFileCheckTool(new FileScope(new FixedFolders(_desk)));
    }

    public void Dispose() { try { Directory.Delete(_desk, true); } catch (IOException) { } }

    private Task<ToolResult> Check(string path, string? format = null, int? minutes = null)
    {
        var a = new JsonObject { ["path"] = path };
        if (format is not null) a["format"] = format;
        if (minutes is not null) a["savedWithinMinutes"] = minutes;
        return _tool.ExecuteAsync(a, null!, default).AsTask();
    }

    [Fact]
    public async Task AFileTheAppIsStillWritingIsConfirmedOnceItIsComplete()
    {
        // CI 2026-12-08: Paint closed its Save dialog, then wrote the PNG a moment later; the check saw 0 bytes and failed
        var path = Path.Combine(_desk, "late.png");
        File.WriteAllBytes(path, []);
        var writer = Task.Run(async () => { await Task.Delay(700); File.WriteAllBytes(path, Png(40, 30, 2, 0, drawn: true)); });
        var r = await Check("Desktop/late.png", "png");
        await writer;
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
    }

    [Fact]
    public async Task AFileThatAppearsJustAfterTheDialogClosesIsFound()
    {
        var path = Path.Combine(_desk, "soon.png");
        var writer = Task.Run(async () => { await Task.Delay(400); File.WriteAllBytes(path, Png(40, 30, 2, 0, drawn: true)); });
        var r = await Check("Desktop/soon.png", "png");
        await writer;
        Assert.Equal(ToolOutcome.Success, r.Outcome);
    }

    [Theory]
    [InlineData(2, 0)]   // RGB, no filter
    [InlineData(6, 1)]   // RGBA, Sub filter
    [InlineData(2, 2)]   // Up
    [InlineData(6, 3)]   // Average
    [InlineData(2, 4)]   // Paeth
    public async Task APictureWithSomethingDrawnInItIsConfirmed(int colourType, int filter)
    {
        File.WriteAllBytes(Path.Combine(_desk, "sun.png"), Png(40, 30, colourType, filter, drawn: true));
        var r = await Check("Desktop/sun.png", "png");
        Assert.Equal(ToolOutcome.Success, r.Outcome);
        Assert.True(r.Verified);
        Assert.Equal(40, r.ObservedState!["width"]!.GetValue<int>());
        Assert.False(r.ObservedState["blank"]!.GetValue<bool>());
        Assert.Contains("something drawn", r.Message);
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(6, 4)]
    public async Task AnEmptyCanvasIsNotADrawing(int colourType, int filter)
    {
        File.WriteAllBytes(Path.Combine(_desk, "sun.png"), Png(40, 30, colourType, filter, drawn: false));
        var r = await Check("Desktop/sun.png", "png");
        Assert.Equal(ToolOutcome.Failure, r.Outcome);
        Assert.Equal("verify_blank_image", r.ErrorCode);
        Assert.False(r.Verified);
        Assert.Equal(FailureKind.Verification, FailureKinds.Classify(r.ErrorCode));
    }

    [Fact]
    public async Task TheFormatComesFromTheBytesNotTheName()
    {
        // Paint kept its default type: a PNG named .jpg is still a PNG
        File.WriteAllBytes(Path.Combine(_desk, "sun.jpg"), Png(8, 8, 2, 0, drawn: true));
        var r = await Check("Desktop/sun.jpg", "jpeg");
        Assert.Equal("wrong_format", r.ErrorCode);
        Assert.Contains("PNG picture", r.Message);
        File.WriteAllBytes(Path.Combine(_desk, "a.png"), [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4]);
        Assert.Equal("wrong_format", (await Check("Desktop/a.png", "png")).ErrorCode);
        Assert.Equal(ToolOutcome.Success, (await Check("Desktop/a.png", "jpg")).Outcome);
    }

    [Fact]
    public async Task AnOldFileIsNotTheOneJustSaved()
    {
        var p = Path.Combine(_desk, "sun.png");
        File.WriteAllBytes(p, Png(8, 8, 2, 0, drawn: true));
        File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddHours(-3));
        Assert.Equal("verify_not_new", (await Check("Desktop/sun.png", "png")).ErrorCode);
        Assert.Equal(ToolOutcome.Success, (await Check("Desktop/sun.png", "png", minutes: 600)).Outcome);
    }

    [Fact]
    public async Task MissingEmptyAndOutsideFilesAreSaidPlainly()
    {
        Assert.Equal("not_found", (await Check("Desktop/nothing.png")).ErrorCode);
        File.WriteAllBytes(Path.Combine(_desk, "zero.png"), []);
        Assert.Equal("verify_empty_file", (await Check("Desktop/zero.png")).ErrorCode);
        Assert.Equal("path_not_allowed", (await Check(Path.Combine(Path.GetTempPath(), "x.png"))).ErrorCode);
        Assert.False(_tool.Definition.Mutates);
        Assert.Equal(RiskTier.Read, _tool.Definition.Risk);
    }

    [Fact]
    public async Task OfficeFilesAndTextAreRecognisedFromTheirContents()
    {
        var docx = Path.Combine(_desk, "note.docx");
        using (var z = ZipFile.Open(docx, ZipArchiveMode.Create)) z.CreateEntry("word/document.xml");
        Assert.Equal("docx", (await Check("Desktop/note.docx", "docx")).ObservedState!["format"]!.GetValue<string>());
        File.WriteAllText(Path.Combine(_desk, "n.txt"), "hello");
        Assert.Equal(ToolOutcome.Success, (await Check("Desktop/n.txt", "txt")).Outcome);
        Assert.Equal("wrong_format", (await Check("Desktop/n.txt", "pdf")).ErrorCode);
    }

    [Fact]
    public async Task ABmpFromPaintIsCheckedForContentToo()
    {
        File.WriteAllBytes(Path.Combine(_desk, "b.bmp"), Bmp(10, 6, drawn: true));
        File.WriteAllBytes(Path.Combine(_desk, "w.bmp"), Bmp(10, 6, drawn: false));
        Assert.Equal(ToolOutcome.Success, (await Check("Desktop/b.bmp", "bmp")).Outcome);
        Assert.Equal("verify_blank_image", (await Check("Desktop/w.bmp", "bmp")).ErrorCode);
    }

    [Theory]
    [InlineData("draw a sun in paint and save it as a png on the desktop", "png")]
    [InlineData("Paint kholo, ek ghar banao aur jpg mein save karo", "jpg")]
    [InlineData("save the drawing as a bitmap", "bmp")]
    public void APictureFormatIsARequirement(string words, string format)
    {
        var req = TaskRequirements.Extract(words);
        Assert.Contains(format, req.Formats);
    }

    [Fact]
    public void SettingAPictureAsWallpaperIsNotAnOutputRequest() =>
        Assert.DoesNotContain("png", TaskRequirements.Extract("set sun.png from Pictures as my wallpaper").Formats);

    [Fact]
    public async Task TheLedgerCountsOnlyAConfirmedSaveAsTheOutput()
    {
        var ledger = new TaskLedger(TaskRequirements.Extract("draw a sun in paint and save it as a png on the desktop"));
        // the UI steps alone (keys, typing a name, pressing Save) deliver nothing
        ledger.Record("ui_press_keys", new JsonObject { ["keys"] = "ctrl+s" }, ToolResult.Ok(new JsonObject(), "pressed", true), true);
        Assert.False(ledger.Progress().Finished);
        // a blank save is not the output
        File.WriteAllBytes(Path.Combine(_desk, "sun.png"), Png(20, 20, 2, 0, drawn: false));
        var blank = new JsonObject { ["path"] = "Desktop/sun.png", ["format"] = "png" };
        ledger.Record(SavedFileCheckTool.Name, blank, await _tool.ExecuteAsync(blank, null!, default), false);
        Assert.False(ledger.Progress().Finished);
        File.WriteAllBytes(Path.Combine(_desk, "sun.png"), Png(20, 20, 2, 0, drawn: true));
        var ok = await _tool.ExecuteAsync(blank, null!, default);
        ledger.Record(SavedFileCheckTool.Name, blank, ok, false);
        ledger.Record(SavedFileCheckTool.Name, blank, ok, false);   // checking twice is still one file
        var p = ledger.Progress();
        Assert.True(p.Finished, string.Join("; ", p.Missing.Concat(p.Problems)));
        Assert.Single(p.Done);
    }

    // ---------- synthetic pictures ----------

    private static byte[] Png(int w, int h, int colourType, int filter, bool drawn)
    {
        var ch = colourType == 6 ? 4 : 3;
        var raw = new byte[h * (w * ch + 1)];
        var prev = new byte[w * ch];
        for (var y = 0; y < h; y++)
        {
            var px = new byte[w * ch];
            for (var x = 0; x < w; x++)
            {
                var ink = drawn && Math.Abs(x - w / 2) < 4 && Math.Abs(y - h / 2) < 4;
                px[x * ch] = ink ? (byte)250 : (byte)255; px[x * ch + 1] = ink ? (byte)200 : (byte)255; px[x * ch + 2] = ink ? (byte)0 : (byte)255;
                if (ch == 4) px[x * ch + 3] = 255;
            }
            var row = y * (w * ch + 1);
            raw[row] = (byte)filter;
            for (var i = 0; i < px.Length; i++)
            {
                int a = i >= ch ? px[i - ch] : 0, b = prev[i], c = i >= ch ? prev[i - ch] : 0;
                var pred = filter switch { 1 => a, 2 => b, 3 => (a + b) >> 1, 4 => Paeth(a, b, c), _ => 0 };
                raw[row + 1 + i] = (byte)(px[i] - pred);
            }
            prev = px;
        }
        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BE(ihdr, 0, w); BE(ihdr, 4, h); ihdr[8] = 8; ihdr[9] = (byte)colourType;
        Chunk(ms, "IHDR", ihdr);
        using (var zs = new MemoryStream())
        {
            using (var z = new ZLibStream(zs, CompressionLevel.Fastest, leaveOpen: true)) z.Write(raw);
            Chunk(ms, "IDAT", zs.ToArray());
        }
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static int Paeth(int a, int b, int c) { var p = a + b - c; int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c); return pa <= pb && pa <= pc ? a : pb <= pc ? b : c; }
    private static void BE(byte[] d, int i, int v) { d[i] = (byte)(v >> 24); d[i + 1] = (byte)(v >> 16); d[i + 2] = (byte)(v >> 8); d[i + 3] = (byte)v; }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4]; BE(len, 0, data.Length); s.Write(len);
        s.Write(System.Text.Encoding.ASCII.GetBytes(type)); s.Write(data);
        s.Write(new byte[4]);   // CRC not read by the checker
    }

    private static byte[] Bmp(int w, int h, bool drawn)
    {
        var stride = (w * 3 + 3) & ~3;
        var d = new byte[54 + stride * h];
        d[0] = (byte)'B'; d[1] = (byte)'M';
        BitConverter.GetBytes(d.Length).CopyTo(d, 2); BitConverter.GetBytes(54).CopyTo(d, 10); BitConverter.GetBytes(40).CopyTo(d, 14);
        BitConverter.GetBytes(w).CopyTo(d, 18); BitConverter.GetBytes(h).CopyTo(d, 22); BitConverter.GetBytes((short)1).CopyTo(d, 26); BitConverter.GetBytes((short)24).CopyTo(d, 28);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var p = 54 + y * stride + x * 3;
                var ink = drawn && x == 3 && y == 2;
                d[p] = ink ? (byte)0 : (byte)255; d[p + 1] = 255; d[p + 2] = 255;
            }
        return d;
    }
}
