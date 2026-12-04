using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using VoxStride.Contracts;
using VoxStride.Core.Diagnostics;
using VoxStride.Speech;

namespace VoxStride.Desktop;

/// <summary>
/// Describes the machine and VoxStride's configuration for troubleshooting, and exports a zip with the logs.
/// Contains no API keys (only whether each key is present), no audio and no history.
/// </summary>
public static class DiagnosticsReport
{
    public static string Environment(AppSettings settings, AppHost? host)
    {
        var sb = new StringBuilder();
        void Line(string k, object? v) => sb.Append(k.PadRight(22)).Append(": ").AppendLine(Convert.ToString(v, CultureInfo.InvariantCulture));
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        Line("VoxStride", UpdateService.CurrentVersion.ToString(3) + "  log session " + DiagnosticsLog.SessionId);
        Line("Executable", System.Environment.ProcessPath);
        Line("Windows", WindowsVersion());
        Line("Runtime", RuntimeInformation.FrameworkDescription + " " + RuntimeInformation.ProcessArchitecture);
        Line("CPU cores / memory", $"{System.Environment.ProcessorCount} / {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1_048_576} MB available");
        Line("Process", $"pid {proc.Id}, {proc.WorkingSet64 / 1_048_576} MB, {proc.Threads.Count} threads, {proc.HandleCount} handles, up {(DateTime.Now - proc.StartTime).TotalMinutes:0} min");
        Line("Culture / UI / zone", $"{CultureInfo.CurrentCulture.Name} / {CultureInfo.CurrentUICulture.Name} / {TimeZoneInfo.Local.Id}");
        Line("Uptime (system)", TimeSpan.FromMilliseconds(System.Environment.TickCount64).ToString(@"d\.hh\:mm", CultureInfo.InvariantCulture));
        sb.AppendLine();
        Line("Speech engine", host?.SpeechEngineLabel ?? "(not started)");
        Line("Microphone (chosen)", settings.MicrophoneName ?? "Windows default");
        Line("Microphone (in use)", host?.MicrophoneLabel ?? "-");
        var devices = Safe(() => WaveInRecorder.Devices().ToArray(), []);
        var def = Safe(WaveInRecorder.DefaultDeviceIndex, -1);
        for (var i = 0; i < devices.Length; i++) Line($"  input device {i}", devices[i] + (i == def ? "   <- Windows default" : ""));
        if (devices.Length == 0) Line("  input devices", "none found");
        Line("Speech recognizers", string.Join(", ", Safe(() => SpeechEnvironment.RecognizerCultures().ToArray(), [])) is { Length: > 0 } r ? r : "none installed");
        Line("Windows voices", string.Join(", ", Safe(() => SpeechEnvironment.Voices().ToArray(), [])));
        sb.AppendLine();
        if (host is not null)
        {
            foreach (var k in Enum.GetValues<ProviderKind>())
                Line($"{k} key", host.Secrets.Load(ProviderSelector.SecretName(k)) is { Length: > 0 } ? "present" : "not set");
            Line("AI providers now", host.ProviderSetupText().Replace("\n", " | "));
        }
        sb.AppendLine();
        sb.AppendLine("Settings:");
        foreach (var (k, v) in settings.Snapshot().OrderBy(p => p.Key, StringComparer.Ordinal)) sb.Append("  ").Append(k.PadRight(28)).Append(' ').AppendLine(v);
        return sb.ToString();
    }

    /// <summary>Writes a zip with all log files and the environment summary; returns the path.</summary>
    /// <summary>The reference of the last saved report (e.g. VS-3F9A2C), to quote when reporting a problem.</summary>
    public static string? LastReference { get; private set; }

    public static string Export(string zipPath, AppSettings settings, AppHost? host, params (string Name, string Content)[] extra)
    {
        DiagnosticsLog.Flush(TimeSpan.FromSeconds(2));
        if (File.Exists(zipPath)) File.Delete(zipPath);
        // §17 (2026-12-04): everything is scrubbed again on the way out: keys, the Windows user name and user folder,
        // e-mail addresses and phone-like numbers (logs were only key-redacted before), and the report gets a reference.
        var user = System.Environment.UserName;
        var reference = "VS-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3));
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var env = zip.CreateEntry("environment.txt");
        using (var w = new StreamWriter(env.Open(), new UTF8Encoding(false)))
            w.Write("Report reference: " + reference + "\r\n" + SupportReport.Scrub(Environment(settings, host), user));
        // §17: the last commands, each from what was heard to what was really done (VX-… ids also appear in the logs)
        using (var w = new StreamWriter(zip.CreateEntry("commands.txt").Open(), new UTF8Encoding(false)))
            w.Write(SupportReport.Scrub(string.Join("\r\n", VoxStride.Core.Diagnostics.CommandTraces.Recent().Select(t => t.Format())), user));
        foreach (var (name, content) in extra)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            w.Write(SupportReport.Scrub(content, user));
        }
        foreach (var f in DiagnosticsLog.Files())
        {
            // The live log is open for writing; read through a shared read (newest part of a very large log only).
            using var src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (src.Length > SupportReport.MaxBytesPerLog) src.Seek(-SupportReport.MaxBytesPerLog, SeekOrigin.End);
            using var r = new StreamReader(src, Encoding.UTF8);
            using var w = new StreamWriter(zip.CreateEntry(Path.GetFileName(f)).Open(), new UTF8Encoding(false));
            w.Write(SupportReport.Scrub(r.ReadToEnd(), user));
        }
        LastReference = reference;
        Log.Info("app", $"diagnostics report {reference} saved ({new FileInfo(zipPath).Length / 1024} KB)");
        return zipPath;
    }

    /// <summary>"Windows 11 24H2 (build 26100.2605)" from the registry (read-only).</summary>
    public static string WindowsVersion()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var build = k?.GetValue("CurrentBuildNumber") as string ?? System.Environment.OSVersion.Version.Build.ToString(CultureInfo.InvariantCulture);
            var ubr = k?.GetValue("UBR") is int u ? "." + u.ToString(CultureInfo.InvariantCulture) : "";
            var name = int.TryParse(build, out var b) && b >= 22000 ? "Windows 11" : "Windows 10";
            var display = k?.GetValue("DisplayVersion") as string;
            var edition = k?.GetValue("EditionID") as string;
            return $"{name} {display} {edition} (build {build}{ubr})".Replace("  ", " ", StringComparison.Ordinal);
        }
        catch (Exception) { return System.Environment.OSVersion.VersionString; }
    }

    private static T Safe<T>(Func<T> f, T fallback) { try { return f(); } catch (Exception) { return fallback; } }
}
