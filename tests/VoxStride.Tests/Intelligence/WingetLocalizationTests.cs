using VoxStride.Core.Packages;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>Handoff item 4: <c>winget show</c> is read on non-English Windows (labels from winget's own translations),
/// including the Chinese full-width colon; unknown labels stay unknown (nothing is guessed).</summary>
public sealed class WingetLocalizationTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void German_show_output_gives_the_same_manifest_as_English()
    {
        var de = $"Gefunden VLC media player [VideoLAN.VLC]\nVersion: 3.0.21\nHerausgeber: VideoLAN\nStartseite: https://www.videolan.org/\nLizenz: GPL-2.0-or-later\n" +
                 $"Installationsprogramm:\n  Installertyp: nullsoft\n  Installer-URL: https://get.videolan.org/vlc/3.0.21/win64/vlc.exe\n  Sha256-Installer: {Sha}\n";
        var en = $"Found VLC media player [VideoLAN.VLC]\nVersion: 3.0.21\nPublisher: VideoLAN\nHomepage: https://www.videolan.org/\nLicense: GPL-2.0-or-later\n" +
                 $"Installer:\n  Installer Type: nullsoft\n  Installer Url: https://get.videolan.org/vlc/3.0.21/win64/vlc.exe\n  Installer SHA256: {Sha}\n";
        var a = WingetParsers.Show(de)!;
        var b = WingetParsers.Show(en)!;
        Assert.Equal(b.BindingText(), a.BindingText());
        Assert.Equal("3.0.21", a.Version);
        Assert.Equal(Sha, a.InstallerSha256);
        Assert.Equal("get.videolan.org", a.InstallerHost);
    }

    [Fact]
    public void Chinese_full_width_colons_and_Japanese_labels_are_read()
    {
        var zh = $"已找到 VLC media player [VideoLAN.VLC]\n版本: 3.0.21\n发布者: VideoLAN\n许可证: GPL-2.0-or-later\n安装：\n  安装程序类型： nullsoft\n" +
                 $"  安装程序 URL： https://get.videolan.org/vlc/3.0.21/win64/vlc.exe\n  安装程序 SHA256： {Sha}\n";
        var m = WingetParsers.Show(zh)!;
        Assert.Equal("3.0.21", m.Version);
        Assert.Equal("VideoLAN", m.Publisher);
        Assert.Equal("nullsoft", m.InstallerType);
        Assert.Equal(Sha, m.InstallerSha256);
        Assert.Equal("get.videolan.org", m.InstallerHost);

        var ja = $"見つかりました VLC media player [VideoLAN.VLC]\nバージョン: 3.0.21\nインストーラー:\n  インストーラーの種類: nullsoft\n  インストーラーの URL: https://get.videolan.org/a.exe\n  インストーラーの SHA256: {Sha}\n";
        var j = WingetParsers.Show(ja)!;
        Assert.Equal("3.0.21", j.Version);
        Assert.Equal(Sha, j.InstallerSha256);
    }

    [Fact]
    public void The_same_field_twice_in_two_languages_is_still_refused()
    {
        // "Version" and its Spanish label both present: ambiguous, refused like any duplicate key
        Assert.Null(WingetParsers.Show("Found X [A.B]\nVersion: 1.0\nVersión: 2.0\n"));
        Assert.Equal("Version", WingetLabels.Canonical(" Versión "));
        Assert.Equal("Something Else", WingetLabels.Canonical("Something Else"));
        Assert.Equal(2, WingetLabels.LabelColon("版本：https://x"));   // the full-width colon comes first
        Assert.Equal(3, WingetLabels.LabelColon("URL: a：b"));
    }
}
