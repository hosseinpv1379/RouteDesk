using System.Security.Cryptography;

namespace RouteDesk.WireSock;

internal sealed record Release(string Hash, int? Bytes = null);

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
            if (result is 3010 or 1641) return result;
            if (result != 0) throw new WireSockException("RuntimeSetupFailed");
        }

        if (!desktopReady()) throw new WireSockException("RuntimeSetupFailed");
        return await installWireSock();
    }
}
