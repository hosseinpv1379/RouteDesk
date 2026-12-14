using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    public const int IdleSeconds = 60;
    private static readonly string[] LoopbackAddresses = ["127.0.0.0/8", "::1/128"];
    private static readonly string[] LanAddresses =
    [
        "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16",
        "fc00::/7", "fe80::/10"
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string Build(XrayLinkConfig profile, SplitMode mode, IReadOnlyList<string> paths,
        Guid adapterId, Func<string, bool>? isDirectory = null)
    {
        var proxy = ServerOutbound(profile);
        if (mode == SplitMode.Include && paths.Count == 0) throw new ConfigException("NoPaths");

        if (mode == SplitMode.Full) paths = [];
        var unique = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new List<string>(paths.Count);
        foreach (string path in paths)
        {
            bool folder = path.EndsWith('/') || path.EndsWith('\\') || (isDirectory ?? Directory.Exists)(path);
            string value = XrayProcessPath.Normalize(path, folder);
            if (unique.Add(value)) normalized.Add(value);
        }

        // Match Xray's case-sensitive folder prefixes. Keep the saved list and its order intact.
        var lookup = unique.GetAlternateLookup<ReadOnlySpan<char>>();
        var processPaths = new List<string>();
        foreach (var value in normalized)
        {
            bool covered = false;
            for (int i = 2; i < value.Length - 1; i++)
                if (value[i] == '/' && lookup.Contains(value.AsSpan(0, i + 1)))
                {
                    covered = true;
                    break;
                }
            if (!covered) processPaths.Add(value);
        }

        string adapterName = $"RouteDeskXray-{adapterId:N}";
        var tun = new JsonObject
        {
            ["name"] = adapterName,
            ["desc"] = "vipnetworkvpn Xray",
            ["guid"] = adapterId.ToString("D"),
            ["mtu"] = 1500,
            ["gateway"] = StringArray("198.18.0.1/16", "fdfe:dcba:9876::1/64"),
            ["autoSystemRoutingTable"] = StringArray("0.0.0.0/0", "::/0"),
            ["autoOutboundsInterface"] = "auto",
            ["autoSystemWfpBlockLeak"] = StringArray("misconfigtun")
        };
        var outbounds = JsonArrayOf(proxy, new JsonObject { ["tag"] = "direct", ["protocol"] = "freedom" });
        var rules = new List<JsonNode?>
        {
            new JsonObject { ["type"] = "field", ["inboundTag"] = StringArray("tun-in"), ["ip"] = StringArray(LoopbackAddresses), ["outboundTag"] = "direct" }
        };

        // Windows resolves names in a shared service. In Include mode keep the existing
        // resolvers reachable even if the proxy is down. App-owned DNS follows its process.
        if (mode != SplitMode.Include)
        {
            tun["dns"] = StringArray("1.1.1.1", "2606:4700:4700::1111");
            tun["autoSystemWfpBlockLeak"] = StringArray("dns", "misconfigtun");
            rules.Add(new JsonObject { ["type"] = "field", ["inboundTag"] = StringArray("tun-in"), ["port"] = 53, ["network"] = "tcp,udp", ["outboundTag"] = "dns" });
            outbounds.Add((JsonNode)new JsonObject
            {
                ["tag"] = "dns",
                ["protocol"] = "dns",
                ["settings"] = new JsonObject
                {
                    ["rewriteAddress"] = "1.1.1.1", ["rewritePort"] = 53, ["rewriteNetwork"] = "tcp",
                    // Without a matching DNS rule A/AAAA go to the built-in resolver instead of the relay.
                    // "direct" here applies the DNS rewrite. dialerProxy still carries the connection.
                    ["rules"] = JsonArrayOf(new JsonObject { ["action"] = "direct" })
                },
                ["streamSettings"] = new JsonObject { ["sockopt"] = new JsonObject { ["dialerProxy"] = "proxy" } }
            });
        }
        rules.Add(new JsonObject { ["type"] = "field", ["inboundTag"] = StringArray("tun-in"), ["ip"] = StringArray(LanAddresses), ["outboundTag"] = "direct" });

        if (processPaths.Count > 0)
            rules.Add(new JsonObject
            {
                ["type"] = "field",
                ["inboundTag"] = StringArray("tun-in"),
                ["process"] = StringArray(processPaths.ToArray()),
                ["outboundTag"] = mode == SplitMode.Include ? "proxy" : "direct"
            });

        string fallback = mode == SplitMode.Include ? "direct" : "proxy";
        rules.Add(new JsonObject { ["type"] = "field", ["inboundTag"] = StringArray("tun-in"), ["outboundTag"] = fallback });

        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "warning", ["access"] = "none" },
            // A short idle limit ends UDP flows sooner, which narrows the window of XTLS/Xray-core#7533 where a reused
            // source port inherits an earlier flow's route. It does not remove that issue.
            ["policy"] = new JsonObject
            {
                ["levels"] = new JsonObject { ["0"] = new JsonObject { ["connIdle"] = IdleSeconds } }
            },
            ["inbounds"] = JsonArrayOf(
                new JsonObject
                {
                    ["tag"] = "tun-in",
                    ["protocol"] = "tun",
                    ["settings"] = tun
                }),
            ["outbounds"] = outbounds,
            ["routing"] = new JsonObject { ["domainStrategy"] = "AsIs", ["rules"] = JsonArrayOf(rules.ToArray()) }
        };

        return config.ToJsonString(JsonOptions);
    }

    // A fixed-destination loopback relay. No TUN, system DNS changes or direct fallback.
    public static string BuildHandshake(XrayLinkConfig profile, int port, string destination)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        return new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "none", ["access"] = "none" },
            ["inbounds"] = JsonArrayOf(new JsonObject
            {
                ["listen"] = "127.0.0.1", ["port"] = port, ["protocol"] = "dokodemo-door",
                ["settings"] = new JsonObject { ["address"] = destination, ["port"] = 443, ["network"] = "tcp" }
            }),
            ["outbounds"] = JsonArrayOf(ServerOutbound(profile))
        }.ToJsonString();
    }

    private static JsonObject ServerOutbound(XrayLinkConfig profile)
    {
        if (profile.Outbound is null && (profile.Port is < 1 or > 65535 || string.IsNullOrWhiteSpace(profile.Address) ||
            (profile.Protocol is XrayProtocol.Vless or XrayProtocol.Vmess && !Guid.TryParseExact(profile.Id, "D", out _)) ||
            (profile.Protocol is XrayProtocol.Trojan or XrayProtocol.Shadowsocks && string.IsNullOrEmpty(profile.Password))))
            throw new ConfigException("BadXrayLink");
        return profile.Outbound is { } outbound ? XrayOutbound.Build(outbound) : ProxyOutbound(profile, StreamSettings(profile));
    }

    private static JsonObject ProxyOutbound(XrayLinkConfig profile, JsonObject streamSettings)
    {
        JsonObject settings = profile.Protocol switch
        {
            XrayProtocol.Vless => new JsonObject
            {
                ["vnext"] = JsonArrayOf(new JsonObject
                {
                    ["address"] = profile.Address,
                    ["port"] = profile.Port,
                    ["users"] = JsonArrayOf(new JsonObject { ["id"] = profile.Id, ["encryption"] = profile.Encryption ?? "none", ["flow"] = profile.Flow })
                })
            },
            XrayProtocol.Vmess => new JsonObject
            {
                ["vnext"] = JsonArrayOf(new JsonObject
                {
                    ["address"] = profile.Address,
                    ["port"] = profile.Port,
                    ["users"] = JsonArrayOf(new JsonObject { ["id"] = profile.Id, ["security"] = profile.Method ?? "auto" })
                })
            },
            XrayProtocol.Trojan => new JsonObject
            {
                ["servers"] = JsonArrayOf(new JsonObject
                {
                    ["address"] = profile.Address, ["port"] = profile.Port, ["password"] = profile.Password
                })
            },
            XrayProtocol.Shadowsocks => new JsonObject
            {
                ["servers"] = JsonArrayOf(new JsonObject
                {
                    ["address"] = profile.Address, ["port"] = profile.Port,
                    ["method"] = profile.Method, ["password"] = profile.Password
                })
            },
            _ => throw new ConfigException("UnsupportedXrayProtocol")
        };
        return new JsonObject
        {
            ["tag"] = "proxy",
            ["protocol"] = profile.Protocol switch
            {
                XrayProtocol.Vless => "vless",
                XrayProtocol.Vmess => "vmess",
                XrayProtocol.Trojan => "trojan",
                _ => "shadowsocks"
            },
            ["settings"] = settings,
            ["streamSettings"] = streamSettings
        };
    }

    private static JsonObject StreamSettings(XrayLinkConfig profile)
    {
        string network = profile.Network is "kcp" or "ws" or "grpc" or "httpupgrade" or "xhttp" ? profile.Network : "raw";
        var stream = new JsonObject
        {
            ["network"] = network,
            ["security"] = profile.Security switch
            {
                XraySecurity.Reality => "reality",
                XraySecurity.Tls => "tls",
                _ => "none"
            }
        };
        if (profile.Security == XraySecurity.Reality)
            stream["realitySettings"] = new JsonObject
            {
                ["serverName"] = profile.ServerName,
                ["fingerprint"] = profile.Fingerprint ?? "chrome",
                ["publicKey"] = profile.PublicKey,
                ["shortId"] = profile.ShortId ?? "",
                ["spiderX"] = profile.SpiderX
            };
        else if (profile.Security == XraySecurity.Tls)
            stream["tlsSettings"] = new JsonObject
            {
                // Without an explicit SNI, TLS verifies the certificate against the host header or server address.
                ["serverName"] = profile.ServerName ?? profile.Host ?? profile.Address,
                ["fingerprint"] = profile.Fingerprint,
                ["alpn"] = profile.Alpn is null ? null : StringArray(profile.Alpn)
            };

        switch (network)
        {
            case "raw" when profile.HttpHeader:
                var request = new JsonObject { ["path"] = StringArray(profile.Path ?? "/") };
                if (profile.Host is not null) request["headers"] = new JsonObject { ["Host"] = StringArray(profile.Host) };
                stream["rawSettings"] = new JsonObject
                {
                    ["header"] = new JsonObject { ["type"] = "http", ["request"] = request }
                };
                break;
            case "ws":
                stream["wsSettings"] = new JsonObject { ["path"] = profile.Path ?? "/", ["host"] = profile.Host };
                break;
            case "httpupgrade":
                stream["httpupgradeSettings"] = new JsonObject { ["path"] = profile.Path ?? "/", ["host"] = profile.Host };
                break;
            case "xhttp":
                stream["xhttpSettings"] = new JsonObject
                {
                    ["path"] = profile.Path ?? "/", ["host"] = profile.Host, ["mode"] = profile.Mode ?? "auto",
                    ["extra"] = profile.XhttpExtra is { } extra ? JsonSerializer.SerializeToNode(extra, XrayJsonContext.Default.JsonElement) : null
                };
                break;
            case "grpc":
                stream["grpcSettings"] = new JsonObject
                {
                    ["serviceName"] = profile.ServiceName ?? "", ["authority"] = profile.Host,
                    ["multiMode"] = profile.Mode == "multi"
                };
                break;
        }
        return stream;
    }

    private static JsonArray StringArray(params string[] values) =>
        new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());

    private static JsonArray JsonArrayOf(params JsonNode?[] values) => new(values);
}
