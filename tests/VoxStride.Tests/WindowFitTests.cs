using VoxStride.Core.Ux;
using Xunit;

namespace VoxStride.Tests;

/// <summary>The Control Center is never larger than (or off) the screen it opens on (owner report 2026-12-03).</summary>
public sealed class WindowFitTests
{
    [Fact]
    public void Keeps_the_preferred_size_on_a_big_screen_centred()
    {
        var (l, t, w, h, max) = WindowPlacement.Fit(new ScreenRect(0, 0, 1920, 1040), 1100, 760, 720, 480);
        Assert.False(max);
        Assert.Equal((1100.0, 760.0), (w, h));
        Assert.Equal((410.0, 140.0), (l, t));
    }

    [Theory]
    [InlineData(1280, 680)]        // 1920×1080 at 150 % (work area in DIPs)
    [InlineData(1366, 728)]        // 1366×768 laptop
    [InlineData(1536, 824)]        // 1920×1080 at 125 %
    public void Shrinks_to_fit_a_smaller_screen_and_stays_inside_it(double workW, double workH)
    {
        var work = new ScreenRect(-1920, 0, workW, workH);                   // also on a monitor left of the primary
        var (l, t, w, h, max) = WindowPlacement.Fit(work, 1100, 760, 720, 480);
        Assert.False(max);
        Assert.True(WindowPlacement.Inside(new ScreenRect(l, t, w, h), work));
        Assert.True(w <= workW - 32 && h <= workH - 32);
    }

    [Fact]
    public void Maximises_when_even_the_minimum_size_does_not_fit()
    {
        var (_, _, _, _, max) = WindowPlacement.Fit(new ScreenRect(0, 0, 800, 500), 1100, 760, 720, 480);
        Assert.True(max);
    }
}
