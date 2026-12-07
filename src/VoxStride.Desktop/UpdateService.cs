using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using VoxStride.Core.Updates;

namespace VoxStride.Desktop;

/// <summary>
/// Keeps VoxStride up to date from GitHub Releases. Downloads the per-user installer over HTTPS, verifies its
/// SHA-256 against the release's SHA256SUMS.txt (refuses to install without a match), then runs it silently and
/// relaunches. No admin rights, no background service.
/// </summary>
public sealed class UpdateService
{
    private static readonly HttpClient Http = CreateClient();

    public static Version CurrentVersion =>
        UpdateLogic.Normalize(Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0));

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("VoxStride", CurrentVersion.ToString(3)));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    // The public "latest release" page redirects to the newest tag and has no 60-per-hour limit like the API (owner's log: 35 rate-limit failures).
    private static readonly HttpClient NoRedirect = CreateNoRedirectClient();

    private static HttpClient CreateNoRedirectClient()
    {
        var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("VoxStride", CurrentVersion.ToString(3)));
        return c;
    }

    public async Task<UpdateInfo?> CheckAsync(CancellationToken ct)
    {
        try
        {
            using var page = await NoRedirect.GetAsync(UpdateLogic.LatestPage, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (page.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // no releases yet
            if ((int)page.StatusCode is >= 300 and < 400 && UpdateLogic.TagFromRedirect(page.Headers.Location) is { } tag)
                return UpdateLogic.FromTag(tag, CurrentVersion);
        }
        catch (HttpRequestException) { /* fall back to the API below */ }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { /* timed out: fall back */ }
        return await CheckViaApiAsync(ct).ConfigureAwait(false);
    }

    private async Task<UpdateInfo?> CheckViaApiAsync(CancellationToken ct)
    {
        using var resp = await Http.GetAsync(UpdateLogic.ReleasesApi, ct).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // no releases yet
        resp.EnsureSuccessStatusCode();
        var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return json is null ? null : UpdateLogic.Evaluate(json, CurrentVersion);
    }

    /// <summary>Downloads and verifies the installer. Returns its local path and its verified SHA-256.</summary>
    public async Task<(string Path, string Sha256)> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken ct)
    {
        if (info.ChecksumsUrl is null) throw new InvalidOperationException("This release has no checksum file, so it can't be verified. Download it manually from GitHub.");
        var sums = await Http.GetStringAsync(info.ChecksumsUrl, ct).ConfigureAwait(false);
        var expected = UpdateLogic.ExpectedHash(sums, info.InstallerName) ?? throw new InvalidOperationException("The release checksum list doesn't include the installer.");

        var dir = Path.Combine(Path.GetTempPath(), "VoxStride-Update");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, info.InstallerName);
        using (var resp = await Http.GetAsync(info.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? info.Size;
            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dst = File.Create(path);
            var buf = new byte[81920];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                done += n;
                if (total > 0) progress?.Report(100.0 * done / total);
            }
        }
        string actual;
        await using (var f = File.OpenRead(path)) actual = Convert.ToHexString(await SHA256.HashDataAsync(f, ct).ConfigureAwait(false));
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(path);
            throw new InvalidOperationException("The downloaded update didn't match its checksum, so I deleted it and kept your current version.");
        }
        return (path, actual);
    }

    /// <summary>
    /// Starts the silent per-user installer; it closes this app, updates in place and relaunches VoxStride. The file is
    /// held open (no writers) and hashed again right before starting, so nothing can swap it after the check (audit F-06).
    /// </summary>
    public static void LaunchInstaller(string installerPath, string expectedSha256)
    {
        var hold = new FileStream(installerPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var actual = Convert.ToHexString(SHA256.HashData(hold));
            if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The update file changed after it was checked, so I didn't start it.");
            Process.Start(new ProcessStartInfo(installerPath, "/SILENT /SUPPRESSMSGBOXES /NORESTART /CURRENTUSER /CLOSEAPPLICATIONS /relaunch=1") { UseShellExecute = true });
        }
        finally { _ = Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(_ => hold.Dispose(), TaskScheduler.Default); }
    }
}
