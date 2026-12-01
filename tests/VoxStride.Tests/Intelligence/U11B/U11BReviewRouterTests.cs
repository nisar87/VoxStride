using VoxStride.Core.Routing;
using Xunit;

namespace VoxStride.Tests.Intelligence.U11B;

/// <summary>Independent review of U11-B (integration U10+U11): ambiguous phrasings defer to the model instead of running
/// a local action; precise ones still route.</summary>
public sealed class U11BReviewRouterTests
{
    private readonly IntentRouter _r = new(new RouterEvalCatalog());

    private string Got(string text)
    {
        var d = _r.Route(text);
        return d.Kind == RouteKind.Direct ? string.Join(";", d.Recipes.Select(RouterLanguageEval.Describe)) : "defer";
    }

    [Fact]
    public void A_k_before_drive_is_a_drive_letter_not_roman_urdu_ke()
    {
        Assert.Contains("k drive", CommandNormalizer.Canonicalize("check c drive k drive"), StringComparison.Ordinal);
        Assert.Equal("defer", Got("check c drive k drive"));                  // two drives named: not one free-space check on C
        Assert.Equal("free:K", Got("how much space on k drive"));
        Assert.Equal("free:K", Got("k drive mein kitni jagah hai"));
    }

    [Theory]
    [InlineData("clean my downloads")]
    [InlineData("clean my desktop")]
    [InlineData("downloads saaf karo")]
    [InlineData("downloads folder saaf karo")]
    [InlineData("desktop ki safai karo")]
    [InlineData("safai karo")]
    [InlineData("ڈیسک ٹاپ صاف کرو")]
    public void Clean_and_saaf_with_a_folder_could_mean_delete_so_they_defer(string text) => Assert.Equal("defer", Got(text));

    [Theory]
    [InlineData("organize my downloads", "organize:downloads")]
    [InlineData("tidy my desktop", "organize:desktop")]
    [InlineData("arrange my documents", "organize:documents")]
    [InlineData("downloads ko tarteeb do", "organize:downloads")]
    [InlineData("temp files saaf karo", "temp")]                                // temp cleanup is its own, clear intent
    public void Organize_tidy_arrange_tarteeb_and_temp_cleanup_still_route(string text, string expected) => Assert.Equal(expected, Got(text));

    [Theory]
    [InlineData("undo everything")]
    [InlineData("sab wapas karo")]
    [InlineData("put everything back")]
    public void Undo_everything_is_not_a_single_undo_step(string text) => Assert.Equal("defer", Got(text));

    [Fact]
    public void A_single_undo_still_routes() => Assert.Equal("undo", Got("undo that"));

    [Theory]
    [InlineData("how much space on a drive")]
    [InlineData("check a drive")]
    [InlineData("how much space is left on a drive")]
    public void The_article_a_is_not_drive_A(string text) => Assert.Equal("defer", Got(text));

    [Theory]
    [InlineData("organize documents except documents")]
    [InlineData("organize my documents except documents")]
    [InlineData("documents ko tarteeb do documents ke ilawa")]
    public void Excluding_the_folders_own_name_defers(string text) => Assert.Equal("defer", Got(text));

    [Fact]
    public void Notepad_plus_is_ambiguous_and_defers_while_plus_plus_is_notepad_plus_plus()
    {
        Assert.Equal("defer", Got("open notepad plus"));
        Assert.Equal("launch:Notepad++", Got("open notepad plus plus"));
        Assert.Equal("launch:Notepad", Got("open notepad"));
    }
}
