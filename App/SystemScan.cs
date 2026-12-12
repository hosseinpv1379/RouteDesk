using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using Microsoft.Win32;
using RouteDesk.Core;

namespace RouteDesk.App;

/// <summary>Finds installed games, social apps and AI apps and the whole folder each one lives in.</summary>
internal static class SystemScan
{
    private const string UninstallPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private static readonly EnumerationOptions Search = new()
    {
        RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true,
        MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = FileAttributes.ReparsePoint
    };

    public static DetectedApp[] Run()
    {
        var shared = SharedRoots();
        var forbidden = ForbiddenTrees();
        var found = new Dictionary<string, DetectedApp>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(DetectedApp app)
        {
            if (!Directory.Exists(app.Folder) || AppCatalog.IsTooBroad(app.Folder, shared, forbidden)) return;
            if (found.ContainsKey(app.Key)) return;
            // The same program found twice keeps its outer folder; different programs may nest (Steam and its games).
            bool Same(DetectedApp other) => other.Name.Equals(app.Name, StringComparison.OrdinalIgnoreCase);
            if (found.Values.Any(other => Same(other) && AppCatalog.IsCovered(app.Folder, [other.Folder]))) return;
            foreach (var inner in found.Values.Where(other => Same(other) && AppCatalog.IsCovered(other.Folder, [app.Folder])).ToArray())
                found.Remove(inner.Key);
            found[app.Key] = app;
            names.Add(app.Name);
        }

        foreach (var game in Safe<InstalledGame>(InstalledGames.Discover))
            Add(new(game.Name, AppCategory.Game, game.InstallDirectory, game.Platform, game.Executables.FirstOrDefault()));

        foreach (var entry in Safe<UninstallEntry>(UninstallEntries))
        {
            var known = AppCatalog.Match(entry.Name);
            if (known is null && !AppCatalog.IsGamePublisher(entry.Publisher, entry.Name)) continue;
            Add(new(known?.Name ?? entry.Name, known?.Category ?? AppCategory.Game, entry.Folder, "Windows", entry.Icon));
        }

        var roots = Roots();
        foreach (var app in AppCatalog.Known.Where(app => !names.Contains(app.Name)))
        {
            foreach (string folder in app.Folders.SelectMany(hint => Expand(hint, roots)))
            {
                if (FindExecutable(folder, app.Executables) is not { } executable) continue;
                Add(new(app.Name, app.Category, folder, "Folder", executable));
                break;
            }
        }

        return found.Values.Select(WithIcon).OrderBy(app => app.Category).ThenBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static T[] Safe<T>(Func<IEnumerable<T>> read)
    {
        try { return read().ToArray(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { return []; }
    }

    private sealed record UninstallEntry(string Name, string? Publisher, string Folder, string? Icon);

    // Keeps a usable icon file, else finds the program's main executable so the list can show its logo.
    private static DetectedApp WithIcon(DetectedApp app)
    {
        if (app.Icon is { } icon && File.Exists(icon) &&
            !Path.GetFileName(icon).StartsWith("unins", StringComparison.OrdinalIgnoreCase)) return app;
        var known = AppCatalog.Known.FirstOrDefault(item => item.Name.Equals(app.Name, StringComparison.OrdinalIgnoreCase));
        string? executable = known is { Executables.Length: > 0 } ? FindExecutable(app.Folder, known.Executables) : null;
        if (executable is null)
        {
            try
            {
                executable = Directory.EnumerateFiles(app.Folder, "*.exe", SearchOption.TopDirectoryOnly)
                    .Where(file => !Path.GetFileName(file).StartsWith("unins", StringComparison.OrdinalIgnoreCase) &&
                        !Path.GetFileName(file).Contains("crash", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(file => Path.GetFileName(file).Contains("update", StringComparison.OrdinalIgnoreCase))
                    .FirstOrDefault() ?? FindExecutable(app.Folder, []);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { }
        }
        return app with { Icon = executable };
    }

    private static IEnumerable<UninstallEntry> UninstallEntries()
    {
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var uninstall = root.OpenSubKey(UninstallPath);
            if (uninstall is null) continue;
            foreach (string name in uninstall.GetSubKeyNames())
            {
                UninstallEntry? entry = null;
                try
                {
                    using var key = uninstall.OpenSubKey(name);
                    if (key?.GetValue("DisplayName") is not string display || string.IsNullOrWhiteSpace(display) ||
                        key.GetValue("SystemComponent") is int and 1) continue;
                    string? folder = AppCatalog.FolderFromUninstallEntry(Value(key, "InstallLocation"), Value(key, "DisplayIcon"),
                        Value(key, "UninstallString"));
                    if (folder is not null)
                        entry = new(display.Trim(), Value(key, "Publisher"), folder, AppCatalog.IconFile(Value(key, "DisplayIcon")));
                }
                catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { }
                if (entry is not null) yield return entry;
            }
        }
    }

    private static string? Value(RegistryKey key, string name) =>
        key.GetValue(name) is string text ? Environment.ExpandEnvironmentVariables(text) : null;

    private static Dictionary<string, string[]> Roots()
    {
        static string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);
        string[] drives = DriveInfo.GetDrives()
            .Where(drive => { try { return drive.DriveType == DriveType.Fixed && drive.IsReady; } catch (IOException) { return false; } })
            .Select(drive => drive.RootDirectory.FullName.TrimEnd('\\')).ToArray();
        return new(StringComparer.OrdinalIgnoreCase)
        {
            ["LocalAppData"] = [Folder(Environment.SpecialFolder.LocalApplicationData)],
            ["AppData"] = [Folder(Environment.SpecialFolder.ApplicationData)],
            ["ProgramFiles"] = [Folder(Environment.SpecialFolder.ProgramFiles)],
            ["ProgramFilesX86"] = [Folder(Environment.SpecialFolder.ProgramFilesX86)],
            ["ProgramData"] = [Folder(Environment.SpecialFolder.CommonApplicationData)],
            ["UserProfile"] = [Folder(Environment.SpecialFolder.UserProfile)],
            ["Drive"] = drives
        };
    }

    private static IEnumerable<string> Expand(string hint, Dictionary<string, string[]> roots)
    {
        int close = hint.IndexOf('}');
        if (!hint.StartsWith('{') || close < 0 || !roots.TryGetValue(hint[1..close], out var bases)) yield break;
        string rest = hint[(close + 1)..].TrimStart('\\');
        foreach (string root in bases.Where(root => !string.IsNullOrEmpty(root)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string path = Path.Combine(root + "\\", rest);
            if (!path.EndsWith('*'))
            {
                yield return path;
                continue;
            }
            string? parent = Path.GetDirectoryName(path);
            if (parent is null || !Directory.Exists(parent)) continue;
            string[] matches;
            try { matches = Directory.GetDirectories(parent, Path.GetFileName(path)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (string match in matches) yield return match;
        }
    }

    /// <summary>The first of <paramref name="executables"/> inside the folder, or any .exe when none are named.</summary>
    private static string? FindExecutable(string folder, string[] executables)
    {
        if (!Directory.Exists(folder)) return null;
        try
        {
            return executables.Length == 0
                ? Directory.EnumerateFiles(folder, "*.exe", Search).FirstOrDefault()
                : executables.Select(exe => Directory.EnumerateFiles(folder, exe, Search).FirstOrDefault())
                    .FirstOrDefault(path => path is not null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { return null; }
    }

    private static string[] SharedRoots()
    {
        var folders = new[]
        {
            Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonProgramFiles, Environment.SpecialFolder.CommonProgramFilesX86,
            Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.StartMenu
        }.Select(Environment.GetFolderPath).ToList();
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (local.Length > 0) folders.Add(Path.Combine(local, "Programs"));
        return folders.Where(folder => folder.Length > 0).ToArray();
    }

    private static string[] ForbiddenTrees()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string files = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return new[]
        {
            windows,
            data.Length > 0 ? Path.Combine(data, "Package Cache") : "",
            local.Length > 0 ? Path.Combine(local, "Package Cache") : "",
            local.Length > 0 ? Path.Combine(local, "Temp") : "",
            local.Length > 0 ? Path.Combine(local, "Microsoft", "WindowsApps") : "",
            files.Length > 0 ? Path.Combine(files, "WindowsApps") : "",
            files.Length > 0 ? Path.Combine(files, "Common Files") : ""
        }.Where(folder => folder.Length > 0).ToArray();
    }
}
