using System.Globalization;
using System.Text.Json.Serialization;

namespace RouteDesk.Core;

/// <summary>Provider counters from Subscription-Userinfo, independent of local TUN statistics.</summary>
public sealed record SubscriptionUsage(long? Upload, long? Download, long? Total, DateTimeOffset? ExpiresUtc)
{
    [JsonIgnore]
    public long? Used => Upload is >= 0 && Download is >= 0 && Upload <= long.MaxValue - Download
        ? Upload + Download : null;

    [JsonIgnore]
    public long? Remaining => Total is > 0 && Used is long used ? Math.Max(0, Total.Value - used) : null;

    public static SubscriptionUsage? Parse(IEnumerable<string> headers)
    {
        long? upload = null, download = null, total = null;
        DateTimeOffset? expires = null;
        foreach (var header in headers)
        foreach (var field in header.Split([';', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            int separator = field.IndexOf('=');
            if (separator <= 0 || !long.TryParse(field.AsSpan(separator + 1).Trim(), NumberStyles.None,
                CultureInfo.InvariantCulture, out long value)) continue;
            switch (field[..separator].Trim().ToLowerInvariant())
            {
                case "upload": upload = value; break;
                case "download": download = value; break;
                case "total": total = value; break;
                case "expire" when value > 0 && value <= DateTimeOffset.MaxValue.ToUnixTimeSeconds():
                    expires = DateTimeOffset.FromUnixTimeSeconds(value);
                    break;
            }
        }
        return upload is null && download is null && total is null && expires is null
            ? null : new(upload, download, total, expires);
    }
}
