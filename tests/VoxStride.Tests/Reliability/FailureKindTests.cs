using System.Text.RegularExpressions;
using VoxStride.Core.Execution;
using Xunit;

namespace VoxStride.Tests.Reliability;

/// <summary>§14: every error code a tool can return has a known kind and a next step (no "technical issue").</summary>
public sealed class FailureKindTests
{
    private static string Src()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "src", "VoxStride.Core"))) return Path.Combine(d.FullName, "src");
        throw new DirectoryNotFoundException("src");
    }

    [Fact]
    public void Every_tool_error_code_in_the_source_has_a_kind()
    {
        var codes = Directory.EnumerateFiles(Src(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"(?:ToolResult\.Fail|ToolValidation\.Invalid)\(""([a-z_]+)""").Select(m => m.Groups[1].Value))
            .Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();
        Assert.True(codes.Count > 100);
        var other = codes.Where(c => FailureKinds.Classify(c) == FailureKind.Other).ToList();
        Assert.True(other.Count == 0, "unclassified: " + string.Join(", ", other));
    }

    [Theory]
    [InlineData("path_not_allowed", FailureKind.Permission, false)]
    [InlineData("scope_denied", FailureKind.Permission, false)]
    [InlineData("element_changed", FailureKind.StaleState, true)]
    [InlineData("window_gone", FailureKind.StaleState, true)]
    [InlineData("app_not_found", FailureKind.NotFound, false)]
    [InlineData("ambiguous_app", FailureKind.Ambiguous, false)]
    [InlineData("verify_failed", FailureKind.Verification, false)]
    [InlineData("wrong_browser", FailureKind.Verification, false)]
    [InlineData("winget_timeout", FailureKind.Timeout, true)]
    [InlineData("browser_unavailable", FailureKind.Connectivity, true)]
    [InlineData("picture_required", FailureKind.Input, false)]
    [InlineData("approval_declined", FailureKind.Cancelled, false)]
    [InlineData("already_applied", FailureKind.AlreadyDone, false)]
    [InlineData("movement_stationary", FailureKind.Unsupported, false)]
    [InlineData("launch_failed", FailureKind.ActionFailed, false)]
    public void Kinds_and_retry_safety(string code, FailureKind kind, bool retry)
    {
        Assert.Equal(kind, FailureKinds.Classify(code));
        Assert.Equal(retry, FailureKinds.RetrySafe(kind));
        Assert.False(string.IsNullOrWhiteSpace(FailureKinds.NextStep(kind)));
    }

    [Fact]
    public void Permission_is_never_retried() => Assert.Contains("Don't retry", FailureKinds.NextStep(FailureKind.Permission));
}
