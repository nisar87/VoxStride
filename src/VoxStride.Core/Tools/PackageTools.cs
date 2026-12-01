using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Diagnostics;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;
using VoxStride.Core.Packages;

namespace VoxStride.Core.Tools;

/// <summary>
/// G-2 services: the verified winget host, the installed-app inventory (U6, the independent check) and the attempts
/// started in this session (so an interrupted install is reconciled before anything is retried). Idle cost: nothing
/// runs until a tool is called; at most 16 attempts are remembered.
/// </summary>
public sealed class PackageServices(IWingetHost winget, IInstalledAppInventory apps, TimeProvider time)
{
    public IWingetHost Winget { get; } = winget;
    public IInstalledAppInventory Apps { get; } = apps;
    public TimeProvider Time { get; } = time;
    /// <summary>Sources the user may install from. Default: the winget community source only (msstore must be added
    /// deliberately; it is a different trust and licensing model).</summary>
    public IReadOnlySet<string> AllowedSources { get; init; } = new HashSet<string>(StringComparer.Ordinal) { PackagePolicy.WingetSource };
    public TimeSpan QueryTimeout { get; init; } = TimeSpan.FromSeconds(20);
    public TimeSpan SearchBudget { get; init; } = TimeSpan.FromSeconds(45);
    /// <summary>How long an install/upgrade step waits for winget before reporting "still running" (kept under the
    /// broker's 60 s step timeout; the installer keeps going and is reconciled by apps_check_package).</summary>
    public TimeSpan InstallWait { get; init; } = TimeSpan.FromSeconds(25);

    private readonly ConcurrentDictionary<string, PackageAttempt> _attempts = new(StringComparer.OrdinalIgnoreCase);

    internal void Remember(PackageAttempt a)
    {
        if (_attempts.Count >= 16) foreach (var old in _attempts.Where(kv => kv.Value.Job.HasExited).Select(kv => kv.Key).ToList()) _attempts.TryRemove(old, out _);
        _attempts[a.Source + ":" + a.Id] = a;
    }

    public PackageAttempt? Attempt(string source, string id) => _attempts.TryGetValue(source + ":" + id, out var a) ? a : null;

    internal WingetLocation? Locate(out string reason) => Winget.Locate(out reason);

    internal async Task<WingetRun> Run(WingetLocation w, WingetCommand c, CancellationToken ct, TimeSpan? timeout = null) =>
        await Winget.RunAsync(w, c, timeout ?? QueryTimeout, ct).ConfigureAwait(false);

    /// <summary>winget show for one exact package (optionally a version). Null manifest + reason on failure.</summary>
    internal async Task<(PackageManifest? Manifest, string? Error)> ShowAsync(WingetLocation w, string id, string source, string? version, CancellationToken ct, TimeSpan? timeout = null)
    {
        var run = await Run(w, WingetArgs.Show(id, source, version), ct, timeout).ConfigureAwait(false);
        if (run.TimedOut) return (null, "winget took too long to answer");
        if (run.ExitCode is WingetCodes.NoApplicationsFound or WingetCodes.NoManifestFound) return (null, version is null ? "winget has no package with exactly that id" : $"winget has no version {version} of that package");
        if (run.ExitCode != 0) return (null, $"winget reported an error ({WingetCodes.Hex(run.ExitCode)})");
        var m = WingetParsers.Show(run.Output);
        if (m is null || !string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) return (null, "winget's answer didn't name the requested package");
        return (m, null);
    }

    /// <summary>winget list for one exact id. Installed = null row; Error set if winget couldn't answer.</summary>
    internal async Task<(InstalledPackage? Row, string? Error)> ListAsync(WingetLocation w, string id, string source, CancellationToken ct, TimeSpan? timeout = null)
    {
        var run = await Run(w, WingetArgs.List(id, source), ct, timeout).ConfigureAwait(false);
        if (run.TimedOut) return (null, "winget took too long to answer");
        if (run.ExitCode == WingetCodes.NoApplicationsFound) return (null, null);
        if (run.ExitCode != 0) return (null, $"winget reported an error ({WingetCodes.Hex(run.ExitCode)})");
        return (WingetParsers.ListRow(run.Output, id), null);
    }

    internal static string Clean(string? s, int max = 120) => s is null ? "" : FriendlyNames.Clean(s, max);
}

/// <summary>One install/upgrade started in this session, with the inventory before it (for reconciliation).</summary>
public sealed record PackageAttempt(string Operation, string Id, string Source, string Name, string TargetVersion, string? VersionBefore,
    IReadOnlyList<InstalledApp> InventoryBefore, IWingetJob Job, DateTimeOffset StartedAt);

/// <summary>Independent evidence after an install/upgrade: winget's own list and Windows' installed-apps registrations.</summary>
public static class PackageEvidence
{
    public sealed record Result(bool WingetShowsTarget, string? WingetVersion, bool InventoryChanged, IReadOnlyList<string> InventoryChanges, string? WingetError);

    /// <summary>Registrations that are new or whose version changed since <paramref name="before"/>.</summary>
    public static IReadOnlyList<InstalledApp> Changes(IReadOnlyList<InstalledApp> before, IReadOnlyList<InstalledApp> after)
    {
        var old = before.GroupBy(a => a.Id).ToDictionary(g => g.Key, g => g.First());
        return after.Where(a => !old.TryGetValue(a.Id, out var o) || !string.Equals(o.Version, a.Version, StringComparison.Ordinal)).ToList();
    }

    public static async Task<Result> CollectAsync(PackageServices s, WingetLocation? w, PackageAttempt a, CancellationToken ct)
    {
        InstalledPackage? row = null; string? err = null;
        if (w is null) err = "winget unavailable";
        else
        {
            // bounded below the broker's verification limit, so the evidence is collected rather than timed out
            try { (row, err) = await s.ListAsync(w, a.Id, a.Source, ct, TimeSpan.FromSeconds(15)).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { err = "winget took too long to answer"; }
        }
        var changes = Changes(a.InventoryBefore, s.Apps.Read());
        // the registration must relate to this package: same version, or a name that matches the package's name
        var related = changes.Where(c => PackageVersions.Same(c.Version, a.TargetVersion) || NameMatches(c.Name, a.Name)).ToList();
        return new Result(row is not null && PackageVersions.Same(row.Version, a.TargetVersion), row?.Version, related.Count > 0,
            related.Select(c => PackageServices.Clean(c.Name, 80) + (c.Version is { } v ? " " + PackageServices.Clean(v, 40) : "")).ToList(), err);
    }

    internal static bool NameMatches(string registration, string package)
    {
        static string Key(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        var r = Key(registration); var p = Key(package);
        if (p.Length < 3 || r.Length < 3) return false;
        return r.Contains(p, StringComparison.Ordinal) || p.Contains(r, StringComparison.Ordinal);
    }

    /// <summary>Verified only when BOTH winget lists the target version and Windows' installed apps show a matching new or
    /// changed registration. One without the other is reported, not claimed.</summary>
    public static ToolVerification Judge(Result e, PackageAttempt a, int? exitCode)
    {
        var name = PackageServices.Clean(a.Name, 80);
        var restart = exitCode is { } c && WingetCodes.RestartNeeded(c);
        if (e.WingetShowsTarget && e.InventoryChanged && !restart)
            return new ToolVerification(true, ToolOutcome.Success, $"{name} {a.TargetVersion} is installed: winget lists that version and Windows' installed apps list shows {string.Join(", ", e.InventoryChanges)}.");
        if (restart)
            return new ToolVerification(false, ToolOutcome.Partial, $"{name}: the installer says Windows must restart to finish. After you restart, ask me to check it.");
        if (e.WingetShowsTarget)
            return new ToolVerification(false, ToolOutcome.Partial, $"winget lists {name} {a.TargetVersion}, but Windows' installed apps list didn't show a matching new entry, so I can't fully confirm it (Store/MSIX apps don't appear there).");
        if (e.InventoryChanged)
            return new ToolVerification(false, ToolOutcome.Partial, $"Windows' installed apps list changed ({string.Join(", ", e.InventoryChanges)}), but winget doesn't list {name} {a.TargetVersion}" + (e.WingetError is { } we ? $" ({we})" : "") + ", so it isn't confirmed.");
        return new ToolVerification(false, ToolOutcome.Unknown, $"winget finished, but I can't find {name} {a.TargetVersion} installed" + (e.WingetError is { } err ? $" ({err})" : "") + ". Treat it as not installed.");
    }
}

// ============================ read-only: search and check ============================

/// <summary>apps_search_packages — read-only search of the allowed winget source(s), with manifest details (untrusted).</summary>
public sealed class AppsSearchPackagesTool(PackageServices s) : ToolBase
{
    public override ToolDefinition Definition { get; } = new(
        "apps_search_packages",
        "Search the Windows Package Manager (winget) for apps to install: id, name, publisher, version, source, homepage, licence and a cost note (free / may be paid or trial / unknown) as the PACKAGE MANIFEST reports them. These are third-party claims, not facts checked by VoxStride: when you recommend one, say where each fact came from (the manifest, or web_research with its sources), flag paid or trial apps, and never buy anything. No changes.",
        Schema.Object(
            ("query", Schema.Str("What to look for, e.g. 'video editor' or an app name (letters, digits, spaces)", null, 64), true),
            ("source", Schema.Str("Package source (default winget)", null, 8, PackagePolicy.KnownSources.ToArray()), false),
            ("max", Schema.Int("How many results (default 5)", 1, 8), false)),
        RiskTier.Read, false);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var src = Str(args, "source", PackagePolicy.WingetSource);
        if (!s.AllowedSources.Contains(src)) return ValueTask.FromResult(ToolValidation.Invalid("source_not_allowed", $"The {src} source isn't allowed in VoxStride's package settings."));
        if (!PackagePolicy.IsValidQuery(Str(args, "query").Trim()))
            return ValueTask.FromResult(ToolValidation.Invalid("invalid_query", "Search words may contain letters, digits, spaces and . + _ ' - only, and must start with a letter or digit."));
        return ValueTask.FromResult(ToolValidation.Valid());
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var q = Str(args, "query").Trim();
        var src = Str(args, "source", PackagePolicy.WingetSource);
        var max = Int(args, "max", 5);
        var w = s.Locate(out var why);
        if (w is null) return ToolResult.Fail("winget_unavailable", why);
        var started = s.Time.GetUtcNow();
        var run = await s.Run(w, WingetArgs.Search(q, src, Math.Min(20, max * 2)), ct).ConfigureAwait(false);
        if (run.TimedOut) return ToolResult.Fail("winget_timeout", "winget took too long to search. Try again in a moment.", true);
        var hits = run.ExitCode == WingetCodes.NoApplicationsFound ? [] : WingetParsers.Search(run.Output, src, out _);
        if (run.ExitCode != 0 && run.ExitCode != WingetCodes.NoApplicationsFound)
            return ToolResult.Fail(run.ExitCode == WingetCodes.SourceAgreementsNotAccepted ? "source_agreements_not_accepted" : "winget_error",
                run.ExitCode == WingetCodes.SourceAgreementsNotAccepted ? "That source's terms haven't been accepted on this PC; VoxStride doesn't accept them for you." : $"winget couldn't search ({WingetCodes.Hex(run.ExitCode)}).");
        var results = new JsonArray();
        var names = new List<string>();
        foreach (var h in hits.Take(max))
        {
            var item = new JsonObject { ["id"] = h.Id, ["name"] = PackageServices.Clean(h.Name, 80), ["version"] = h.Version, ["source"] = src };
            if (s.Time.GetUtcNow() - started < s.SearchBudget)
            {
                var (m, err) = await s.ShowAsync(w, h.Id, src, null, ct, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                if (m is not null)
                {
                    var (kind, note) = PackageCost.Classify(m);
                    item["publisher"] = m.Publisher is { } p ? PackageServices.Clean(p, 80) : null;
                    item["version"] = m.Version is { } v && PackagePolicy.IsValidVersion(v) ? v : h.Version;
                    item["homepage"] = m.Homepage;
                    item["publisherUrl"] = m.PublisherUrl;
                    item["license"] = m.License is { } l ? PackageServices.Clean(l, 80) : null;
                    item["licenseUrl"] = m.LicenseUrl;
                    item["description"] = m.Description is { } d ? PackageServices.Clean(d, 200) : null;
                    item["cost"] = kind;
                    item["costNote"] = PackageServices.Clean(note, 200);
                    item["installerHost"] = m.InstallerHost;
                }
                else item["details"] = "not available: " + err;
            }
            else item["details"] = "not fetched (time budget)";
            results.Add(item);
            names.Add($"{PackageServices.Clean(h.Name, 60)} ({h.Id})");
        }
        var state = new JsonObject
        {
            ["query"] = q, ["source"] = src, ["sourceDescription"] = PackagePolicy.Describe(src), ["results"] = results,
            ["provenance"] = "Names, publishers, licences, homepages and cost notes come from the package manifests in the " + PackagePolicy.Describe(src) + ". They are claims by the package's contributors, not checked by VoxStride. Cost notes are a heuristic.",
            ["untrusted"] = true,
        };
        var msg = results.Count == 0 ? $"winget found no packages for \"{q}\"."
            : $"winget found {results.Count} package{(results.Count == 1 ? "" : "s")} for \"{q}\": {string.Join("; ", names)}. These details come from the package manifests, not from me.";
        return ToolResult.Ok(state, msg, true);
    }
}

/// <summary>apps_check_package — read-only: is a package installed (winget and Windows' list), and how did an install or
/// update started in this session end? Used after a long installer, a restart or an interruption (reconciliation).</summary>
public sealed class AppsCheckPackageTool(PackageServices s) : ToolBase
{
    public override ToolDefinition Definition { get; } = new(
        "apps_check_package",
        "Check whether a winget package is installed and which version (winget's list plus Windows' installed apps), and how an install/update I started earlier ended (still running, finished, cancelled, restart needed). Use after an installer finishes or was interrupted, before trying again. No changes.",
        Schema.Object(
            ("packageId", Schema.Str("Exact package id, e.g. VideoLAN.VLC", PackagePolicy.IdSchemaPattern, 128), true),
            ("source", Schema.Str("Package source (default winget)", null, 8, PackagePolicy.KnownSources.ToArray()), false)),
        RiskTier.Read, false);

    public override ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var src = Str(args, "source", PackagePolicy.WingetSource);
        if (!s.AllowedSources.Contains(src)) return ValueTask.FromResult(ToolValidation.Invalid("source_not_allowed", $"The {src} source isn't allowed in VoxStride's package settings."));
        if (!PackagePolicy.IsValidId(Str(args, "packageId"), src)) return ValueTask.FromResult(ToolValidation.Invalid("invalid_package_id", "That isn't a valid package id."));
        return ValueTask.FromResult(ToolValidation.Valid());
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var id = Str(args, "packageId");
        var src = Str(args, "source", PackagePolicy.WingetSource);
        var w = s.Locate(out var why);
        var attempt = s.Attempt(src, id);
        var state = new JsonObject { ["packageId"] = id, ["source"] = src, ["checkedAt"] = s.Time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture), ["untrusted"] = true };
        string msg;
        if (attempt is not null)
        {
            var running = !attempt.Job.HasExited;
            state["attempt"] = new JsonObject
            {
                ["operation"] = attempt.Operation, ["targetVersion"] = attempt.TargetVersion, ["versionBefore"] = attempt.VersionBefore,
                ["running"] = running, ["exitCode"] = attempt.Job.ExitCode is { } c ? WingetCodes.Hex(c) : null,
            };
            if (running)
            {
                state["installed"] = null;
                return ToolResult.Ok(state, $"The {attempt.Operation} of {PackageServices.Clean(attempt.Name, 80)} is still running. Finish the installer's steps (and Windows' permission prompt if it asks), then ask me again.", true);
            }
            var e = await PackageEvidence.CollectAsync(s, w, attempt, ct).ConfigureAwait(false);
            var verdict = attempt.Job.ExitCode is { } code && WingetCodes.Explain(code) is { } fail
                ? new ToolVerification(false, ToolOutcome.Failure, fail.Message + (e.WingetShowsTarget ? "" : $" {PackageServices.Clean(attempt.Name, 80)} {attempt.TargetVersion} is not installed (checked)."))
                : PackageEvidence.Judge(e, attempt, attempt.Job.ExitCode);
            state["installedVersion"] = e.WingetVersion;
            state["wingetShowsTarget"] = e.WingetShowsTarget;
            state["installedAppsChanges"] = new JsonArray(e.InventoryChanges.Select(x => (JsonNode)x!).ToArray());
            state["verified"] = verdict.Verified;
            msg = verdict.Message ?? "";
            return ToolResult.Ok(state, msg, true);
        }
        if (w is null) return ToolResult.Fail("winget_unavailable", why);
        var (row, err) = await s.ListAsync(w, id, src, ct).ConfigureAwait(false);
        if (err is not null) return ToolResult.Fail("winget_error", $"I couldn't check: {err}.");
        state["installed"] = row is not null;
        state["installedVersion"] = row?.Version;
        state["availableUpdate"] = row?.Available;
        msg = row is null ? $"{id} isn't installed (according to winget)."
            : $"{PackageServices.Clean(row.Name, 80)} {row.Version} is installed" + (row.Available is { } av ? $"; version {av} is available." : ".");
        return ToolResult.Ok(state, msg, true);
    }
}

// ============================ install and update (High risk, exact approval) ============================

/// <summary>Shared install/update logic: exact manifest, approval card, re-check before start, bounded wait, evidence.</summary>
public abstract class PackageChangeToolBase(PackageServices s) : ToolBase
{
    protected PackageServices S { get; } = s;
    protected abstract bool IsUpdate { get; }
    public abstract string Operation { get; }

    protected static JsonObject Args(string verb) => Schema.Object(
        ("packageId", Schema.Str("Exact package id from apps_search_packages, e.g. VideoLAN.VLC", PackagePolicy.IdSchemaPattern, 128), true),
        ("source", Schema.Str("Package source (default winget)", null, 8, PackagePolicy.KnownSources.ToArray()), false),
        ("version", Schema.Str($"Exact version to {verb} (default: the latest the source offers; it is shown to the user and bound to the approval)", PackagePolicy.VersionSchemaPattern, 64), false));

    private sealed record Plan(PackageManifest Manifest, string Source, string Version, PackageScope Scope, InstalledPackage? Before, bool AcceptPackageAgreements, bool AcceptSourceAgreements, string Digest);

    public override async ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var id = Str(args, "packageId");
        var src = Str(args, "source", PackagePolicy.WingetSource);
        var version = args["version"] is null ? null : Str(args, "version");
        if (!S.AllowedSources.Contains(src)) return ToolValidation.Invalid("source_not_allowed", $"The {src} source isn't allowed in VoxStride's package settings, so I won't install from it.");
        if (!PackagePolicy.IsValidId(id, src)) return ToolValidation.Invalid("invalid_package_id", "That isn't a valid package id. Search for the app first and use its exact id.");
        if (version is not null && !PackagePolicy.IsValidVersion(version)) return ToolValidation.Invalid("invalid_version", "That isn't a valid version.");
        var scope = Str(args, "scope", "user") == "machine" ? PackageScope.Machine : PackageScope.User;
        var w = S.Locate(out var why);
        if (w is null) return ToolValidation.Invalid("winget_unavailable", why);

        // reconcile first: never start a second action for a package whose last one hasn't been accounted for
        if (S.Attempt(src, id) is { } prior && !prior.Job.HasExited)
            return ToolValidation.Invalid("package_action_in_progress", $"The earlier {prior.Operation} of {PackageServices.Clean(prior.Name, 80)} is still running. Let it finish, then I'll check it (apps_check_package) before anything else.");

        var (before, listErr) = await S.ListAsync(w, id, src, ct).ConfigureAwait(false);
        if (listErr is not null) return ToolValidation.Invalid("winget_error", $"I couldn't check what is installed: {listErr}.");
        if (!IsUpdate && before is not null)
            return ToolValidation.Invalid("already_installed", $"{PackageServices.Clean(before.Name, 80)} {before.Version} is already installed. I can update it instead.");
        if (IsUpdate && before is null)
            return ToolValidation.Invalid("not_installed", $"{id} isn't installed (according to winget), so there's nothing to update.");

        var (m, err) = await S.ShowAsync(w, id, src, version, ct).ConfigureAwait(false);
        if (m is null) return ToolValidation.Invalid("package_not_found", $"I couldn't read that package's details: {err}.");
        var target = version ?? m.Version;
        if (src == PackagePolicy.WingetSource && (!PackagePolicy.IsValidVersion(target) || (version is not null && !string.Equals(m.Version, version, StringComparison.Ordinal))))
            return ToolValidation.Invalid("version_unknown", "winget didn't report an exact version for that package, so I can't ask you to approve one.");
        if (src == PackagePolicy.WingetSource && m.InstallerSha256 is null)
            return ToolValidation.Invalid("no_installer_hash", "That package doesn't report an installer checksum, so I won't install it.");
        if (IsUpdate)
        {
            var cmp = PackageVersions.Compare(target, before!.Version);
            if (cmp is <= 0) return ToolValidation.Invalid("no_update_available", $"{PackageServices.Clean(before.Name, 80)} {before.Version} is already the newest version I can offer ({target}).");
        }

        var name = PackageServices.Clean(m.Name, 80);
        var (costKind, costNote) = PackageCost.Classify(m);
        var acceptPkg = m.Agreements.Count > 0;
        var acceptSrc = src == PackagePolicy.StoreSource;
        var lines = new List<string>
        {
            $"App: {name}",
            $"Package id: {m.Id}",
            $"Publisher: {(m.Publisher is { } p ? PackageServices.Clean(p, 80) : "not reported")}" + (m.PublisherUrl is { } pu ? $" ({PackageServices.Clean(pu, 120)})" : ""),
            IsUpdate ? $"Version: {PackageServices.Clean(before!.Version, 40)} → {target}" : $"Version: {target ?? "the version the Store offers"}",
            $"Source: {PackagePolicy.Describe(src)}",
            $"Licence: {(m.License is { } l ? PackageServices.Clean(l, 80) : "not reported")}" + (m.LicenseUrl is { } lu ? $" ({PackageServices.Clean(lu, 120)})" : ""),
            "Cost: " + PackageServices.Clean(costNote, 200) + (costKind == "paid_or_trial" ? " I won't buy anything." : ""),
        };
        if (acceptPkg)
        {
            lines.Add("By approving you accept the package's agreements:");
            lines.AddRange(m.Agreements.Take(8).Select(a => "  " + PackageServices.Clean(a, 200)));
        }
        if (acceptSrc) lines.Add("By approving you accept the Microsoft Store source terms for this install.");
        lines.Add($"Installer: {PackageServices.Clean(m.InstallerType ?? "not reported", 30)} from {PackageServices.Clean(m.InstallerHost ?? "not reported", 80)}" + (m.InstallerSha256 is { } h ? $"; winget checks its SHA-256 {h[..16]}…" : ""));
        lines.Add("Download size: not reported by winget.");
        if (m.Dependencies.Count > 0) lines.Add("winget may also install what it needs: " + PackageServices.Clean(string.Join(", ", m.Dependencies), 200));
        if (!IsUpdate)
            lines.Add(scope == PackageScope.User ? "Scope: just for you (no administrator rights needed unless the installer asks)."
                : "Scope: all users. Windows will ask for administrator permission; you decide in Windows' own prompt, VoxStride never approves it for you.");
        else lines.Add("The installer may ask for administrator permission; you decide in Windows' own prompt.");
        lines.Add("The installer opens; follow its steps. Afterwards I check winget's list and Windows' installed apps.");

        var digest = RunAuthority.HashTranscript(string.Join("\n", Operation, src, scope, target, before?.Version, acceptPkg, acceptSrc, m.BindingText()));
        ctx.Items["plan"] = new Plan(m, src, target ?? "", scope, before, acceptPkg, acceptSrc, digest);
        var title = IsUpdate ? $"Update {name} to {target}?" : $"Install {name} {target}?";
        return ToolValidation.NeedsApproval(new ApprovalRequest(ctx.Auth.RunId, Definition.Name, Operation, digest, title, lines, RiskTier.High));
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var plan = (Plan)ctx.Items["plan"];
        var m = plan.Manifest;
        var name = PackageServices.Clean(m.Name, 80);
        // the winget binary is re-verified and the package re-read just before starting: the approved package, version,
        // installer and agreements must be exactly what runs (A02: a changed manifest after approval starts nothing)
        var w = S.Locate(out var why);
        if (w is null) return ToolResult.Fail("winget_unavailable", why);
        var pinned = plan.Source == PackagePolicy.WingetSource ? plan.Version : null;
        var (now, err) = await S.ShowAsync(w, m.Id, plan.Source, pinned, ct).ConfigureAwait(false);
        if (now is null || now.BindingText() != m.BindingText())
            return ToolResult.Fail("changed_since_approved", $"{name}'s package details changed after you approved (or couldn't be read again{(err is null ? "" : ": " + err)}), so I didn't start anything.");
        var (current, listErr) = await S.ListAsync(w, m.Id, plan.Source, ct).ConfigureAwait(false);
        if (listErr is not null || current?.Version != plan.Before?.Version)
            return ToolResult.Fail("changed_since_approved", "What is installed changed after you approved, so I didn't start anything.");

        var cmd = IsUpdate
            ? WingetArgs.Upgrade(m.Id, plan.Source, pinned, plan.AcceptPackageAgreements, plan.AcceptSourceAgreements)
            : WingetArgs.Install(m.Id, plan.Source, pinned, plan.Scope, plan.AcceptPackageAgreements, plan.AcceptSourceAgreements);
        var inventoryBefore = S.Apps.Read();
        ctx.EnsureCanWrite(ct);
        var job = S.Winget.Start(w, cmd);
        if (job is null) return ToolResult.Fail("launch_failed", "Windows didn't start the Windows Package Manager. Nothing was installed.");
        var attempt = new PackageAttempt(IsUpdate ? "update" : "install", m.Id, plan.Source, m.Name, plan.Version, plan.Before?.Version, inventoryBefore, job, S.Time.GetUtcNow());
        S.Remember(attempt);
        ctx.Items["attempt"] = attempt;
        ctx.Items["winget"] = w;

        bool ended;
        try { ended = await job.WaitAsync(S.InstallWait, ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            // A08: stop waiting, never stop the installer (stopping one half-way can break the app); reconcile later
            return new ToolResult(ToolOutcome.Unknown, State(attempt, running: true), "cancelled_waiting",
                $"I stopped waiting, but the {attempt.Operation} of {name} was already started and may still finish. Ask me to check it (I'll look at what is really installed) before trying again.",
                false, false, [m.Id], null, TimeSpan.Zero);
        }
        if (!ended)
            return new ToolResult(ToolOutcome.Partial, State(attempt, running: true), null,
                $"The {attempt.Operation} of {name} is running. Follow the installer's steps; when it's done, ask me to check it.", false, false, [m.Id], null, TimeSpan.Zero);
        var code = job.ExitCode ?? -1;
        if (WingetCodes.Explain(code) is { } fail)
        {
            // honest about what is on the PC after a failed or cancelled run (checked, not assumed)
            var e = await PackageEvidence.CollectAsync(S, w, attempt, CancellationToken.None).ConfigureAwait(false);
            var after = e.WingetShowsTarget ? $" However, winget now lists {name} {plan.Version}; ask me to check it."
                : e.InventoryChanged ? $" Windows' installed apps list changed ({string.Join(", ", e.InventoryChanges)}); ask me to check it."
                : IsUpdate ? $" {name} stays at {plan.Before?.Version} (checked)." : $" {name} is not installed (checked).";
            var r = ToolResult.Fail(fail.Code, fail.Message + after);
            return r with { ObservedState = State(attempt, running: false), ChangedResources = e.WingetShowsTarget || e.InventoryChanged ? [m.Id] : [] };
        }
        return new ToolResult(ToolOutcome.Success, State(attempt, running: false), null,
            $"winget finished the {attempt.Operation} of {name}" + (WingetCodes.RestartNeeded(code) ? "; Windows needs a restart to finish it." : "."), false, false, [m.Id], null, TimeSpan.Zero);
    }

    private static JsonObject State(PackageAttempt a, bool running) => new()
    {
        ["packageId"] = a.Id, ["source"] = a.Source, ["operation"] = a.Operation, ["targetVersion"] = a.TargetVersion, ["versionBefore"] = a.VersionBefore,
        ["running"] = running, ["exitCode"] = a.Job.ExitCode is { } c ? WingetCodes.Hex(c) : null,
    };

    public override async ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        if (!ctx.Items.TryGetValue("attempt", out var o) || o is not PackageAttempt a) return new ToolVerification(false, ToolOutcome.Unknown, "Nothing to verify.");
        var name = PackageServices.Clean(a.Name, 80);
        if (!a.Job.HasExited)
            return new ToolVerification(false, ToolOutcome.Partial, $"The {a.Operation} of {name} is still running, so it isn't confirmed yet. When the installer is done, ask me to check it.");
        var e = await PackageEvidence.CollectAsync(S, ctx.Items["winget"] as WingetLocation, a, ct).ConfigureAwait(false);
        return PackageEvidence.Judge(e, a, a.Job.ExitCode);
    }
}

/// <summary>apps_install_package — installs one exact winget package version after the user approves the exact card.</summary>
public sealed class AppsInstallPackageTool(PackageServices s) : PackageChangeToolBase(s)
{
    public const string Op = "apps.install_package";
    public override string Operation => Op;
    protected override bool IsUpdate => false;

    public override ToolDefinition Definition { get; } = new(
        "apps_install_package",
        "Install one app with the Windows Package Manager (winget): exact package id from apps_search_packages, from an allowed source, the exact version shown to the user. The user approves a card with the id, publisher, version, source, licence/cost and agreements; the installer opens and Windows may ask for administrator permission, which the user decides. Afterwards it is checked against winget's list and Windows' installed apps; open it with apps_launch to check it starts. Never buys anything.",
        WithScope(Args("install")),
        RiskTier.High, true);

    private static JsonObject WithScope(JsonObject schema)
    {
        schema["properties"]!.AsObject()["scope"] = Schema.Str("user (default, just this user) or machine (all users; Windows asks for administrator permission)", null, 8, "user", "machine");
        return schema;
    }
}

/// <summary>apps_update_package — updates one installed winget package to an exact newer version after approval.</summary>
public sealed class AppsUpdatePackageTool(PackageServices s) : PackageChangeToolBase(s)
{
    public const string Op = "apps.update_package";
    public override string Operation => Op;
    protected override bool IsUpdate => true;

    public override ToolDefinition Definition { get; } = new(
        "apps_update_package",
        "Update one installed app with the Windows Package Manager (winget) to an exact newer version (default: the latest the source offers), after the user approves a card with the id, publisher, old → new version, source and licence. The installer may open and Windows may ask for administrator permission. Afterwards the installed version is checked; use apps_launch to check it still starts.",
        Args("update to"),
        RiskTier.High, true);
}
