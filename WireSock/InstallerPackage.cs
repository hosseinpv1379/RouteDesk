using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Runtime.InteropServices;

namespace RouteDesk.WireSock;

internal sealed record Release(string Hash, int? Bytes = null);

internal sealed record PackageRelease(string Sha256, int Bytes);
internal sealed record ProductRelease(string Version, Dictionary<string, PackageRelease> Packages)
{
    public Release ForArchitecture(string architecture)
    {
        var package = Packages[architecture];
        return new(package.Sha256, package.Bytes);
    }
}

internal sealed record XrayRelease(string Version, string Sha256, int Bytes, Dictionary<string, string> Files);

/// <summary>The pinned Xray-core build bundled with the x64 installer, and the SHA-256 of each file RouteDesk runs.</summary>
public static class XrayPayload
{
    public static string Version => InstallerReleases.Pinned.Xray.Version;
    public static IReadOnlyDictionary<string, string> Files => InstallerReleases.Pinned.Xray.Files;
}

internal sealed record InstallerReleases(ProductRelease WireSock, ProductRelease DesktopRuntime, string MinimumDesktopRuntime,
    XrayRelease Xray)
{
    public static InstallerReleases Pinned { get; } = Load();

    public static string WindowsArchitecture => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => "x64",
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        _ => throw new WireSockException("UnsupportedWindows")
    };

    private static InstallerReleases Load()
    {
        using var manifest = typeof(InstallerReleases).Assembly.GetManifestResourceStream("InstallerReleases.json")!;
        return JsonSerializer.Deserialize(manifest, InstallerReleaseJsonContext.Default.InstallerReleases)!;
    }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(InstallerReleases))]
internal partial class InstallerReleaseJsonContext : JsonSerializerContext;

internal static class InstallerPackage
{
    public static async Task<string> Find(string directory, Release release, string missing = "LocalInstallerMissing")
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
        {
            if (!Path.GetExtension(file).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                (release.Bytes is int bytes && new FileInfo(file).Length != bytes))
                continue;

            if (await Matches(file, release)) return file;
        }

        throw new WireSockException(missing);
    }

    public static async Task<bool> Matches(string file, Release release)
    {
        await using var stream = File.OpenRead(file);
        return await Matches(stream, release);
    }

    public static async Task<bool> Matches(Stream stream, Release release)
    {
        if (stream.Length is 0 or > 160 * 1024 * 1024 ||
            (release.Bytes is int bytes && stream.Length != bytes)) return false;
        var digest = release.Hash.Length == 128
            ? await SHA512.HashDataAsync(stream)
            : await SHA256.HashDataAsync(stream);
        return CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(release.Hash));
    }

    public static async Task<int> InstallApproved(Func<Task<int>>? installDesktop, Func<bool> desktopReady,
        Func<Task<int>> installWireSock)
    {
        if (installDesktop is not null)
        {
            int result = await installDesktop();
            if (result is 3010 or 1641 or 1602) return result;
            if (result != 0) throw new WireSockException("RuntimeSetupFailed");
        }

        if (!desktopReady()) throw new WireSockException("RuntimeSetupFailed");
        return await installWireSock();
    }
}
