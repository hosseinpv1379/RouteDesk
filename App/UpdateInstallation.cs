using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;
using RouteDesk.Core;

namespace RouteDesk.App;

internal sealed record UpdateInstallation(string Executable, bool? AllUsers)
{
    private const string UninstallKey =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{FF063920-2688-4B71-9573-19F4F4ECD243}_is1";

    // Releases ship one offline installer per Windows architecture, matching the installer's ArchitecturesAllowed.
    public string AssetName => GitHubRelease.InstallerAsset(RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => "x64",
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        _ => throw new PlatformNotSupportedException()
    });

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
                    (string.Equals(Path.Combine(directory, "vipnetworkvpn.exe"), executable, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(Path.Combine(directory, "RouteDesk.exe"), executable, StringComparison.OrdinalIgnoreCase)))
                    return new(executable, hive == RegistryHive.LocalMachine);
            }
        }
        return new(executable, null);
    }

    public Task Start(string package)
    {
        // An installed copy is upgraded in place; a copy outside an installation gets the regular setup wizard.
        if (AllUsers is bool machine)
            StartProcess(package, machine ? "/ALLUSERS" : "/CURRENTUSER",
                $"/DIR={Path.GetDirectoryName(Executable)}", "/RouteDeskUpdate=1");
        else
            StartProcess(package);
        return Task.CompletedTask;
    }

    private static void StartProcess(string file, params string[] args)
    {
        var info = new ProcessStartInfo(file) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file) };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var started = Process.Start(info) ?? throw new Win32Exception("Could not start the vipnetworkvpn update.");
    }
}
