using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using RouteDesk.Core;

namespace RouteDesk.WireSock;

public static class TunnelTelemetry
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    public static CounterSample? ReadCounters(string profile, IReadOnlyList<IPAddress> addresses, bool allowSharedName)
    {
        try
        {
            var interfaces = NetworkInterface.GetAllNetworkInterfaces();
            var candidates = interfaces.Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
                .Select(adapter => new TunnelAdapter(adapter.Id, adapter.Name, adapter.Description,
                    adapter.GetIPProperties().UnicastAddresses.Select(address => address.Address).ToArray()));
            var match = TunnelAdapterSelection.Find(candidates, profile, addresses, allowSharedName);
            if (match is null) return null;
            var statistics = interfaces.First(adapter => adapter.Id == match.Id).GetIPStatistics();
            long received = statistics.BytesReceived;
            long sent = statistics.BytesSent;
            return received >= 0 && sent >= 0 ? new(match.Id, new TrafficAmount(received, sent), Clock.Elapsed) : null;
        }
        catch (NetworkInformationException) { return null; }
    }

    public static async Task<long?> MeasureLatency(string host)
    {
        using var ping = new Ping();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            var reply = await ping.SendPingAsync(host, TimeSpan.FromMilliseconds(1250),
                cancellationToken: cancellation.Token);
            return reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
        }
        catch (Exception e) when (e is PingException or System.Net.Sockets.SocketException or OperationCanceledException)
        {
            return null;
        }
    }
}
