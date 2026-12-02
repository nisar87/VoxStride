using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Diagnostics;
using VoxStride.Core.Execution;
using VoxStride.Core.Packages;
using VoxStride.Core.Tasks;
using VoxStride.Core.Tools;
using Xunit;

namespace VoxStride.Tests.Intelligence;

/// <summary>Handoff item 4 (Microsoft Store source as a hand-off): only a fixed, escaped Store search link is opened; the
/// user installs; verified only when a Store window started; never in background tasks.</summary>
public sealed class StoreHandoffTests : IDisposable
{
    private readonly Harness _h = new();
    private readonly FakeStoreLauncher _store = new();
    private bool _enabled = true;

    public StoreHandoffTests()
    {
        var services = new PackageServices(new FakeWinget(), new FakeInstalledApps(), _h.Time) { StoreApp = _store, StoreHandoffEnabled = () => _enabled };
        _h.Registry.Add(new AppsOpenStoreTool(services));
    }

    public void Dispose() => _h.Dispose();
    private Task<ToolResult> Open(string app) => _h.Call(_h.Mint(), "apps_open_store", new JsonObject { ["app"] = app });

    [Fact]
    public async Task Opens_an_escaped_store_search_and_says_the_user_installs()
    {
        var r = await Open("  WhatsApp   Desktop ");
        Assert.Equal(ExecutionStatus.Verified, ExecutionStatuses.Classify(r, true));
        Assert.Equal("ms-windows-store://search/?query=WhatsApp%20Desktop", _store.Opened.Single());
        Assert.Contains("press Get yourself", r.Message!, StringComparison.Ordinal);
        Assert.Contains("cost money", r.Message!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("whatsapp&cid=1")]          // query-string injection characters
    [InlineData("x/../../launch")]
    [InlineData("ms-settings:privacy")]
    [InlineData("")]
    [InlineData("<script>")]
    public async Task Anything_that_is_not_a_plain_app_name_is_refused_and_nothing_opens(string app)
    {
        var r = await Open(app);
        Assert.NotEqual(ToolOutcome.Success, r.Outcome);
        Assert.Empty(_store.Opened);
    }

    [Fact]
    public async Task Already_open_store_is_partial_and_a_refusal_is_a_failure()
    {
        _store.Check = SettingsWindowCheck.AlreadyOpen;
        Assert.Equal(ToolOutcome.Partial, (await Open("Spotify")).Outcome);
        _store.Refuse = true;
        Assert.Equal("open_failed", (await Open("Spotify")).ErrorCode);
    }

    [Fact]
    public void Links_and_task_policy()
    {
        Assert.True(StoreLink.IsSearchUri(StoreLink.SearchUri("واٹس ایپ")));         // Urdu names are fine (escaped)
        Assert.False(StoreLink.IsSearchUri("ms-windows-store://pdp/?productid=9NKSQGP7F2NH"));
        Assert.False(StoreLink.IsSearchUri("ms-windows-store://search/?query=a%3Db"));   // "=" is not part of an app name
        Assert.False(StoreLink.IsSearchUri("ms-windows-store://search/?query=a&b"));     // unescaped: not a link this class builds
        Assert.True(TaskRunner.NeverInTasks("apps_open_store"));
    }

    [Fact]
    public async Task Off_by_default_until_the_user_switches_it_on_and_then_nothing_opens()
    {
        Assert.False(new PackageServices(new FakeWinget(), new FakeInstalledApps(), _h.Time).StoreHandoffEnabled());
        _enabled = false;
        var r = await Open("WhatsApp");
        Assert.Equal("store_handoff_off", r.ErrorCode);
        Assert.Contains("switched off", r.Message!, StringComparison.Ordinal);
        Assert.Empty(_store.Opened);
    }
}
