using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace RouteDesk.Core;

/// <summary>Extract client outbounds only. RouteDesk owns the TUN, DNS, routes and logging.</summary>
internal static class XrayOutbound
{
    private static readonly Dictionary<string, XrayProtocol> Protocols = new(StringComparer.OrdinalIgnoreCase)
    {
        ["vless"] = XrayProtocol.Vless, ["vmess"] = XrayProtocol.Vmess, ["trojan"] = XrayProtocol.Trojan,
        ["shadowsocks"] = XrayProtocol.Shadowsocks, ["http"] = XrayProtocol.Http, ["socks"] = XrayProtocol.Socks,
        ["wireguard"] = XrayProtocol.WireGuard, ["hysteria"] = XrayProtocol.Hysteria, ["masque"] = XrayProtocol.Masque
    };

    private static string? Field(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public static SubscriptionContent Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 40
            });
            var servers = new List<XrayLinkConfig>();
            int skipped = 0;
            int expandedBytes = 0;
            void Append(JsonElement outbound, string? title)
            {
                if (servers.Count >= XraySubscriptionParser.MaxServers) { skipped++; return; }
                try { servers.Add(FromElement(outbound, title)); }
                catch (ConfigException) { skipped++; }
            }
            void Add(JsonElement outbound, string? title)
            {
                if (Field(outbound, "protocol") is "blackhole" or "block" or "direct" or "freedom" or "dns" or "loopback") return;
                // Older profiles group multiple endpoints under one transport.
                if (outbound.ValueKind == JsonValueKind.Object && outbound.TryGetProperty("settings", out var settings) &&
                    settings.ValueKind == JsonValueKind.Object)
                {
                    string key = settings.TryGetProperty("vnext", out _) ? "vnext" : "servers";
                    if (settings.TryGetProperty(key, out var endpoints) && endpoints.ValueKind == JsonValueKind.Array &&
                        endpoints.GetArrayLength() > 1)
                    {
                        Validate(outbound);
                        var copy = JsonSerializer.SerializeToNode(outbound, XrayJsonContext.Default.JsonElement)!.AsObject();
                        var options = copy["settings"]!.AsObject();
                        options.Remove(key);
                        int overhead = System.Text.Encoding.UTF8.GetByteCount(copy.ToJsonString());
                        foreach (var endpoint in endpoints.EnumerateArray())
                        {
                            if (servers.Count >= XraySubscriptionParser.MaxServers) { skipped++; continue; }
                            // Bound amplification when many endpoints share large transport settings.
                            expandedBytes += overhead;
                            if (expandedBytes > XraySubscriptionParser.MaxBytes) throw new ConfigException("BadSubscription");
                            options[key] = new JsonArray(JsonSerializer.SerializeToNode(endpoint, XrayJsonContext.Default.JsonElement));
                            Append(JsonSerializer.SerializeToElement(copy, XrayJsonContext.Default.JsonObject), title);
                        }
                        return;
                    }
                }
                Append(outbound, title);
            }
            void Read(JsonElement item)
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    if (servers.Count >= XraySubscriptionParser.MaxServers) { skipped++; return; }
                    try { servers.Add(XrayLink.Parse(item.GetString()!)); }
                    catch (ConfigException) { skipped++; }
                }
                else if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("outbounds", out var list) &&
                         list.ValueKind == JsonValueKind.Array)
                {
                    string? title = Field(item, "remarks") ?? Field(item, "name");
                    foreach (var outbound in list.EnumerateArray()) Add(outbound, title);
                }
                else Add(item, Field(item, "remarks"));
            }
            if (document.RootElement.ValueKind == JsonValueKind.Array)
                foreach (var item in document.RootElement.EnumerateArray()) Read(item);
            else Read(document.RootElement);
            if (servers.Count == 0) throw new ConfigException("NoSupportedSubscriptionServers");
            return XraySubscriptionParser.Finish(servers, skipped);
        }
        catch (JsonException) { throw new ConfigException("BadSubscription"); }
    }

    public static XrayLinkConfig FromElement(JsonElement outbound, string? title)
    {
        string protocol = Field(outbound, "protocol")?.ToLowerInvariant() ?? "";
        if (!Protocols.TryGetValue(protocol, out var kind) || !outbound.TryGetProperty("settings", out var settings) ||
            settings.ValueKind != JsonValueKind.Object || outbound.TryGetProperty("proxySettings", out _))
            throw new ConfigException("BadXrayLink");

        JsonElement endpoint = settings;
        if (kind == XrayProtocol.WireGuard)
        {
            if (Field(settings, "secretKey") is not { Length: > 0 } || !settings.TryGetProperty("peers", out var peers) ||
                peers.ValueKind != JsonValueKind.Array || peers.GetArrayLength() == 0 || Field(peers[0], "endpoint") is null)
                throw new ConfigException("BadXrayLink");
        }
        else
        {
            if (settings.TryGetProperty("vnext", out var values) || settings.TryGetProperty("servers", out values))
            {
                if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() != 1) throw new ConfigException("BadXrayLink");
                endpoint = values[0];
            }
            if (string.IsNullOrWhiteSpace(Field(endpoint, "address")) || !endpoint.TryGetProperty("port", out var port) ||
                port.ValueKind != JsonValueKind.Number || !port.TryGetUInt16(out var number) || number == 0)
                throw new ConfigException("BadXrayLink");
        }
        var proxy = new JsonObject { ["protocol"] = protocol, ["tag"] = "proxy" };
        foreach (string key in new[] { "settings", "streamSettings", "mux" })
        {
            if (!outbound.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) continue;
            if (value.ValueKind != JsonValueKind.Object) throw new ConfigException("BadXrayLink");
            Validate(value);
            proxy[key] = JsonSerializer.SerializeToNode(value, XrayJsonContext.Default.JsonElement);
        }
        string? tag = Field(outbound, "tag");
        string label = string.IsNullOrWhiteSpace(title) ? tag ?? protocol :
            string.IsNullOrEmpty(tag) || tag == "proxy" ? title : title + " · " + tag;
        var stream = outbound.TryGetProperty("streamSettings", out var transport) ? transport : default;
        return new XrayLinkConfig
        {
            Name = XrayLink.ReadName(label), Protocol = kind, Outbound = JsonSerializer.SerializeToElement(proxy, XrayJsonContext.Default.JsonObject),
            Network = Field(stream, "network") ?? "raw",
            Security = Field(stream, "security") switch
            {
                "tls" => XraySecurity.Tls, "reality" => XraySecurity.Reality, _ => XraySecurity.None
            }
        };
    }

    // Subscriptions are untrusted. Do not follow external files or caller-supplied route dependencies.
    internal static void Validate(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in value.EnumerateArray()) Validate(entry);
        }
        if (value.ValueKind != JsonValueKind.Object) return;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in value.EnumerateObject())
        {
            string key = property.Name.ToLowerInvariant();
            if (!names.Add(key) || key.EndsWith("file", StringComparison.Ordinal) ||
                key is "dialerproxy" or "proxysettings" or "interface" or "masquerade" or "masterkeylog" or "keylog" or "reverse")
                throw new ConfigException("BadXrayLink");
            Validate(property.Value);
        }
    }

    public static JsonObject Build(JsonElement outbound)
    {
        var normalized = FromElement(outbound, null);
        return JsonNode.Parse(normalized.Outbound!.Value.GetRawText())!.AsObject();
    }
}

[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(int[]))]
internal partial class XrayJsonContext : JsonSerializerContext;
