using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Documents;
using VoxStride.Core.Execution;
using VoxStride.Core.Files;
using VoxStride.Core.Live;
using VoxStride.Core.Tools;
using VoxStride.Core.Voice;
using Xunit;

namespace VoxStride.Tests;

/// <summary>
/// Owner correction phase 2026-12-02, P2: "separate PDF files with the weather for different cities" produced one DOCX,
/// then a second DOCX with the same information. These run the real document tool through the live companion, writing
/// real files to a temporary folder, and read the PDFs back.
/// </summary>
public sealed class MultiDeliverableTests : IAsyncDisposable
{
    private sealed class Folders(string documents) : IKnownFolders
    {
        public string? Resolve(KnownFolder f) => f is KnownFolder.Documents ? documents : null;
    }

    private sealed class Mic : IAudioCaptureDevice
    {
        public string Label => "test mic";
        public int SampleRate => 16000;
        public event Action<byte[]>? DataAvailable;
        public event Action<string>? Error;
        public void Start() { _ = DataAvailable; _ = Error; }
        public void Stop() { }
        public void Dispose() { }
    }

    private sealed class NeverApproves : IUserApproval
    {
        public Task<Approval?> RequestAsync(ApprovalRequest request, CancellationToken ct) => Task.FromResult<Approval?>(null);
    }

    private readonly TempDir _docs = new();
    private readonly FakeTransports _transports = new();
    private readonly LiveCompanion _c;
    private readonly List<CompanionCaption> _captions = [];

    public MultiDeliverableTests()
    {
        var registry = new ToolRegistry().Add(new CreateDocumentTool(new FileScope(new Folders(_docs.Path))));
        var authority = new RunAuthority(TimeProvider.System);
        var approval = new LiveApproval(new NeverApproves(), TimeProvider.System);
        var broker = new ToolBroker(registry, authority, new InMemoryJournal(), approval, new NoStandingRules(), new RecordingSink(), TimeProvider.System);
        _c = new LiveCompanion(_transports.Create, new AudioHub(() => new Mic()) { AutoGainEnabled = false }, new FakeSpeaker(), registry, broker, authority, approval, null,
            new LiveOptions { TranscriptGrace = TimeSpan.FromMilliseconds(200) }, TimeProvider.System);
        _c.Caption += c => { lock (_captions) _captions.Add(c); };
    }

    public async ValueTask DisposeAsync() { await _c.DisposeAsync(); _docs.Dispose(); }

    private FakeLiveTransport T => _transports[^1];

    private static async Task Until(Func<bool> condition, int ms = 5000)
    {
        for (var i = 0; i < ms / 20 && !condition(); i++) await Task.Delay(20);
        Assert.True(condition(), "condition not reached in time");
    }

    private static LiveFunctionCall Create(string id, string format, string name, string text) =>
        new(id, "files_create_document", new JsonObject { ["format"] = format, ["name"] = name, ["text"] = text, ["open"] = false });

    private const string Ask = "Create separate PDF files with today's weather for Lahore, Karachi and Islamabad";

    [Fact]
    public async Task TheAiIsToldTheTaskIsNotFinishedAfterTheFirstFile()
    {
        await _c.StartAsync();
        T.Raise(new LiveInputText(Ask));
        T.Raise(new LiveToolCall([Create("c1", "pdf", "Lahore weather", "# Lahore weather\n- Sunny, 31 °C\n- Humidity 40 %")]));
        await Until(() => T.ToolResponses.Count == 1);
        var task = T.ToolResponses[0].Response["task"]!.AsObject();
        Assert.False(task["finished"]!.GetValue<bool>());
        var missing = task["stillMissing"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
        Assert.Contains(missing, m => m.Contains("Karachi"));
        Assert.Contains(missing, m => m.Contains("Islamabad"));
    }

    [Fact]
    public async Task ThreeSeparateVerifiedPdfsFinishTheTask()
    {
        await _c.StartAsync();
        T.Raise(new LiveInputText(Ask));
        T.Raise(new LiveToolCall([
            Create("c1", "pdf", "Lahore weather", "# Lahore weather\n- Sunny, 31 °C\n- Humidity 40 %"),
            Create("c2", "pdf", "Karachi weather", "# Karachi weather\n- Humid, 29 °C\n- Sea breeze from the south-west"),
            Create("c3", "pdf", "Islamabad weather", "# Islamabad weather\n- Clear, 22 °C\n- Humidity 35 %"),
        ]));
        await Until(() => T.ToolResponses.Count == 3);
        Assert.All(T.ToolResponses, r => Assert.True(r.Response["verified"]!.GetValue<bool>()));
        Assert.True(T.ToolResponses[2].Response["task"]!["finished"]!.GetValue<bool>());
        var files = Directory.GetFiles(_docs.Path, "*.pdf").OrderBy(f => f).ToList();
        Assert.Equal(3, files.Count);                                                     // the number of files
        foreach (var f in files)
        {
            Assert.True(File.ReadAllBytes(f).AsSpan().StartsWith("%PDF-"u8));             // a real PDF
            var text = string.Concat(DocumentReader.Read(f, null, CancellationToken.None).Blocks.Select(b => b.Text));
            var city = Path.GetFileNameWithoutExtension(f).Split(' ')[0];
            Assert.Contains(city, text);                                                  // its own city
            foreach (var other in new[] { "Lahore", "Karachi", "Islamabad" }.Where(c => c != city)) Assert.DoesNotContain(other, text);
        }
        T.Raise(new LiveTurnComplete());
        await Task.Delay(100);
        lock (_captions) Assert.DoesNotContain(_captions, c => c.Speaker == CaptionSpeaker.System && c.Text.Contains("partly"));
    }

    [Fact]
    public async Task ADocxInsteadOfAPdfIsCalledOutAndReportedToTheUser()
    {
        await _c.StartAsync();
        T.Raise(new LiveInputText(Ask));
        T.Raise(new LiveToolCall([Create("c1", "docx", "Lahore weather", "# Lahore weather\n- Sunny, 31 °C")]));
        await Until(() => T.ToolResponses.Count == 1);
        var problems = T.ToolResponses[0].Response["task"]!["problems"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
        Assert.Contains(problems, p => p.Contains("Word document") && p.Contains("PDF"));
        T.Raise(new LiveTurnComplete());                                                  // the model stops here, as it did
        await Until(() => { lock (_captions) return _captions.Any(c => c.Speaker == CaptionSpeaker.System && c.Text.StartsWith("Only partly done")); });
    }

    [Fact]
    public async Task UrduScriptInAPdfIsRefusedWithTheReasonNotSwitched()
    {
        await _c.StartAsync();
        T.Raise(new LiveInputText("make a pdf with this line"));
        T.Raise(new LiveToolCall([Create("c1", "pdf", "line", "لاہور کا موسم")]));
        await Until(() => T.ToolResponses.Count == 1);
        Assert.Equal("pdf_script_unsupported", T.ToolResponses[0].Response["error"]!.GetValue<string>());
        Assert.Empty(Directory.GetFiles(_docs.Path));
    }
}

public sealed class PdfWriterTests
{
    [Fact]
    public void WritesAReadablePdfWithHeadingsBulletsAndTables()
    {
        var text = "# Weather report\nA long paragraph " + string.Concat(Enumerable.Repeat("that keeps going ", 40)) + "end.\n- First point\n- Second point\n\n| City | °C |\n|---|---|\n| Lahore | 31 |\n| Karachi | 29 |";
        var (bytes, expected) = PdfWriter.Build(text, "Pakistan – today’s weather");
        Assert.True(bytes.AsSpan().StartsWith("%PDF-1.4"u8));
        var path = Path.Combine(Path.GetTempPath(), $"vx-pdf-{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllBytes(path, bytes);
            var read = DocumentReader.Read(path, null, CancellationToken.None);
            Assert.Equal("pdf", read.Format);
            Assert.Empty(PdfWriter.Check(read, expected));
            Assert.Contains("today’s", string.Concat(read.Blocks.Select(b => b.Text)));    // WinAnsi punctuation round-trips
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LongDocumentsFlowOntoMorePages()
    {
        var text = string.Join("\n", Enumerable.Range(1, 200).Select(i => $"Line number {i} of the report."));
        var (bytes, expected) = PdfWriter.Build(text);
        var path = Path.Combine(Path.GetTempPath(), $"vx-pdf-{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllBytes(path, bytes);
            var read = DocumentReader.Read(path, null, CancellationToken.None);
            Assert.True(read.Blocks.Count(b => b.Kind == "page-text") >= 3);
            Assert.Empty(PdfWriter.Check(read, expected));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void TextItCannotShowIsNamed()
    {
        Assert.Equal("", PdfWriter.Unsupported("Lahore 31 °C – “sunny” • café €5"));
        Assert.NotEqual("", PdfWriter.Unsupported("لاہور"));
        Assert.Throws<PdfTextUnsupportedException>(() => PdfWriter.Build("موسم"));
    }

    [Fact]
    public void ADifferentFileIsNotAcceptedAsTheWrittenPdf()
    {
        var (_, expected) = PdfWriter.Build("# Lahore\nSunny");
        var (other, _) = PdfWriter.Build("# Karachi\nHumid");
        var path = Path.Combine(Path.GetTempPath(), $"vx-pdf-{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllBytes(path, other);
            Assert.NotEmpty(PdfWriter.Check(DocumentReader.Read(path, null, CancellationToken.None), expected));
        }
        finally { File.Delete(path); }
    }
}
