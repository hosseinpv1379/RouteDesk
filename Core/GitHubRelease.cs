using System.Text.Json;

namespace RouteDesk.Core;

public sealed record UpdatePackage(Version Version, Uri Download, long Size, string? Sha256)
{
    public Uri Checksums => new(Download, "SHA256SUMS.txt");
}

public static class GitHubRelease
{
    private const string Repository = "hosseinpv1379/RouteDesk";
    public const string ReleasesPage = "https://github.com/" + Repository + "/releases";
    public const string LatestApi = "https://api.github.com/repos/" + Repository + "/releases/latest";
    public static string InstallerAsset(string architecture) => $"RouteDesk-{architecture}.exe";
    private const long MaxPackageSize = 512 * 1024 * 1024;

    public static UpdatePackage? FindUpdate(JsonElement release, Version current, string assetName)
    {
        string? tag = release.GetProperty("tag_name").GetString();
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
            tag is null || !tag.StartsWith('v') || !Version.TryParse(tag[1..], out var version) ||
            version.Build < 0 || version.Revision >= 0 || tag != $"v{version}")
            throw new InvalidDataException("Invalid RouteDesk release.");

        if (version <= new Version(current.Major, current.Minor, Math.Max(current.Build, 0))) return null;

        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != assetName) continue;
            var expected = new Uri($"{ReleasesPage}/download/{tag}/{assetName}");
            long size = asset.GetProperty("size").GetInt64();
            if (asset.GetProperty("browser_download_url").GetString() != expected.AbsoluteUri ||
                asset.GetProperty("state").GetString() != "uploaded" || size is <= 0 or > MaxPackageSize)
                throw new InvalidDataException("Invalid RouteDesk asset.");

            var digest = asset.TryGetProperty("digest", out var property) ? property.GetString() : null;
            if (digest is not null && (!digest.StartsWith("sha256:", StringComparison.Ordinal) || !IsSha256(digest[7..])))
                throw new InvalidDataException("Invalid RouteDesk asset digest.");
            return new UpdatePackage(version, expected, size, digest?[7..]);
        }

        throw new InvalidDataException("RouteDesk asset not found.");
    }

    public static string ReadChecksum(string manifest, string assetName)
    {
        using var reader = new StringReader(manifest);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 66 && IsSha256(line[..64]) &&
                line[64] == ' ' && line[65] is ' ' or '*' && line[66..] == assetName)
                return line[..64];
        }
        throw new InvalidDataException("RouteDesk asset digest not found.");
    }

    private static bool IsSha256(string hash) => hash.Length == 64 && hash.All(char.IsAsciiHexDigit);
}
