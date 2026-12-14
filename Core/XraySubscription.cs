namespace RouteDesk.Core;

public sealed record SubscriptionContent(IReadOnlyList<XrayLinkConfig> Servers, int Skipped, SubscriptionUsage? Usage = null);

/// <summary>Reads a v2ray-style subscription: share links one per line, usually wrapped in base64.</summary>
public static class XraySubscriptionParser
{
    public const int MaxServers = 500;
    public const int MaxBytes = 4 * 1024 * 1024;

    private static bool IsJson(string text) => text.StartsWith('{') || text.StartsWith('[') ||
        text.StartsWith("//", StringComparison.Ordinal) || text.StartsWith("/*", StringComparison.Ordinal);

    public static SubscriptionContent ParseImport(string body)
    {
        string text = body.Trim().TrimStart('\uFEFF').Trim();
        if (text.Length == 0) throw new ConfigException("BadXrayLink");
        if (!IsJson(text) && !text.Contains('\n') && !text.Contains('\r') && text.Contains("://", StringComparison.Ordinal))
            return new([XrayLink.Parse(text)], 0);
        return Parse(text);
    }

    public static SubscriptionContent Parse(string body)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(body) > MaxBytes) throw new ConfigException("BadSubscription");
        string text = body.Trim().TrimStart('\uFEFF').Trim();
        if (IsJson(text)) return XrayOutbound.Parse(text);
        if (!text.Contains("://", StringComparison.Ordinal))
            text = (XrayLink.DecodeBase64(text) ?? throw new ConfigException("BadSubscription")).TrimStart('\uFEFF').Trim();
        if (IsJson(text)) return XrayOutbound.Parse(text);

        var servers = new List<XrayLinkConfig>();
        int skipped = 0;
        foreach (var raw in text.AsSpan().EnumerateLines())
        {
            string line = raw.Trim().ToString();
            if (line.Length == 0) continue;
            if (servers.Count >= MaxServers || !XrayLink.LooksLikeLink(line))
            {
                skipped++;
                continue;
            }
            try { servers.Add(XrayLink.Parse(line)); }
            catch (ConfigException) { skipped++; }
        }
        if (servers.Count == 0) throw new ConfigException(skipped > 0 ? "NoSupportedSubscriptionServers" : "BadSubscription");
        return Finish(servers, skipped);
    }

    internal static SubscriptionContent Finish(List<XrayLinkConfig> servers, int skipped)
    {
        // Several providers give all outbounds the same tag. Keep them separately selectable.
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var server in servers)
        {
            string label = server.Name;
            for (int index = 2; !used.Add(server.Name); index++)
            {
                string suffix = " (" + index + ")";
                server.Name = label[..Math.Min(label.Length, 70 - suffix.Length)].TrimEnd() + suffix;
            }
        }
        return new(servers, skipped);
    }

    public static Uri ValidateUrl(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") ||
            uri.Host.Length == 0 || url.Length > 2048)
            throw new ConfigException("BadSubscriptionUrl");
        return uri;
    }

    public static async Task<SubscriptionContent> DownloadAsync(HttpClient client, string url, CancellationToken token = default)
    {
        Uri uri = ValidateUrl(url);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode) throw new ConfigException("SubscriptionFetchFailed");
            if (response.Content.Headers.ContentLength > MaxBytes)
                throw new ConfigException("BadSubscription");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var limited = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0)
            {
                if (limited.Length + read > MaxBytes) throw new ConfigException("BadSubscription");
                limited.Write(buffer, 0, read);
            }
            var content = Parse(System.Text.Encoding.UTF8.GetString(limited.GetBuffer(), 0, (int)limited.Length));
            return response.Headers.TryGetValues("Subscription-Userinfo", out var headers)
                ? content with { Usage = SubscriptionUsage.Parse(headers) } : content;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            throw new ConfigException("SubscriptionFetchFailed");
        }
    }
}
