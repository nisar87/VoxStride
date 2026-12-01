using System.IO.Compression;
using System.Text;
using VoxStride.Core.Documents;
using Xunit;

namespace VoxStride.Tests.Intelligence.Final;

/// <summary>
/// The B30 layout checker must catch each kind of unreadable slide. Decks are made by the product writer and then
/// broken by editing their XML directly (the checker never sees which edit was made).
/// </summary>
public class PptxLayoutCheckerTests
{
    private static byte[] Deck(params SlideSpec[] slides) => PptxWriter.Build(slides).Bytes;

    private static byte[] Normal() => Deck(
        new SlideSpec("Sales update 1", ["Revenue up 12% (1)", "Offers down 4% (2)"], "Source: report-1.txt"),
        new SlideSpec("Support update 2", ["Tickets down 9% (1)"], null));

    private static byte[] Edit(byte[] pptx, string part, Func<string, string> change)
    {
        using var outMs = new MemoryStream();
        using (var src = new ZipArchive(new MemoryStream(pptx), ZipArchiveMode.Read))
        using (var dst = new ZipArchive(outMs, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var e in src.Entries)
            {
                string text;
                using (var r = new StreamReader(e.Open(), Encoding.UTF8)) text = r.ReadToEnd();
                if (e.FullName == part)
                {
                    var changed = change(text);
                    Assert.NotEqual(text, changed);   // the edit really happened
                    text = changed;
                }
                using var w = new StreamWriter(dst.CreateEntry(e.FullName).Open(), new UTF8Encoding(false));
                w.Write(text);
            }
        return outMs.ToArray();
    }

    private const string Slide1 = "ppt/slides/slide1.xml";
    private const string ContentPh = """<p:ph idx="1"/></p:nvPr></p:nvSpPr><p:spPr>""";

    [Fact]
    public void Font_metrics_come_from_the_bundled_font_and_are_plausible()
    {
        var f = new PptxLayoutChecker.FontMetrics(File.ReadAllBytes(Path.Combine(Benchmark.RepoRoot, "src", "VoxStride.Core", "Creative", "Fonts", "DejaVuSans-subset.ttf")));
        Assert.Equal(2048, f.UnitsPerEm);
        Assert.True(f.TryAdvance('M', out var m));
        Assert.True(f.TryAdvance('i', out var i));
        Assert.True(f.TryAdvance(' ', out _));
        Assert.True(m > 2 * i, $"M {m} vs i {i}: proportional widths expected");
        // cross-checked with an independent implementation (Pillow ImageFont.getlength at 2048 px = font units)
        Assert.Equal(1767, m);
        Assert.Equal(569, i);
    }

    [Fact]
    public void A_normal_deck_is_readable()
    {
        var r = PptxLayoutChecker.Check(Normal());
        Assert.True(r.Readable, r.Summary);
        Assert.Equal(2, r.Slides);
        Assert.Equal(4, r.Frames.Count(f => f.IsText));
        Assert.All(r.Frames.Where(f => f.IsText), f => Assert.True(f.MinPt >= 24, $"{f.Shape} {f.MinPt}"));   // master: title 40 pt, body 24 pt
        Assert.Contains(r.Frames, f => f.Shape == "Title 1" && f.MaxPt == 40);
    }

    [Fact]
    public void Too_much_text_overflows_the_box()
    {
        // the writer now continues long content on the next slide, so the over-full box is made by editing the XML
        var many = string.Concat(Enumerable.Range(1, 14).Select(i => $"<a:p><a:r><a:rPr lang=\"en-US\" dirty=\"0\"/><a:t>Point number {i} with a fairly long explanation of the quarter</a:t></a:r></a:p>"));
        var bad = Edit(Normal(), "ppt/slides/slide1.xml", x => x.Replace("<a:p><a:r><a:rPr lang=\"en-US\" dirty=\"0\"/><a:t>Revenue up 12% (1)</a:t></a:r></a:p>", many, StringComparison.Ordinal));
        var r = PptxLayoutChecker.Check(bad);
        Assert.False(r.Readable);
        Assert.Contains(r.Issues, i => i.Problem.Contains("overflows the box", StringComparison.Ordinal));
    }

    [Fact]
    public void The_writer_continues_long_content_on_numbered_slides_that_fit()
    {
        var many = Enumerable.Range(1, 14).Select(i => $"Point number {i} with a fairly long explanation of the quarter").ToList();
        var specs = PptxWriter.Paginate([new SlideSpec("Long", many, "notes"), new SlideSpec("Short", ["one"], null)]);
        Assert.Equal(["Long (1/3)", "Long (2/3)", "Long (3/3)", "Short"], specs.Select(s => s.Title));
        Assert.Equal(many, specs.Take(3).SelectMany(s => s.Bullets));                 // nothing dropped or reordered
        Assert.Equal("notes", specs[0].Notes); Assert.Null(specs[1].Notes);
        var r = PptxLayoutChecker.Check(Deck(new SlideSpec("Long", many, null)));
        Assert.Equal(3, r.Slides);
        Assert.True(r.Readable, string.Join("; ", r.Issues.Select(i => i.Problem)));
    }

    [Fact]
    public void Long_title_wraps_and_overflows_the_title_frame()
    {
        var r = PptxLayoutChecker.Check(Deck(new SlideSpec(string.Join(" ", Enumerable.Repeat("Quarterly", 14)), ["a"], null)));
        Assert.Contains(r.Issues, i => i.Shape == "Title 1" && i.Problem.Contains("overflows", StringComparison.Ordinal));
    }

    [Fact]
    public void A_word_wider_than_the_frame_is_flagged()
    {
        var r = PptxLayoutChecker.Check(Deck(new SlideSpec("T", [new string('W', 60)], null)));
        Assert.Contains(r.Issues, i => i.Problem.Contains("split mid-word", StringComparison.Ordinal));
    }

    [Fact]
    public void Frame_outside_the_slide_is_flagged()
    {
        var bad = Edit(Normal(), Slide1, x => x.Replace(ContentPh, ContentPh + """<a:xfrm><a:off x="9000000" y="1825625"/><a:ext cx="10515600" cy="4351338"/></a:xfrm>""", StringComparison.Ordinal));
        var r = PptxLayoutChecker.Check(bad);
        Assert.Contains(r.Issues, i => i.Slide == 1 && i.Problem.Contains("leaves the", StringComparison.Ordinal));
    }

    [Fact]
    public void Overlapping_text_frames_are_flagged()
    {
        var bad = Edit(Normal(), Slide1, x => x.Replace(ContentPh, ContentPh + """<a:xfrm><a:off x="838200" y="900000"/><a:ext cx="10515600" cy="4351338"/></a:xfrm>""", StringComparison.Ordinal));
        var r = PptxLayoutChecker.Check(bad);
        Assert.Contains(r.Issues, i => i.Problem.Contains("overlaps", StringComparison.Ordinal));
    }

    [Fact]
    public void Small_text_is_flagged()
    {
        var bad = Edit(Normal(), Slide1, x => x.Replace("""<a:rPr lang="en-US" dirty="0"/><a:t>Revenue""", """<a:rPr lang="en-US" sz="1000" dirty="0"/><a:t>Revenue""", StringComparison.Ordinal));
        var r = PptxLayoutChecker.Check(bad);
        Assert.Contains(r.Issues, i => i.Problem.Contains("10 pt", StringComparison.Ordinal));
    }

    [Fact]
    public void Master_style_shrink_is_seen_through_the_inheritance_chain()
    {
        var bad = Edit(Normal(), "ppt/slideMasters/slideMaster1.xml", x => x.Replace("""<a:defRPr sz="2400">""", """<a:defRPr sz="1200">""", StringComparison.Ordinal));
        var r = PptxLayoutChecker.Check(bad);
        Assert.Contains(r.Issues, i => i.Problem.Contains("12 pt", StringComparison.Ordinal));
    }

    [Fact]
    public void Empty_placeholder_is_flagged()
    {
        var r = PptxLayoutChecker.Check(Deck(new SlideSpec("", ["only a bullet"], null)));
        Assert.Contains(r.Issues, i => i.Problem.Contains("empty title placeholder", StringComparison.Ordinal));
    }

    [Fact]
    public void Picture_outside_the_slide_or_on_text_is_flagged()
    {
        const string pic = """<p:pic><p:nvPicPr><p:cNvPr id="9" name="Picture 9"/><p:cNvPicPr/><p:nvPr/></p:nvPicPr><p:blipFill/><p:spPr><a:xfrm><a:off x="11000000" y="2000000"/><a:ext cx="3000000" cy="2000000"/></a:xfrm></p:spPr></p:pic>""";
        var bad = Edit(Normal(), Slide1, x => x.Replace("</p:spTree>", pic + "</p:spTree>", StringComparison.Ordinal));
        var r = PptxLayoutChecker.Check(bad);
        Assert.Contains(r.Issues, i => i.Shape == "Picture 9" && i.Problem.Contains("leaves the", StringComparison.Ordinal));
        Assert.Contains(r.Issues, i => i.Problem.Contains("overlaps 'Picture 9'", StringComparison.Ordinal) || (i.Shape == "Picture 9" && i.Problem.Contains("overlaps", StringComparison.Ordinal)));
    }

    [Fact]
    public void Autofit_scale_counts_toward_the_minimum_size()
    {
        var bad = Edit(Normal(), Slide1, x => x.Replace("""<p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:rPr lang="en-US" dirty="0"/><a:t>Revenue""",
            """<p:txBody><a:bodyPr><a:normAutofit fontScale="50000"/></a:bodyPr><a:lstStyle/><a:p><a:r><a:rPr lang="en-US" dirty="0"/><a:t>Revenue""", StringComparison.Ordinal));
        var r = PptxLayoutChecker.Check(bad);
        Assert.Contains(r.Issues, i => i.Problem.Contains("12 pt", StringComparison.Ordinal));
    }
}
