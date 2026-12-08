using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace RouteDesk.Core;

public sealed class ConfigException(string message) : Exception(message);

public sealed class WireGuardConfig
{
    private readonly List<string> interfaceLines = [];
    private readonly List<List<string>> peers = [];
    public bool RemovedHooks { get; private set; }
    public IReadOnlyList<IPAddress> InterfaceAddresses { get; private set; } = [];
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
        config.InterfaceAddresses = ValidateAddresses(access.Required("Address"));
        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var peer in config.peers)
        {
            Fields fields = new(peer);
            ValidateKey(fields.Required("PublicKey"));
            if (fields.Optional("PresharedKey") is { } preshared) ValidateKey(preshared);
            ValidateAddresses(fields.Required("AllowedIPs"));
            hosts.Add(ValidateEndpoint(fields.Required("Endpoint")));
        }
        config.EndpointHost = hosts.Count == 1 ? hosts.Single() : null;
        return config;
    }

    public string Render() => RenderInternal(null);

    public string Render(SplitMode mode, IReadOnlyList<string> paths)
    {
        if (mode == SplitMode.Include && paths.Count == 0) throw new ConfigException("NoPaths");
        if (paths.Any(path => !ValidPath(path))) throw new ConfigException("BadPath");
        var field = mode == SplitMode.Include ? "AllowedApps" : "DisallowedApps";
        return RenderInternal(paths.Count == 0 ? null : $"#@ws:{field} = {string.Join(", ", paths)}");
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

    private static IPAddress[] ValidateAddresses(string value)
    {
        var addresses = new List<IPAddress>();
        foreach (var item in value.Split(',', StringSplitOptions.TrimEntries))
        {
            var segments = item.Split('/');
            if (segments.Length != 2 || !IPAddress.TryParse(segments[0], out var address) ||
                !int.TryParse(segments[1], NumberStyles.None, CultureInfo.InvariantCulture, out int prefix) ||
                prefix > (address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128))
                throw new ConfigException("BadAddress");
            addresses.Add(address);
        }
        return [.. addresses];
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
