using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Tasks;
using RouteDesk.Core;
using RouteDesk.WireSock;
using Serilog;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace RouteDesk.App;

internal readonly record struct RatePoint(TimeSpan Time, TrafficRate? Rate);

internal sealed partial class MainViewModel
{
    private readonly Stopwatch telemetryClock = Stopwatch.StartNew();
    private ActiveTelemetry? activeTelemetry;
    private TimeSpan lastTrafficSave;
    private bool trafficDirty;

    public bool TracksConnection => activeTelemetry is not null;
    public string? MeasuredProfile => activeTelemetry?.Profile.Name;
    public bool HasLatencyTarget => activeTelemetry?.Host is not null;
    public bool LatencyProbed => activeTelemetry?.LatencyProbed == true;
    public long? Latency => activeTelemetry?.Latency;
    public bool CountersAvailable => activeTelemetry?.CountersAvailable == true;
    public bool HasCounterBaseline => activeTelemetry?.HasCounterBaseline == true;
    public TrafficRate? CurrentRate => activeTelemetry?.Rate;
    public TrafficAmount SessionTraffic => activeTelemetry?.Measurement.Total ?? default;
    public TrafficAmount RecordedTraffic => (activeTelemetry?.Profile ?? Selected)?.MeasuredTraffic ?? default;
    public IReadOnlyCollection<RatePoint> RateHistory =>
        activeTelemetry is { } active ? active.History : Array.Empty<RatePoint>();

    private void SetStatus(TunnelStatus status)
    {
        Status = status;
        if (status.Offline && activeTelemetry is not null)
        {
            activeTelemetry = null;
            FlushTraffic();
        }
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
                candidates.Add(new ActiveTelemetry(profile, parsed, allowSharedName: false));
            }
            catch (Exception e) when (e is ConfigException or CryptographicException or FormatException) { }
        }
        if (candidates.Count == 0) return;

        var found = await Task.Run(() =>
        {
            var matches = candidates.Select(candidate => (Candidate: candidate, Sample: ReadCounters(candidate)))
                .Where(entry => entry.Sample is not null).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : default;
        });
        if (found.Candidate is not null && Status.State == TunnelState.Connected && activeTelemetry is null)
        {
            found.Candidate.Measurement.Update(found.Sample);
            found.Candidate.CountersAvailable = true;
            found.Candidate.HasCounterBaseline = true;
            activeTelemetry = found.Candidate;
            Changed?.Invoke();
        }
    }

    public async Task SampleTelemetry()
    {
        if (Busy || Status.State != TunnelState.Connected || activeTelemetry is not { } active) return;

        var now = telemetryClock.Elapsed;
        if (!active.MeasuringLatency && now >= active.NextProbe && active.Host is { } host)
            _ = SampleLatency(active, host, now);
        if (active.ReadingCounters) return;

        active.ReadingCounters = true;
        try
        {
            var sample = await Task.Run(() => ReadCounters(active));
            if (active != activeTelemetry || Status.State != TunnelState.Connected) return;

            var update = active.Measurement.Update(sample);
            active.CountersAvailable = sample is not null;
            active.HasCounterBaseline |= active.CountersAvailable;
            active.Rate = update.Rate;
            if (update.Delta != default)
            {
                active.Profile.MeasuredTraffic += update.Delta;
                trafficDirty = true;
            }

            TimeSpan time = telemetryClock.Elapsed;
            if (active.CountersAvailable || active.History.Count > 0) active.History.Enqueue(new RatePoint(time, active.Rate));
            while (active.History.TryPeek(out var point) && time - point.Time > TimeSpan.FromSeconds(45))
                active.History.Dequeue();
            if (trafficDirty && time - lastTrafficSave >= TimeSpan.FromSeconds(15)) FlushTraffic();
            Changed?.Invoke();
        }
        finally { active.ReadingCounters = false; }
    }

    private async Task SampleLatency(ActiveTelemetry active, string host, TimeSpan now)
    {
        active.MeasuringLatency = true;
        active.NextProbe = now + TimeSpan.FromSeconds(6);
        try
        {
            var latency = await TunnelTelemetry.MeasureLatency(host);
            if (active != activeTelemetry || Status.State != TunnelState.Connected) return;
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

    private static CounterSample? ReadCounters(ActiveTelemetry active) =>
        TunnelTelemetry.ReadCounters(active.Profile.WireSockName, active.Addresses, active.AllowSharedName);

    private sealed class ActiveTelemetry(Profile profile, WireGuardConfig config, bool allowSharedName)
    {
        public Profile Profile { get; } = profile;
        public IReadOnlyList<IPAddress> Addresses { get; } = config.InterfaceAddresses;
        public string? Host { get; } = config.EndpointHost;
        public bool AllowSharedName { get; } = allowSharedName;
        public TrafficMeasurement Measurement { get; } = new();
        public Queue<RatePoint> History { get; } = new();
        public bool MeasuringLatency { get; set; }
        public bool ReadingCounters { get; set; }
        public bool CountersAvailable { get; set; }
        public bool HasCounterBaseline { get; set; }
        public TimeSpan NextProbe { get; set; }
        public bool LatencyProbed { get; set; }
        public long? Latency { get; set; }
        public TrafficRate? Rate { get; set; }
    }
}
