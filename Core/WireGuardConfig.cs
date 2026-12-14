using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace RouteDesk.Core;

public sealed class ConfigException(string message) : Exception(message);

public sealed class WireGuardConfig
{
    private readonly List<string> interfaceLines = [];
    private readonly List<List<string>> peers = [];
    private readonly List<(IPNetwork Network, bool Allowed)> routes = [];
    public bool RemovedHooks { get; private set; }
    public IReadOnlyList<IPAddress> InterfaceAddresses { get; private set; } = [];
    public IReadOnlyList<IPAddress> DnsAddresses { get; private set; } = [];
    public string? EndpointHost { get; private set; }

    public static WireGuardConfig Parse(string text)
    {
        var config = new WireGuardConfig();
        List<string>? section = null;
        var seenInterface = false;
        using var reader = new StringReader(text.TrimStart('\uFEFF'));
        while (reader.ReadLine() is { } line)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            bool vendor = trimmed.StartsWith("#@ws:", StringComparison.OrdinalIgnoreCase);
            if (!vendor && trimmed[0] is '#' or ';') continue;
            if (trimmed.Equals("[Interface]", StringComparison.OrdinalIgnoreCase) && !seenInterface && section is null)
            {
                section = config.interfaceLines;
                seenInterface = true;
                continue;
            }
            if (trimmed.Equals("[Peer]", StringComparison.OrdinalIgnoreCase) && seenInterface)
            {
                section = [];
                config.peers.Add(section);
                continue;
            }
            if (section is null || trimmed.StartsWith('['))
                throw new ConfigException("BadSection");

            var parts = trimmed[(vendor ? 5 : 0)..].Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || parts[0].Length == 0 || parts[0].Any(c => !char.IsAsciiLetterOrDigit(c)))
                throw new ConfigException("BadField");

            string key = parts[0].ToUpperInvariant();
            if (key is "PREUP" or "POSTUP" or "PREDOWN" or "POSTDOWN")
            {
                config.RemovedHooks = true;
                continue;
            }

            if (key is "ALLOWEDAPPS" or "DISALLOWEDAPPS") continue;
            section.Add(trimmed);
        }

        if (config.peers.Count == 0) throw new ConfigException("BadSection");
        Fields access = new(config.interfaceLines);
        ValidateKey(access.Required("PrivateKey"));
        config.InterfaceAddresses = ParseAddresses(access.Required("Address")).Select(item => item.Address).ToArray();
        config.DnsAddresses = config.interfaceLines
            .Select(line => line.Split('=', 2, StringSplitOptions.TrimEntries))
            .Where(parts => parts[0].Equals("DNS", StringComparison.OrdinalIgnoreCase))
            .SelectMany(parts => parts[1].Split(',', StringSplitOptions.TrimEntries))
            .Select(value => IPAddress.TryParse(value, out var address) ? address : null)
            .OfType<IPAddress>().ToArray();
        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var peer in config.peers)
        {
            Fields fields = new(peer);
            ValidateKey(fields.Required("PublicKey"));
            if (fields.Optional("PresharedKey") is { } preshared) ValidateKey(preshared);
            config.routes.AddRange(ParseAddresses(fields.Required("AllowedIPs"))
                .Select(item => (Network(item.Address, item.Prefix), true)));
            foreach (var line in peer)
            {
                var parts = (line.StartsWith("#@ws:", StringComparison.OrdinalIgnoreCase) ? line[5..] : line)
                    .Split('=', 2, StringSplitOptions.TrimEntries);
                if (!parts[0].Equals("DisallowedIPs", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var value in parts[1].Split(',', StringSplitOptions.TrimEntries))
                {
                    if (IPAddress.TryParse(value, out var address))
                        config.routes.Add((new IPNetwork(address, address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128), false));
                    else if (TryParsePrefix(value, out address, out int prefix))
                        config.routes.Add((Network(address, prefix), false));
                }
            }
            hosts.Add(ValidateEndpoint(fields.Required("Endpoint")));
        }
        config.EndpointHost = hosts.Count == 1 ? hosts.Single() : null;
        return config;
    }

    public bool CanProbe(IPAddress address) =>
        !IPAddress.IsLoopback(address) && !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any) &&
        !address.IsIPv6Multicast && !address.IsIPv6LinkLocal && !address.IsIPv4MappedToIPv6 &&
        (address.AddressFamily != AddressFamily.InterNetwork || address.GetAddressBytes()[0] < 224) &&
        !InterfaceAddresses.Contains(address) &&
        InterfaceAddresses.Any(source => source.AddressFamily == address.AddressFamily) &&
        routes.Any(route => route.Allowed && route.Network.Contains(address)) &&
        !routes.Any(route => !route.Allowed && route.Network.Contains(address));

    public string Render() => RenderInternal(null);

    public string Render(SplitMode mode, IReadOnlyList<string> paths)
    {
        if (mode == SplitMode.Full) return RenderFull();
        if (mode == SplitMode.Include && paths.Count == 0) throw new ConfigException("NoPaths");
        if (paths.Any(path => !ValidPath(path))) throw new ConfigException("BadPath");
        var field = mode == SplitMode.Include ? "AllowedApps" : "DisallowedApps";
        return RenderInternal(paths.Count == 0 ? null : $"#@ws:{field} = {string.Join(", ", paths)}");
    }

    private string RenderFull()
    {
        var families = InterfaceAddresses.Select(ip => ip.AddressFamily).Distinct().ToArray();
        // Never guess which of several peers should become the internet gateway.
        if (peers.Count > 1)
        {
            if (families.Any(f => !routes.Any(r => r.Allowed && r.Network.PrefixLength == 0 &&
                r.Network.BaseAddress.AddressFamily == f)) || routes.Any(r => !r.Allowed))
                throw new ConfigException("FullNeedsGateway");
            return Render();
        }

        string defaults = string.Join(", ", families.Select(f => f == AddressFamily.InterNetwork ? "0.0.0.0/0" : "::/0"));
        List<string> lines = ["[Interface]", .. interfaceLines, "", "[Peer]"];
        foreach (string line in peers[0])
        {
            string key = (line.StartsWith("#@ws:", StringComparison.OrdinalIgnoreCase) ? line[5..] : line)
                .Split('=', 2)[0].Trim();
            if (key.Equals("AllowedIPs", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("DisallowedIPs", StringComparison.OrdinalIgnoreCase)) continue;
            lines.Add(line);
        }
        lines.Add("AllowedIPs = " + defaults);
        return string.Join("\r\n", lines) + "\r\n";
    }

    public static bool ValidPath(string path) =>
        !string.IsNullOrWhiteSpace(path) && path == path.Trim() &&
        !path.Any(c => c is ',' or '\r' or '\n' or '\0') &&
        ((path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/') ||
         path.StartsWith(@"\\", StringComparison.Ordinal));

    private string RenderInternal(string? split)
    {
        List<string> lines = ["[Interface]", .. interfaceLines];
        foreach (var peer in peers)
        {
            lines.AddRange(["", "[Peer]", .. peer]);
            if (split is not null) lines.Add(split);
        }
        return string.Join("\r\n", lines) + "\r\n";
    }

    private static void ValidateKey(string key)
    {
        Span<byte> bytes = stackalloc byte[32];
        bool valid = key.Length == 44 && Convert.TryFromBase64String(key, bytes, out int written) && written == 32;
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);
        if (!valid) throw new ConfigException("BadKey");
    }

    private static IEnumerable<(IPAddress Address, int Prefix)> ParseAddresses(string value)
    {
        foreach (var item in value.Split(',', StringSplitOptions.TrimEntries))
        {
            if (!TryParsePrefix(item, out var address, out int prefix)) throw new ConfigException("BadAddress");
            yield return (address, prefix);
        }
    }

    private static bool TryParsePrefix(string value, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IPAddress? address, out int prefix)
    {
        int slash = value.IndexOf('/');
        address = null;
        prefix = 0;
        return slash > 0 && IPAddress.TryParse(value.AsSpan(0, slash), out address) &&
            int.TryParse(value.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out prefix) &&
            prefix <= (address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128);
    }

    private static IPNetwork Network(IPAddress address, int prefix)
    {
        byte[] bytes = address.GetAddressBytes();
        for (int i = prefix / 8; i < bytes.Length; i++)
        {
            int bits = Math.Clamp(prefix - i * 8, 0, 8);
            bytes[i] &= (byte)(0xff << (8 - bits));
        }
        return new IPNetwork(new IPAddress(bytes), prefix);
    }

    private static string ValidateEndpoint(string value)
    {
        int separator = value.LastIndexOf(':');
        if (separator <= 0 ||
            !ushort.TryParse(value.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
            port == 0)
            throw new ConfigException("BadEndpoint");
        var host = value[..separator];
        bool valid = host.StartsWith('[') && host.EndsWith(']')
            ? IPAddress.TryParse(host[1..^1], out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6
            : Uri.CheckHostName(host) is UriHostNameType.Dns or UriHostNameType.IPv4;
        if (!valid) throw new ConfigException("BadEndpoint");
        return host.Trim('[', ']');
    }

    private sealed class Fields(IEnumerable<string> lines)
    {
        public string Required(string name) =>
            Optional(name) ?? throw new ConfigException("MissingField");

        public string? Optional(string name)
        {
            var values = lines.Where(line => !line.StartsWith('#'))
                .Select(line => line.Split('=', 2, StringSplitOptions.TrimEntries))
                .Where(parts => parts[0].Equals(name, StringComparison.OrdinalIgnoreCase))
                .Select(parts => parts[1]).ToArray();
            if (values.Length > 1 || (values.Length == 1 && values[0].Length == 0))
                throw new ConfigException("BadField");
            return values.SingleOrDefault();
        }
    }
}
