using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RouteDesk.Core;

public static class XrayProcessPath
{
    public static string Normalize(string path, bool directory)
    {
        if (string.IsNullOrWhiteSpace(path) || path != path.Trim() ||
            path.IndexOfAny(['*', '?']) >= 0 || path.Any(char.IsControl))
            throw new ConfigException("UnsupportedXrayPath");

        string value = path.Replace('\\', '/');
        if (value.Length < 3 || !char.IsAsciiLetter(value[0]) || value[1] != ':' || value[2] != '/' || value.StartsWith("//", StringComparison.Ordinal))
            throw new ConfigException("UnsupportedXrayPath");
        value = char.ToUpperInvariant(value[0]) + value[1..];
        while (value.Contains("//", StringComparison.Ordinal)) value = value.Replace("//", "/", StringComparison.Ordinal);
        if (value[2..].Split('/').Any(segment => segment is "." or ".." || segment.Contains(':')))
            throw new ConfigException("UnsupportedXrayPath");

        value = value.TrimEnd('/');
        if (value.Length == 2) value += "/";
        if (directory && !value.EndsWith('/')) value += "/";
        if (!directory && value.EndsWith('/')) throw new ConfigException("UnsupportedXrayPath");
        return value;
    }

    public static string CanonicalizeExisting(string path, bool directory)
    {
        string normalized = Normalize(path, directory);
        if (!OperatingSystem.IsWindows()) return normalized;

        string nativePath = normalized.Replace('/', '\\');
        if (nativePath.Length > 3) nativePath = nativePath.TrimEnd('\\');
        var buffer = new StringBuilder(32768);
        uint length = GetLongPathName(nativePath, buffer, (uint)buffer.Capacity);
        if (length == 0 || length >= buffer.Capacity) throw new ConfigException("UnsupportedXrayPath");
        string actualCase = buffer.ToString();
        if (actualCase.StartsWith("\\\\?\\", StringComparison.Ordinal)) actualCase = actualCase[4..];
        return Normalize(actualCase, directory);
    }

    [DllImport("kernel32.dll", EntryPoint = "GetLongPathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathName(string shortPath, StringBuilder longPath, uint bufferLength);
}

public static class XrayConfigBuilder
{
    private static readonly string[] LoopbackAddresses = ["127.0.0.0/8", "::1/128"];
    private static readonly string[] LanAddresses =
    [
        "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16",
        "fc00::/7", "fe80::/10"
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string Build(XrayLinkConfig profile, SplitMode mode, IReadOnlyList<string> paths,
        Guid adapterId, Func<string, bool>? isDirectory = null)
    {
        if (profile.Port is < 1 or > 65535 || !Guid.TryParseExact(profile.Id, "D", out _))
            throw new ConfigException("BadVlessLink");
        if (mode == SplitMode.Include && paths.Count == 0) throw new ConfigException("NoPaths");

        var processPaths = new List<string>();
        foreach (string path in paths)
        {
            bool folder = isDirectory?.Invoke(path) ?? (path.EndsWith('/') || path.EndsWith('\\') || Directory.Exists(path));
            string value = XrayProcessPath.Normalize(path, folder);
            if (!processPaths.Contains(value, StringComparer.Ordinal)) processPaths.Add(value);
        }

        string adapterName = $"RouteDeskXray-{adapterId:N}";
        object securitySettings = profile.Security == XraySecurity.Reality
            ? new
            {
                serverName = profile.ServerName,
                fingerprint = profile.Fingerprint ?? "chrome",
                publicKey = profile.PublicKey,
                shortId = profile.ShortId ?? "",
                spiderX = profile.SpiderX
            }
            : new
            {
                serverName = profile.ServerName,
                fingerprint = profile.Fingerprint,
                alpn = profile.Alpn
            };

        string security = profile.Security == XraySecurity.Reality ? "reality" : "tls";
        object streamSettings = new
        {
            network = "raw",
            security,
            tlsSettings = profile.Security == XraySecurity.Tls ? securitySettings : null,
            realitySettings = profile.Security == XraySecurity.Reality ? securitySettings : null
        };

        var rules = new List<object>
        {
            new { type = "field", inboundTag = new[] { "tun-in" }, ip = LoopbackAddresses, outboundTag = "direct" },
            new { type = "field", inboundTag = new[] { "tun-in" }, port = 53, network = "tcp,udp", outboundTag = "dns" },
            new { type = "field", inboundTag = new[] { "tun-in" }, ip = LanAddresses, outboundTag = "direct" }
        };

        if (processPaths.Count > 0)
            rules.Add(new
            {
                type = "field",
                inboundTag = new[] { "tun-in" },
                process = processPaths.ToArray(),
                outboundTag = mode == SplitMode.Include ? "proxy" : "direct"
            });

        string fallback = mode == SplitMode.Include ? "direct" : "proxy";
        rules.Add(new { type = "field", inboundTag = new[] { "tun-in" }, outboundTag = fallback });

        object config = new
        {
            log = new { loglevel = "warning", access = "none" },
            inbounds = new object[]
            {
                new
                {
                    tag = "tun-in",
                    protocol = "tun",
                    settings = new
                    {
                        name = adapterName,
                        desc = "RouteDesk Xray",
                        guid = adapterId.ToString("D"),
                        mtu = 1500,
                        gateway = new[] { "198.18.0.1/16", "fdfe:dcba:9876::1/64" },
                        dns = new[] { "1.1.1.1", "2606:4700:4700::1111" },
                        autoSystemRoutingTable = new[] { "0.0.0.0/0", "::/0" },
                        autoOutboundsInterface = "auto",
                        autoSystemWfpBlockLeak = new[] { "dns", "misconfigtun" }
                    }
                }
            },
            outbounds = new object[]
            {
                new
                {
                    tag = "proxy",
                    protocol = "vless",
                    settings = new
                    {
                        vnext = new[]
                        {
                            new
                            {
                                address = profile.Address,
                                port = profile.Port,
                                users = new[]
                                {
                                    new { id = profile.Id, encryption = "none", flow = profile.Flow }
                                }
                            }
                        }
                    },
                    streamSettings
                },
                new { tag = "direct", protocol = "freedom" },
                new
                {
                    tag = "dns",
                    protocol = "dns",
                    settings = new { rewriteAddress = "1.1.1.1", rewritePort = 53 },
                    streamSettings = new { sockopt = new { dialerProxy = "proxy" } }
                },
                new { tag = "block", protocol = "blackhole" }
            },
            routing = new { domainStrategy = "AsIs", rules }
        };

        return JsonSerializer.Serialize(config, JsonOptions);
    }
}
