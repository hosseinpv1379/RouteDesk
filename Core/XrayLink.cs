using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace RouteDesk.Core;

public enum XrayProtocol { Vless, Vmess, Trojan, Shadowsocks, Http, Socks, WireGuard, Hysteria, Masque }

// Tls and Reality keep their stored values from profiles saved before None was added.
public enum XraySecurity { Tls, Reality, None }

/// <summary>
/// Parsed connection data. Callers must store this only inside the existing DPAPI protected profile field.
/// The class deliberately does not render its fields in ToString().
/// </summary>
public sealed class XrayLinkConfig
{
    public JsonElement? Outbound { get; set; }
    public string Name { get; set; } = "Xray";
    public XrayProtocol Protocol { get; set; }
    public string Address { get; set; } = "";
    public int Port { get; set; }
    /// <summary>VLESS or VMess user UUID.</summary>
    public string Id { get; set; } = "";
    /// <summary>Trojan or Shadowsocks password.</summary>
    public string? Password { get; set; }
    /// <summary>Shadowsocks cipher, or the VMess security setting.</summary>
    public string? Method { get; set; }
    public XraySecurity Security { get; set; }
    public string? ServerName { get; set; }
    public string? Fingerprint { get; set; }
    public string[]? Alpn { get; set; }
    public string? PublicKey { get; set; }
    public string? ShortId { get; set; }
    public string? SpiderX { get; set; }
    public string? Encryption { get; set; }
    public bool HttpHeader { get; set; }
    public JsonElement? XhttpExtra { get; set; }
    public string? Flow { get; set; }
    /// <summary>Xray transport: raw, ws, grpc, httpupgrade or xhttp.</summary>
    public string Network { get; set; } = "raw";
    public string? Path { get; set; }
    public string? Host { get; set; }
    public string? ServiceName { get; set; }
    public string? Mode { get; set; }
}

public static partial class XrayLink
{
    public static readonly string[] Schemes = ["vless", "vmess", "trojan", "ss", "shadowsocks", "socks", "socks5",
        "http", "https", "hysteria2", "hy2", "masque", "wireguard", "wg"];

    private static readonly HashSet<string> Fingerprints = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "firefox", "safari", "edge", "ios", "android", "qq", "360", "random", "randomized"
    };

    private static readonly HashSet<string> ShadowsocksMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "aes-128-gcm", "aes-256-gcm", "chacha20-poly1305", "chacha20-ietf-poly1305", "xchacha20-poly1305",
        "xchacha20-ietf-poly1305", "2022-blake3-aes-128-gcm", "2022-blake3-aes-256-gcm", "2022-blake3-chacha20-poly1305"
    };

    private static readonly HashSet<string> VmessSecurity = new(StringComparer.OrdinalIgnoreCase)
    {
        "auto", "aes-128-gcm", "chacha20-poly1305", "none", "zero"
    };

    public static bool LooksLikeLink(string line)
    {
        int separator = line.IndexOf("://", StringComparison.Ordinal);
        return separator > 0 && Schemes.Contains(line[..separator], StringComparer.OrdinalIgnoreCase);
    }

    public static XrayLinkConfig Parse(string link)
    {
        if (string.IsNullOrWhiteSpace(link) || link.Length > 8192) throw new ConfigException("BadXrayLink");
        string text = link.Trim();
        int separator = text.IndexOf("://", StringComparison.Ordinal);
        string scheme = separator > 0 ? text[..separator].ToLowerInvariant() : "";
        return scheme switch
        {
            "vless" => ParseVless(text),
            "trojan" => ParseTrojan(text),
            "vmess" when text.Split('#')[0].Contains('@') => ParseVmessUri(text),
            "vmess" => ParseVmess(text[(separator + 3)..]),
            "http" or "https" or "socks" or "socks5" or "hysteria2" or "hy2" or "masque" or "wireguard" or "wg"
                => ParseProxy(text, scheme),
            "ss" or "shadowsocks" => ParseShadowsocks(text[(separator + 3)..]),
            _ => throw new ConfigException("UnsupportedXrayProtocol")
        };
    }

    private sealed record UriParts(string Host, int Port, string UserInfo, Dictionary<string, string> Query, string Name);

    private static UriParts SplitUri(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri)) throw new ConfigException("BadXrayLink");
        try
        {
            if (uri.Port is < 1 or > 65535 || uri.IdnHost.Length == 0 || uri.AbsolutePath is not ("" or "/"))
                throw new ConfigException("BadVlessAddress");
            return new(NormalizeHost(uri.IdnHost), uri.Port, Uri.UnescapeDataString(uri.UserInfo), ParseQuery(uri.Query),
                ReadName(uri.Fragment.Length > 1 ? Uri.UnescapeDataString(uri.Fragment[1..]) : null));
        }
        catch (UriFormatException) { throw new ConfigException("BadVlessAddress"); }
        catch (InvalidOperationException) { throw new ConfigException("BadVlessAddress"); }
    }

    private static XrayLinkConfig ParseVless(string link)
    {
        var parts = SplitUri(link);
        if (parts.UserInfo.Contains(':') || !Guid.TryParseExact(parts.UserInfo, "D", out var id))
            throw new ConfigException("BadVlessId");
        string encryption = Get(parts.Query, "encryption") ?? "none";
        if (encryption.Equals("none", StringComparison.OrdinalIgnoreCase) || encryption.Length == 0) encryption = "none";
        else if (!encryption.StartsWith("mlkem768x25519plus.", StringComparison.Ordinal))
            throw new ConfigException("BadVlessEncryption");
        var config = new XrayLinkConfig
        {
            Protocol = XrayProtocol.Vless, Encryption = encryption, Name = parts.Name, Address = parts.Host, Port = parts.Port,
            Id = id.ToString("D").ToLowerInvariant()
        };
        ApplyStream(config, parts.Query, XraySecurity.None);
        return config;
    }

    private static XrayLinkConfig ParseTrojan(string link)
    {
        var parts = SplitUri(link);
        var config = new XrayLinkConfig
        {
            Protocol = XrayProtocol.Trojan, Name = parts.Name, Address = parts.Host, Port = parts.Port,
            Password = ValidSecret(parts.UserInfo)
        };
        ApplyStream(config, parts.Query, XraySecurity.Tls);
        return config;
    }

    private static XrayLinkConfig ParseVmess(string body)
    {
        string json = DecodeBase64(body.Split('#')[0]) ?? throw new ConfigException("BadXrayLink");
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(json);
            root = document.RootElement.Clone();
        }
        catch (JsonException) { throw new ConfigException("BadXrayLink"); }
        if (root.ValueKind != JsonValueKind.Object) throw new ConfigException("BadXrayLink");

        string? Field(string name) => root.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null
            }
            : null;

        if (!int.TryParse(Field("port"), NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535)
            throw new ConfigException("BadVlessAddress");
        if (!Guid.TryParseExact(Field("id") ?? "", "D", out var id)) throw new ConfigException("BadVlessId");
        string method = string.IsNullOrWhiteSpace(Field("scy")) ? "auto" : Field("scy")!.Trim();
        if (!VmessSecurity.Contains(method)) throw new ConfigException("UnsupportedXraySecurity");

        string network = (Field("net") ?? "tcp").Trim();
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["type"] = network };
        void Copy(string from, string to)
        {
            if (Field(from) is { Length: > 0 } value) query[to] = value.Trim();
        }
        if (network == "grpc" && Field("type") is "multi" or "gun") Copy("type", "mode");
        else Copy("type", "headerType");
        Copy("host", network == "grpc" ? "authority" : "host");
        Copy("path", network.Equals("grpc", StringComparison.OrdinalIgnoreCase) ? "serviceName" : "path");
        Copy("tls", "security");
        Copy("sni", "sni");
        Copy("alpn", "alpn");
        Copy("fp", "fp");
        Copy("pbk", "pbk");
        Copy("sid", "sid");
        Copy("mode", "mode");

        var config = new XrayLinkConfig
        {
            Protocol = XrayProtocol.Vmess, Name = ReadName(Field("ps")), Address = NormalizeHost(Field("add") ?? ""),
            Port = port, Id = id.ToString("D").ToLowerInvariant(), Method = method.ToLowerInvariant()
        };
        ApplyStream(config, query, XraySecurity.None);
        return config;
    }

    private static XrayLinkConfig ParseShadowsocks(string body)
    {
        string name = "Xray";
        int hash = body.IndexOf('#');
        if (hash >= 0)
        {
            name = ReadName(Uri.UnescapeDataString(body[(hash + 1)..]));
            body = body[..hash];
        }

        // SIP002 is userinfo@host:port[/?plugin=…]; the legacy form base64-encodes method:password@host:port.
        if (!body.Contains('@')) body = DecodeBase64(body.TrimEnd('/')) ?? throw new ConfigException("BadXrayLink");
        int at = body.LastIndexOf('@');
        if (at <= 0) throw new ConfigException("BadXrayLink");
        string userInfo = body[..at];
        string server = body[(at + 1)..];

        int queryStart = server.IndexOf('?');
        if (queryStart >= 0)
        {
            var query = ParseQuery(server[queryStart..]);
            if (Get(query, "plugin") is { Length: > 0 }) throw new ConfigException("UnsupportedShadowsocksPlugin");
            server = server[..queryStart];
        }
        server = server.TrimEnd('/');

        string credentials = Uri.UnescapeDataString(userInfo);
        if (!credentials.Contains(':')) credentials = DecodeBase64(credentials) ?? throw new ConfigException("BadXrayLink");
        int colon = credentials.IndexOf(':');
        if (colon <= 0) throw new ConfigException("BadXrayLink");
        string method = credentials[..colon].Trim().ToLowerInvariant();
        if (!ShadowsocksMethods.Contains(method)) throw new ConfigException("UnsupportedShadowsocksMethod");

        // "http://" only lends Uri its host:port parsing; a missing port would otherwise read as 80.
        if (!Uri.TryCreate("http://" + server, UriKind.Absolute, out var endpoint) ||
            (endpoint.IsDefaultPort && !server.EndsWith(":80", StringComparison.Ordinal)) ||
            endpoint.Port is < 1 or > 65535 || endpoint.AbsolutePath != "/")
            throw new ConfigException("BadVlessAddress");

        return new XrayLinkConfig
        {
            Protocol = XrayProtocol.Shadowsocks, Name = name, Address = NormalizeHost(endpoint.IdnHost), Port = endpoint.Port,
            Method = method, Password = ValidSecret(credentials[(colon + 1)..]), Security = XraySecurity.None, Network = "raw"
        };
    }

    /// <summary>Reads the transport and TLS settings shared by VLESS, VMess and Trojan links.</summary>
    private static void ApplyStream(XrayLinkConfig config, IReadOnlyDictionary<string, string> query, XraySecurity defaultSecurity)
    {
        config.Network = (Get(query, "type") ?? "tcp").ToLowerInvariant() switch
        {
            "tcp" or "raw" or "" => "raw",
            "kcp" or "mkcp" when string.IsNullOrEmpty(Get(query, "seed")) => "kcp",
            "ws" or "websocket" => "ws",
            "grpc" or "gun" => "grpc",
            "httpupgrade" => "httpupgrade",
            "xhttp" or "splithttp" => "xhttp",
            _ => throw new ConfigException("UnsupportedXrayTransport")
        };

        string? headerType = Get(query, "headerType");
        if (headerType is { Length: > 0 } && !headerType.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            if (config.Network != "raw" || !headerType.Equals("http", StringComparison.OrdinalIgnoreCase))
                throw new ConfigException("UnsupportedXrayTransport");
            config.HttpHeader = true;
        }

        if (config.Network == "xhttp" && Get(query, "extra") is { Length: > 0 } extra)
        {
            try
            {
                using var doc = JsonDocument.Parse(extra, new JsonDocumentOptions { MaxDepth = 24 });
                if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new ConfigException("BadXrayLink");
                XrayOutbound.Validate(doc.RootElement);
                config.XhttpExtra = doc.RootElement.Clone();
            }
            catch (JsonException) { throw new ConfigException("BadXrayLink"); }
        }

        if (config.HttpHeader || config.Network is "ws" or "httpupgrade" or "xhttp")
        {
            string path = Get(query, "path") is { Length: > 0 } value ? value : "/";
            if (path.Length > 1024 || !path.StartsWith('/') || path.Any(char.IsControl)) throw new ConfigException("UnsupportedXrayTransport");
            config.Path = path;
            if (Get(query, "host") is { Length: > 0 } host) config.Host = NormalizeHost(host.Split(',')[0].Trim());
        }
        if (config.Network == "grpc")
        {
            string service = Get(query, "serviceName") ?? Get(query, "path") ?? "";
            if (service.Length > 256 || service.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
                throw new ConfigException("UnsupportedXrayTransport");
            config.ServiceName = service.TrimStart('/');
            if (Get(query, "authority") is { Length: > 0 } authority) config.Host = NormalizeHost(authority);
        }
        string? mode = Get(query, "mode");
        if (mode is { Length: > 0 })
        {
            mode = mode.ToLowerInvariant();
            bool valid = config.Network switch
            {
                "grpc" => mode is "gun" or "multi",
                "xhttp" => mode is "auto" or "packet-up" or "stream-up" or "stream-one",
                _ => true
            };
            if (!valid) throw new ConfigException("UnsupportedXrayTransport");
            if (config.Network is "grpc" or "xhttp") config.Mode = mode;
        }

        string security = (Get(query, "security") ?? "").ToLowerInvariant();
        config.Security = security switch
        {
            "tls" => XraySecurity.Tls,
            "reality" => XraySecurity.Reality,
            "none" => XraySecurity.None,
            "" => defaultSecurity,
            _ => throw new ConfigException("UnsupportedXraySecurity")
        };

        string? serverName = Get(query, "sni") ?? Get(query, "serverName") ?? Get(query, "peer");
        if (!string.IsNullOrWhiteSpace(serverName)) config.ServerName = NormalizeHost(serverName);
        string? fingerprint = Get(query, "fp");
        if (fingerprint is { Length: > 0 })
        {
            if (!Fingerprints.Contains(fingerprint)) throw new ConfigException("BadVlessFingerprint");
            config.Fingerprint = fingerprint.ToLowerInvariant();
        }
        if (Get(query, "alpn") is { Length: > 0 } alpn) config.Alpn = ParseAlpn(alpn);

        string? publicKey = Get(query, "pbk") ?? Get(query, "publicKey");
        string? shortId = Get(query, "sid") ?? Get(query, "shortId");
        string? spiderX = Get(query, "spx");
        if (config.Security == XraySecurity.Reality)
        {
            if (config.Network is not ("raw" or "grpc" or "xhttp")) throw new ConfigException("UnsupportedXrayTransport");
            if (string.IsNullOrWhiteSpace(config.ServerName) || !IsBase64UrlKey(publicKey))
                throw new ConfigException("BadRealityParameters");
            if (shortId is { Length: > 0 } && (shortId.Length > 16 || shortId.Length % 2 != 0 || shortId.Any(c => !Uri.IsHexDigit(c))))
                throw new ConfigException("BadRealityParameters");
            if (spiderX is { Length: > 0 } && (spiderX.Length > 256 || !spiderX.StartsWith('/') || spiderX.Any(char.IsControl)))
                throw new ConfigException("BadRealityParameters");
            config.PublicKey = publicKey;
            config.ShortId = string.IsNullOrEmpty(shortId) ? null : shortId.ToLowerInvariant();
            config.SpiderX = string.IsNullOrEmpty(spiderX) ? null : spiderX;
        }
        else if (!string.IsNullOrEmpty(publicKey))
            throw new ConfigException("BadVlessSecurity");

        string? flow = Get(query, "flow");
        if (flow is { Length: > 0 })
        {
            if (config.Protocol != XrayProtocol.Vless || flow.ToLowerInvariant() is not ("xtls-rprx-vision" or "xtls-rprx-vision-udp443") ||
                config.Network != "raw" || config.Security == XraySecurity.None)
                throw new ConfigException("BadVlessFlow");
            config.Flow = flow.ToLowerInvariant();
        }
    }

    private static string ValidSecret(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 256 || value.Any(char.IsControl)) throw new ConfigException("BadXrayPassword");
        return value;
    }

    internal static string ReadName(string? value)
    {
        string name = string.IsNullOrWhiteSpace(value) ? "Xray" : new string(value.Trim().Where(c => !char.IsControl(c)).ToArray());
        if (name.Length == 0) return "Xray";
        // Subscription names are often long; keep the start instead of rejecting the whole server.
        return name.Length > 70 ? name[..70].TrimEnd() : name;
    }

    /// <summary>Decodes standard or URL-safe base64 with or without padding; null when the text is not base64.</summary>
    public static string? DecodeBase64(string value)
    {
        string text = new(value.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (text.Length == 0) return null;
        text = text.Replace('-', '+').Replace('_', '/');
        text = text.TrimEnd('=');
        text += (text.Length % 4) switch { 2 => "==", 3 => "=", 0 => "", _ => "!" };
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(Convert.FromBase64String(text)); }
        catch (Exception e) when (e is FormatException or DecoderFallbackException) { return null; }
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (query.Length < 2) return values;
        foreach (string part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int separator = part.IndexOf('=');
            string key = Uri.UnescapeDataString(separator < 0 ? part : part[..separator]);
            string value = separator < 0 ? "" : Uri.UnescapeDataString(part[(separator + 1)..]);
            if (key.Length == 0 || value.Any(char.IsControl)) throw new ConfigException("BadXrayLink");
            // Unknown parameters are ignored so links from subscriptions with extra client hints still import.
            values.TryAdd(key, value);
        }
        return values;
    }

    private static string? Get(IReadOnlyDictionary<string, string> values, string name) =>
        values.TryGetValue(name, out string? value) ? value : null;

    private static string NormalizeHost(string value)
    {
        value = value.Trim();
        if (value.Length > 2 && value[0] == '[' && value[^1] == ']') value = value[1..^1];
        if (IPAddress.TryParse(value, out var address)) return address.ToString();
        try
        {
            string ascii = new IdnMapping().GetAscii(value.TrimEnd('.')).ToLowerInvariant();
            if (ascii.Length is < 1 or > 253 || ascii.Split('.').Any(label => label.Length is < 1 or > 63 ||
                label[0] == '-' || label[^1] == '-' || label.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))))
                throw new ConfigException("BadVlessAddress");
            return ascii;
        }
        catch (ArgumentException) { throw new ConfigException("BadVlessAddress"); }
    }

    private static string[] ParseAlpn(string value)
    {
        string[] parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is 0 or > 4 || parts.Any(part => part is not ("h2" or "http/1.1" or "h3")) ||
            parts.Distinct(StringComparer.Ordinal).Count() != parts.Length)
            throw new ConfigException("BadVlessAlpn");
        return parts;
    }

    private static bool IsBase64UrlKey(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 64 || value.Any(c =>
            !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '='))) return false;
        string unpadded = value.TrimEnd('=');
        int padding = value.Length - unpadded.Length;
        if (unpadded.Length != 43 || padding > 1) return false;
        string base64 = unpadded.Replace('-', '+').Replace('_', '/') + "=";
        try { return Convert.FromBase64String(base64).Length == 32; }
        catch (FormatException) { return false; }
    }
}
