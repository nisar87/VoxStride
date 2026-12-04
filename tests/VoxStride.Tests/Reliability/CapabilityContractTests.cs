using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VoxStride.Contracts;
using VoxStride.Core.Execution;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using VoxStride.Core.Voice;
using VoxStride.Tests.Intelligence;
using Xunit;

namespace VoxStride.Tests.Reliability;

/// <summary>
/// §4 of the Production Intelligence assignment: one consistent capability contract, checked automatically over every tool
/// the app registers (<see cref="U9Catalog"/>, itself kept in step with AppHost). A failure here names the tool and the rule.
/// </summary>
public sealed class CapabilityContractTests
{
    private static readonly IReadOnlyList<ITool> All = U9Catalog.AllTools();

    [Fact]
    public void EveryToolSchemaIsAWellFormedObjectWithTypedPropertiesAndRealRequiredNames()
    {
        var problems = new List<string>();
        foreach (var t in All)
        {
            var d = t.Definition;
            var s = d.ParametersSchema;
            if (s["type"]?.GetValue<string>() != "object") problems.Add($"{d.Name}: schema is not an object");
            var props = s["properties"] as JsonObject;
            if (props is null) { problems.Add($"{d.Name}: no properties object"); continue; }
            if (s["required"] is JsonArray req)
                foreach (var r in req)
                    if (!props.ContainsKey(r!.GetValue<string>())) problems.Add($"{d.Name}: required '{r}' is not a property");
            foreach (var (k, v) in props)
            {
                if (v is not JsonObject p || (p["type"] is null && p["enum"] is null && p["anyOf"] is null && p["oneOf"] is null))
                    problems.Add($"{d.Name}.{k}: property has no type");
                else if (p["enum"] is JsonArray e && (e.Count == 0 || e.Select(x => x!.ToJsonString()).Distinct().Count() != e.Count))
                    problems.Add($"{d.Name}.{k}: empty or duplicated enum");
            }
        }
        Assert.Equal("", string.Join("\n", problems));
    }

    [Fact]
    public void NamesAreUniqueAndEveryToolDescribesItselfToTheModel()
    {
        var names = All.Select(t => t.Definition.Name).ToList();
        Assert.Equal("", string.Join(",", names.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key)));
        Assert.Equal("", string.Join(",", All.Where(t => t.Definition.Description.Trim().Length < 20).Select(t => t.Definition.Name)));
        Assert.Equal("", string.Join(",", All.GroupBy(t => t.Definition.Description).Where(g => g.Count() > 1).Select(g => g.Key)));
    }

    [Fact]
    public void ARiskTierMatchesWhetherTheToolChangesAnything()
    {
        // a read-only tier on a tool that changes things would skip approvals; a change tier on a read would block reads
        var wrong = All.Select(t => t.Definition).Where(d => d.Mutates != (d.Risk != RiskTier.Read)).Select(d => $"{d.Name} mutates={d.Mutates} risk={d.Risk}");
        Assert.Equal("", string.Join("\n", wrong));
    }

    [Fact]
    public void AChangeIsReportedDoneOnlyWhenVerified()
    {
        // every combination: a mutating tool without verification is never Verified/Completed (no false success)
        foreach (var outcome in Enum.GetValues<ToolOutcome>())
        foreach (var code in new string?[] { null, "cancelled", "approval_declined", "x" })
        {
            var s = ExecutionStatuses.Classify(outcome, verified: false, code, mutates: true);
            Assert.True(s is not (ExecutionStatus.Verified or ExecutionStatus.Completed or ExecutionStatus.PartiallyCompleted), $"{outcome}/{code} -> {s}");
        }
        Assert.Equal(ExecutionStatus.Verified, ExecutionStatuses.Classify(ToolOutcome.Success, true, null, true));
    }

    /// <summary>Mutating tools that keep <see cref="ToolBase"/>'s default VerifyAsync: their Execute observes the result
    /// itself (read-back, window/page re-observation, task/workflow store) and sets Verified from that observation, and the
    /// central classification turns anything unobserved into "Unverified". A new tool must either verify independently or
    /// be added here after checking that its Execute observes the outcome.</summary>
    private static readonly HashSet<string> VerifiesInsideExecute = new(StringComparer.Ordinal)
    {
        "apps_focus_window", "ui_invoke", "ui_set_value", "ui_type_text", "dictation_type", "ui_click", "companion_control",
        "browser_click", "browser_fill", "browser_back", "browser_fill_form", "browser_submit_form", "mail_draft_open",
        "task_delegate", "task_control", "task_instruct",
        "workflow_save", "workflow_review", "workflow_run", "workflow_manage", "workflow_schedule",
    };

    [Fact]
    public void EveryChangingToolVerifiesIndependentlyOrIsAReviewedSelfObservingTool()
    {
        var unreviewed = All.Where(t => t.Definition.Mutates && t is ToolBase && t.GetType().GetMethod("VerifyAsync")!.DeclaringType == typeof(ToolBase)
                                        && !VerifiesInsideExecute.Contains(t.Definition.Name)).Select(t => t.Definition.Name);
        Assert.Equal("", string.Join(",", unreviewed));
        var stale = VerifiesInsideExecute.Where(n => All.All(t => t.Definition.Name != n));
        Assert.Equal("", string.Join(",", stale));
    }

    [Fact]
    public void TheBackgroundTaskExclusionListNamesOnlyRealTools()
    {
        // a renamed tool left in NeverInTasks would silently become available to background tasks
        var src = File.ReadAllText(Path.Combine(Benchmark.RepoRoot, "src", "VoxStride.Core", "Tasks", "TaskRunner.cs"));
        var body = src[src.IndexOf("public static bool NeverInTasks", StringComparison.Ordinal)..];
        body = body[..body.IndexOf("; //", StringComparison.Ordinal)];
        var literals = Regex.Matches(body, "\"([a-z_]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.True(literals.Count > 10, string.Join(",", literals));
        var names = All.Select(t => t.Definition.Name).ToList();
        var missing = literals.Where(l => l.EndsWith('_') ? !names.Any(n => n.StartsWith(l, StringComparison.Ordinal)) : !names.Contains(l));
        Assert.Equal("", string.Join(",", missing));
        Assert.True(TaskRunner.NeverInTasks(CompanionControlTool.Name));
    }

    /// <summary>Companion menu items and how the conversation reaches each one. "UI only" entries are deliberate and say why.</summary>
    private static readonly Dictionary<string, string> CompanionMenu = new(StringComparer.Ordinal)
    {
        ["End conversation"] = "UI only: ending the conversation from inside it would cut the reply; the user ends it with the button",
        ["Start talking"] = "UI only: nothing is listening yet",
        ["Mute microphone"] = "companion_control mute_mic",
        ["Unmute microphone"] = "UI only by voice: a muted microphone can't hear 'unmute' (privacy, §5); typed unmute_mic works",
        ["I'm using speakers (no headset)"] = "UI only: audio device setting",
        ["Character"] = "not yet: switching character from a tool call restarts the voice session (planned)",
        ["Use my own picture…"] = "UI only: needs the user to pick a file",
        ["Size & position"] = "submenu",
        ["Keep on top of other windows"] = "UI only: window setting",
        ["Move to the next screen"] = "UI only: window placement",
        ["Bigger"] = "companion_control bigger",
        ["Smaller"] = "companion_control smaller",
        ["Full control…"] = "UI only by owner decision (ADR-0015): never by voice",
        ["Companions"] = "companion_control open_settings",
        ["Settings"] = "companion_control open_settings",
        ["Hide character (open from the tray)"] = "UI only: hiding the character from a conversation would hide its own controls",
    };

    [Fact]
    public void EveryCompanionMenuItemIsReachableByConversationOrDeliberatelyUiOnly()
    {
        var src = File.ReadAllText(Path.Combine(Benchmark.RepoRoot, "src", "VoxStride.Desktop", "CompanionWindow.xaml.cs"));
        var start = src.IndexOf("var chars = new MenuItem", StringComparison.Ordinal);
        var from = src.LastIndexOf("void Add(string header", start, StringComparison.Ordinal);
        var to = src.IndexOf("Add(\"Hide character", start, StringComparison.Ordinal);
        var region = src[from..to] + "Add(\"Hide character (open from the tray)\")";
        // literal headers, including both sides of "cond ? "A" : "B"" and a leading check mark
        var headers = Regex.Matches(region, "\\$?\"((?:[^\"\\\\]|\\\\.)*)\"").Select(m => m.Groups[1].Value.Replace("✓ ", "").Trim())
            .Where(h => h.Length > 0 && char.IsUpper(h[0]) && !h.StartsWith("Turn off Full control", StringComparison.Ordinal)).Distinct().ToList();
        Assert.True(headers.Count >= 10, string.Join("|", headers));
        Assert.Equal("", string.Join(",", headers.Where(h => !CompanionMenu.ContainsKey(h))));
        foreach (var route in CompanionMenu.Values.Where(v => v.StartsWith("companion_control ", StringComparison.Ordinal)))
            Assert.True(CompanionControlTool.TryAction(route["companion_control ".Length..], out _), route);
    }

    [Theory]
    [InlineData("stop", true)]
    [InlineData("Stop.", true)]
    [InlineData("cancel", true)]
    [InlineData("never mind", true)]
    [InlineData("be quiet", true)]
    [InlineData("VoxStride, stop talking", true)]
    [InlineData("ruko", true)]
    [InlineData("bas karo", true)]
    [InlineData("chup ho jao", true)]
    [InlineData("بس کرو", true)]
    [InlineData("stop the music", false)]
    [InlineData("bas stop pe utar do", false)]
    [InlineData("don't stop", false)]
    [InlineData("how do I stop Windows updates?", false)]
    [InlineData("write the word stop in notepad", false)]
    [InlineData("", false)]
    public void AStopIsOnlyTheWholeUtterance(string text, bool stop) => Assert.Equal(stop, StopPhrases.IsWholeStop(text));

    [Theory]
    [InlineData("bigger")]
    [InlineData("smaller")]
    [InlineData("open_settings")]
    public async Task NewSelfActionsGoThroughTheSameControlAndReportItsResult(string action)
    {
        var c = new RecordingControl();
        var tool = new CompanionControlTool(c);
        var args = new JsonObject { ["action"] = action };
        Assert.True((await tool.ValidateAsync(args, Ctx(), default)).Ok);
        var r = await tool.ExecuteAsync(args, Ctx(), default);
        Assert.True(CompanionControlTool.TryAction(action, out var a));
        Assert.Equal(a, c.Last);
        Assert.False(CompanionControlTool.NeedsCharacter(a));
        Assert.True(r.Verified);
        Assert.Equal(2, r.ObservedState!["activeTasks"]!.GetValue<int>());
    }

    private static ToolContext Ctx() =>
        new(new RunAuthority(TimeProvider.System).Mint(
                new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), "make yourself bigger", RunAuthority.HashTranscript("make yourself bigger"), "en-US", [], DateTimeOffset.UtcNow, InputMode.Typed, null, null),
                [CompanionControlTool.Name], TimeSpan.FromMinutes(1)),
            new InMemoryJournal(), new VoxStride.Tests.RecordingSink(), "s1", () => true);

    private sealed class RecordingControl : ICompanionControl
    {
        public CompanionAction? Last;
        private static readonly CompanionStatus S = new(true, false, "connected", "Nova", "Signature 3D", true, "relaxed", false, "idle", 2, null);
        public CompanionStatus Status() => S;
        public Task<CompanionActionResult> RunAsync(CompanionAction action, string? value, string source, CancellationToken ct)
        {
            Last = action;
            return Task.FromResult(new CompanionActionResult(true, true, "ok", null, S));
        }
    }
}
