using System.Security.Cryptography;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;
using VoxStride.Core.Policy;
using VoxStride.Core.Web;

namespace VoxStride.Core.Tools;

/// <summary>
/// web_download_check — asks the server what a file is (name, size, type) without downloading it, and prepares a
/// download plan. Nothing is written. Addresses with long query strings are not contacted (they could carry data out);
/// their plan shows "size unknown" and the user sees the full address in the approval.
/// </summary>
public sealed class WebDownloadCheckTool(IWebDownloader downloader, DownloadPlans plans, UserPermissions? permissions = null) : ToolBase
{
    private readonly UserPermissions _permissions = permissions ?? UserPermissions.Default;

    public override ToolDefinition Definition { get; } = new(
        "web_download_check",
        "Check a file on the web before downloading it: returns its name, size and type and a planId for web_download. Nothing is downloaded or saved. " +
        "Only everyday documents, images, audio, video and archives; programs, installers and scripts are never downloaded.",
        Schema.Object(("url", Schema.Str("File address (https)", "^https://[^\\s]{3,2040}$", 2048), true)),
        RiskTier.Read, false);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (!Uri.TryCreate(Str(args, "url").Trim(), UriKind.Absolute, out var u)) return ValueTask.FromResult(ToolValidation.Invalid("bad_url", "That isn't a complete https address."));
        if (WebUrlPolicy.Check(u, _permissions, modelSupplied: false) is { } r) return ValueTask.FromResult(ToolValidation.Invalid(r.Code, r.Message));
        ctx.Items["url"] = u;
        return ValueTask.FromResult(ToolValidation.Valid());
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var url = (Uri)ctx.Items["url"];
        var quiet = WebUrlPolicy.Check(url, _permissions, modelSupplied: true) is null;
        DownloadProbe probe = quiet
            ? await downloader.ProbeAsync(url, ct).ConfigureAwait(false)
            : new DownloadProbe(true, null, null, url.AbsoluteUri, null, "", null, []);
        if (!probe.Ok) return ToolResult.Fail(probe.Error ?? "probe_failed", probe.Message ?? "The file couldn't be checked.");
        var name = DownloadTypes.SafeName(probe.ServerFileName) ?? DownloadTypes.SafeName(Uri.TryCreate(probe.FinalUrl, UriKind.Absolute, out var fu) ? fu.AbsolutePath : url.AbsolutePath);
        if (name is not null && Path.GetExtension(name).Length == 0 && DownloadTypes.ExtensionForMime(probe.ContentType) is { } mimeExt) name += mimeExt;
        if (name is null) return ToolResult.Fail("no_file_name", "I couldn't work out a safe file name for that download.");
        var ext = Path.GetExtension(name);
        if (!DownloadTypes.IsAllowedExtension(ext))
            return ToolResult.Fail("file_type_not_allowed", $"{name} is a kind of file I don't download ({(ext.Length > 0 ? ext : "no extension")}). Programs, installers, scripts and macro files are never downloaded.");
        var plan = plans.Add(ctx.Auth.RunId, url, probe.FinalUrl, name, probe.Length, probe.ContentType, quiet);
        var size = plan.Length is { } l ? Bytes(l) : "unknown";
        return ToolResult.Ok(new JsonObject
        {
            ["planId"] = plan.Id, ["fileName"] = name, ["sizeBytes"] = plan.Length, ["size"] = size, ["contentType"] = probe.ContentType.Length > 0 ? probe.ContentType : null,
            ["from"] = WebUrlPolicy.Origin(new Uri(probe.FinalUrl)), ["redirected"] = probe.Redirects.Count > 0, ["checkedWithServer"] = quiet, ["untrusted"] = true,
        }, $"{name} ({size}) from {new Uri(probe.FinalUrl).Host} can be downloaded. Use web_download with planId {plan.Id}; the user approves it on screen.", true);
    }

    internal static string Bytes(long b) => b >= 1 << 20 ? $"{b / 1048576.0:0.#} MB" : b >= 1024 ? $"{b / 1024.0:0.#} KB" : $"{b} bytes";
}

/// <summary>
/// web_download — downloads a checked file into an allowed folder (Downloads by default) after the user approves the
/// exact name, source, size and destination. Streams to a temporary file with a size cap, then checks that the final
/// address is still the approved site and that the bytes really are the claimed type (never an executable) before the
/// file gets its name. Never overwrites, never opens or runs the file. Verified by re-reading the saved file's SHA-256.
/// </summary>
public sealed class WebDownloadTool(IWebDownloader downloader, DownloadPlans plans, FileScope scope) : FileOpsToolBase(scope)
{
    public const string Operation = "web.download";
    public const int DefaultMaxMb = 100;

    public override ToolDefinition Definition { get; } = new(
        "web_download",
        "Download a file checked with web_download_check into an allowed folder (default Downloads). The user approves the name, source, size and folder on screen. " +
        "Never overwrites and never opens or runs the file.",
        Schema.Object(
            ("planId", Schema.Str("planId from web_download_check", "^dl[0-9a-f]{12}$", 14), true),
            ("folder", Schema.Str("Folder to save into, e.g. 'Downloads' or 'Documents\\\\Project' (default Downloads)", null, 400), false),
            ("name", Schema.Str("File name to use (same extension)", @"^[^\\/:*?""<>|]{1,120}$", 120), false),
            ("maxMB", Schema.Int("Largest size to accept in MB (default 100)", 1, 500), false)),
        RiskTier.Moderate, true);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var plan = plans.Get(Str(args, "planId"));
        if (plan is null) return Invalid("plan_unknown", "That download plan doesn't exist or expired. Check the file again with web_download_check.");
        var folderText = args["folder"]?.GetValue<string>() is { Length: > 0 } f ? f : "Downloads";
        if (!Scope.TryResolve(folderText, out var folder, out var err)) return Invalid("path_not_allowed", err);
        if (!Directory.Exists(folder)) return Invalid("not_found", "That folder doesn't exist.");
        var name = plan.FileName;
        if (args["name"]?.GetValue<string>() is { Length: > 0 } wanted)
        {
            var safe = DownloadTypes.SafeName(wanted);
            if (safe is null) return Invalid("invalid_name", "That isn't a valid file name.");
            if (Path.GetExtension(safe).Length == 0) safe += Path.GetExtension(plan.FileName);
            if (!Path.GetExtension(safe).Equals(Path.GetExtension(plan.FileName), StringComparison.OrdinalIgnoreCase))
                return Invalid("extension_changed", $"The file is a {Path.GetExtension(plan.FileName)} file; keep that extension.");
            name = safe;
        }
        var max = (long)Int(args, "maxMB", DefaultMaxMb) * 1024 * 1024;
        if (plan.Length is { } len && len > max) return Invalid("too_large", $"The file is {WebDownloadCheckTool.Bytes(len)}, more than the {max / 1048576} MB limit.");
        var target = CreateDocumentTool.FreeName(folder, Path.GetFileNameWithoutExtension(name), Path.GetExtension(name).TrimStart('.'));
        if (!Scope.TryResolve(target, out target, out err)) return Invalid("path_not_allowed", err);
        ctx.Items["plan"] = plan;
        ctx.Items["target"] = target;
        ctx.Items["max"] = plan.Length ?? max;
        var size = plan.Length is { } l ? WebDownloadCheckTool.Bytes(l) : $"unknown (stopped above {max / 1048576} MB)";
        var lines = new List<string>
        {
            $"File: {Path.GetFileName(target)}",
            $"From: {new Uri(plan.FinalUrl).Host}",
            "Address: " + Wrap(plan.Url.AbsoluteUri),
            $"Size: {size}",
            $"Save to: {folder}",
            "It won't be opened or run.",
        };
        if (!plan.Probed) lines.Add("The address carries extra information to that site; it is only contacted if you approve.");
        return ValueTask.FromResult(ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, Operation,
            InvokeUiTool.OrganizationPlannerDigest(plan.Id, plan.Url.AbsoluteUri, plan.FinalUrl, target, (plan.Length ?? -1).ToString(System.Globalization.CultureInfo.InvariantCulture)),
            $"Download {Path.GetFileName(target)} ({size})?", lines, RiskTier.Moderate)));
    }

    private static ValueTask<ToolValidation> Invalid(string code, string msg) => ValueTask.FromResult(ToolValidation.Invalid(code, msg));

    /// <summary>The whole address, broken every 80 characters so the approval card shows all of it.</summary>
    internal static string Wrap(string url) => string.Join("\n", Enumerable.Range(0, (url.Length + 79) / 80).Select(i => url.Substring(i * 80, Math.Min(80, url.Length - i * 80))));

    /// <summary>Every address of the download (first and each redirect) must be on the approved address's site or the
    /// site the check saw it end on; anything else is refused before it is requested.</summary>
    internal static Func<Uri, string?> ApprovedSites(DownloadPlan plan)
    {
        var allowed = new[] { plan.Url, new Uri(plan.FinalUrl) };
        return u => allowed.Any(a => WebUrlPolicy.SameOrigin(a, u)) ? null : $"The download tried to go to {u.Host}, which isn't the approved {new Uri(plan.FinalUrl).Host}. Nothing was saved.";
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var plan = (DownloadPlan)ctx.Items["plan"];
        var target = (string)ctx.Items["target"];
        var folder = Path.GetDirectoryName(target)!;
        var temp = Path.Combine(folder, "~" + Path.GetFileName(target) + "." + Convert.ToHexString(RandomNumberGenerator.GetBytes(3)) + ".vsdownload");
        var moved = false;
        ctx.EnsureCanWrite(ct);
        try
        {
            DownloadFetch fetch;
            await using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                fetch = await downloader.FetchAsync(plan.Url, fs, (long)ctx.Items["max"], ApprovedSites(plan), ct).ConfigureAwait(false);
            if (!fetch.Ok) return ToolResult.Fail(fetch.Error ?? "download_failed", (fetch.Message ?? "The download failed.") + (fetch.Message?.EndsWith("Nothing was saved.", StringComparison.Ordinal) == true ? "" : " Nothing was saved."));
            // belt and braces: the final address is on an approved site (the downloader already refused any other hop)
            if (!Uri.TryCreate(fetch.FinalUrl, UriKind.Absolute, out var got) || ApprovedSites(plan)(got) is { } off)
                return ToolResult.Fail("redirect_changed", "The download came from an address that wasn't approved. Nothing was saved.");
            if (plan.Length is { } len && fetch.Bytes != len)
                return ToolResult.Fail("size_changed", $"The file was {WebDownloadCheckTool.Bytes(fetch.Bytes)}, not the approved {WebDownloadCheckTool.Bytes(len)}. Nothing was saved.");
            var ext = Path.GetExtension(target);
            if (!DownloadTypes.ContentMatches(ext, fetch.Head))
                return ToolResult.Fail("type_mismatch", DownloadTypes.LooksExecutable(fetch.Head)
                    ? "The file is actually a program, so I deleted it. Nothing was saved."
                    : $"The file's contents don't look like a {ext} file, so I didn't keep it. Nothing was saved.");
            ctx.EnsureCanWrite(ct);
            if (File.Exists(target)) target = CreateDocumentTool.FreeName(folder, Path.GetFileNameWithoutExtension(target), ext.TrimStart('.'));
            File.Move(temp, target, overwrite: false);
            moved = true;
            MarkFromInternet(target, plan);
            ctx.Items["fetch"] = fetch;
            ctx.Items["saved"] = target;
            return ToolResult.Ok(new JsonObject
            {
                ["path"] = target, ["bytes"] = fetch.Bytes, ["sha256"] = fetch.Sha256, ["from"] = new Uri(fetch.FinalUrl).Host, ["opened"] = false,
            }, $"I downloaded {Path.GetFileName(target)} ({WebDownloadCheckTool.Bytes(fetch.Bytes)}) to {Path.GetFileName(folder)}.", false, [target]);
        }
        finally
        {
            if (!moved) try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            plans.Remove(plan.Id);
        }
    }

    /// <summary>Windows "Mark of the Web", so SmartScreen and Office Protected View treat the file as downloaded.</summary>
    private static void MarkFromInternet(string path, DownloadPlan plan)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { File.WriteAllText(path + ":Zone.Identifier", $"[ZoneTransfer]\r\nZoneId=3\r\nHostUrl={new Uri(plan.FinalUrl).GetLeftPart(UriPartial.Path)}\r\n"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { Log.Warn("web", "could not mark the download as from the internet", ex); }
    }

    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        if (!ctx.Items.TryGetValue("saved", out var p) || p is not string saved) return ValueTask.FromResult(new ToolVerification(false, result.Outcome));
        var fetch = (DownloadFetch)ctx.Items["fetch"];
        try
        {
            using var fs = File.OpenRead(saved);
            var ok = fs.Length == fetch.Bytes && Convert.ToHexString(SHA256.HashData(fs)) == fetch.Sha256;
            return ValueTask.FromResult(new ToolVerification(ok, ok ? ToolOutcome.Success : ToolOutcome.Unknown, ok ? null : "The saved file doesn't match what was downloaded."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ValueTask.FromResult(new ToolVerification(false, ToolOutcome.Unknown, "The saved file couldn't be read back.")); }
    }
}
