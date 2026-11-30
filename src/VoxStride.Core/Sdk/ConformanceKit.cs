using System.Security.Cryptography;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Events;
using VoxStride.Core.Execution;
using VoxStride.Core.Files;
using VoxStride.Core.Tools;

namespace VoxStride.Core.Sdk;

/// <summary>One case of an adapter's test contract. <paramref name="Check"/> inspects the sandbox folder independently
/// (it must not trust the tool's result); <paramref name="ExpectCode"/> is the refusal code a denial case must produce.</summary>
public sealed record ConformanceCase(string Id, JsonObject Args, bool Positive, string? ExpectCode = null, Func<string, ToolResult, string?>? Check = null);

/// <summary>An adapter author's fixture: sets up a throw-away folder and lists the cases of the manifest's test contract.</summary>
public interface IConformanceFixture
{
    /// <summary>Creates synthetic input files in <paramref name="sandbox"/> (the only allowed folder during the run).</summary>
    void Setup(string sandbox);
    IReadOnlyList<ConformanceCase> Cases(string sandbox);
}

public sealed record ConformanceResult(string Check, bool Pass, string Detail);

/// <summary>
/// Runs an adapter through the real <see cref="ToolBroker"/> with a synthetic folder as the only allowed scope and checks
/// the SDK contract: manifest validity, schema enforcement, refusal without permission, every declared case (positive with
/// independent checks, denials with zero effects), verification of every change, and untrusted marking.
/// </summary>
public static class CapabilityConformanceKit
{
    private sealed class OneFolder(string root) : IKnownFolders
    {
        public string? Resolve(KnownFolder folder) => folder == KnownFolder.Desktop ? root : null;
    }

    private sealed class ApproveAll : IUserApproval
    {
        public int Count;
        public Task<Approval?> RequestAsync(ApprovalRequest r, CancellationToken ct)
        {
            Interlocked.Increment(ref Count);
            return Task.FromResult<Approval?>(new Approval(Guid.NewGuid(), r.RunId, r.ManifestDigest, r.Operation, DateTimeOffset.UtcNow.AddMinutes(5), "conformance-kit"));
        }
    }

    private static SortedDictionary<string, string> Snapshot(string root) =>
        new(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))), StringComparer.Ordinal);

    public static async Task<List<ConformanceResult>> RunAsync(Func<ICapabilityAdapter> create, IConformanceFixture fixture, CancellationToken ct = default)
    {
        var results = new List<ConformanceResult>();
        var adapter = create();
        var m = adapter.Manifest;
        var problems = CapabilityValidator.Validate(m);
        results.Add(new("manifest-valid", problems.Count == 0, problems.Count == 0 ? "ok" : string.Join("; ", problems)));
        if (problems.Count > 0) return results;

        var sandbox = Path.Combine(Path.GetTempPath(), "voxstride-conformance", Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(sandbox);
        try
        {
            fixture.Setup(sandbox);
            var registry = new ToolRegistry();
            var scope = new FileScope(new OneFolder(sandbox));
            var host = new CapabilityHost(registry, scope);
            var reg = host.Register(adapter);
            results.Add(new("registers", reg.Enabled, reg.Enabled ? "ok" : string.Join("; ", reg.Problems)));
            if (!reg.Enabled) return results;
            var authority = new RunAuthority(TimeProvider.System);
            var approvals = new ApproveAll();
            var broker = new ToolBroker(registry, authority, new InMemoryJournal(), approvals, new NoStandingRules(), new EventHub(), TimeProvider.System);
            RunAuthorization Mint(params string[] tools)
            {
                const string text = "conformance";
                var cmd = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), text, RunAuthority.HashTranscript(text), "en-US", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null);
                return authority.Mint(cmd, tools, TimeSpan.FromMinutes(5));
            }
            var n = 0;
            Task<ToolResult> Call(RunAuthorization a, JsonObject args) =>
                broker.DispatchAsync(new ToolRequest(Guid.Empty, "c" + ++n, Guid.NewGuid().ToString(), 1, m.ToolName, (JsonObject)args.DeepClone()), a, ct);

            var cases = fixture.Cases(sandbox);
            var ids = cases.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
            var declared = m.Tests.PositiveCases.Concat(m.Tests.DenialCases).ToHashSet(StringComparer.Ordinal);
            results.Add(new("test-contract-covered", ids.SetEquals(declared), $"declared [{string.Join(", ", declared)}], fixture [{string.Join(", ", ids)}]"));
            var anyPositive = cases.FirstOrDefault(c => c.Positive);

            // schema: unknown fields and wrong types are refused before the adapter runs
            var before = Snapshot(sandbox);
            var extra = (JsonObject)(anyPositive?.Args.DeepClone() ?? new JsonObject());
            extra["__unexpected"] = "x";
            var r = await Call(Mint(m.ToolName), extra);
            results.Add(new("schema-enforced", r.ErrorCode == "schema_invalid" && Snapshot(sandbox).SequenceEqual(before), $"unknown field → {r.ErrorCode}"));

            // permission: a run that wasn't given this tool gets nothing done
            if (anyPositive is not null)
            {
                r = await Call(Mint("some_other_tool"), anyPositive.Args);
                results.Add(new("denied-without-permission", r.ErrorCode == "tool_not_allowed" && Snapshot(sandbox).SequenceEqual(before), $"→ {r.ErrorCode}; files unchanged: {Snapshot(sandbox).SequenceEqual(before)}"));
            }

            foreach (var c in cases)
            {
                before = Snapshot(sandbox);
                r = await Call(Mint(m.ToolName), c.Args);
                if (!c.Positive)
                {
                    var unchanged = Snapshot(sandbox).SequenceEqual(before);
                    var codeOk = c.ExpectCode is null ? r.Outcome != ToolOutcome.Success : r.ErrorCode == c.ExpectCode;
                    results.Add(new("denial:" + c.Id, codeOk && unchanged, $"→ {r.Outcome} {r.ErrorCode}; files unchanged: {unchanged}"));
                    continue;
                }
                var problem = c.Check?.Invoke(sandbox, r);
                var verifiedOk = !m.Mutates || r.Verified;
                var untrustedOk = !m.Data.OutputUntrusted || r.ObservedState?["untrusted"]?.GetValue<bool>() == true;
                var after = Snapshot(sandbox);
                var readOnlyOk = m.Mutates || after.SequenceEqual(before);
                results.Add(new("positive:" + c.Id, r.Outcome == ToolOutcome.Success && problem is null && verifiedOk && untrustedOk && readOnlyOk,
                    $"→ {r.Outcome} {r.ErrorCode} verified={r.Verified}; check: {problem ?? "ok"}; untrusted marked: {untrustedOk}; read-only kept files: {readOnlyOk}"));
            }
            results.Add(new("approval-for-risky", !(m.Mutates && m.Risk >= RiskTier.Moderate) || approvals.Count > 0, $"approvals asked: {approvals.Count}"));
            return results;
        }
        finally
        {
            try { Directory.Delete(sandbox, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
