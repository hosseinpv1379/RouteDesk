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
        JsonObject securitySettings = profile.Security == XraySecurity.Reality
            ? new JsonObject
            {
                ["serverName"] = profile.ServerName,
                ["fingerprint"] = profile.Fingerprint ?? "chrome",
                ["publicKey"] = profile.PublicKey,
                ["shortId"] = profile.ShortId ?? "",
                ["spiderX"] = profile.SpiderX
            }
            : new JsonObject
            {
                ["serverName"] = profile.ServerName,
                ["fingerprint"] = profile.Fingerprint,
                ["alpn"] = profile.Alpn is null ? null : StringArray(profile.Alpn)
            };

        string security = profile.Security == XraySecurity.Reality ? "reality" : "tls";
        var streamSettings = new JsonObject
        {
            ["network"] = "raw",
            ["security"] = security,
            ["tlsSettings"] = profile.Security == XraySecurity.Tls ? securitySettings : null,
            ["realitySettings"] = profile.Security == XraySecurity.Reality ? securitySettings : null
        };

        var rules = new List<JsonNode?>
        {
            new JsonObject { ["type"] = "field", ["inboundTag"] = StringArray("tun-in"), ["ip"] = StringArray(LoopbackAddresses), ["outboundTag"] = "direct" },
            new JsonObject { ["type"] = "field", ["inboundTag"] = StringArray("tun-in"), ["port"] = 53, ["network"] = "tcp,udp", ["outboundTag"] = "dns" },
            new JsonObject { ["type"] = "field", ["inboundTag"] = StringArray("tun-in"), ["ip"] = StringArray(LanAddresses), ["outboundTag"] = "direct" }
        };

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
                    ["settings"] = new JsonObject
                    {
                        ["name"] = adapterName,
                        ["desc"] = "RouteDesk Xray",
                        ["guid"] = adapterId.ToString("D"),
                        ["mtu"] = 1500,
                        ["gateway"] = StringArray("198.18.0.1/16", "fdfe:dcba:9876::1/64"),
                        ["dns"] = StringArray("1.1.1.1", "2606:4700:4700::1111"),
                        ["autoSystemRoutingTable"] = StringArray("0.0.0.0/0", "::/0"),
                        ["autoOutboundsInterface"] = "auto",
                        ["autoSystemWfpBlockLeak"] = StringArray("dns", "misconfigtun")
                    }
                }),
            ["outbounds"] = JsonArrayOf(
                new JsonObject
                {
                    ["tag"] = "proxy",
                    ["protocol"] = "vless",
                    ["settings"] = new JsonObject
                    {
                        ["vnext"] = JsonArrayOf(
                            new JsonObject
                            {
                                ["address"] = profile.Address,
                                ["port"] = profile.Port,
                                ["users"] = JsonArrayOf(
                                    new JsonObject { ["id"] = profile.Id, ["encryption"] = "none", ["flow"] = profile.Flow })
                            }
                        )
                    },
                    ["streamSettings"] = streamSettings
                },
                new JsonObject { ["tag"] = "direct", ["protocol"] = "freedom" },
                new JsonObject
                {
                    ["tag"] = "dns",
                    ["protocol"] = "dns",
                    ["settings"] = new JsonObject { ["rewriteAddress"] = "1.1.1.1", ["rewritePort"] = 53 },
                    ["streamSettings"] = new JsonObject { ["sockopt"] = new JsonObject { ["dialerProxy"] = "proxy" } }
                },
                new JsonObject { ["tag"] = "block", ["protocol"] = "blackhole" }
            ),
            ["routing"] = new JsonObject { ["domainStrategy"] = "AsIs", ["rules"] = JsonArrayOf(rules.ToArray()) }
        };

        return config.ToJsonString(JsonOptions);
    }

    private static JsonArray StringArray(params string[] values) =>
        new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());

    private static JsonArray JsonArrayOf(params JsonNode?[] values) => new(values);
}
