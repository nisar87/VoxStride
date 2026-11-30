using System.Globalization;

namespace VoxStride.Core.Diagnostics;

public enum NetworkVerdict { Ok, OkButSlow, NoAdapter, NoGateway, GatewayUnreachable, DnsFailure, InternetUnreachable, CaptivePortalOrFiltered }

public sealed record NetworkDiagnosisResult(
    DateTimeOffset MeasuredAt,
    NetworkVerdict Verdict,
    IReadOnlyList<NetworkAdapterInfo> Adapters,
    ProbeResult Gateway,
    ProbeResult Dns,
    ProbeResult Internet,
    IReadOnlyList<Finding> Findings);

/// <summary>
/// Step-by-step local network check: adapter → default gateway → name lookup → a fixed test page, each with its own
/// timeout. Only fixed endpoints are contacted (the Windows connectivity test host), no speed test (it would use data
/// and is not a measurement of the user's problem), and nothing is changed: no adapter reset, no DNS or firewall change.
/// Each finding says whether it was measured or is a possible explanation.
/// </summary>
public sealed class NetworkDiagnosis(INetworkProbe probe, TimeProvider time)
{
    /// <summary>The same fixed endpoint Windows itself uses to detect internet access.</summary>
    public const string ConnectTestHost = "www.msftconnecttest.com";
    public const string ConnectTestUrl = "http://www.msftconnecttest.com/connecttest.txt";
    public const string ConnectTestBody = "Microsoft Connect Test";

    public static readonly TimeSpan GatewayTimeout = TimeSpan.FromSeconds(1.5);
    public static readonly TimeSpan DnsTimeout = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(5);
    public const double SlowGatewayMs = 50, SlowInternetMs = 1500;

    public async Task<NetworkDiagnosisResult> RunAsync(CancellationToken ct)
    {
        var at = time.GetUtcNow();
        var adapters = probe.Adapters();
        var up = adapters.Where(a => a.Up).ToList();
        var f = new List<Finding>();
        if (up.Count == 0)
        {
            f.Add(new Finding(FindingKind.Measured, "adapter", adapters.Count == 0 ? "No network adapter was found." : "No network adapter is connected (Wi-Fi and cable are both down or switched off)."));
            f.Add(new Finding(FindingKind.Possible, "adapter", "Check that Wi-Fi is switched on (or the cable is plugged in) and that Airplane mode is off. You can open Settings › Network & internet."));
            var skip = ProbeResult.NotRun("no connected adapter");
            return new NetworkDiagnosisResult(at, NetworkVerdict.NoAdapter, adapters, skip, skip, skip, f);
        }
        f.Add(new Finding(FindingKind.Measured, "adapter", "Connected: " + string.Join(", ", up.Select(a => $"{FriendlyNames.Clean(a.Name)} ({a.Kind}{(a.SpeedBitsPerSecond is { } s && s > 0 ? ", link " + Mbps(s) : "")})")) + "."));
        if (!up.Any(a => a.HasGateway))
        {
            f.Add(new Finding(FindingKind.Measured, "gateway", "The connected adapter has no router (default gateway) address."));
            f.Add(new Finding(FindingKind.Possible, "gateway", "The router may not have given this computer an address yet. Reconnecting to the Wi-Fi or restarting the router usually fixes this; I don't change network settings myself."));
            var skip = ProbeResult.NotRun("no default gateway");
            return new NetworkDiagnosisResult(at, NetworkVerdict.NoGateway, adapters, skip, skip, skip, f);
        }

        var gw = await Guard(() => probe.PingGatewayAsync(GatewayTimeout, ct), GatewayTimeout, ct).ConfigureAwait(false);
        f.Add(new Finding(FindingKind.Measured, "gateway", gw.Status == ProbeStatus.Ok ? $"The router answered in {gw.Milliseconds:0} ms." : $"The router did not answer ({Describe(gw)})."));
        var dns = await Guard(() => probe.ResolveConnectTestHostAsync(DnsTimeout, ct), DnsTimeout, ct).ConfigureAwait(false);
        f.Add(new Finding(FindingKind.Measured, "dns", dns.Status == ProbeStatus.Ok ? $"Name lookup worked in {dns.Milliseconds:0} ms." : $"Name lookup failed ({Describe(dns)})."));
        var web = dns.Status == ProbeStatus.Ok
            ? await Guard(() => probe.FetchConnectTestAsync(FetchTimeout, ct), FetchTimeout, ct).ConfigureAwait(false)
            : ProbeResult.NotRun("name lookup failed");
        if (web.Status != ProbeStatus.NotRun)
            f.Add(new Finding(FindingKind.Measured, "internet", web.Status switch
            {
                ProbeStatus.Ok => $"The internet test page loaded in {web.Milliseconds:0} ms.",
                ProbeStatus.Unexpected => "The internet test page returned something else than expected.",
                _ => $"The internet test page did not load ({Describe(web)}).",
            }));

        NetworkVerdict verdict;
        if (dns.Status != ProbeStatus.Ok)
        {
            verdict = gw.Status == ProbeStatus.Ok ? NetworkVerdict.DnsFailure : NetworkVerdict.GatewayUnreachable;
            f.Add(verdict == NetworkVerdict.DnsFailure
                ? new Finding(FindingKind.Possible, "dns", "The router is reachable but names can't be looked up, so the problem is likely the router's internet connection or its DNS. Restarting the router is the usual first step.")
                : new Finding(FindingKind.Possible, "gateway", "The computer can't reach the router. Weak Wi-Fi or a router problem are the usual causes; try moving closer or restarting the router."));
        }
        else if (web.Status == ProbeStatus.Unexpected)
        {
            verdict = NetworkVerdict.CaptivePortalOrFiltered;
            f.Add(new Finding(FindingKind.Possible, "internet", "This network may need you to sign in through a web page (hotel, café or office Wi-Fi), or it filters traffic. Opening any website in your browser usually shows the sign-in page."));
        }
        else if (web.Status != ProbeStatus.Ok)
        {
            verdict = NetworkVerdict.InternetUnreachable;
            f.Add(new Finding(FindingKind.Possible, "internet", "Names can be looked up but the test page didn't load, so the internet connection itself may be down or very slow. Restarting the router, or checking with your internet provider, are the usual next steps."));
        }
        else
        {
            var slowGw = gw.Status == ProbeStatus.Ok && gw.Milliseconds >= SlowGatewayMs;
            var slowWeb = web.Milliseconds >= SlowInternetMs;
            verdict = slowGw || slowWeb ? NetworkVerdict.OkButSlow : NetworkVerdict.Ok;
            if (gw.Status != ProbeStatus.Ok)
                f.Add(new Finding(FindingKind.Possible, "gateway", "The router didn't answer the check, but the internet works; many routers simply ignore these checks."));
            if (slowGw) f.Add(new Finding(FindingKind.Possible, "gateway", "The router answered slowly, which often means a weak or crowded Wi-Fi signal. Moving closer to the router may help."));
            if (slowWeb) f.Add(new Finding(FindingKind.Possible, "internet", "The internet answered slowly. The connection may be busy (other downloads or devices) or the provider may be slow."));
            if (verdict == NetworkVerdict.Ok) f.Add(new Finding(FindingKind.Measured, "internet", "The connection works right now. I didn't run a speed test, so I can't tell how fast it is."));
        }
        return new NetworkDiagnosisResult(at, verdict, adapters, gw, dns, web, f);
    }

    /// <summary>Each probe gets a hard bound even if the adapter ignores its own timeout.</summary>
    private static async Task<ProbeResult> Guard(Func<Task<ProbeResult>> run, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            var task = run();
            var done = await Task.WhenAny(task, Task.Delay(timeout + TimeSpan.FromSeconds(1), ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return done == task ? await task.ConfigureAwait(false) : new ProbeResult(ProbeStatus.TimedOut, null, "no answer in time");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return new ProbeResult(ProbeStatus.Failed, null, ex.GetType().Name); }
    }

    private static string Describe(ProbeResult r) => r.Status switch
    {
        ProbeStatus.TimedOut => "no answer in time",
        ProbeStatus.NotRun => "not checked: " + r.Detail,
        _ => r.Detail is { Length: > 0 } d ? FriendlyNames.Clean(d) : "failed",
    };

    private static string Mbps(long bps) => bps >= 1_000_000_000 ? (bps / 1e9).ToString("0.#", CultureInfo.InvariantCulture) + " Gbps" : (bps / 1e6).ToString("0", CultureInfo.InvariantCulture) + " Mbps";
}
