using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using RouteDesk.Core;

namespace RouteDesk.WireSock;

public sealed record TunnelSample(CounterSample Counters, IPInterfaceProperties Properties);
public sealed record TunnelLatency(double Milliseconds, IPEndPoint Destination);

public static class TunnelTelemetry
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly IPEndPoint[] PublicTargets =
        [new(IPAddress.Parse("1.1.1.1"), 443), new(IPAddress.Parse("2606:4700:4700::1111"), 443)];
    private const SocketOptionName UnicastInterface = (SocketOptionName)31;

    public static IPEndPoint[] LatencyTargets(WireGuardConfig config) =>
        config.DnsAddresses.Where(config.CanProbe).Distinct().Take(2).Select(address => new IPEndPoint(address, 53))
            .Concat(PublicTargets).Where(target => config.CanProbe(target.Address)).Distinct().ToArray();

    public static TunnelSample? Read(string profile, IReadOnlyList<IPAddress> addresses, bool allowSharedName)
    {
        try
        {
            var candidates = NetworkInterface.GetAllNetworkInterfaces()
                .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
                .Select(adapter => (Adapter: adapter, Properties: adapter.GetIPProperties())).ToArray();
            var match = TunnelAdapterSelection.Find(candidates.Select(item =>
                new TunnelAdapter(item.Adapter.Id, item.Adapter.Name, item.Adapter.Description,
                    item.Properties.UnicastAddresses.Select(address => address.Address).ToArray())),
                profile, addresses, allowSharedName);
            if (match is null) return null;
            var candidate = candidates.First(item => item.Adapter.Id == match.Id);
            var statistics = candidate.Adapter.GetIPStatistics();
            long received = statistics.BytesReceived;
            long sent = statistics.BytesSent;
            return received >= 0 && sent >= 0
                ? new(new CounterSample(match.Id, new TrafficAmount(received, sent), Clock.Elapsed), candidate.Properties)
                : null;
        }
        catch (NetworkInformationException) { return null; }
    }

    public static async Task<TunnelLatency?> MeasureLatency(TunnelSample sample, IReadOnlyList<IPAddress> addresses,
        IEnumerable<IPEndPoint> destinations)
    {
        if (!OperatingSystem.IsWindows()) return null;
        foreach (var destination in destinations)
        {
            var source = sample.Properties.UnicastAddresses.Select(item => item.Address)
                .FirstOrDefault(address => address.AddressFamily == destination.AddressFamily && addresses.Contains(address));
            if (source is null) continue;

            try
            {
                bool ipv4 = source.AddressFamily == AddressFamily.InterNetwork;
                int? index = ipv4 ? sample.Properties.GetIPv4Properties()?.Index : sample.Properties.GetIPv6Properties()?.Index;
                if (index is not > 0) continue;
                using var socket = new Socket(source.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                // Winsock takes the IPv4 interface index in network byte order, and IPv6 in host byte order.
                socket.SetSocketOption(ipv4 ? SocketOptionLevel.IP : SocketOptionLevel.IPv6, UnicastInterface,
                    ipv4 ? IPAddress.HostToNetworkOrder(index.Value) : index.Value);
                socket.Bind(new IPEndPoint(source, 0));
                using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(1250));
                long started = Stopwatch.GetTimestamp();
                await socket.ConnectAsync(destination, timeout.Token).ConfigureAwait(false);
                return new(Stopwatch.GetElapsedTime(started).TotalMilliseconds, destination);
            }
            catch (Exception e) when (e is SocketException or NetworkInformationException or OperationCanceledException)
            {
                // Try another eligible destination on the same adapter.
            }
        }
        return null;
    }
}
