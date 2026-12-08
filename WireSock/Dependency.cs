using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RouteDesk.WireSock;

public record Installation(string CliPath, Version Version);
public record InstallPackageInfo(string Product, string Publisher, long Bytes);

[SupportedOSPlatform("windows")]
public sealed partial class Dependency(string dataDirectory, IProcessRunner runner)
{
    public const string OfficialSite = "https://wiresock.net/wiresock-secure-connect/download";
    public const string License = "https://wiresock.net/license/wiresock_eula";
    public const string RuntimeVersion = "10.0.15";
    public static readonly Version MinimumVersion = new(3, 8, 2, 1);
    internal static Release CurrentRelease() => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => new("BB46770C2BE2AF619AA08BC0F53F430088317AF0E966192B653F91E1E8483504", 17_182_072),
        Architecture.X86 => new("24A985C865F763C330022AFCDEC0D1EC545909E33934F5FF332E9A15770AE17A", 16_394_976),
        Architecture.Arm64 => new("0E6E2D4C2342D36F1102650720A223F80C46C154F5FD1B93814F05A18D9BC08F", 16_333_656),
        _ => throw new WireSockException("UnsupportedWindows")
    };

    private static Release DesktopRelease() => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => new("f838960962172f1a769c49fa600e6f60f56f8d08a28e3cb878890ffc2e3a7a2e1b65697588e23efa767b8b8e8523ec01f55e875120507dde16d9a0869102dab3"),
        Architecture.X86 => new("9a6d83c00aa9e292085ca234c0074cff67070ae48832f64e9184b2f062b0af05052626bee633bd87e5df0837958435a5098d84e2e969a18cb43f3f65f73e0f74"),
        Architecture.Arm64 => new("b779fe1854152758e3dcce804df4be6ccea9c13507c764a42583db6817b0d34d05458dd9530a5b377de352e636b77485279391cfc8f9f7d95611e1c1ff659796"),
        _ => throw new WireSockException("UnsupportedWindows")
    };

    public Installation? Detect()
    {
        return CandidateDirectories().Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(dir => new[] { dir, Path.Combine(dir, "command-line"), Path.Combine(dir, "bin") })
            .Select(dir => Path.Combine(dir, "wiresock-connect-cli.exe")).Where(File.Exists)
            .Select(path => new Installation(path, ReadVersion(path)))
            .OrderByDescending(entry => entry.Version).FirstOrDefault();
    }

    private static Version ReadVersion(string path)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        foreach (var raw in new[] { info.ProductVersion, info.FileVersion })
        {
            if (Version.TryParse(VersionExpression().Match(raw ?? "").Value, out var version))
                return version;
        }
        return new Version(0, 0);
    }

    private static IEnumerable<string> CandidateDirectories()
    {
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                     Environment.GetEnvironmentVariable("ProgramW6432") })
        {
            if (string.IsNullOrEmpty(root)) continue;
            foreach (var directory in Directory.EnumerateDirectories(root, "*WireSock*"))
                yield return directory;
        }

        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (key is null) continue;
            foreach (var name in key.GetSubKeyNames())
            {
                using var item = key.OpenSubKey(name);
                if (item?.GetValue("DisplayName") is not string display ||
                    !display.Contains("WireSock Secure Connect", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (item.GetValue("InstallLocation") is string location && Path.IsPathFullyQualified(location))
                    yield return location.TrimEnd(Path.DirectorySeparatorChar);
                if (item.GetValue("DisplayIcon") is string icon)
                {
                    var path = IconExpression().Match(icon).Groups[1].Value;
                    if (Path.IsPathFullyQualified(path) && Path.GetDirectoryName(path) is { } dir)
                        yield return dir;
                }
            }
        }
    }

    public async Task<int?> Install(string? localFile, Func<IReadOnlyList<InstallPackageInfo>, bool> approve)
    {
        var release = CurrentRelease();
        string source = localFile ?? await InstallerPackage.Find(AppContext.BaseDirectory, release);
        if (!await InstallerPackage.Matches(source, release)) throw new WireSockException("HashMismatch");

        string? desktopSource = null;
        var desktop = DesktopRelease();
        if (!HasDesktopRuntime())
        {
            string directory = localFile is null ? AppContext.BaseDirectory : Path.GetDirectoryName(Path.GetFullPath(source))!;
            try { desktopSource = await InstallerPackage.Find(directory, desktop, "DesktopRuntimeMissing"); }
            catch (WireSockException e) when (e.Message == "DesktopRuntimeMissing" &&
                !directory.TrimEnd(Path.DirectorySeparatorChar).Equals(
                    AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            {
                desktopSource = await InstallerPackage.Find(AppContext.BaseDirectory, desktop, "DesktopRuntimeMissing");
            }
        }

        string folder = Path.Combine(dataDirectory, $"Setup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            string wireSockFile = Path.Combine(folder, "WireSockSetup.exe");
            var wireSockInfo = await Stage(source, wireSockFile, release, $"WireSock Secure Connect {MinimumVersion}");
            var packages = new List<InstallPackageInfo>();
            string desktopFile = Path.Combine(folder, "WindowsDesktopRuntime.exe");
            if (desktopSource is not null)
                packages.Add(await Stage(desktopSource, desktopFile, desktop, $".NET Desktop Runtime {RuntimeVersion}"));
            packages.Add(wireSockInfo);

            if (!approve(packages)) return null;
            return await InstallerPackage.InstallApproved(
                desktopSource is null ? null : () => RunInstaller(desktopFile, "/install", "/quiet", "/norestart"),
                HasDesktopRuntime, () => RunInstaller(wireSockFile, "/quiet"));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private async Task<InstallPackageInfo> Stage(string source, string destination, Release release, string product)
    {
        File.Copy(source, destination);
        if (!await InstallerPackage.Matches(destination, release)) throw new WireSockException("HashMismatch");

        string powershell = Path.Combine(Environment.SystemDirectory,
            "WindowsPowerShell", "v1.0", "powershell.exe");
        const string script = "$s=Get-AuthenticodeSignature -LiteralPath $env:ROUTEDESK_SIGNED_INSTALLER; " +
            "if ($s.Status -ne 'Valid' -or -not $s.SignerCertificate) { exit 1 }; $s.SignerCertificate.Subject";
        var signature = await runner.Run(powershell,
            ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", script], TimeSpan.FromSeconds(45), destination);
        if (signature.ExitCode != 0 || string.IsNullOrWhiteSpace(signature.Output))
            throw new WireSockException("BadSignature");

        return new InstallPackageInfo(product, signature.Output.Trim(), new FileInfo(destination).Length);
    }

    private static async Task<int> RunInstaller(string file, params string[] arguments)
    {
        var info = new ProcessStartInfo(file) { UseShellExecute = true, Verb = "runas" };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new WireSockException("SetupFailed");
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    private static bool HasDesktopRuntime()
    {
        var architecture = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var options = hive.OpenSubKey($@"SOFTWARE\dotnet\Setup\InstalledVersions\{architecture}");
            if (options?.GetValue("InstallLocation") is string location &&
                Path.IsPathFullyQualified(location) && File.Exists(Path.Combine(location, "dotnet.exe")) &&
                HasFramework(location, "Microsoft.WindowsDesktop.App", "PresentationFramework.dll") &&
                HasFramework(location, "Microsoft.NETCore.App", "coreclr.dll"))
                return true;
        }
        return false;
    }

    private static bool HasFramework(string location, string framework, string runtimeFile)
    {
        string root = Path.Combine(location, "shared", framework);
        return Directory.Exists(root) && Directory.EnumerateDirectories(root).Any(directory =>
            Version.TryParse(Path.GetFileName(directory), out var version) && version.Major == 10 &&
            File.Exists(Path.Combine(directory, runtimeFile)));
    }

    [GeneratedRegex(@"\d+\.\d+\.\d+(?:\.\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex VersionExpression();

    [GeneratedRegex("^\"?([^\"]+?\\.exe)(?:\"|,|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IconExpression();
}
