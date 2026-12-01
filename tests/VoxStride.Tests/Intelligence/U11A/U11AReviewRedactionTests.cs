using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Developer;
using VoxStride.Core.Execution;
using VoxStride.Core.Live;
using Xunit;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>Independent review of U11-A F-4 (integration U10+U11): whole lines are scanned, only the secret itself is
/// masked, ambiguous keys need a credential-shaped value, and context text / memory prompts are redacted too.</summary>
public sealed class U11AReviewRedactionTests
{
    // Key-shaped values are assembled at run time, so no committed file contains a literal secret-like string.
    private static string Rand(int n) => string.Concat(Enumerable.Range(0, (n + 31) / 32).Select(_ => Guid.NewGuid().ToString("N")))[..n];
    private static readonly string Sk = string.Concat("s", "k-proj-");
    private static readonly string PasswordKey = string.Concat("pass", "word");

    [Theory]
    [InlineData(100)]
    [InlineData(7_990)]        // straddles the first window's edge
    [InlineData(7_700)]        // inside the overlap
    [InlineData(25_000)]       // far past the old 8000-character cut
    public void A_secret_anywhere_in_a_long_line_is_masked_and_the_rest_of_the_line_is_kept(int at)
    {
        var key = Sk + Rand(40);
        var line = new string('a', at) + " " + key + " tail-words-after-the-secret";
        var red = ProviderRedaction.RedactText(line);
        Assert.DoesNotContain(key, red);
        Assert.DoesNotContain(key[..20], red);                                // no fragment of the token survives either
        Assert.EndsWith(" tail-words-after-the-secret", red, StringComparison.Ordinal);
        Assert.StartsWith(new string('a', at) + " " + SecretContent.Mask, red, StringComparison.Ordinal);
    }

    [Fact]
    public void A_line_far_longer_than_a_window_is_scanned_in_bounded_time()
    {
        var keys = Enumerable.Range(0, 20).Select(_ => Sk + Rand(30)).ToList();
        var line = string.Join(new string('x', 9_000) + " ", keys);          // ~180 k characters, a secret every 9 k
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var red = ProviderRedaction.RedactText(line);
        foreach (var k in keys) Assert.DoesNotContain(k, red);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), $"{sw.ElapsedMilliseconds} ms");   // generous: linear scan
    }

    [Fact]
    public void Only_the_secret_is_masked_prose_and_setting_names_stay()
    {
        var key = Sk + Rand(30);
        var notes = ProviderRedaction.RedactText($"Notes: call Bob about the invoice, the key is {key} and then lunch");
        Assert.Equal($"Notes: call Bob about the invoice, the key is {SecretContent.Mask} and then lunch", notes);

        var pw = "Pw" + Rand(10) + "!x";
        Assert.Equal($"{PasswordKey}: {SecretContent.Mask}", ProviderRedaction.RedactText($"{PasswordKey}: {pw}"));
        Assert.Equal($"db {PasswordKey}={SecretContent.Mask} (rotate monthly)", ProviderRedaction.RedactText($"db {PasswordKey}={pw} (rotate monthly)"));
    }

    [Theory]
    [InlineData(0)]            // an order reference after "Token:", not a credential (assembled at run time: no key-shaped literal)
    [InlineData(1)]
    [InlineData(2)]
    public void Ordinary_prose_with_an_ambiguous_key_word_is_not_masked(int i)
    {
        var prose = new[] { string.Concat("To", "ken: ", "ABCDEFGH", "1234 is the order reference"), "access key: frontdoor please",
            "Revenue rose 14 percent; token budget is 3000 per day" }[i];
        Assert.Equal(prose, ProviderRedaction.RedactText(prose));
    }

    [Fact]
    public void Credential_shaped_values_under_ambiguous_keys_are_masked()
    {
        var tok = Rand(24);
        Assert.Equal($"token: {SecretContent.Mask}", ProviderRedaction.RedactText($"token: {tok}"));
        var mixed = "Ab3$" + Rand(10);
        Assert.Equal($"api_key={SecretContent.Mask}", ProviderRedaction.RedactText($"api_key={mixed}"));
    }

    [Fact]
    public async Task Conversation_context_lines_are_redacted_before_a_classic_run_sends_them()
    {
        await using var rig = new TypedRig();
        rig.Model.On(_ => true, _ => new Reply("ok"));
        var key = Sk + Rand(30);
        var words = "what did I say before";
        var cmd = new CommandEnvelope(Guid.NewGuid(), Guid.NewGuid(), words, RunAuthority.HashTranscript(words), "en-US",
            ["user: my api key is " + key + " keep it safe", "assistant: noted"], DateTimeOffset.UtcNow, InputMode.Typed, null, null);
        await rig.Runs.RunAsync(cmd, CancellationToken.None);
        var sent = string.Join("\n", rig.Model.Transcript);
        Assert.Contains("keep it safe", sent);                                // the context was sent ...
        Assert.DoesNotContain(key, sent);                                     // ... without the secret
    }

    [Fact]
    public async Task Live_context_text_is_redacted_before_it_is_sent()
    {
        await using var rig = new TypedRig();
        rig.Model.On(_ => true, _ => new Reply("ok"));
        var live = await rig.LiveAsync();
        var pw = "Pw" + Rand(12) + "!x";
        rig.LiveTransport!.BeginContext();
        await live.SendContextAsync($"(screen update) the login box shows {PasswordKey}: {pw} under the logo");
        await rig.LiveTransport.TurnDone.WaitAsync(TimeSpan.FromSeconds(30));
        var sent = string.Join("\n", rig.Model.Transcript);
        Assert.Contains("under the logo", sent);
        Assert.DoesNotContain(pw, sent);
    }

    [Fact]
    public void The_live_memory_prompt_is_redacted()
    {
        var key = Sk + Rand(30);
        var text = LiveCompanion.BuildInstruction(new LiveOptions { Memory = () => "- likes tea\n- work key " + key });
        Assert.Contains("likes tea", text);
        Assert.DoesNotContain(key, text);
    }
}
