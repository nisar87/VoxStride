using VoxStride.Contracts;
using VoxStride.Core.Tools;
using VoxStride.Core.Ux;
using Xunit;

namespace VoxStride.Tests.Reliability;

/// <summary>P8: each provider's real setup becomes one readiness value and a plain summary with the next step.</summary>
public sealed class ProviderSetupTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    private static ProviderState S(ProviderKind k, bool key = true, string role = "none", bool budget = false,
        ProviderErrorKind? err = null, int errMin = 0, int? okMin = null) =>
        new(k, key, role, k + "-model", budget, err, err is null ? null : T0.AddMinutes(errMin), okMin is null ? null : T0.AddMinutes(okMin.Value));

    [Theory]
    [InlineData(false, false, null, null, ProviderReadiness.NoKey)]
    [InlineData(true, true, null, null, ProviderReadiness.BudgetReached)]
    [InlineData(true, false, ProviderErrorKind.Unauthorized, null, ProviderReadiness.KeyRejected)]
    [InlineData(true, false, ProviderErrorKind.RateLimited, null, ProviderReadiness.RateLimited)]
    [InlineData(true, false, ProviderErrorKind.Timeout, null, ProviderReadiness.Unreachable)]
    [InlineData(true, false, ProviderErrorKind.Server, null, ProviderReadiness.Failing)]
    [InlineData(true, false, ProviderErrorKind.Unauthorized, 5, ProviderReadiness.Ready)]   // a later success clears the error
    [InlineData(true, false, null, null, ProviderReadiness.Untested)]
    public void ReadinessFollowsTheNewestRealOutcome(bool key, bool budget, ProviderErrorKind? err, int? okMin, ProviderReadiness want) =>
        Assert.Equal(want, ProviderSetup.Readiness(S(ProviderKind.OpenAI, key, "active", budget, err, 1, okMin)));

    [Fact]
    public void AKeySavedButNotChosenIsSaidSo() =>
        Assert.Equal(ProviderReadiness.NotChosen, ProviderSetup.Readiness(S(ProviderKind.OpenAI)));

    [Fact]
    public void ARejectedMainKeyNamesTheBackupAndTheFix()
    {
        var text = ProviderSetup.Describe([S(ProviderKind.OpenAI, role: "active", err: ProviderErrorKind.Unauthorized), S(ProviderKind.Gemini, role: "fallback", okMin: 2), S(ProviderKind.Ollama, key: false)]);
        Assert.Contains("OpenAI isn't usable right now, so Gemini (backup) takes over.", text);
        Assert.Contains("The key was rejected.", text);
        Assert.Contains("OpenAI: main, key rejected", text);
        Assert.Contains("Gemini: backup, working", text);
        Assert.DoesNotContain("live voice conversation needs", text);
    }

    [Fact]
    public void NoProviderChosenAndNoGeminiKeyAreExplained()
    {
        var text = ProviderSetup.Describe([S(ProviderKind.OpenAI, key: false), S(ProviderKind.Gemini, key: false), S(ProviderKind.Ollama, key: false)]);
        Assert.StartsWith("No AI provider is chosen", text);
        Assert.Contains("needs a Gemini or OpenAI key", text);
    }

    [Fact] // re-audit 2026-12-14: live conversation also works with OpenAI Realtime, so an OpenAI key alone is enough
    public void AnOpenAIKeyAloneIsEnoughForLiveConversation()
    {
        var text = ProviderSetup.Describe([S(ProviderKind.OpenAI, role: "active"), S(ProviderKind.Gemini, key: false), S(ProviderKind.Ollama, key: false)]);
        Assert.DoesNotContain("live voice conversation needs", text);
    }

    [Fact]
    public void TheDailyLimitSaysWhenItResets()
    {
        var text = ProviderSetup.Describe([S(ProviderKind.Gemini, role: "active", budget: true)]);
        Assert.Contains("Gemini isn't usable right now. Today's usage limit is reached; it resets at midnight", text);
    }

    [Fact]
    public void HealthKeepsTheLastSuccessAndTheLastErrorSeparately()
    {
        var time = new ManualTime(T0);
        var h = new ProviderHealth(time);
        h.Succeeded(ProviderKind.Gemini);
        time.Advance(TimeSpan.FromMinutes(1));
        h.Failed(ProviderKind.Gemini, ProviderErrorKind.RateLimited);
        var (ok, err, at) = h.Last(ProviderKind.Gemini);
        Assert.Equal(T0, ok);
        Assert.Equal(ProviderErrorKind.RateLimited, err);
        Assert.Equal(ProviderReadiness.RateLimited, ProviderSetup.Readiness(new ProviderState(ProviderKind.Gemini, true, "active", "m", false, err, at, ok)));
        time.Advance(TimeSpan.FromMinutes(1));
        h.Succeeded(ProviderKind.Gemini);
        (ok, err, at) = h.Last(ProviderKind.Gemini);
        Assert.Equal(ProviderReadiness.Ready, ProviderSetup.Readiness(new ProviderState(ProviderKind.Gemini, true, "active", "m", false, err, at, ok)));
    }

    [Fact]
    public void TheStatusCarriesTheProviderSummaryAndNeverAKey()
    {
        var json = CompanionControlTool.ToJson(new CompanionStatus(true, false, "connected", "Nova", "Signature 3D", true, "active", false, "idle", 0, null, "Thinking uses Gemini."));
        Assert.Equal("Thinking uses Gemini.", json["aiSetup"]!.GetValue<string>());
        Assert.DoesNotContain("key\":", json.ToJsonString().Replace("aiSetup", ""));
    }

    [Theory]
    [InlineData(LiveFailureKind.KeyRejected, ProviderErrorKind.Unauthorized)]
    [InlineData(LiveFailureKind.QuotaReached, ProviderErrorKind.RateLimited)]
    [InlineData(LiveFailureKind.Network, ProviderErrorKind.Disconnected)]
    [InlineData(LiveFailureKind.MicrophoneUnavailable, null)]   // the PC's microphone is not Gemini's fault
    [InlineData(LiveFailureKind.SpeakerUnavailable, null)]
    public void ALiveConnectionFailureCountsForGeminiOnlyWhenItIsTheProviders(LiveFailureKind live, ProviderErrorKind? want) =>
        Assert.Equal(want, VoxStride.Core.Live.LiveCompanion.ProviderError(live));
}
