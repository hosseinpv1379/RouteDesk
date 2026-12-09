using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.Win32;
using RouteDesk.Core;

namespace RouteDesk.App;

internal sealed record UpdateInstallation(string Executable, bool? AllUsers)
{
    private const string UninstallKey =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{FF063920-2688-4B71-9573-19F4F4ECD243}_is1";
    public const string PortableArgument = "--apply-portable-update";

    public string AssetName => AllUsers is not null ? GitHubRelease.SetupAsset :
        RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "RouteDesk-win-x64.exe",
            Architecture.Arm64 => "RouteDesk-win-arm64.exe",
            Architecture.X86 => "RouteDesk-win-x86.exe",
            _ => throw new PlatformNotSupportedException()
        };

    public static UpdateInstallation Current()
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing executable path.");
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(UninstallKey);
                if (key?.GetValue("InstallLocation") is string directory &&
                    string.Equals(Path.Combine(directory, "RouteDesk.exe"), executable, StringComparison.OrdinalIgnoreCase))
                    return new(executable, hive == RegistryHive.LocalMachine);
            }
        }
        return new(executable, null);
    }

    public async Task Start(string package)
    {
        if (AllUsers is bool machine)
        {
            StartProcess(package, machine ? "/ALLUSERS" : "/CURRENTUSER",
                $"/DIR={Path.GetDirectoryName(Executable)}", "/RouteDeskUpdate=1");
            return;
        }

        using var parent = Process.GetCurrentProcess();
        await using var executable = File.OpenRead(Executable);
        string currentHash = Convert.ToHexString(await SHA256.HashDataAsync(executable));
        StartProcess(package, PortableArgument, Executable, parent.Id.ToString(CultureInfo.InvariantCulture),
            parent.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture), currentHash);
    }

    public static void ApplyPortable(string[] args)
    {
        if (args.Length != 5 || !int.TryParse(args[2], out int parentId) || !long.TryParse(args[3], out long started) ||
            args[4].Length != 64)
            throw new InvalidDataException("Invalid update handoff.");

        string source = Environment.ProcessPath ?? throw new InvalidOperationException("Missing executable path.");
        string target = Path.GetFullPath(args[1]);
        if (!Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid portable update target.");

        Process? parent = null;
        try { parent = Process.GetProcessById(parentId); }
        catch (ArgumentException) { }
        using (parent)
        {
            if (parent is not null)
            {
                try
                {
                    if (!parent.HasExited && parent.StartTime.ToUniversalTime().Ticks == started)
                    {
                        if (!string.Equals(parent.MainModule?.FileName, target, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("The update target does not match the running app.");
                        if (!parent.WaitForExit(20000)) throw new TimeoutException("RouteDesk did not exit.");
                    }
                }
                catch (Exception e) when ((e is InvalidOperationException or Win32Exception) && parent.HasExited) { }
            }
        }

        string unique = target + "." + Guid.NewGuid().ToString("N");
        string staged = unique + ".new";
        string backup = unique + ".bak";
        try
        {
            File.Copy(source, staged);
            if (!MatchesCurrentExecutable(target, args[4])) throw new InvalidDataException("Portable target changed.");
            File.Replace(staged, target, backup);
            try { StartProcess(target); }
            catch
            {
                File.Replace(backup, target, null);
                throw;
            }
            TryDelete(backup);
        }
        finally { TryDelete(staged); }
    }

    private static bool MatchesCurrentExecutable(string target, string expectedHash)
    {
        using var stream = File.OpenRead(target);
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(stream), Convert.FromHexString(expectedHash));
    }

    private static void StartProcess(string file, params string[] args)
    {
        var info = new ProcessStartInfo(file) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file) };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var started = Process.Start(info) ?? throw new Win32Exception("Could not start the RouteDesk update.");
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
