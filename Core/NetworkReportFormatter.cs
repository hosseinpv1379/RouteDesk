using System.Globalization;
using System.Text;

namespace RouteDesk.Core;

public static class NetworkReportFormatter
{
    public static string Format(DateTimeOffset generatedUtc, string connectionState, int? tunnelMtu,
        int? configuredDnsCount, bool endpointResolved, TunnelProbeSummary? endpointProbe,
        double? tunnelRoundTripMilliseconds)
    {
        static string Number(double? value, string suffix) => value is double number && double.IsFinite(number)
            ? number.ToString("0.##", CultureInfo.InvariantCulture) + suffix
            : "Unknown";

        var report = new StringBuilder();
        report.AppendLine("vipnetworkvpn network report");
        report.Append("Generated UTC: ").AppendLine(generatedUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        report.Append("Connection state: ").AppendLine(connectionState);
        report.Append("Tunnel MTU: ").AppendLine(tunnelMtu?.ToString(CultureInfo.InvariantCulture) ?? "Unknown");
        report.Append("Configured DNS server count: ").AppendLine(configuredDnsCount?.ToString(CultureInfo.InvariantCulture) ?? "Unknown");
        report.Append("Endpoint DNS resolution: ").AppendLine(endpointResolved ? "Resolved" : "Unknown or failed");
        report.Append("Endpoint probe RTT: ").AppendLine(Number(endpointProbe?.AverageMilliseconds, " ms"));
        report.Append("Endpoint probe jitter: ").AppendLine(Number(endpointProbe?.JitterMilliseconds, " ms"));
        report.Append("Endpoint probe loss: ").AppendLine(endpointProbe is null ? "Unknown" :
            endpointProbe.FailurePercent.ToString("0.#", CultureInfo.InvariantCulture) + "%");
        report.Append("Latest in-tunnel RTT: ").AppendLine(Number(tunnelRoundTripMilliseconds, " ms"));
        report.AppendLine("This report omits profile names, hostnames, IP addresses, file paths, and tunnel configuration.");
        return report.ToString();
    }
}
