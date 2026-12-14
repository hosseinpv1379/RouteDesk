using System.Text.Json;
using System.Text.Json.Nodes;

namespace RouteDesk.Core;

public static partial class XrayLink
{
    private static XrayLinkConfig ParseVmessUri(string text)
    {
        var parts = SplitUri(text);
        string user = parts.UserInfo;
        if (!user.Contains(':') && !Guid.TryParse(user, out _)) user = DecodeBase64(user) ?? user;
        string[] fields = user.Split(':', 2);
        string method = fields.Length == 2 ? fields[0] : Get(parts.Query, "encryption") ?? "auto";
        if (!VmessSecurity.Contains(method)) throw new ConfigException("UnsupportedXraySecurity");
        if (!Guid.TryParseExact(fields[^1], "D", out var id)) throw new ConfigException("BadVlessId");
        var node = new XrayLinkConfig
        {
            Name = parts.Name, Protocol = XrayProtocol.Vmess, Address = parts.Host, Port = parts.Port,
            Id = id.ToString("D"), Method = method.ToLowerInvariant()
        };
        ApplyStream(node, parts.Query, XraySecurity.None);
        return node;
    }

    private static XrayLinkConfig ParseProxy(string link, string scheme)
    {
        var parts = SplitUri(link);
        string? Option(string name) => Get(parts.Query, name);
        string protocol = scheme switch
        {
            "hy2" or "hysteria2" => "hysteria",
            "socks5" => "socks",
            "wg" => "wireguard",
            "https" => "http",
            _ => scheme
        };
        var settings = new JsonObject { ["address"] = parts.Host, ["port"] = parts.Port };
        var stream = new JsonObject();
        if (scheme is "https" or "masque" or "hy2" or "hysteria2" || Option("security") == "tls")
        {
            stream["security"] = "tls";
            stream["tlsSettings"] = new JsonObject { ["serverName"] = NormalizeHost(Option("sni") ?? parts.Host) };
            if (Option("alpn") is { Length: > 0 } alpn)
                stream["tlsSettings"]!["alpn"] = JsonSerializer.SerializeToNode(ParseAlpn(alpn), XrayJsonContext.Default.StringArray);
        }
        if (protocol == "hysteria")
        {
            settings["version"] = 2;
            stream["network"] = "hysteria";
            stream["hysteriaSettings"] = new JsonObject { ["version"] = 2, ["auth"] = ValidSecret(parts.UserInfo) };
            if (Option("obfs") is { Length: > 0 } obfs)
            {
                if (obfs != "salamander") throw new ConfigException("UnsupportedXrayTransport");
                var mask = new JsonObject
                {
                    ["type"] = obfs,
                    ["settings"] = new JsonObject { ["password"] = ValidSecret(Option("obfs-password") ?? "") }
                };
                stream["finalmask"] = new JsonObject { ["udp"] = new JsonArray(mask) };
            }
        }
        else if (protocol == "wireguard")
        {
            string Key(string value)
            {
                if (!IsBase64UrlKey(value.Replace('+', '-').Replace('/', '_'))) throw new ConfigException("BadXrayLink");
                return value.Replace('-', '+').Replace('_', '/').TrimEnd('=') + "=";
            }
            string host = parts.Host.Contains(':') ? "[" + parts.Host + "]" : parts.Host;
            var peer = new JsonObject
            {
                ["publicKey"] = Key(Option("publickey") ?? Option("public-key") ?? ""),
                ["endpoint"] = $"{host}:{parts.Port}"
            };
            if (Option("presharedkey") is { Length: > 0 } psk) peer["preSharedKey"] = Key(psk);
            settings = new JsonObject
            {
                ["secretKey"] = Key(parts.UserInfo), ["peers"] = new JsonArray(peer), ["noKernelTun"] = true
            };
            if (Option("address") is { Length: > 0 } addresses)
                settings["address"] = JsonSerializer.SerializeToNode(addresses.Split(',', StringSplitOptions.TrimEntries), XrayJsonContext.Default.StringArray);
            if (int.TryParse(Option("mtu"), out int mtu)) settings["mtu"] = mtu;
            if (Option("reserved") is { Length: > 0 } reserved)
            {
                var bytes = reserved.Split(',');
                if (bytes.Length != 3 || bytes.Any(b => !byte.TryParse(b, out _))) throw new ConfigException("BadXrayLink");
                settings["reserved"] = JsonSerializer.SerializeToNode(bytes.Select(int.Parse).ToArray(), XrayJsonContext.Default.Int32Array);
            }
        }
        else
        {
            JsonObject credentials = settings;
            if (protocol == "masque")
            {
                stream["network"] = "masque";
                credentials = new JsonObject { ["host"] = Option("host") ?? parts.Host };
                if (Option("path") is { } path) credentials["path"] = path;
                stream["masqueSettings"] = credentials;
            }
            if (parts.UserInfo.Length != 0)
            {
                string user = ValidSecret(parts.UserInfo);
                if (protocol == "socks" && !user.Contains(':')) user = DecodeBase64(user) ?? user;
                string[] fields = user.Split(':', 2);
                credentials["user"] = fields[0];
                credentials["pass"] = fields.Length == 2 ? fields[1] : "";
            }
        }
        var outbound = new JsonObject { ["protocol"] = protocol, ["settings"] = settings, ["streamSettings"] = stream };
        return XrayOutbound.FromElement(JsonSerializer.SerializeToElement(outbound, XrayJsonContext.Default.JsonObject), parts.Name);
    }
}
