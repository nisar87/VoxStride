using VoxStride.Core.Packages;
using VoxStride.Windows;
using Xunit;

namespace VoxStride.Tests.Windows;

/// <summary>
/// G-2 against the REAL Windows Package Manager on the CI runner, read-only: locate and verify winget (package family,
/// protected folder, Microsoft Authenticode signer), then version/search/show/list through the fixed templates and the
/// parsers. Nothing is installed or updated, no setting is changed and no agreement is accepted. Install/update
/// end-to-end stays BLOCKED-owner (docs/intelligence/phases/U11D-packages.md).
/// </summary>
public sealed class WingetWindowsTests
{
    private static readonly WindowsWingetHost Host = new();

    private static WingetLocation? LocateOrReport()
    {
        var w = Host.Locate(out var why);
        Console.WriteLine(w is null ? $"G2-WINGET BLOCKED-unavailable: {why}" : $"G2-WINGET located {w.Executable} version={w.PackageVersion} evidence={string.Join(" ; ", w.Evidence)}");
        return w;
    }

    [Fact]
    public void Winget_is_found_only_as_the_microsoft_signed_app_installer_or_refused_with_a_reason()
    {
        var w = Host.Locate(out var why);
        if (w is null)
        {
            // honest outcome on a runner without App Installer: refused with a user-facing reason, never a fallback to PATH
            Assert.False(string.IsNullOrWhiteSpace(why));
            Console.WriteLine("G2-WINGET BLOCKED-unavailable: " + why);
            return;
        }
        Assert.EndsWith(@"\winget.exe", w.Executable, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(@"\WindowsApps\Microsoft.DesktopAppInstaller_", w.Executable, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("_8wekyb3d8bbwe", Path.GetFileName(Path.GetDirectoryName(w.Executable))!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(w.Evidence, e => e.StartsWith("Authenticode valid", StringComparison.Ordinal) && e.Contains("O=Microsoft Corporation"));
        Console.WriteLine($"G2-WINGET located {w.Executable} evidence={string.Join(" ; ", w.Evidence)}");
    }

    [Fact]
    public void Signer_check_requires_microsoft_corporation()
    {
        Assert.True(WindowsWingetHost.IsMicrosoft("CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US"));
        Assert.False(WindowsWingetHost.IsMicrosoft("CN=Microsoft Corporation"));                       // no organisation
        Assert.False(WindowsWingetHost.IsMicrosoft("CN=Micros0ft Corporation, O=Micros0ft Corporation"));
        Assert.False(WindowsWingetHost.IsMicrosoft("CN=Evil, O=Evil Ltd, OU=Microsoft Corporation"));
        // exact RDN values, one each (review G2-7): no prefix/substring tricks, no second O
        Assert.False(WindowsWingetHost.IsMicrosoft("CN=Microsoft Corporation Evil, O=Microsoft Corporation"));
        Assert.False(WindowsWingetHost.IsMicrosoft("CN=Microsoft Corporation, O=Microsoft Corporation, O=Evil Ltd"));
        Assert.False(WindowsWingetHost.IsMicrosoft("CN=Evil, OU=CN=Microsoft Corporation, O=Microsoft Corporation"));
        Assert.False(WindowsWingetHost.IsMicrosoft("not a distinguished name"));
    }

    [Fact]
    public async Task The_host_refuses_to_mix_read_only_and_changing_commands()
    {
        var fake = new WingetLocation(@"C:\nonexistent\winget.exe", null, []);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Host.RunAsync(fake, WingetArgs.Install("A.B", "winget", "1.0", PackageScope.User, false, false), TimeSpan.FromSeconds(1), CancellationToken.None));
        Assert.Throws<InvalidOperationException>(() => Host.Start(fake, WingetArgs.Show("A.B", "winget")));
    }

    [Fact]
    public async Task Real_winget_answers_version_search_show_and_list_read_only()
    {
        var w = LocateOrReport();
        if (w is null) return;
        var version = await Host.RunAsync(w, WingetArgs.Version(), TimeSpan.FromSeconds(60), CancellationToken.None);
        Console.WriteLine($"G2-WINGET --version exit={version.ExitCode} out={version.Output.Trim()}");
        Assert.Equal(0, version.ExitCode);
        Assert.StartsWith("v", version.Output.Trim());

        // search the official community source only; first use may refresh the source index (network), so allow time
        var search = await Host.RunAsync(w, WingetArgs.Search("PowerToys", "winget", 10), TimeSpan.FromSeconds(180), CancellationToken.None);
        Console.WriteLine($"G2-WINGET search exit=0x{search.ExitCode:X8} timedOut={search.TimedOut} chars={search.Output.Length}");
        if (search.TimedOut || search.ExitCode != 0)
        {
            Console.WriteLine("G2-WINGET search output tail: " + Tail(search.Output));
            Assert.Fail($"real winget search failed (0x{search.ExitCode:X8}, timedOut={search.TimedOut})");
        }
        var hits = WingetParsers.Search(search.Output, "winget", out var dropped);
        Console.WriteLine($"G2-WINGET search hits={string.Join(", ", hits.Select(h => h.Id + "@" + h.Version))} dropped={dropped}");
        Assert.Contains(hits, h => h.Id == "Microsoft.PowerToys");

        var show = await Host.RunAsync(w, WingetArgs.Show("Microsoft.PowerToys", "winget"), TimeSpan.FromSeconds(120), CancellationToken.None);
        Assert.Equal(0, show.ExitCode);
        var m = WingetParsers.Show(show.Output);
        Assert.NotNull(m);
        Console.WriteLine($"G2-WINGET show id={m!.Id} version={m.Version} publisher={m.Publisher} license={m.License} installerHost={m.InstallerHost} sha={(m.InstallerSha256 is null ? "none" : "present")} cost={PackageCost.Classify(m).Kind}");
        Assert.Equal("Microsoft.PowerToys", m.Id);
        if (m.Version is not null && PackagePolicy.IsValidVersion(m.Version))
        {
            // English display language on the runner: every field the approval card binds is read
            Assert.NotNull(m.Publisher);
            Assert.NotNull(m.InstallerSha256);
            Assert.NotNull(m.InstallerHost);
        }
        else Console.WriteLine("G2-WINGET show: fields not parsed (non-English output?) — the tools refuse to ask for approval without an exact version");

        // list: an exact id that is surely not installed, and one the runner image usually has (reported, not required)
        var none = await Host.RunAsync(w, WingetArgs.List("VoxStride.NotARealPackage", "winget"), TimeSpan.FromSeconds(120), CancellationToken.None);
        Console.WriteLine($"G2-WINGET list(not installed) exit=0x{none.ExitCode:X8}");
        Assert.Null(none.ExitCode == 0 ? WingetParsers.ListRow(none.Output, "VoxStride.NotARealPackage") : null);
        var git = await Host.RunAsync(w, WingetArgs.List("Git.Git", "winget"), TimeSpan.FromSeconds(120), CancellationToken.None);
        var row = git.ExitCode == 0 ? WingetParsers.ListRow(git.Output, "Git.Git") : null;
        Console.WriteLine($"G2-WINGET list Git.Git exit=0x{git.ExitCode:X8} row={(row is null ? "none" : row.Name + " " + row.Version + " avail=" + row.Available)}");
    }

    private static string Tail(string s) => s.Length > 800 ? s[^800..] : s;
}
