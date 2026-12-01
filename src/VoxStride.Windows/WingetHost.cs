using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using VoxStride.Contracts;
using VoxStride.Core.Packages;

namespace VoxStride.Windows;

/// <summary>
/// G-2: the Windows side of the winget adapter.
/// <list type="bullet">
/// <item>winget is found ONLY through the Microsoft App Installer package family
/// (<c>Microsoft.DesktopAppInstaller_8wekyb3d8bbwe</c>, whose publisher id is Microsoft's), never through PATH or the
/// per-user App Execution Alias (which any program could shadow). The file must be inside the protected
/// <c>%ProgramFiles%\WindowsApps</c> folder, must not be a link, and must carry a valid Authenticode signature whose
/// signer is Microsoft Corporation. Anything else → refused with a reason; nothing runs.</item>
/// <item>Arguments come only from <see cref="WingetCommand"/> (built from fixed templates) and are passed as an argument
/// list: no shell, no command line string, no "runas". Windows shows its own permission prompt if an installer needs it.</item>
/// <item>Read-only queries are bounded; on timeout VoxStride stops ITS OWN query child (winget search/show/list). An
/// install/upgrade is never stopped.</item>
/// </list>
/// Nothing here runs unless a tool asks: no timers, threads or caches.
/// </summary>
public sealed class WindowsWingetHost : IWingetHost
{
    public const string PackageFamily = "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe";
    private const int MaxOutputChars = 512 * 1024;

    public WingetLocation? Locate(out string reason)
    {
        var evidence = new List<string>();
        const string missing = "The Windows Package Manager (App Installer from Microsoft) isn't available here, so I can't install or update apps. You can get \"App Installer\" from the Microsoft Store yourself.";
        try
        {
            var (fullName, version) = BestPackage();
            if (fullName is null) { reason = missing; return null; }
            evidence.Add("package " + fullName);
            var dir = PackagePath(fullName);
            if (dir is null) { reason = missing; return null; }
            var exe = Path.Combine(dir, "winget.exe");
            var windowsApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps") + Path.DirectorySeparatorChar;
            if (!Path.GetFullPath(exe).StartsWith(windowsApps, StringComparison.OrdinalIgnoreCase))
            {
                reason = "winget isn't in Windows' protected app folder, so I won't run it.";
                Log.Warn("packages", "winget path outside WindowsApps: refused");
                return null;
            }
            var info = new FileInfo(exe);
            if (!info.Exists) { reason = missing; return null; }
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                reason = "winget is a link, not the real program, so I won't run it.";
                return null;
            }
            evidence.Add("in " + windowsApps.TrimEnd(Path.DirectorySeparatorChar));
            var trust = WinTrust.Verify(exe);
            if (trust != 0)
            {
                reason = "winget's signature couldn't be verified, so I won't run it.";
                Log.Warn("packages", $"winget signature check failed 0x{trust:X8}");
                return null;
            }
            var signer = WinTrust.Signer(exe);
            if (signer is null || !IsMicrosoft(new X500DistinguishedName(signer)))
            {
                reason = "winget isn't signed by Microsoft, so I won't run it.";
                Log.Warn("packages", "winget signer is not Microsoft: refused");
                return null;
            }
            evidence.Add("Authenticode valid, signer " + signer);
            reason = "";
            return new WingetLocation(exe, version, evidence);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or IOException or UnauthorizedAccessException or Win32Exception)
        {
            Log.Warn("packages", "winget could not be located", ex);
            reason = missing;
            return null;
        }
    }

    /// <summary>The signer's subject, parsed by RDN (review G2-7): exactly one CN and exactly one O, each exactly
    /// "Microsoft Corporation". A self-made certificate fails WinVerifyTrust before this; the root is not pinned
    /// (documented residual).</summary>
    public static bool IsMicrosoft(X500DistinguishedName subject)
    {
        const string CommonName = "2.5.4.3", Organization = "2.5.4.10";
        var cn = new List<string>(); var o = new List<string>();
        foreach (var rdn in subject.EnumerateRelativeDistinguishedNames())
        {
            if (rdn.HasMultipleElements) return false;
            var oid = rdn.GetSingleElementType().Value;
            var value = rdn.GetSingleElementValue();
            if (oid == CommonName && value is not null) cn.Add(value);
            if (oid == Organization && value is not null) o.Add(value);
        }
        return cn.Count == 1 && o.Count == 1 && cn[0] == "Microsoft Corporation" && o[0] == "Microsoft Corporation";
    }

    public static bool IsMicrosoft(string subject)
    {
        try { return IsMicrosoft(new X500DistinguishedName(subject)); }
        catch (System.Security.Cryptography.CryptographicException) { return false; }
    }

    public async Task<WingetRun> RunAsync(WingetLocation winget, WingetCommand command, TimeSpan timeout, CancellationToken ct)
    {
        if (command.ChangesThePc) throw new InvalidOperationException("install/upgrade must use Start");
        using var p = new Process { StartInfo = Info(winget, command, hidden: true) };
        try { if (!p.Start()) return new WingetRun(-1, "", false); }
        catch (Win32Exception ex) { Log.Warn("packages", $"winget did not start (error {ex.NativeErrorCode})"); return new WingetRun(-1, "", false); }
        p.StandardInput.Close();
        var output = Drain(p.StandardOutput);
        var errors = Drain(p.StandardError);
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bound.CancelAfter(timeout);
        try
        {
            await p.WaitForExitAsync(bound.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // our own read-only query child (search/show/list): stopped so it can't linger. Installs never come here.
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (Win32Exception) { }
            if (ct.IsCancellationRequested) throw;
            return new WingetRun(-1, "", true);
        }
        var text = await output.ConfigureAwait(false);
        await errors.ConfigureAwait(false);
        return new WingetRun(p.ExitCode, text, false);
    }

    public IWingetJob? Start(WingetLocation winget, WingetCommand command)
    {
        if (!command.ChangesThePc) throw new InvalidOperationException("read-only commands use RunAsync");
        var p = new Process { StartInfo = Info(winget, command, hidden: true), EnableRaisingEvents = true };
        var job = new Job(p);                                  // subscribes to Exited before the start, so no exit is missed
        try
        {
            if (!p.Start()) { p.Dispose(); return null; }
        }
        catch (Win32Exception ex)
        {
            Log.Warn("packages", $"winget did not start (error {ex.NativeErrorCode})");
            p.Dispose();
            return null;
        }
        Log.Info("packages", $"winget {command.Verb} started pid={p.Id}");
        p.StandardInput.Close();
        job.Started(Drain(p.StandardOutput), Drain(p.StandardError));
        return job;
    }

    public IWingetJob Reattach(int processId, DateTime processStartUtc)
    {
        try
        {
            var p = Process.GetProcessById(processId);
            // the same process only if its start time matches (ids are reused); otherwise it has ended
            if (Math.Abs((p.StartTime.ToUniversalTime() - processStartUtc).TotalSeconds) < 2) return new ReattachedJob(p, processStartUtc);
            p.Dispose();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { }
        return new ReattachedJob(null, processStartUtc);
    }

    private static ProcessStartInfo Info(WingetLocation winget, WingetCommand command, bool hidden)
    {
        var si = new ProcessStartInfo(winget.Executable)
        {
            UseShellExecute = false,                       // no shell: the argument list is passed as is
            RedirectStandardInput = true,                  // closed at once: winget can never wait for typed answers
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = hidden,                       // winget's console only; the installer's own window still shows
            WorkingDirectory = Environment.SystemDirectory,
        };
        foreach (var a in command.Arguments) si.ArgumentList.Add(a);
        return si;
    }

    private static async Task<string> Drain(StreamReader r)
    {
        var sb = new StringBuilder();
        var buf = new char[8192];
        int n;
        while ((n = await r.ReadAsync(buf.AsMemory()).ConfigureAwait(false)) > 0)
        {
            sb.Append(buf, 0, n);
            if (sb.Length > MaxOutputChars) sb.Remove(0, sb.Length - MaxOutputChars);   // keep the tail, bounded
        }
        return sb.ToString();
    }

    /// <summary>An install/upgrade VoxStride started. The exit code is captured on exit and the Process is disposed then
    /// (review G2-7); it is never killed.</summary>
    private sealed class Job : IWingetJob
    {
        private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task<string> _output = Task.FromResult("");
        private Task<string> _errors = Task.FromResult("");
        private readonly Process _p;

        public Job(Process p)
        {
            _p = p;
            p.Exited += (_, _) =>
            {
                int code;
                try { code = p.ExitCode; } catch (InvalidOperationException) { code = -1; }
                _exit.TrySetResult(code);
                _ = Task.WhenAll(_output, _errors).ContinueWith(_ => p.Dispose(), TaskScheduler.Default);
            };
        }

        public void Started(Task<string> output, Task<string> errors)
        {
            _output = output; _errors = errors;
            try { ProcessId = _p.Id; ProcessStartUtc = _p.StartTime.ToUniversalTime(); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        }

        public int? ProcessId { get; private set; }
        public DateTime? ProcessStartUtc { get; private set; }
        public bool HasExited => _exit.Task.IsCompleted;
        public int? ExitCode => _exit.Task.IsCompleted ? _exit.Task.Result : null;
        public string OutputTail => _output.IsCompleted ? Tail(_output.Result) : "";
        private static string Tail(string s) => s.Length > 2000 ? s[^2000..] : s;

        public async Task<bool> WaitAsync(TimeSpan max, CancellationToken ct)
        {
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bound.CancelAfter(max);
            try
            {
                await _exit.Task.WaitAsync(bound.Token).ConfigureAwait(false);
                try { await Task.WhenAll(_output, _errors).WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false); } catch (TimeoutException) { }
                return true;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return false;                              // still running: never stopped by VoxStride
            }
        }
    }

    /// <summary>After a restart: watches the earlier process if it still runs (exit code unknown either way).</summary>
    private sealed class ReattachedJob : IWingetJob
    {
        private readonly TaskCompletionSource _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ReattachedJob(Process? p, DateTime start)
        {
            ProcessStartUtc = start;
            if (p is null) { _exit.TrySetResult(); return; }
            ProcessId = p.Id;
            _ = p.WaitForExitAsync().ContinueWith(_ => { _exit.TrySetResult(); p.Dispose(); }, TaskScheduler.Default);
        }

        public int? ProcessId { get; }
        public DateTime? ProcessStartUtc { get; }
        public bool HasExited => _exit.Task.IsCompleted;
        public int? ExitCode => null;
        public string OutputTail => "";

        public async Task<bool> WaitAsync(TimeSpan max, CancellationToken ct)
        {
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bound.CancelAfter(max);
            try { await _exit.Task.WaitAsync(bound.Token).ConfigureAwait(false); return true; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        }
    }

    // ---- App Installer package lookup (kernel32, Windows 10+) ----

    private static (string? FullName, string? Version) BestPackage()
    {
        uint count = 0, len = 0;
        var rc = WingetNative.GetPackagesByPackageFamily(PackageFamily, ref count, IntPtr.Zero, ref len, IntPtr.Zero);
        if (rc != WingetNative.ErrorInsufficientBuffer || count == 0) return (null, null);
        var names = Marshal.AllocHGlobal(IntPtr.Size * (int)count);
        var buffer = Marshal.AllocHGlobal((int)len * 2);
        try
        {
            rc = WingetNative.GetPackagesByPackageFamily(PackageFamily, ref count, names, ref len, buffer);
            if (rc != 0) return (null, null);
            var arch = RuntimeInformation.ProcessArchitecture switch { Architecture.Arm64 => "arm64", Architecture.X86 => "x86", _ => "x64" };
            string? best = null; Version? bestVersion = null;
            for (var i = 0; i < count; i++)
            {
                var full = Marshal.PtrToStringUni(Marshal.ReadIntPtr(names, i * IntPtr.Size));
                if (full is null) continue;
                var parts = full.Split('_');
                if (parts.Length != 5 || !parts[0].Equals("Microsoft.DesktopAppInstaller", StringComparison.Ordinal) || !parts[4].Equals("8wekyb3d8bbwe", StringComparison.Ordinal)) continue;
                if (!parts[2].Equals(arch, StringComparison.OrdinalIgnoreCase) && !parts[2].Equals("neutral", StringComparison.OrdinalIgnoreCase)) continue;
                if (!System.Version.TryParse(parts[1], out var v)) continue;
                if (bestVersion is null || v > bestVersion) { best = full; bestVersion = v; }
            }
            return (best, bestVersion?.ToString());
        }
        finally
        {
            Marshal.FreeHGlobal(names);
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string? PackagePath(string fullName)
    {
        uint len = 0;
        var rc = WingetNative.GetPackagePathByFullName(fullName, ref len, null);
        if (rc != WingetNative.ErrorInsufficientBuffer || len == 0) return null;
        var buf = new char[len];
        rc = WingetNative.GetPackagePathByFullName(fullName, ref len, buf);
        return rc == 0 ? new string(buf, 0, (int)Math.Max(0, len - 1)).TrimEnd('\0') : null;
    }
}

internal static class WingetNative
{
    public const int ErrorInsufficientBuffer = 122;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern int GetPackagesByPackageFamily(string packageFamilyName, ref uint count, IntPtr packageFullNames, ref uint bufferLength, IntPtr buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern int GetPackagePathByFullName(string packageFullName, ref uint pathLength, [Out] char[]? path);
}

/// <summary>Authenticode check of one file (no revocation network calls, no UI).</summary>
internal static class WinTrust
{
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, ref WINTRUST_DATA pWVTData);

    /// <summary>0 when the file has a valid, trusted embedded signature; otherwise the WinVerifyTrust error.</summary>
    public static int Verify(string path)
    {
        var pathPtr = Marshal.StringToHGlobalUni(path);
        var fileInfo = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = pathPtr };
        var filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fileInfo, filePtr, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2,              // WTD_UI_NONE
                fdwRevocationChecks = 0,     // WTD_REVOKE_NONE (no network)
                dwUnionChoice = 1,           // WTD_CHOICE_FILE
                pFile = filePtr,
                dwStateAction = 0,           // WTD_STATEACTION_IGNORE
                dwProvFlags = 0x1000,        // WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            return WinVerifyTrust(IntPtr.Zero, GenericVerifyV2, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(filePtr);
            Marshal.FreeHGlobal(pathPtr);
        }
    }

    /// <summary>Subject of the embedded signer certificate, or null.</summary>
    public static string? Signer(string path)
    {
        try
        {
#pragma warning disable SYSLIB0057 // reads the Authenticode signer of a file whose signature WinVerifyTrust has just validated
            using var cert = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            return cert.Subject;
        }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }
}
