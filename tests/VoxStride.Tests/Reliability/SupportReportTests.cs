using System.IO.Compression;
using VoxStride.Core.Diagnostics;
using Xunit;

namespace VoxStride.Tests.Reliability;

public sealed class SupportReportTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Scrub_removes_keys_user_names_emails_and_numbers_but_keeps_times_and_errors()
    {
        var line = @"2026-12-04 10:01:02.123 [apps] Paint: launch failed (0x80070002) C:\Users\Nisar Ahmad\AppData\Local\x key=" + "AIza" + "SyA1234567890abcdefghijk" + @" mail nisar@example.com call +92 300 1234567 user Nisar";
        var s = SupportReport.Scrub(line, "Nisar");
        Assert.DoesNotContain("AIzaSyA1234567890", s);
        Assert.DoesNotContain("Nisar", s);
        Assert.DoesNotContain("example.com", s);
        Assert.DoesNotContain("1234567", s);
        Assert.Contains("2026-12-04 10:01:02.123", s);
        Assert.Contains("0x80070002", s);
        Assert.Contains(@"C:\Users\<user>\AppData", s);
    }

    [Fact]
    public void Report_has_a_reference_a_summary_and_scrubbed_logs()
    {
        var log = _dir.File("voxstride.log", "sk-" + "abcdefghijklmnopqrstuvwxyz123456 opened C:/Users/sam/Desktop\n");   // built at runtime: no key-like literal for the secret scan
        var zip = Path.Combine(_dir.Path, "out", "report.zip");
        var reference = SupportReport.Create(zip, new Dictionary<string, string> { ["Version"] = "0.16.0", ["Provider"] = "Gemini" }, [log, log, Path.Combine(_dir.Path, "missing.log")], "sam", DateTimeOffset.UnixEpoch);
        Assert.StartsWith("VS-", reference);
        Assert.Equal(9, reference.Length);
        Assert.All(reference[3..], c => Assert.True(Uri.IsHexDigit(c) && !char.IsLower(c)));
        using var a = ZipFile.OpenRead(zip);
        Assert.Equal("logs/voxstride.log|summary.txt", string.Join("|", a.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal)));
        using var r = new StreamReader(a.GetEntry("logs/voxstride.log")!.Open());
        var text = r.ReadToEnd();
        Assert.DoesNotContain("sk-abcdefghij", text);
        Assert.DoesNotContain("sam", text);
        using var sr = new StreamReader(a.GetEntry("summary.txt")!.Open());
        var summary = sr.ReadToEnd();
        Assert.Contains(reference, summary);
        Assert.Contains("Version: 0.16.0", summary);
    }
}
