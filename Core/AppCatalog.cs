using System.Text.RegularExpressions;

namespace RouteDesk.Core;

public enum AppCategory { Game, Social, AI }

/// <summary>
/// A well-known program. <see cref="DisplayName"/> matches the Windows "Apps &amp; features" entry; <see cref="Folders"/> are
/// install-folder guesses where {LocalAppData}, {AppData}, {ProgramFiles}, {ProgramFilesX86}, {ProgramData}, {UserProfile}
/// and {Drive} (every fixed drive root) are expanded and a trailing * matches a folder-name prefix. A guessed folder only
/// counts when one of <see cref="Executables"/> exists inside it.
/// </summary>
public sealed record CatalogApp(string Name, AppCategory Category, string DisplayName, string[] Executables, string[] Folders)
{
    private Regex Pattern { get; } = new(DisplayName, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public bool MatchesDisplayName(string displayName) => Pattern.IsMatch(displayName.Trim());
}

// Icon is a file whose icon represents the program (its main .exe or the .ico from its install record), when known.
public sealed record DetectedApp(string Name, AppCategory Category, string Folder, string Source, string? Icon = null)
{
    public string Key => AppCatalog.FolderKey(Folder);
}

public static class AppCatalog
{
    private static CatalogApp Game(string name, string display, string[] exes, params string[] folders) =>
        new(name, AppCategory.Game, display, exes, folders);
    private static CatalogApp Social(string name, string display, string[] exes, params string[] folders) =>
        new(name, AppCategory.Social, display, exes, folders);
    private static CatalogApp Ai(string name, string display, string[] exes, params string[] folders) =>
        new(name, AppCategory.AI, display, exes, folders);

    public static readonly IReadOnlyList<CatalogApp> Known =
    [
        // Games and launchers
        Game("War Thunder", @"^War\s?Thunder\b", ["aces.exe"], @"{LocalAppData}\WarThunder", @"{ProgramFiles}\WarThunder",
            @"{ProgramFilesX86}\WarThunder", @"{Drive}\WarThunder", @"{Drive}\Games\WarThunder", @"{Drive}\Gaijin\WarThunder"),
        Game("Enlisted", @"^Enlisted\b", ["enlisted.exe"], @"{LocalAppData}\Enlisted", @"{Drive}\Games\Enlisted"),
        Game("Crossout", @"^Crossout\b", ["crossout.exe"], @"{LocalAppData}\Crossout", @"{Drive}\Games\Crossout"),
        Game("World of Tanks", @"^World of Tanks\b", ["WorldOfTanks.exe"], @"{Drive}\Games\World_of_Tanks*",
            @"{Drive}\World_of_Tanks*"),
        Game("World of Warships", @"^World of Warships\b", ["WorldOfWarships.exe"], @"{Drive}\Games\World_of_Warships*",
            @"{Drive}\World_of_Warships*"),
        Game("Wargaming Game Center", @"^Wargaming\.net Game Center\b", ["wgc.exe"], @"{ProgramData}\Wargaming.net\GameCenter"),
        Game("Steam", @"^Steam$", ["steam.exe"], @"{ProgramFilesX86}\Steam", @"{ProgramFiles}\Steam"),
        Game("Epic Games Launcher", @"^Epic Games Launcher\b", ["EpicGamesLauncher.exe"], @"{ProgramFilesX86}\Epic Games\Launcher",
            @"{ProgramFiles}\Epic Games\Launcher"),
        Game("Fortnite", @"^Fortnite\b", ["FortniteLauncher.exe"], @"{ProgramFiles}\Epic Games\Fortnite", @"{Drive}\Epic Games\Fortnite"),
        Game("Battle.net", @"^Battle\.net$", ["Battle.net.exe"], @"{ProgramFilesX86}\Battle.net", @"{ProgramFiles}\Battle.net"),
        Game("Call of Duty", @"^Call of Duty\b", [], @"{ProgramFilesX86}\Call of Duty", @"{ProgramFiles}\Call of Duty",
            @"{Drive}\Games\Call of Duty"),
        Game("Overwatch", @"^Overwatch\b", ["Overwatch.exe"], @"{ProgramFilesX86}\Overwatch", @"{ProgramFiles}\Overwatch"),
        Game("Riot Client", @"^Riot Client\b", ["RiotClientServices.exe"], @"{Drive}\Riot Games\Riot Client"),
        Game("VALORANT", @"^VALORANT\b", ["VALORANT.exe"], @"{Drive}\Riot Games\VALORANT"),
        Game("League of Legends", @"^League of Legends\b", ["LeagueClient.exe"], @"{Drive}\Riot Games\League of Legends"),
        Game("EA app", @"^EA app$", ["EADesktop.exe"], @"{ProgramFiles}\Electronic Arts\EA Desktop"),
        Game("Ubisoft Connect", @"^Ubisoft Connect\b", ["UbisoftConnect.exe"], @"{ProgramFilesX86}\Ubisoft\Ubisoft Game Launcher"),
        Game("Rockstar Games Launcher", @"^Rockstar Games Launcher\b", ["Launcher.exe"], @"{ProgramFiles}\Rockstar Games\Launcher"),
        Game("Grand Theft Auto V", @"^Grand Theft Auto V\b", ["PlayGTAV.exe", "GTA5.exe"],
            @"{ProgramFiles}\Rockstar Games\Grand Theft Auto V"),
        Game("Minecraft Launcher", @"^Minecraft Launcher\b", ["MinecraftLauncher.exe"], @"{ProgramFilesX86}\Minecraft Launcher"),
        Game("Roblox", @"^Roblox Player\b", ["RobloxPlayerBeta.exe"], @"{LocalAppData}\Roblox"),
        Game("Genshin Impact", @"^Genshin Impact\b", ["GenshinImpact.exe", "YuanShen.exe"], @"{ProgramFiles}\Genshin Impact"),
        Game("Honkai: Star Rail", @"^Honkai:? Star Rail\b", ["StarRail.exe"], @"{ProgramFiles}\Star Rail"),
        Game("HoYoPlay", @"^HoYoPlay\b", ["HYP.exe"], @"{ProgramFiles}\HoYoPlay"),
        Game("Wuthering Waves", @"^Wuthering Waves\b", [], @"{ProgramFiles}\Wuthering Waves", @"{Drive}\Wuthering Waves"),
        Game("Escape from Tarkov", @"^Escape from Tarkov\b", ["EscapeFromTarkov.exe"], @"{Drive}\Battlestate Games\EFT",
            @"{Drive}\Battlestate Games\Escape from Tarkov"),
        Game("Battlestate Games Launcher", @"^(BsgLauncher|Battlestate Games Launcher)\b", ["BsgLauncher.exe"],
            @"{Drive}\Battlestate Games\BsgLauncher"),
        Game("Arena Breakout: Infinite", @"^Arena Breakout:? Infinite\b", [], @"{Drive}\Arena Breakout Infinite"),
        Game("Delta Force", @"^Delta Force\b", [], @"{Drive}\Delta Force"),
        Game("Path of Exile", @"^Path of Exile\b", ["PathOfExile.exe", "PathOfExile_x64.exe"],
            @"{ProgramFilesX86}\Grinding Gear Games\Path of Exile"),
        Game("osu!", @"^osu!", ["osu!.exe"], @"{LocalAppData}\osu!"),
        // Android emulators are how many people play PUBG Mobile, Call of Duty Mobile and Free Fire on Windows.
        Game("BlueStacks", @"^BlueStacks\b", ["HD-Player.exe"], @"{ProgramFiles}\BlueStacks_nxt", @"{ProgramFiles}\BlueStacks"),
        Game("LDPlayer", @"^LDPlayer\b", ["dnplayer.exe"], @"{Drive}\LDPlayer\LDPlayer9", @"{Drive}\LDPlayer\LDPlayer4.0"),
        Game("GameLoop", @"^Game ?Loop\b", ["AppMarket.exe"], @"{ProgramFiles}\TxGameAssistant", @"{Drive}\TxGameAssistant"),
        Game("MuMu Player", @"^MuMu\s?Player\b", ["MuMuPlayer.exe", "NemuPlayer.exe"], @"{ProgramFiles}\Netease\MuMuPlayer-12.0",
            @"{ProgramFiles}\Netease\MuMu Player 12"),
        Game("NoxPlayer", @"^Nox(Player|\s?App Player)?$", ["Nox.exe"], @"{ProgramFilesX86}\Nox", @"{ProgramFiles}\Nox"),

        // Social and messaging
        Social("Telegram", @"^Telegram Desktop\b", ["Telegram.exe"], @"{AppData}\Telegram Desktop"),
        Social("Discord", @"^Discord$", ["Discord.exe"], @"{LocalAppData}\Discord"),
        Social("Discord PTB", @"^Discord PTB$", ["DiscordPTB.exe"], @"{LocalAppData}\DiscordPTB"),
        Social("Discord Canary", @"^Discord Canary$", ["DiscordCanary.exe"], @"{LocalAppData}\DiscordCanary"),
        Social("WhatsApp", @"^WhatsApp\b", ["WhatsApp.exe"], @"{LocalAppData}\WhatsApp"),
        Social("Signal", @"^Signal\b", ["Signal.exe"], @"{LocalAppData}\Programs\signal-desktop"),
        Social("Slack", @"^Slack$", ["slack.exe"], @"{LocalAppData}\slack"),
        Social("Zoom", @"^Zoom(\s?Workplace)?\b", ["Zoom.exe"], @"{AppData}\Zoom", @"{ProgramFiles}\Zoom"),
        Social("Skype", @"^Skype\b", ["Skype.exe"], @"{ProgramFilesX86}\Microsoft\Skype for Desktop"),
        Social("Microsoft Teams (classic)", @"^Microsoft Teams( classic)?$", ["Teams.exe"], @"{LocalAppData}\Microsoft\Teams"),
        Social("Viber", @"^Viber$", ["Viber.exe"], @"{LocalAppData}\Viber"),
        Social("TeamSpeak", @"^TeamSpeak\b", ["ts3client_win64.exe", "ts3client_win32.exe", "TeamSpeak.exe"],
            @"{ProgramFiles}\TeamSpeak 3 Client", @"{ProgramFiles}\TeamSpeak", @"{LocalAppData}\Programs\TeamSpeak"),
        Social("Element", @"^Element$", ["Element.exe"], @"{LocalAppData}\element-desktop"),
        Social("WeChat", @"^(WeChat|Weixin)\b", ["WeChat.exe", "Weixin.exe"], @"{ProgramFiles}\Tencent\WeChat",
            @"{ProgramFilesX86}\Tencent\WeChat", @"{ProgramFiles}\Tencent\Weixin"),
        Social("LINE", @"^LINE$", ["LINE.exe"], @"{LocalAppData}\LINE"),

        // AI apps and AI coding tools
        Ai("ChatGPT", @"^ChatGPT\b", ["ChatGPT.exe"], @"{LocalAppData}\Programs\ChatGPT"),
        Ai("Claude", @"^Claude$", ["claude.exe"], @"{LocalAppData}\AnthropicClaude"),
        Ai("Cursor", @"^Cursor\b", ["Cursor.exe"], @"{LocalAppData}\Programs\cursor"),
        Ai("Windsurf", @"^Windsurf\b", ["Windsurf.exe"], @"{LocalAppData}\Programs\Windsurf"),
        Ai("Trae", @"^Trae\b", ["Trae.exe"], @"{LocalAppData}\Programs\Trae"),
        Ai("Kiro", @"^Kiro\b", ["Kiro.exe"], @"{LocalAppData}\Programs\Kiro"),
        Ai("Antigravity", @"^Antigravity\b", ["Antigravity.exe"], @"{LocalAppData}\Programs\Antigravity"),
        Ai("Perplexity", @"^Perplexity\b", ["Perplexity.exe"], @"{LocalAppData}\Programs\Perplexity"),
        Ai("Ollama", @"^Ollama\b", ["ollama.exe", "ollama app.exe"], @"{LocalAppData}\Programs\Ollama"),
        Ai("LM Studio", @"^LM[ -]?Studio\b", ["LM Studio.exe"], @"{LocalAppData}\Programs\LM Studio",
            @"{LocalAppData}\Programs\lm-studio"),
        Ai("Jan", @"^Jan$", ["Jan.exe"], @"{LocalAppData}\Programs\jan", @"{LocalAppData}\Programs\Jan"),
        Ai("Msty", @"^Msty\b", ["Msty.exe"], @"{LocalAppData}\Programs\Msty"),
        Ai("GPT4All", @"^GPT4All\b", ["chat.exe"], @"{UserProfile}\gpt4all"),
    ];

    // Publishers whose "Apps & features" entries are games or game launchers, used for games not in the catalog.
    private static readonly Regex GamePublisher = new(
        @"\b(Gaijin|Wargaming|Lesta|Riot Games|Blizzard|Activision|Electronic Arts|Ubisoft|Rockstar Games|Bungie|Battlestate|" +
        @"miHoYo|HoYoverse|COGNOSPHERE|Krafton|PUBG|NetEase Games|Kuro Games|Garena|Nexon|Smilegate|Embark Studios|" +
        @"Grinding Gear|Mojang|Roblox|Bethesda|CD PROJEKT|2K Games|Square Enix|BANDAI NAMCO|SEGA|CAPCOM|KONAMI|" +
        @"Respawn|Valve|Epic Games|Gameloft|Pearl Abyss|NCSOFT|Level Infinite|Proxima Beta|Arena Breakout)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex NotAGame = new(
        @"\b(redistributable|redist|runtime|driver|sdk|anti-?cheat|easyanticheat|battleye|vanguard|directx|vcredist|" +
        @"prerequisites?|uninstall|update(r)?|helper|services?|crash ?report(er)?|overlay)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string RouteName(string path, string? description = null)
    {
        string trimmed = path.TrimEnd('/', '\\');
        string leaf = trimmed[(trimmed.LastIndexOfAny(['/', '\\']) + 1)..];
        if (leaf.Length == 0) return path;
        string? title = description?.Trim();
        if (string.IsNullOrEmpty(title) || title.Equals("VIP", StringComparison.OrdinalIgnoreCase) ||
            title.Equals("vipnetworkvpn", StringComparison.OrdinalIgnoreCase) ||
            title.Equals(leaf, StringComparison.OrdinalIgnoreCase)) return leaf;
        return title;
    }

    public static string GameProfileName(string game, string server)
    {
        string title = game.Trim();
        if (title.Length > 52) title = title[..52].TrimEnd();
        string suffix = server.Trim();
        int remaining = 70 - title.Length - 3;
        if (suffix.Length > remaining) suffix = suffix[..remaining].TrimEnd();
        return $"{title} - {suffix}";
    }

    public static CatalogApp? Match(string displayName) =>
        string.IsNullOrWhiteSpace(displayName) ? null : Known.FirstOrDefault(app => app.MatchesDisplayName(displayName));

    public static bool IsGamePublisher(string? publisher, string displayName) =>
        !string.IsNullOrWhiteSpace(publisher) && GamePublisher.IsMatch(publisher) && !NotAGame.IsMatch(displayName);

    /// <summary>Install folder of an "Apps &amp; features" entry: InstallLocation, else the folder of its icon or uninstaller.</summary>
    public static string? FolderFromUninstallEntry(string? installLocation, string? displayIcon, string? uninstallString)
    {
        if (Clean(installLocation) is { } location && IsAbsolute(location)) return Squirrel(TrimFolder(location));
        foreach (var candidate in new[] { FileFromCommand(displayIcon), FileFromCommand(uninstallString) })
        {
            if (candidate is null || !IsAbsolute(candidate)) continue;
            if (WindowsFileName(candidate).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)) continue;
            string? folder = WindowsParent(candidate);
            if (!string.IsNullOrEmpty(folder)) return Squirrel(TrimFolder(folder));
        }
        return null;
    }

    /// <summary>The icon file named by an install record's DisplayIcon value, such as "C:\App\app.exe",0.</summary>
    public static string? IconFile(string? displayIcon) =>
        FileFromCommand(displayIcon) is { } file && IsAbsolute(file) ? file : null;

    // Registry entries always contain Windows paths, even when parsed on another OS.
    private static string WindowsFileName(string path) => path[(path.LastIndexOfAny(['\\', '/']) + 1)..];

    private static string? WindowsParent(string path)
    {
        int slash = path.LastIndexOfAny(['\\', '/']);
        return slash < 2 ? null : slash == 2 ? path[..3] : path[..slash];
    }

    // Squirrel installers (Discord, Slack, Claude…) keep each version in app-x.y.z beside Update.exe; route the parent.
    private static string Squirrel(string folder)
    {
        string name = WindowsFileName(folder);
        return name.StartsWith("app-", StringComparison.OrdinalIgnoreCase) && name.Length > 4 && char.IsAsciiDigit(name[4]) &&
            WindowsParent(folder) is { Length: > 0 } parent ? parent : folder;
    }

    private static string? FileFromCommand(string? command)
    {
        string? text = Clean(command);
        if (text is null) return null;
        if (text.StartsWith('"'))
        {
            int end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end] : null;
        }
        int comma = text.LastIndexOf(',');
        if (comma > 0 && int.TryParse(text[(comma + 1)..].Trim(), out _)) text = text[..comma];
        int exe = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? text[..(exe + 4)] : text.Trim();
    }

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string text = value.Trim();
        if (text.Length > 1 && text[0] == '"' && text[^1] == '"' && text.IndexOf('"', 1) == text.Length - 1) text = text[1..^1];
        return text.Trim().Length == 0 ? null : text.Trim();
    }

    private static bool IsAbsolute(string path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/' &&
        path.IndexOfAny(Path.GetInvalidPathChars()) < 0;

    private static string TrimFolder(string folder)
    {
        string trimmed = folder.Replace('/', '\\').TrimEnd('\\');
        return trimmed.Length == 2 ? trimmed + "\\" : trimmed;
    }

    public static string FolderKey(string folder) => TrimFolder(folder).ToUpperInvariant();

    private static bool IsSameOrUnder(string path, string root)
    {
        string a = FolderKey(path), b = FolderKey(root);
        return a == b || a.StartsWith(b.TrimEnd('\\') + "\\", StringComparison.Ordinal);
    }

    /// <summary>
    /// Rejects folders that would route far more than one program: drive roots, shared system folders and anything that
    /// contains them, and anything inside <paramref name="forbiddenTrees"/> such as the Windows folder.
    /// </summary>
    public static bool IsTooBroad(string folder, IEnumerable<string> sharedRoots, IEnumerable<string> forbiddenTrees)
    {
        string key = FolderKey(folder);
        if (key.Length <= 3) return true;
        if (sharedRoots.Any(root => !string.IsNullOrEmpty(root) && IsSameOrUnder(root, folder))) return true;
        return forbiddenTrees.Any(tree => !string.IsNullOrEmpty(tree) && (IsSameOrUnder(folder, tree) || IsSameOrUnder(tree, folder)));
    }

    /// <summary>True when the folder, or a folder containing it, is already in the routed list.</summary>
    public static bool IsCovered(string folder, IEnumerable<string> routedPaths) =>
        routedPaths.Any(path => IsAbsolute(path) && IsSameOrUnder(folder, path));
}
