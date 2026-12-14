using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using RouteDesk.Core;

namespace RouteDesk.App;

internal sealed record InstalledGame(string Platform, string Name, string InstallDirectory, string[] Executables)
{
    public string Key => Platform + ":" + Path.GetFullPath(InstallDirectory).TrimEnd(Path.DirectorySeparatorChar)
        .ToUpperInvariant();
}

internal static partial class InstalledGames
{
    public static InstalledGame[] Discover()
    {
        var games = new Dictionary<string, InstalledGame>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in SteamRoots()) AddSteam(root, games);
        AddEpic(games);
        AddRiot(games);
        return games.Values.OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(game => game.Platform, StringComparer.Ordinal).ToArray();
    }

    private static IEnumerable<string> SteamRoots()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        if (key?.GetValue("SteamPath") is string userPath && Directory.Exists(userPath)) yield return userPath;
        string? programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(programFiles))
        {
            string defaultPath = Path.Combine(programFiles, "Steam");
            if (Directory.Exists(defaultPath)) yield return defaultPath;
        }
    }

    private static void AddSteam(string root, IDictionary<string, InstalledGame> games)
    {
        foreach (string library in SteamLibraries(root))
        {
            string steamApps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(steamApps)) continue;
            foreach (string manifest in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"))
            {
                try
                {
                    string text = File.ReadAllText(manifest);
                    string? name = VdfValue(text, "name");
                    string? directory = VdfValue(text, "installdir");
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(directory)) continue;
                    string install = Path.GetFullPath(Path.Combine(steamApps, "common", directory));
                    var executables = TopLevelExecutables(install);
                    if (executables.Length > 0) Add(games, new("Steam", name, install, executables));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            }
        }
    }

    private static IEnumerable<string> SteamLibraries(string root)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string fullRoot = Path.GetFullPath(root);
        if (seen.Add(fullRoot)) yield return fullRoot;
        string manifest = Path.Combine(fullRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(manifest)) yield break;
        foreach (Match match in LibraryPathExpression().Matches(File.ReadAllText(manifest)))
        {
            string path = UnescapeVdf(match.Groups[1].Value);
            if (Directory.Exists(path) && seen.Add(Path.GetFullPath(path))) yield return path;
        }
    }

    private static string? VdfValue(string text, string name)
    {
        var match = Regex.Match(text, $"(?im)^\\s*\"{Regex.Escape(name)}\"\\s*\"((?:\\\\.|[^\"])*)\"");
        return match.Success ? UnescapeVdf(match.Groups[1].Value) : null;
    }

    private static string UnescapeVdf(string value) => value.Replace("\\\\", "\\", StringComparison.Ordinal)
        .Replace("\\\"", "\"", StringComparison.Ordinal);

    private static void AddEpic(IDictionary<string, InstalledGame> games)
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(root)) return;
        foreach (string file in Directory.EnumerateFiles(root, "*.item"))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                var item = document.RootElement;
                if (!item.TryGetProperty("DisplayName", out var nameValue) ||
                    !item.TryGetProperty("InstallLocation", out var locationValue)) continue;
                string? name = nameValue.GetString();
                string? install = locationValue.GetString();
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(install) || !Directory.Exists(install)) continue;
                string? launch = item.TryGetProperty("LaunchExecutable", out var launchValue) ? launchValue.GetString() : null;
                string[] executables = Executables(install, launch);
                if (executables.Length > 0) Add(games, new("Epic", name, Path.GetFullPath(install), executables));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        }
    }

    private static void AddRiot(IDictionary<string, InstalledGame> games)
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Riot Games");
        string manifest = Path.Combine(root, "RiotClientInstalls.json");
        if (!File.Exists(manifest)) return;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(manifest));
            if (!document.RootElement.TryGetProperty("associated_games", out var associated)) return;
            foreach (var game in associated.EnumerateObject())
            {
                if (!game.Value.TryGetProperty("path", out var pathValue) || pathValue.GetString() is not { } executable ||
                    !Path.IsPathFullyQualified(executable) || !File.Exists(executable)) continue;
                string name = game.Name.Split('.')[0];
                string install = Path.GetDirectoryName(executable)!;
                Add(games, new("Riot", name, install, [Path.GetFullPath(executable)]));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
    }

    private static string[] Executables(string install, string? launch)
    {
        string? primary = null;
        if (!string.IsNullOrWhiteSpace(launch))
        {
            string candidate = Path.GetFullPath(Path.Combine(install, launch));
            if (candidate.StartsWith(Path.GetFullPath(install).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) && File.Exists(candidate) && Path.GetExtension(candidate).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                primary = candidate;
        }
        return (primary is null ? TopLevelExecutables(install) : [primary]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string[] TopLevelExecutables(string install)
    {
        if (!Directory.Exists(install)) return [];
        return Directory.EnumerateFiles(install, "*.exe", SearchOption.TopDirectoryOnly)
            .Where(file => !Path.GetFileName(file).StartsWith("unins", StringComparison.OrdinalIgnoreCase) &&
                !Path.GetFileName(file).Contains("redist", StringComparison.OrdinalIgnoreCase))
            .Take(25).Select(Path.GetFullPath).ToArray();
    }

    private static void Add(IDictionary<string, InstalledGame> games, InstalledGame game)
    {
        if (game.Executables.Length == 0 || !Directory.Exists(game.InstallDirectory)) return;
        games.TryAdd(game.Key, game with { Name = AppCatalog.RouteName(game.InstallDirectory, game.Name) });
    }

    [GeneratedRegex("(?im)^\\s*\\\"(?:[0-9]+|path)\\\"\\s*\\\"((?:\\\\.|[^\\\"])*)\\\"")]
    private static partial Regex LibraryPathExpression();
}
