using System.Globalization;
using System.Net;

namespace RouteDesk.Core;

public enum XraySecurity { Tls, Reality }

/// <summary>
/// Parsed connection data. Callers must store this only inside the existing DPAPI protected profile field.
/// The class deliberately does not render its fields in ToString().
/// </summary>
public sealed class XrayLinkConfig
{
    public string Name { get; set; } = "Xray";
    public string Address { get; set; } = "";
    public int Port { get; set; }
    public string Id { get; set; } = "";
    public XraySecurity Security { get; set; }
    public string? ServerName { get; set; }
    public string? Fingerprint { get; set; }
    public string[]? Alpn { get; set; }
    public string? PublicKey { get; set; }
    public string? ShortId { get; set; }
    public string? SpiderX { get; set; }
    public string? Flow { get; set; }
}

public static class XrayLink
{
    private static readonly HashSet<string> AllowedParameters = new(StringComparer.OrdinalIgnoreCase)
    {
        "encryption", "security", "type", "headerType", "sni", "fp", "alpn", "pbk", "sid", "spx", "flow"
    };

    private static readonly HashSet<string> Fingerprints = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "firefox", "safari", "edge", "random", "randomized"
    };

    public static XrayLinkConfig Parse(string link)
    {
        if (string.IsNullOrWhiteSpace(link) || link.Length > 8192 || !Uri.TryCreate(link.Trim(), UriKind.Absolute, out var uri) ||
            !uri.Scheme.Equals("vless", StringComparison.OrdinalIgnoreCase))
            throw new ConfigException("BadVlessLink");

        string host;
        string userInfo;
        string query;
        string fragment;
        string absolutePath;
        int port;
        try
        {
            host = uri.IdnHost;
            userInfo = uri.UserInfo;
            query = uri.Query;
            fragment = uri.Fragment;
            absolutePath = uri.AbsolutePath;
            port = uri.Port;
        }
        catch (UriFormatException)
        {
            throw new ConfigException("BadVlessAddress");
        }

        if (port is < 1 or > 65535 || host.Length == 0 || absolutePath is not ("" or "/"))
            throw new ConfigException("BadVlessAddress");

        string id = Uri.UnescapeDataString(userInfo);
        if (id.Contains(':') || !Guid.TryParseExact(id, "D", out var parsedId))
            throw new ConfigException("BadVlessId");

        string address = NormalizeHost(host);
        var parameters = ParseQuery(query);
        string encryption = Get(parameters, "encryption") ?? "";
        if (!encryption.Equals("none", StringComparison.OrdinalIgnoreCase))
            throw new ConfigException("BadVlessEncryption");

        string transport = Get(parameters, "type") ?? "tcp";
        if (!transport.Equals("tcp", StringComparison.OrdinalIgnoreCase) &&
            !transport.Equals("raw", StringComparison.OrdinalIgnoreCase))
            throw new ConfigException("UnsupportedXrayTransport");

        foreach (string key in parameters.Keys)
            if (!AllowedParameters.Contains(key))
                throw new ConfigException("UnknownVlessParameter");

        string? headerType = Get(parameters, "headerType");
        if (headerType is not null && !headerType.Equals("none", StringComparison.OrdinalIgnoreCase))
            throw new ConfigException("UnsupportedXrayTransport");

        XraySecurity security = (Get(parameters, "security") ?? "").ToLowerInvariant() switch
        {
            "tls" => XraySecurity.Tls,
            "reality" => XraySecurity.Reality,
            _ => throw new ConfigException("UnsupportedXraySecurity")
        };

        string? serverName = Get(parameters, "sni");
        if (!string.IsNullOrWhiteSpace(serverName)) serverName = NormalizeHost(serverName);
        string? fingerprint = Get(parameters, "fp");
        if (fingerprint is not null && !Fingerprints.Contains(fingerprint))
            throw new ConfigException("BadVlessFingerprint");

        string[]? alpn = Get(parameters, "alpn") is { } alpnValue
            ? ParseAlpn(alpnValue)
            : null;

        string? publicKey = Get(parameters, "pbk");
        string? shortId = Get(parameters, "sid");
        string? spiderX = Get(parameters, "spx");
        string? flow = Get(parameters, "flow");
        if (flow is not null && !flow.Equals("xtls-rprx-vision", StringComparison.OrdinalIgnoreCase))
            throw new ConfigException("BadVlessFlow");

        if (security == XraySecurity.Reality)
        {
            if (string.IsNullOrWhiteSpace(serverName) || !IsBase64UrlKey(publicKey))
                throw new ConfigException("BadRealityParameters");
            if (shortId is not null && (shortId.Length > 16 || shortId.Length % 2 != 0 || shortId.Any(c => !Uri.IsHexDigit(c))))
                throw new ConfigException("BadRealityParameters");
            if (spiderX is not null && (spiderX.Length > 256 || !spiderX.StartsWith('/') || spiderX.Any(char.IsControl)))
                throw new ConfigException("BadRealityParameters");
        }
        else if (publicKey is not null || shortId is not null || spiderX is not null)
            throw new ConfigException("BadVlessSecurity");

        string name = fragment.Length > 1 ? Uri.UnescapeDataString(fragment[1..]) : "Xray";
        if (string.IsNullOrWhiteSpace(name)) name = "Xray";
        if (name.Length > 70 || name.Any(char.IsControl)) throw new ConfigException("BadName");

        return new XrayLinkConfig
        {
            Name = name,
            Address = address,
            Port = port,
            Id = parsedId.ToString("D").ToLowerInvariant(),
            Security = security,
            ServerName = serverName,
            Fingerprint = fingerprint?.ToLowerInvariant(),
            Alpn = alpn,
            PublicKey = publicKey,
            ShortId = shortId?.ToLowerInvariant(),
            SpiderX = spiderX,
            Flow = flow?.ToLowerInvariant()
        };
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (query.Length < 2) return values;
        foreach (string part in query[1..].Split('&', StringSplitOptions.None))
        {
            if (part.Length == 0) throw new ConfigException("BadVlessLink");
            int separator = part.IndexOf('=');
            if (separator <= 0) throw new ConfigException("BadVlessLink");
            string key = Uri.UnescapeDataString(part[..separator]);
            string value = Uri.UnescapeDataString(part[(separator + 1)..]);
            if (key.Length == 0 || value.Any(char.IsControl) || !values.TryAdd(key, value))
                throw new ConfigException("BadVlessLink");
        }
        return values;
    }

    private static string? Get(IReadOnlyDictionary<string, string> values, string name) =>
        values.TryGetValue(name, out string? value) ? value : null;

    private static string NormalizeHost(string value)
    {
        if (value.Length > 2 && value[0] == '[' && value[^1] == ']') value = value[1..^1];
        if (IPAddress.TryParse(value, out var address)) return address.ToString();
        try
        {
            string ascii = new IdnMapping().GetAscii(value.TrimEnd('.')).ToLowerInvariant();
            if (ascii.Length is < 1 or > 253 || ascii.Split('.').Any(label => label.Length is < 1 or > 63 ||
                label[0] == '-' || label[^1] == '-' || label.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')))
                throw new ConfigException("BadVlessAddress");
            return ascii;
        }
        catch (ArgumentException) { throw new ConfigException("BadVlessAddress"); }
    }

    private static string[] ParseAlpn(string value)
    {
        string[] parts = value.Split(',', StringSplitOptions.None);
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
