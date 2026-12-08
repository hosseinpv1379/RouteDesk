using System.Net;

namespace RouteDesk.Core;

public readonly record struct TrafficAmount(long Received, long Sent)
{
    public static TrafficAmount operator +(TrafficAmount left, TrafficAmount right) =>
        new(left.Received + right.Received, left.Sent + right.Sent);
}

public readonly record struct TrafficRate(double DownloadBits, double UploadBits);
public sealed record CounterSample(string AdapterId, TrafficAmount Bytes, TimeSpan Timestamp);
public sealed record TrafficUpdate(TrafficAmount Delta, TrafficRate? Rate);

public sealed class TrafficMeasurement
{
    private CounterSample? previous;
    public TrafficAmount Total { get; private set; }

    public TrafficUpdate Update(CounterSample? current)
    {
        if (current is null)
        {
            // Keep the last reading across transient enumeration failures. The next rate
            // will use the actual elapsed time and the next sample must match the adapter.
            return new(default, null);
        }

        var prior = previous;
        previous = current;
        if (prior is null || prior.AdapterId != current.AdapterId ||
            current.Bytes.Received < prior.Bytes.Received || current.Bytes.Sent < prior.Bytes.Sent ||
            current.Timestamp <= prior.Timestamp)
            return new(default, null);

        var delta = new TrafficAmount(current.Bytes.Received - prior.Bytes.Received,
            current.Bytes.Sent - prior.Bytes.Sent);
        Total += delta;
        double seconds = (current.Timestamp - prior.Timestamp).TotalSeconds;
        return new(delta, new TrafficRate(delta.Received * 8d / seconds, delta.Sent * 8d / seconds));
    }
}

public sealed record TunnelAdapter(string Id, string Name, string Description, IReadOnlyList<IPAddress> Addresses);

public static class TunnelAdapterSelection
{
    public static TunnelAdapter? Find(IEnumerable<TunnelAdapter> candidates, string profile,
        IReadOnlyList<IPAddress> configuredAddresses, bool allowSharedName)
    {
        var addressMatches = candidates.Where(adapter => adapter.Addresses.Any(configuredAddresses.Contains)).ToArray();
        var named = addressMatches.Where(adapter => adapter.Name.Equals(profile, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (named.Length > 0) return named.Length == 1 ? named[0] : null;
        if (!allowSharedName) return null;

        var vendor = addressMatches.Where(adapter => IsVendorAdapter(adapter.Name) ||
            IsVendorAdapter(adapter.Description)).ToArray();
        return vendor.Length == 1 ? vendor[0] : null;
    }

    private static bool IsVendorAdapter(string value) =>
        value.Equals("WireSock Virtual Adapter", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("WireSockPro Virtual Adapter", StringComparison.OrdinalIgnoreCase);
}
