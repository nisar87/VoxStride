using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using VoxStride.Contracts;

namespace VoxStride.Core.Diagnostics;

/// <summary>
/// §17 (2026-12-04): a support report the user can look at before sharing. A zip with a summary (version, Windows,
/// provider/model names, state) and the recent log files, scrubbed again here: API keys and tokens (Log.Redact), the
/// Windows user name in paths, e-mail addresses, and phone-like numbers. Nothing is sent anywhere; the user decides.
/// The report has a short reference (e.g. VS-3F9A2C) to quote when reporting "Open Paint failed".
/// </summary>
public static partial class SupportReport
{
    public const long MaxBytesPerLog = 4 * 1024 * 1024;   // newest part of each log only

    public static string Scrub(string text, string? userName)
    {
        if (string.IsNullOrEmpty(text)) return text;
        text = Log.Redact(text);
        text = Email().Replace(text, "<email>");
        text = UserPath().Replace(text, m => m.Groups[1].Value + "<user>");
        if (userName is { Length: >= 2 }) text = Regex.Replace(text, @"(?<![\p{L}\p{Nd}])" + Regex.Escape(userName) + @"(?![\p{L}\p{Nd}])", "<user>", RegexOptions.IgnoreCase);
        text = Phone().Replace(text, "<number>");
        return text;
    }

    /// <summary>Writes the report to <paramref name="zipPath"/> and returns its reference.</summary>
    public static string Create(string zipPath, IReadOnlyDictionary<string, string> facts, IEnumerable<string> logFiles, string? userName, DateTimeOffset now)
    {
        var reference = "VS-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(3));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(zipPath))!);
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var summary = new StringBuilder()
            .AppendLine("VoxStride support report " + reference)
            .AppendLine("Created: " + now.ToString("yyyy-MM-dd HH:mm zzz"))
            .AppendLine("Contains: this summary and recent app logs with keys, your user name, e-mail addresses and numbers removed.")
            .AppendLine("Not included: API keys, audio, screenshots, your files. Review it before you share it.")
            .AppendLine();
        foreach (var (k, v) in facts) summary.AppendLine($"{k}: {Scrub(v, userName)}");
        WriteEntry(zip, "summary.txt", summary.ToString());
        foreach (var file in logFiles.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string text;
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length > MaxBytesPerLog) fs.Seek(-MaxBytesPerLog, SeekOrigin.End);
                using var r = new StreamReader(fs, Encoding.UTF8);
                text = r.ReadToEnd();
            }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            WriteEntry(zip, "logs/" + Path.GetFileName(file), Scrub(text, userName));
        }
        return reference;
    }

    private static void WriteEntry(ZipArchive zip, string name, string text)
    {
        using var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        w.Write(text);
    }

    [GeneratedRegex(@"((?:[A-Za-z]:)?[\\/]+Users[\\/]+)[^\\/""':\r\n]+?(?=[\\/]|$)", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex UserPath();
    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")] private static partial Regex Email();
    [GeneratedRegex(@"(?<![\w.:\-])\+?\d[\d \-]{9,}\d(?![\w.:\-])")] private static partial Regex Phone();
}
