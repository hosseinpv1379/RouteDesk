using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using RouteDesk.Core;
using RouteDesk.WireSock;
using Serilog;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace RouteDesk.App;

internal readonly record struct RatePoint(TimeSpan Time, TrafficRate? Rate);
internal sealed record ServerProbeReading(Guid ProfileId, string ProfileName, string Endpoint,
    TunnelProbeSummary Summary);

internal sealed partial class MainViewModel
{
    private readonly Stopwatch telemetryClock = Stopwatch.StartNew();
    private ActiveTelemetry? activeTelemetry;
    private TrafficMeasurement xrayTraffic = new();
    public event Action? XrayTrafficChanged;
    public TrafficRate? XrayRate { get; private set; }
    public TrafficAmount XrayTotal => xrayTraffic.Total;
    private bool readingXray;

    private async Task SampleXray(XrayTunnel tunnel)
    {
        if (readingXray) return;
        readingXray = true;
        try
        {
            var sample = await Task.Run(() => tunnel.ReadCounters(telemetryClock.Elapsed));
            if (tunnel != xray || Status.State != TunnelState.Connected) return;
            XrayRate = xrayTraffic.Update(sample).Rate;
            if (activeSession is not null && sample is not null) activeSession.Traffic = XrayTotal;
            XrayTrafficChanged?.Invoke();
        }
        finally { readingXray = false; }
    }
    private TimeSpan lastTrafficSave;
    private bool trafficDirty;

    public IReadOnlyList<TunnelSessionRecord> RecentSessions => Settings.Sessions
        .OrderByDescending(session => session.StartedUtc).Take(20).ToArray();

    private static async Task<(IPAddress? Address, TunnelProbeSummary? Summary)> ProbeEndpoint(string? host,
        int attempts, int timeoutMilliseconds)
    {
        if (string.IsNullOrWhiteSpace(host)) return (null, null);
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host);
            if (addresses.Length == 0) return (null, null);
            var address = addresses[0];
            return (address, await TunnelTelemetry.MeasureEndpoint(address, attempts, timeoutMilliseconds));
        }
        catch (Exception e) when (e is SocketException or ArgumentException or PingException or InvalidOperationException)
        {
            return (null, null);
        }
    }

    private async Task RecordAfterProbe(TunnelSessionRecord session, IPAddress address)
    {
        var result = await TunnelTelemetry.MeasureEndpoint(address, attempts: 1, timeoutMilliseconds: 350);
        if (activeSession == session) session.After = result;
    }

    public bool TracksConnection => activeTelemetry is not null;
    public SplitMode? ActiveWireGuardMode => activeTelemetry?.Profile.Mode;
    public string? MeasuredProfile => activeTelemetry?.Profile.Name;
    public int? TunnelMtu => activeTelemetry is { } active && ReadTunnel(active) is { } sample
        ? sample.Properties.GetIPv4Properties()?.Mtu : null;
    public bool UsesVirtualAdapter => activeTelemetry?.UsesVirtualAdapter == true;
    public bool HasLatencyTarget => activeTelemetry?.LatencyTargets.Length > 0;
    public bool LatencyProbed => activeTelemetry?.LatencyProbed == true;
    public TunnelLatency? Latency => activeTelemetry?.Latency;
    public bool CountersAvailable => activeTelemetry?.CountersAvailable == true;
    public bool HasCounterBaseline => activeTelemetry?.HasCounterBaseline == true;
    public TrafficRate? CurrentRate => activeTelemetry?.Rate;
    public TrafficAmount SessionTraffic => activeTelemetry?.Measurement.Total ?? default;
    public TrafficAmount RecordedTraffic => (activeTelemetry?.Profile ?? Selected)?.MeasuredTraffic ?? default;
    public IReadOnlyCollection<RatePoint> RateHistory =>
        activeTelemetry is { } active ? active.History : Array.Empty<RatePoint>();

    public string? SelectedEndpointHost
    {
        get
        {
            if (Selected?.Engine != ProfileEngine.WireGuard) return null;
            try { return WireGuardConfig.Parse(Unprotect(Selected.ProtectedConfig)).EndpointHost; }
            catch (Exception e) when (e is ConfigException or CryptographicException or FormatException) { return null; }
        }
    }

    public IReadOnlyList<IPAddress> SelectedTunnelDns
    {
        get
        {
            if (Selected?.Engine != ProfileEngine.WireGuard) return [];
            try { return WireGuardConfig.Parse(Unprotect(Selected.ProtectedConfig)).DnsAddresses; }
            catch (Exception e) when (e is ConfigException or CryptographicException or FormatException) { return []; }
        }
    }

    public async Task<TunnelProbeSummary> ProbeTarget(IPAddress address, int port = 443)
    {
        var active = activeTelemetry;
        if (Status.State != TunnelState.Connected || active is null)
            throw new WireSockException("ProbeRequiresTunnel");
        if (!active.Config.CanProbe(address)) throw new WireSockException("ProbeTargetNotRouted");
        if (port is < 1 or > 65535) throw new WireSockException("BadProbePort");
        var sample = await Task.Run(() => ReadTunnel(active));
        if (active != activeTelemetry || Status.State != TunnelState.Connected)
            throw new WireSockException("ProbeRequiresTunnel");
        if (sample is null) throw new WireSockException("TunnelAdapterUnavailable");
        return await TunnelTelemetry.MeasureTarget(sample, active.Addresses, new IPEndPoint(address, port));
    }

    public async Task<IReadOnlyList<ServerProbeReading>> ProbeServers()
    {
        var profiles = Settings.Profiles.Where(profile => profile.Engine == ProfileEngine.WireGuard).ToArray();
        return await Task.WhenAll(profiles.Select(async profile =>
        {
            string? endpoint = null;
            try
            {
                endpoint = WireGuardConfig.Parse(Unprotect(profile.ProtectedConfig)).EndpointHost;
                if (string.IsNullOrWhiteSpace(endpoint)) throw new FormatException();
                IPAddress[] addresses = await Dns.GetHostAddressesAsync(endpoint);
                if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
                var summary = await TunnelTelemetry.MeasureEndpoint(addresses[0]);
                return new ServerProbeReading(profile.Id, profile.Name, endpoint, summary);
            }
            catch (Exception e) when (e is SocketException or WireSockException or ConfigException or
                CryptographicException or FormatException or PingException)
            {
                return new ServerProbeReading(profile.Id, profile.Name, endpoint ?? "", TunnelProbeSummary.From(5, []));
            }
        }));
    }

    public Task WriteNetworkReport(string file) => Execute("ExportNetworkReport", async () =>
    {
        var (endpointAddress, endpointProbe) = await ProbeEndpoint(SelectedEndpointHost, attempts: 3, timeoutMilliseconds: 500);
        string report = NetworkReportFormatter.Format(DateTimeOffset.UtcNow, Status.State.ToString(), TunnelMtu,
            Selected?.Engine == ProfileEngine.WireGuard ? SelectedTunnelDns.Count : null,
            endpointAddress is not null, endpointProbe, Latency?.Milliseconds);
        await File.WriteAllTextAsync(file, report, new UTF8Encoding(false));
        Notice = "NetworkReportSaved";
    });

    private void SetStatus(TunnelStatus status)
    {
        Status = status;
        connectionState.Observe(status);
        if (status.Offline && activeTelemetry is not null)
        {
            CompleteSession();
            activeTelemetry = null;
            FlushTraffic();
        }
        else if (status.Offline && activeSession is not null) CompleteSession();
    }

    private void CompleteSession()
    {
        if (activeSession is not { } session) return;
        session.EndedUtc = DateTimeOffset.UtcNow;
        if (activeTelemetry is { HasCounterBaseline: true } active) session.Traffic = active.Measurement.Total;
        Settings.Sessions.Insert(0, session);
        if (Settings.Sessions.Count > 20) Settings.Sessions.RemoveRange(20, Settings.Sessions.Count - 20);
        activeSession = null;
        try { Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Session history could not be saved");
        }
        Changed?.Invoke();
    }

    private async Task RecoverTelemetry()
    {
        if (Status.State != TunnelState.Connected || activeTelemetry is not null) return;

        // A pre-existing connection can only be attributed to an owned profile when
        // an active adapter has that profile's exact generated name and address.
        var candidates = new List<ActiveTelemetry>();
        foreach (var profile in Settings.Profiles.Where(p => Settings.ManagedProfiles.Contains(p.Id)))
        {
            try
            {
                var parsed = WireGuardConfig.Parse(Unprotect(profile.ProtectedConfig));
                if (profile.Mode == SplitMode.Full) parsed = WireGuardConfig.Parse(parsed.Render(profile.Mode, profile.Paths));
                candidates.Add(new ActiveTelemetry(profile, parsed, usesVirtualAdapter: true, allowSharedName: false, Settings.KillSwitch));
            }
            catch (Exception e) when (e is ConfigException or CryptographicException or FormatException) { }
        }
        if (candidates.Count == 0) return;

        long version = operationVersion;
        var found = await Task.Run(() =>
        {
            var matches = candidates.Select(candidate => (Candidate: candidate, Sample: ReadTunnel(candidate)))
                .Where(entry => entry.Sample is not null).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : default;
        });
        if (found.Sample is { } sample && version == operationVersion && Status.State == TunnelState.Connected && activeTelemetry is null)
        {
            found.Candidate.Measurement.Update(sample.Counters);
            found.Candidate.AdapterId = sample.Counters.AdapterId;
            found.Candidate.CountersAvailable = true;
            found.Candidate.HasCounterBaseline = true;
            activeTelemetry = found.Candidate;
            Changed?.Invoke();
        }
    }

    public async Task SampleTelemetry()
    {
        if (Busy || Status.State != TunnelState.Connected) return;
        if (xray is { } tunnel)
        {
            await SampleXray(tunnel);
            return;
        }
        if (activeTelemetry is not { UsesVirtualAdapter: true, ReadingCounters: false } active) return;

        active.ReadingCounters = true;
        try
        {
            var sample = await Task.Run(() => ReadTunnel(active));
            if (active != activeTelemetry || Status.State != TunnelState.Connected) return;

            var update = active.Measurement.Update(sample?.Counters);
            active.CountersAvailable = sample is not null;
            active.HasCounterBaseline |= active.CountersAvailable;
            active.Rate = update.Rate;
            if (update.Delta != default)
            {
                active.Profile.MeasuredTraffic += update.Delta;
                trafficDirty = true;
            }

            TimeSpan time = telemetryClock.Elapsed;
            string? adapterId = sample?.Counters.AdapterId;
            if (adapterId != active.AdapterId)
            {
                active.AdapterId = adapterId;
                active.AdapterVersion++;
                active.Latency = null;
                active.LatencyProbed = false;
                active.NextProbe = time;
            }

            if (active.CountersAvailable || active.History.Count > 0) active.History.Enqueue(new RatePoint(time, active.Rate));
            while (active.History.TryPeek(out var point) && time - point.Time > TimeSpan.FromSeconds(45))
                active.History.Dequeue();
            if (trafficDirty && time - lastTrafficSave >= TimeSpan.FromSeconds(15)) FlushTraffic();
            Changed?.Invoke();
            if (sample is not null && !active.MeasuringLatency && time >= active.NextProbe && active.LatencyTargets.Length > 0)
                _ = SampleLatency(active, sample, time);
        }
        finally { active.ReadingCounters = false; }
    }

    private async Task SampleLatency(ActiveTelemetry active, TunnelSample sample, TimeSpan now)
    {
        active.MeasuringLatency = true;
        active.NextProbe = now + TimeSpan.FromSeconds(6);
        long adapterVersion = active.AdapterVersion;
        try
        {
            var latency = await TunnelTelemetry.MeasureLatency(sample, active.Addresses, active.LatencyTargets);
            if (active != activeTelemetry || Status.State != TunnelState.Connected || adapterVersion != active.AdapterVersion) return;
            active.Latency = latency;
            active.LatencyProbed = true;
            Changed?.Invoke();
        }
        finally { active.MeasuringLatency = false; }
    }

    public void FlushTraffic()
    {
        if (!trafficDirty) return;
        lastTrafficSave = telemetryClock.Elapsed;
        try
        {
            Save();
            trafficDirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Traffic totals could not be saved");
        }
    }

    private static TunnelSample? ReadTunnel(ActiveTelemetry active) =>
        TunnelTelemetry.Read(active.Profile.WireSockName, active.Addresses, active.AllowSharedName);

    private sealed class ActiveTelemetry(Profile profile, WireGuardConfig config, bool usesVirtualAdapter, bool allowSharedName, bool networkLock)
    {
        public Profile Profile { get; } = profile;
        public WireGuardConfig Config { get; } = config;
        public IReadOnlyList<IPAddress> Addresses { get; } = config.InterfaceAddresses;
        public IPEndPoint[] LatencyTargets { get; } = TunnelTelemetry.LatencyTargets(config);
        public bool UsesVirtualAdapter { get; } = usesVirtualAdapter;
        public bool AllowSharedName { get; } = allowSharedName;
        public bool NetworkLock { get; } = networkLock;
        public string? AdapterId { get; set; }
        public long AdapterVersion { get; set; }
        public TrafficMeasurement Measurement { get; } = new();
        public Queue<RatePoint> History { get; } = new();
        public bool MeasuringLatency { get; set; }
        public bool ReadingCounters { get; set; }
        public bool CountersAvailable { get; set; }
        public bool HasCounterBaseline { get; set; }
        public TimeSpan NextProbe { get; set; }
        public bool LatencyProbed { get; set; }
        public TunnelLatency? Latency { get; set; }
        public TrafficRate? Rate { get; set; }
    }
}
