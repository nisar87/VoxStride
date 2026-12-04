using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Reliability;

/// <summary>§7: Store apps listed in shell:AppsFolder (synthetic entries).</summary>
public sealed class PackagedAppTests
{
    [Fact]
    public void Keeps_packaged_apps_and_drops_classic_paths_and_system_entries()
    {
        var kept = PackagedApps.Filter(
        [
            ("Photos", "Microsoft.Windows.Photos_8wekyb3d8bbwe!App"),
            ("WhatsApp", "5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App"),
            ("Spotify", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"),
            ("Notepad++", @"C:\Program Files\Notepad++\notepad++.exe"),            // classic: found elsewhere
            ("Chrome", "Chrome"),                                                    // a classic app id
            ("Settings", "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel"),
            ("Help", "https://example.com"),
            ("", "Some.App_123abc!App"),
            ("Photos", "Microsoft.Windows.Photos_8wekyb3d8bbwe!SecondTile"),        // duplicate name: first wins
        ]);
        Assert.Equal("Photos|WhatsApp|Spotify", string.Join("|", kept.Select(k => k.Name)));
        Assert.Equal("Microsoft.Windows.Photos_8wekyb3d8bbwe!App", kept[0].Aumid);
    }

    [Theory]
    [InlineData("Photos", "Photos", true)]
    [InlineData("IMG_001.jpg - Photos", "Photos", true)]
    [InlineData("Photos Legacy", "Photos", false)]
    [InlineData("", "Photos", false)]
    public void Framed_window_titles(string title, string app, bool ours) => Assert.Equal(ours, PackagedApps.FramedTitleMatches(title, app));

    [Fact]
    public void A_discovered_store_app_opens_by_name()
    {
        var apps = new List<AppEntry> { new("packaged:wa", "WhatsApp", @"shell:AppsFolder\5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App", ["whatsapp"], "packaged") };
        Assert.Equal("WhatsApp", AppResolver.Resolve(apps, "whatsapp").App?.DisplayName);
        Assert.Equal("WhatsApp", AppResolver.Resolve(apps, "my whatsapp").App?.DisplayName);
    }
}
