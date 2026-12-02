using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>Finding 1 (startup): the installer-word pre-check never changes the policy's answer.</summary>
public sealed class AppLaunchPolicyPrefilterTests
{
    [Fact]
    public void The_prefilter_skips_only_text_the_installer_regex_cannot_match()
    {
        var samples = new List<string>
        {
            "setup", "Setup", "OneDriveSetup", "unins000", "uninstall x", "Visual Studio Installer", "updater", "Windows Update", "updates",
            "installshield", "uninst2", "notepad", "Google Chrome", "Spotify", "Microsoft Edge", "Zoom", "update-checker", "x_setup_y",
            "ſetup", "İnstall", "INSTALL", "un\u0130ns", "Ｓetup", "Kelvin K", "naïve app", "واٹس ایپ", "steam", "upd ate", "set up",
        };
        // every printable ASCII two-letter neighbourhood around the key words, plus random-ish names
        foreach (var w in new[] { "setup", "install", "unins", "update" })
            for (var c = 32; c < 127; c++) { samples.Add((char)c + w); samples.Add(w + (char)c); samples.Add(w.Replace(w[1], (char)c)); }
        var rnd = new Random(12345);
        for (var i = 0; i < 5000; i++)
            samples.Add(new string(Enumerable.Range(0, rnd.Next(1, 14)).Select(_ => "abcdefghijklmnopqrstuvwxyz SETUPINSTALDE0123456789-_.ſİ"[rnd.Next(55)]).ToArray()));
        foreach (var s in samples)
            if (AppLaunchPolicy.InstallerWordMatches(s)) Assert.True(AppLaunchPolicy.MayBeInstallerWord(s), $"prefilter would skip a match: '{s}'");
        // and the policy itself still refuses the classic cases
        Assert.True(AppLaunchPolicy.IsDenied("OneDrive Setup", @"C:\x\OneDriveSetup.exe", [], out _));
        Assert.True(AppLaunchPolicy.IsDenied("ſetup", @"C:\x\app.exe", [], out _) == AppLaunchPolicy.InstallerWordMatches("ſetup"));
        Assert.False(AppLaunchPolicy.IsDenied("Spotify", @"C:\x\Spotify.exe", [], out _));
    }
}
