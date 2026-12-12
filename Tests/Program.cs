using RouteDesk.Core;
using RouteDesk.WireSock;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

string releaseHash = new('a', 64);
string releaseJson = $$"""
    {
      "tag_name": "v0.4.0", "draft": false, "prerelease": false,
      "assets": [{
        "name": "RouteDesk-x64.exe", "state": "uploaded", "size": 196000000,
        "browser_download_url": "https://github.com/hosseinpv1379/RouteDesk/releases/download/v0.4.0/RouteDesk-x64.exe",
        "digest": "sha256:{{releaseHash}}"
      }]
    }
    """;
using (var release = JsonDocument.Parse(releaseJson))
{
    var package = GitHubRelease.FindUpdate(release.RootElement, new Version(0, 3, 1, 0), GitHubRelease.InstallerAsset("x64"));
    Check(package is { Size: 196000000, Sha256: not null } && package.Sha256 == releaseHash &&
        package.Checksums.AbsoluteUri.EndsWith("/v0.4.0/SHA256SUMS.txt"),
        "Read a verified installer asset from a newer stable GitHub release");
    Check(GitHubRelease.FindUpdate(release.RootElement, new Version(0, 4, 0, 0), GitHubRelease.InstallerAsset("x64")) is null,
        "Skip the installed version even when its assembly version has a revision");
}
using (var forged = JsonDocument.Parse(releaseJson.Replace("https://github.com/", "https://example.test/")))
{
    bool rejected = false;
    try { GitHubRelease.FindUpdate(forged.RootElement, new Version(0, 3, 1), GitHubRelease.InstallerAsset("x64")); }
    catch (InvalidDataException) { rejected = true; }
    Check(rejected, "Reject an update asset outside the official RouteDesk repository");
}
Check(GitHubRelease.ReadChecksum($"{new string('b', 64)}  README.md\n{releaseHash}  RouteDesk-x64.exe", GitHubRelease.InstallerAsset("x64")) == releaseHash,
    "Find the checksum for the selected asset in the published manifest");

Check(AppCatalog.Match("War Thunder") is { Name: "War Thunder", Category: AppCategory.Game } &&
    AppCatalog.Match("Telegram Desktop version 5.9") is { Category: AppCategory.Social } &&
    AppCatalog.Match("Cursor (User)") is { Category: AppCategory.AI } && AppCatalog.Match("Notepad++") is null &&
    AppCatalog.Match("Discord PTB") is { Name: "Discord PTB" },
    "Recognize games, social apps and AI apps by their Windows install names");
Check(AppCatalog.IsGamePublisher("Gaijin Network Ltd", "Some Gaijin Game") &&
    !AppCatalog.IsGamePublisher("Riot Games, Inc", "Riot Vanguard") &&
    !AppCatalog.IsGamePublisher("Microsoft Corporation", "Microsoft Edge"),
    "Treat entries from game publishers as games, but not their anti-cheat or runtime packages");
Check(AppCatalog.FolderFromUninstallEntry(@"""D:\Games\WarThunder\""", null, null) == @"D:\Games\WarThunder" &&
    AppCatalog.FolderFromUninstallEntry(null, @"C:\Users\u\AppData\Local\Discord\app.ico", null) == @"C:\Users\u\AppData\Local\Discord" &&
    AppCatalog.FolderFromUninstallEntry(null, @"""C:\Users\u\AppData\Local\slack\app-4.41.0\slack.exe"",0", null) ==
        @"C:\Users\u\AppData\Local\slack" &&
    AppCatalog.FolderFromUninstallEntry(null, null, @"""C:\Games\Tool\uninst.exe"" /S") == @"C:\Games\Tool" &&
    AppCatalog.FolderFromUninstallEntry(null, null, "MsiExec.exe /X{1234}") is null &&
    AppCatalog.IconFile(@"""C:\Games\WarThunder\launcher.exe"",0") == @"C:\Games\WarThunder\launcher.exe" &&
    AppCatalog.IconFile("relative.ico") is null,
    "Find the whole install folder from install location, icon or uninstaller, above Squirrel version folders");
string[] sharedRoots = [@"C:\Program Files", @"C:\Users\u\AppData\Local"];
string[] forbiddenTrees = [@"C:\Windows"];
Check(AppCatalog.IsTooBroad(@"D:\", sharedRoots, forbiddenTrees) &&
    AppCatalog.IsTooBroad(@"C:\Program Files", sharedRoots, forbiddenTrees) &&
    AppCatalog.IsTooBroad(@"C:\Users", sharedRoots, forbiddenTrees) &&
    AppCatalog.IsTooBroad(@"C:\Windows\Installer\{X}", sharedRoots, forbiddenTrees) &&
    !AppCatalog.IsTooBroad(@"C:\Program Files\Genshin Impact", sharedRoots, forbiddenTrees) &&
    !AppCatalog.IsTooBroad(@"C:\Users\u\AppData\Local\WarThunder", sharedRoots, forbiddenTrees),
    "Refuse to route drive roots, shared system folders or the Windows folder");
Check(AppCatalog.IsCovered(@"D:\Games\WarThunder", [@"d:\games\warthunder\"]) &&
    AppCatalog.IsCovered(@"D:\Games\WarThunder\win64", [@"D:\Games\WarThunder"]) &&
    !AppCatalog.IsCovered(@"D:\Games\WarThunder2", [@"D:\Games\WarThunder"]) &&
    !AppCatalog.IsCovered(@"D:\Games\WarThunder", [@"D:\Games\WarThunder\launcher.exe"]),
    "Recognize folders that are already routed");

string key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
string config = $"""
    [Interface]
    PrivateKey = {key}
    Address = 10.1.2.3/32, fd00::2/128
    PreUp = fixture command

    [Peer]
    PublicKey = {key}
    AllowedIPs = 0.0.0.0/0, ::/0
    Endpoint = [2001:db8::1]:51820
    #@ws:DisallowedApps = old.exe
    """;
string[] paths = [@"C:\Games\آزمون پوشه", @"C:\Program Files\Example\app.exe"];
var parsed = WireGuardConfig.Parse(config);
Check(parsed.EndpointHost == "2001:db8::1" && parsed.InterfaceAddresses.Count == 2,
    "Expose IPv6 endpoint and virtual adapter addresses without a key");
Check(WireGuardConfig.Parse(config + "\n" + config[config.IndexOf("[Peer]")..].Replace("[2001:db8::1]", "vpn.example.test"))
    .EndpointHost is null, "Expose a single endpoint host only when all peers use the same host");
Check(TunnelTelemetry.LatencyTargets(parsed).SequenceEqual(
    [IPEndPoint.Parse("1.1.1.1:443"), IPEndPoint.Parse("[2606:4700:4700::1111]:443")]),
    "Use IPv4 and IPv6 destinations inside the tunnel independently of the WireGuard endpoint");
var restricted = WireGuardConfig.Parse(config
    .Replace("PreUp = fixture command", "DNS = 10.1.2.1, 10.1.2.3")
    .Replace("0.0.0.0/0, ::/0", "10.1.2.3/24"));
Check(TunnelTelemetry.LatencyTargets(restricted).SequenceEqual([IPEndPoint.Parse("10.1.2.1:53")]),
    "Probe a routed private DNS address and skip the local tunnel address and out-of-route targets");
var excluded = WireGuardConfig.Parse(config + "\n#@ws:DisallowedIPs = 1.1.1.1, 2606:4700:4700::/48");
Check(TunnelTelemetry.LatencyTargets(excluded).Length == 0, "Skip addresses that WireSock excludes from the tunnel");
Check(parsed.RemovedHooks && !parsed.Render().Contains("fixture command"), "Remove config hooks");
Check(!parsed.Render().Contains("DisallowedApps"), "Discard imported split rules");
Check(parsed.Render(SplitMode.Include, paths).Contains("#@ws:AllowedApps = " + string.Join(", ", paths)), "Include Persian and space paths");
Check(parsed.Render(SplitMode.Exclude, paths).Contains("#@ws:DisallowedApps"), "Exclude mode");
Check(!parsed.Render(SplitMode.Exclude, []).Contains("DisallowedApps"), "Allow empty exclude list");
Reject(() => parsed.Render(SplitMode.Include, []), "NoPaths");
Reject(() => parsed.Render(SplitMode.Include, [@"C:\Bad,Path"]), "BadPath");
Reject(() => WireGuardConfig.Parse(config.Replace(key, "bad")), "BadKey");
Reject(() => WireGuardConfig.Parse(config.Replace("fd00::2/128", "fd00::2/129")), "BadAddress");
Reject(() => WireGuardConfig.Parse(config.Replace("51820", "0")), "BadEndpoint");
Reject(() => WireGuardConfig.Parse(config.Replace("[Peer]", "[Unknown]")), "BadSection");

string transientId = Guid.NewGuid().ToString("D");
string transientPublicKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
var realityNode = XrayLink.Parse($"vless://{transientId}@Example.COM:443?encryption=none&security=reality&type=tcp&sni=front.example&fp=chrome&pbk={transientPublicKey}&sid=ab12#Game%20Proxy");
Check(realityNode.Security == XraySecurity.Reality && realityNode.Address == "example.com" &&
    realityNode.Name == "Game Proxy" && realityNode.Id == transientId,
    "Parse supported VLESS REALITY links");
var tlsNode = XrayLink.Parse($"vless://{Guid.NewGuid():D}@tls.example:443?encryption=none&security=tls&type=raw&sni=tls.example&alpn=h2,http%2F1.1");
Check(tlsNode.Security == XraySecurity.Tls && tlsNode.Alpn?.SequenceEqual(["h2", "http/1.1"]) == true,
    "Parse supported VLESS TLS parameters");
var ipv6Node = XrayLink.Parse($"vless://{Guid.NewGuid():D}@[2001:db8::8]:443?encryption=none&security=tls");
Check(ipv6Node.Address == "2001:db8::8", "Normalize bracketed IPv6 VLESS server addresses");
Reject(() => XrayLink.Parse($"vless://{Guid.NewGuid():D}@host.example:443?encryption=none&security=tls&type=ws&path=%2Fgame"), "UnsupportedXrayTransport");
Reject(() => XrayLink.Parse($"vless://{Guid.NewGuid():D}@host.example:443?encryption=none&security=tls&packetEncoding=xudp"), "UnknownVlessParameter");
Reject(() => XrayLink.Parse($"vless://{Guid.NewGuid():D}@host.example:443?encryption=none&security=reality&sni=front.example&pbk=bad"), "BadRealityParameters");
Reject(() => XrayLink.Parse($"vless://{Guid.NewGuid():D}@host.example:443?encryption=none&security=reality&sni=front.example&pbk={transientPublicKey}=="), "BadRealityParameters");
RejectAny(() => XrayLink.Parse($"vless://{Guid.NewGuid():D}@host.example:70000?encryption=none&security=tls"), "BadVlessAddress", "BadVlessLink");
Reject(() => XrayLink.Parse($"vless://not-a-uuid@host.example:443?encryption=none&security=tls"), "BadVlessId");

string gameFile = XrayProcessPath.Normalize(@"c:\Games\آزمایش\client.exe", directory: false);
string gameFolder = XrayProcessPath.Normalize(@"C:\Games\آزمایش", directory: true);
string similarlyNamedFolder = XrayProcessPath.Normalize(@"C:\Games\آزمایش2", directory: true);
string secondSameName = XrayProcessPath.Normalize(@"D:\Other\client.exe", directory: false);
Check(gameFile == "C:/Games/آزمایش/client.exe" && gameFolder.EndsWith("/", StringComparison.Ordinal) &&
    !similarlyNamedFolder.StartsWith(gameFolder, StringComparison.OrdinalIgnoreCase),
    "Normalize Windows process paths and keep folder-prefix boundaries");
Check(gameFile.EndsWith("/client.exe", StringComparison.Ordinal) && secondSameName.EndsWith("/client.exe", StringComparison.Ordinal) &&
    !gameFile.Equals(secondSameName, StringComparison.OrdinalIgnoreCase),
    "Keep same-named executables distinct by full path");
Check(XrayProcessPath.Normalize(@"C:\Program Files\بازی\client.exe", false).Contains("Program Files/بازی", StringComparison.Ordinal),
    "Retain spaces and Persian characters in process paths");
Check(XrayProcessPath.Normalize(@"C:\Games\A,B\client.exe", false).Contains("A,B", StringComparison.Ordinal),
    "Retain commas in JSON-escaped process paths");
Reject(() => XrayProcessPath.Normalize(@"\\server\share\app.exe", false), "UnsupportedXrayPath");
if (OperatingSystem.IsWindows())
{
    string caseTestFolder = Path.Combine(Path.GetTempPath(), $"RouteDesk Xray {Guid.NewGuid():N}");
    try
    {
        Directory.CreateDirectory(caseTestFolder);
        string caseTestFile = Path.Combine(caseTestFolder, "Client.EXE");
        File.WriteAllBytes(caseTestFile, Array.Empty<byte>());
        string canonical = XrayProcessPath.CanonicalizeExisting(Path.Combine(caseTestFolder.ToLowerInvariant(), "client.exe"), false);
        Check(canonical.EndsWith("/Client.EXE", StringComparison.Ordinal),
            "Resolve an existing Windows process path to on-disk casing");
    }
    finally
    {
        if (Directory.Exists(caseTestFolder)) Directory.Delete(caseTestFolder, recursive: true);
    }
}

string includeJson = XrayConfigBuilder.Build(realityNode, SplitMode.Include,
    [@"C:\Games\آزمایش\client.exe", @"C:\Games\آزمایش\client.exe", @"c:\games\آزمایش\CLIENT.EXE",
        @"C:\Games\آزمایش", @"C:\Games\آزمایش2", @"D:\Other\client.exe"],
    Guid.NewGuid(), path => !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
using (var document = JsonDocument.Parse(includeJson))
{
    var root = document.RootElement;
    var tun = root.GetProperty("inbounds")[0].GetProperty("settings");
    var rules = root.GetProperty("routing").GetProperty("rules");
    var process = rules[3];
    int lastRule = rules.GetArrayLength() - 1;
    Check(tun.GetProperty("autoSystemRoutingTable").GetArrayLength() == 2 &&
        tun.GetProperty("autoSystemWfpBlockLeak").GetArrayLength() == 2 &&
        tun.GetProperty("autoOutboundsInterface").GetString() == "auto",
        "Generate explicit dual-stack TUN, DNS-leak filters and loop protection");
    Check(rules[0].GetProperty("ip").GetArrayLength() == 2 && rules[1].GetProperty("port").GetInt32() == 53 &&
        rules[1].GetProperty("network").GetString() == "tcp,udp" &&
        rules[2].GetProperty("ip").EnumerateArray().Any(ip => ip.GetString() == "fe80::/10"),
        "Route loopback, DNS and LAN/IPv6 before app rules");
    Check(process.GetProperty("process").GetArrayLength() == 5 &&
        process.GetProperty("process")[0].GetString() == "C:/Games/آزمایش/client.exe" &&
        process.GetProperty("process")[1].GetString() == "C:/games/آزمایش/CLIENT.EXE" &&
        process.GetProperty("process")[2].GetString() == "C:/Games/آزمایش/" &&
        process.GetProperty("process")[3].GetString() == "C:/Games/آزمایش2/" &&
        process.GetProperty("outboundTag").GetString() == "proxy" &&
        rules[lastRule].GetProperty("outboundTag").GetString() == "direct",
        "Generate Include process precedence, exact files and folder matching");
    Check(root.GetProperty("outbounds")[2].GetProperty("streamSettings").GetProperty("sockopt")
        .GetProperty("dialerProxy").GetString() == "proxy",
        "Send system DNS through the configured proxy outbound");
    Check(root.GetProperty("policy").GetProperty("levels").GetProperty("0").GetProperty("connIdle").GetInt32() ==
        XrayConfigBuilder.IdleSeconds && XrayConfigBuilder.IdleSeconds <= 60,
        "End idle Xray flows early to narrow the UDP flow reuse window");
}
Check(XrayPayload.Version == "26.11.9" && XrayPayload.Files.Count == 2 &&
    XrayPayload.Files.ContainsKey("xray.exe") && XrayPayload.Files.ContainsKey("wintun.dll") &&
    XrayPayload.Files.Values.All(hash => hash.Length == 64 && hash.All(char.IsAsciiHexDigit)),
    "Pin the bundled Xray-core and Wintun binaries by SHA-256");
string excludeJson = XrayConfigBuilder.Build(tlsNode, SplitMode.Exclude, [], Guid.NewGuid());
using (var document = JsonDocument.Parse(excludeJson))
{
    var rules = document.RootElement.GetProperty("routing").GetProperty("rules");
    int lastRule = rules.GetArrayLength() - 1;
    Check(rules[lastRule].GetProperty("outboundTag").GetString() == "proxy" && rules.GetArrayLength() == 4,
        "Empty Exclude list proxies the default while retaining system routes");
}
string excludePathsJson = XrayConfigBuilder.Build(tlsNode, SplitMode.Exclude,
    [@"C:\Apps\browser.exe"], Guid.NewGuid());
using (var document = JsonDocument.Parse(excludePathsJson))
{
    var rules = document.RootElement.GetProperty("routing").GetProperty("rules");
    int lastRule = rules.GetArrayLength() - 1;
    Check(rules[3].GetProperty("outboundTag").GetString() == "direct" &&
        rules[lastRule].GetProperty("outboundTag").GetString() == "proxy",
        "Generate Exclude process priority before proxy fallback");
}
Reject(() => XrayConfigBuilder.Build(realityNode, SplitMode.Include, [], Guid.NewGuid()), "NoPaths");
var legacySettings = JsonSerializer.Deserialize<Settings>("""{"Profiles":[{"Name":"legacy","ProtectedConfig":"ciphertext"}]}""")!;
Check(legacySettings.Profiles.Single().Engine == ProfileEngine.WireGuard,
    "Treat profiles serialized before engine selection as WireGuard");

var settingsPath = Path.Combine(Path.GetTempPath(), $"RouteDesk-test-{Guid.NewGuid():N}", "settings.json");
try
{
    var store = new SettingsStore(settingsPath);
    var profile = new Profile { Name = "آزمون", Paths = [.. paths], Mode = SplitMode.Exclude, ProtectedConfig = "ciphertext-fixture",
        MeasuredTraffic = new TrafficAmount(1234, 5678) };
    var fallbackProfile = new Profile { Name = "Backup profile", ProtectedConfig = "fallback-ciphertext-fixture" };
    profile.FallbackProfileId = fallbackProfile.Id;
    var xrayProfile = new Profile { Name = "VLESS fixture", Engine = ProfileEngine.Xray, ProtectedConfig = "dpapi-ciphertext-fixture" };
    var settings = new Settings { SelectedId = profile.Id, Profiles = [profile, fallbackProfile, xrayProfile], KillSwitch = true,
        AutoConnect = true, AutoReconnect = true,
        GamePreferences = [new GamePreference { Key = "Steam:C:\\Games\\Sample", Name = "Sample", Favorite = true,
            ProfileId = profile.Id, AutoConnect = true, InstallDirectory = @"C:\Games\Sample", Executables = [@"C:\Games\Sample\game.exe"] }],
        Sessions = [new TunnelSessionRecord { ProfileName = "Sample profile", EndpointHost = "vpn.example.test",
            StartedUtc = DateTimeOffset.UnixEpoch, EndedUtc = DateTimeOffset.UnixEpoch.AddMinutes(2),
            Before = TunnelProbeSummary.From(3, [20, 24, 21]), After = TunnelProbeSummary.From(3, [30, 34, 31]),
            Traffic = new TrafficAmount(900, 600) }] };
    settings.ManagedProfiles.Add(profile.Id);
    store.Save(settings);
    var reloaded = store.Load();
    Check(reloaded.SelectedId == profile.Id && reloaded.Profiles[0].Name == profile.Name &&
        reloaded.Profiles[0].Paths.SequenceEqual(paths) && reloaded.Profiles[0].Mode == SplitMode.Exclude &&
        reloaded.KillSwitch && reloaded.AutoConnect && reloaded.AutoReconnect && reloaded.ManagedProfiles.Contains(profile.Id) &&
        reloaded.GamePreferences.Single().AutoConnect && reloaded.GamePreferences.Single().Executables.Single().EndsWith("game.exe") &&
        reloaded.Profiles[0].FallbackProfileId == fallbackProfile.Id,
        "Reload profile, split rules, game preferences and reconnect settings");
    Check(!File.ReadAllText(settingsPath).Contains(key), "Settings schema only stores protected config");
    Check(reloaded.Profiles[0].MeasuredTraffic == profile.MeasuredTraffic, "Restore recorded traffic totals");
    Check(reloaded.Sessions.Single().Before?.AverageMilliseconds == 21.666666666666668 &&
        reloaded.Sessions.Single().After?.Successes == 3 && reloaded.Sessions.Single().Traffic == new TrafficAmount(900, 600),
        "Persist measured before/after session history without tunnel config data");
    Check(reloaded.Profiles[2].Id == xrayProfile.Id && reloaded.Profiles[2].Engine == ProfileEngine.Xray &&
        reloaded.Profiles[2].ProtectedConfig == xrayProfile.ProtectedConfig,
        "Persist the Xray engine type and protected profile payload");
    settings.LightTheme = true;
    store.Save(settings);
    File.WriteAllText(settingsPath, "{broken");
    Check(!store.Load().LightTheme, "Recover last valid backup");
    store.Save(settings);
    Check(store.Load().LightTheme, "Save after recovery");
    Check(store.Load().VirtualAdapter, "Use virtual adapter mode by default");
    File.WriteAllText(settingsPath, """{"VirtualAdapter":false}""");
    Check(!store.Load().VirtualAdapter, "Preserve an existing transparent-mode setting");
}
finally { Directory.Delete(Path.GetDirectoryName(settingsPath)!, true); }

Check(Cli.ParseStatus("Status: Connected\r\nExternal IP: 203.0.113.8").ExternalIp?.ToString() == "203.0.113.8", "Parse connected status and IP");
Check(Cli.ParseStatus("Status: Reconnecting").State == TunnelState.Reconnecting, "Parse a reconnecting tunnel status");
Check(Cli.ParseStatus("Status: Error").State == TunnelState.Error, "Parse an explicit tunnel error status");
Check(Cli.ParseStatus("NotConnected").Offline, "Distinguish NotConnected");
Check(Cli.ParseStatus("Not connected\r\n").Offline, "Recognize the spaced offline message documented for newer versions");
Check(Cli.ParseStatus("Status: Disconnected from home").Offline, "Read an offline state with a profile suffix");
Check(Cli.ParseStatus("Connected\nDisconnected").State == TunnelState.Unknown, "Reject ambiguous status");
Check(Cli.ParseStatus("WireSock says that it Connected").State == TunnelState.Unknown, "Reject log line as status");
var fake = new FakeRunner(FakeRunner.PinnedCliHelp, helpExitCode: 1);
var cli = new Cli("fake-wiresock-connect-cli.exe", fake);
await cli.InspectHelp();
Check(cli.Capabilities.CanConnect && cli.Capabilities.CanUseNetworkLock && cli.Capabilities.VirtualAdapter &&
    !cli.Capabilities.CanUseFallbackConfig, "Read the pinned CLI help even when usage exits nonzero and leave fallback disabled");
await cli.Import("RouteDesk_test", @"C:\Test Configs\RouteDesk_test.conf");
Check(fake.Commands[1].SequenceEqual(["import", @"C:\Test Configs\RouteDesk_test.conf"]), "Pass path as one argument");
string fallbackConfigPath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "RouteDesk fallback.conf"));
await cli.Connect("RouteDesk_test", true, true);
Check(fake.Commands.Any(args => args.SequenceEqual(["connect", "RouteDesk_test", "-exit", "-network-lock", "on", "-lac"])),
    "Pass only options advertised by the installed version help");
await cli.Disconnect();
Check((await cli.Status()).Offline, "Confirm disconnect");
await cli.Delete("RouteDesk_test");
Check(!await cli.HasProfile("RouteDesk_test"), "Confirm owned profile deletion");
await cli.ResetNetworkLock();
Check(fake.Commands.Last().SequenceEqual(["reset-network-lock"]), "Restore internet command");

string fallbackHelp = FakeRunner.PinnedCliHelp.Replace("[-exit]", "[-exit] [-fallback-config <path>]", StringComparison.Ordinal);
var fallbackRunner = new FakeRunner(fallbackHelp);
var fallbackCli = new Cli("fake-cli-with-fallback.exe", fallbackRunner);
await fallbackCli.InspectHelp();
await fallbackCli.Connect("RouteDesk_test", networkLock: false, virtualAdapter: false, fallbackConfigPath: fallbackConfigPath);
Check(fallbackRunner.Commands.Any(args => args.SequenceEqual(["connect", "RouteDesk_test", "-exit",
        "-network-lock", "off", "-fallback-config", fallbackConfigPath])),
    "Pass fallback configuration only when its path syntax appears on the connect help line");

const string legacyCliHelp = """
Usage: wiresock-connect-cli <command>
list
connect <profile> [-exit] [-lac]
disconnect
status
import <path>
delete <profile>
""";
var legacyCapabilities = CliCapabilities.Parse(legacyCliHelp);
Check(legacyCapabilities.CanConnect && !legacyCapabilities.CanUseNetworkLock && !legacyCapabilities.CanUseFallbackConfig,
    "Keep unadvertised network lock and fallback options disabled");
var legacyCliRunner = new FakeRunner(legacyCliHelp);
var legacyCli = new Cli("fake-older-cli.exe", legacyCliRunner);
await legacyCli.InspectHelp();
bool rejectedLock = false;
try { await legacyCli.Connect("RouteDesk_test", true, false); }
catch (WireSockException e) when (e.Message == "CliHelpUnsupported") { rejectedLock = true; }
Check(rejectedLock && legacyCliRunner.Commands.Count == 1,
    "Reject network lock before running any unadvertised command");

var connectionAdapter = new FakeTunnelAdapter();
var stateMachine = new TunnelConnectionStateMachine();
var phases = new List<TunnelConnectionPhase>();
stateMachine.Changed += phases.Add;
await stateMachine.Connect(connectionAdapter, "RouteDesk_test", networkLock: false, virtualAdapter: true);
Check(stateMachine.Phase == TunnelConnectionPhase.Connected &&
    phases.SequenceEqual([TunnelConnectionPhase.Connecting, TunnelConnectionPhase.Connected]),
    "Confirm connected only after the adapter reports a connected status");
stateMachine.Observe(new(TunnelState.Connecting));
Check(stateMachine.Phase == TunnelConnectionPhase.Reconnecting, "Move an active connection into reconnecting");
stateMachine.Observe(new(TunnelState.Error));
Check(stateMachine.Phase == TunnelConnectionPhase.Error, "Reflect an adapter-reported error state");
stateMachine.Observe(new(TunnelState.Connected));
await stateMachine.Disconnect(connectionAdapter);
Check(stateMachine.Phase == TunnelConnectionPhase.Disconnected &&
    phases.TakeLast(2).SequenceEqual([TunnelConnectionPhase.Disconnecting, TunnelConnectionPhase.Disconnected]),
    "Complete disconnect through the adapter");

var incompleteAdapter = new FakeTunnelAdapter(connectResult: TunnelState.Connecting);
var failedConnection = new TunnelConnectionStateMachine();
try { await failedConnection.Connect(incompleteAdapter, "RouteDesk_test", false, true); }
catch (WireSockException e) when (e.Message == "ConnectFailed") { }
Check(failedConnection.Phase == TunnelConnectionPhase.Error,
    "Do not mark a command acknowledgement as connected without a connected status");
failedConnection.Observe(new(TunnelState.Disconnected));
Check(failedConnection.Phase == TunnelConnectionPhase.Disconnected, "Recover the state machine after an error");

var probeSummary = TunnelProbeSummary.From(5, [10, 14, 9]);
Check(probeSummary.Successes == 3 && probeSummary.AverageMilliseconds == 11 &&
    probeSummary.JitterMilliseconds == 4.5 && probeSummary.FailurePercent == 40,
    "Summarize real ping samples without inventing failed readings");
Check(TunnelProbeSummary.From(5, []).AverageMilliseconds is null &&
    TunnelProbeSummary.From(5, []).FailurePercent == 100,
    "Keep endpoint metrics unknown when every probe fails");
string networkReport = NetworkReportFormatter.Format(DateTimeOffset.UnixEpoch, "Connected", 1420, 2,
    endpointResolved: true, probeSummary, tunnelRoundTripMilliseconds: 12.5);
Check(networkReport.Contains("Endpoint DNS resolution: Resolved", StringComparison.Ordinal) &&
    networkReport.Contains("Configured DNS server count: 2", StringComparison.Ordinal) &&
    !networkReport.Contains("vpn.example.test", StringComparison.Ordinal) &&
    !networkReport.Contains("203.0.113.8", StringComparison.Ordinal),
    "Export network measurements without profile names, hostnames or addresses");
Check(NetworkReportFormatter.Format(DateTimeOffset.UnixEpoch, "Unknown", null, null, false, null, null)
    .Contains("Configured DNS server count: Unknown", StringComparison.Ordinal),
    "Keep unavailable report measurements unknown instead of reporting zero");

string runtimeSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
string safeLog = SafeActivityLog.Format(runtimeSecret, succeeded: false);
Check(!safeLog.Contains(runtimeSecret, StringComparison.Ordinal) && safeLog == "Operation Other failed",
    "Never write unrecognized secret-shaped values into activity logs");

var meter = new TrafficMeasurement();
Check(meter.Update(new("tun-a", new(1000, 2000), TimeSpan.Zero)).Rate is null,
    "Baseline excludes counters from previous sessions");
var sample = meter.Update(new("tun-a", new(1200, 2050), TimeSpan.FromSeconds(2)));
Check(sample.Delta == new TrafficAmount(200, 50) && sample.Rate == new TrafficRate(800, 200),
    "Compute independent rates using actual elapsed seconds");
Check(meter.Update(null).Rate is null, "Clear live rate while adapter unavailable");
sample = meter.Update(new("tun-a", new(1400, 2100), TimeSpan.FromSeconds(6)));
Check(sample.Rate == new TrafficRate(400, 100) && meter.Total == new TrafficAmount(400, 100),
    "Do not double count resumed samples after a read gap");
Check(meter.Update(new("tun-a", new(1, 2), TimeSpan.FromSeconds(7))).Rate is null,
    "Rebaseline a reset without counting fictitious traffic");
Check(meter.Update(new("tun-b", new(70000, 80000), TimeSpan.FromSeconds(8))).Rate is null &&
    meter.Total == new TrafficAmount(400, 100), "Never subtract counters across adapters");
sample = meter.Update(new("tun-b", new(70000, 80000), TimeSpan.FromSeconds(9)));
Check(sample.Rate == new TrafficRate(0, 0), "Report real zero for an idle tunnel");

IPAddress tunnelIp = IPAddress.Parse("192.0.2.2");
var physical = new TunnelAdapter("physical", "Ethernet", "Network Adapter", [tunnelIp]);
var virtualTunnel = new TunnelAdapter("virtual", "RouteDesk_test", "WireSock Virtual Adapter", [tunnelIp]);
Check(TunnelAdapterSelection.Find([physical], "RouteDesk_test", [tunnelIp], true) is null,
    "Never report physical interface traffic as tunnel usage");
Check(TunnelAdapterSelection.Find([physical, virtualTunnel], "RouteDesk_test", [tunnelIp], false) == virtualTunnel,
    "Identify an owned tunnel from its profile name and address");
var shared = virtualTunnel with { Name = "Local Area Connection" };
Check(TunnelAdapterSelection.Find([physical, shared], "RouteDesk_test", [tunnelIp], true) == shared &&
    TunnelAdapterSelection.Find([physical, shared], "RouteDesk_test", [tunnelIp], false) is null,
    "Only allow a branded shared adapter when the mode is known");
Check(TunnelAdapterSelection.Find([shared, shared with { Id = "ambiguous" }], "RouteDesk_test", [tunnelIp], true) is null,
    "Refuse ambiguous virtual adapters");

string installerDirectory = Directory.CreateTempSubdirectory("RouteDesk-packages-").FullName;
try
{
    byte[] validInstaller = [0x4d, 0x5a, 0x01];
    var release = new Release(Convert.ToHexString(SHA256.HashData(validInstaller)), validInstaller.Length);
    string decoy = Path.Combine(installerDirectory, "wiresock-wrong.exe");
    File.WriteAllBytes(decoy, [0x4d, 0x5a, 0x02]);
    string nested = Directory.CreateDirectory(Path.Combine(installerDirectory, "nested")).FullName;
    File.WriteAllBytes(Path.Combine(nested, "wiresock.exe"), validInstaller);
    File.WriteAllBytes(Path.Combine(installerDirectory, "wiresock.zip"), validInstaller);
    try
    {
        await InstallerPackage.Find(installerDirectory, release);
        throw new InvalidOperationException("Expected no local installer.");
    }
    catch (WireSockException e) when (e.Message == "LocalInstallerMissing")
    {
        Check(true, "Ignore nonmatching, nested and non-EXE packages");
    }
    Check(!await InstallerPackage.Matches(decoy, release), "Reject a same-size package with the wrong SHA-256");
    string matchingFile = Path.Combine(installerDirectory, "نسخهٔ محلی.EXE");
    File.WriteAllBytes(matchingFile, validInstaller);
    Check(await InstallerPackage.Find(installerDirectory, release) == matchingFile,
        "Find the matching local EXE despite filename changes");
    var runtime = new Release(Convert.ToHexString(SHA512.HashData(validInstaller)));
    Check(await InstallerPackage.Find(installerDirectory, runtime, "DesktopRuntimeMissing") == matchingFile,
        "Find the local Desktop Runtime by SHA-512 without a filename or size pin");
}
finally { Directory.Delete(installerDirectory, recursive: true); }

List<string> installCalls = [];
var installCode = await InstallerPackage.InstallApproved(
    () => { installCalls.Add("desktop"); return Task.FromResult(0); },
    () => { installCalls.Add("verify"); return true; },
    () => { installCalls.Add("wiresock"); return Task.FromResult(0); });
Check(installCode == 0 && installCalls.SequenceEqual(["desktop", "verify", "wiresock"]),
    "Install Desktop Runtime before WireSock");
installCalls.Clear();
installCode = await InstallerPackage.InstallApproved(null, () => true,
    () => { installCalls.Add("wiresock"); return Task.FromResult(0); });
Check(installCode == 0 && installCalls.SequenceEqual(["wiresock"]), "Skip already installed Desktop Runtime");
installCalls.Clear();
installCode = await InstallerPackage.InstallApproved(() => Task.FromResult(3010), () => true,
    () => { installCalls.Add("wiresock"); return Task.FromResult(0); });
Check(installCode == 3010 && installCalls.Count == 0, "Defer WireSock when Desktop Runtime requires a reboot");
try
{
    await InstallerPackage.InstallApproved(() => Task.FromResult(1603), () => true,
        () => throw new InvalidOperationException("WireSock should not run after failed Desktop Runtime setup."));
    throw new InvalidOperationException("Expected Desktop Runtime setup failure.");
}
catch (WireSockException e) when (e.Message == "RuntimeSetupFailed")
{
    Check(true, "Stop on failed Desktop Runtime setup");
}
try
{
    await InstallerPackage.InstallApproved(() => Task.FromResult(0), () => false,
        () => throw new InvalidOperationException("WireSock should not run when Desktop Runtime is missing."));
    throw new InvalidOperationException("Expected missing Desktop Runtime after setup.");
}
catch (WireSockException e) when (e.Message == "RuntimeSetupFailed")
{
    Check(true, "Verify Desktop Runtime after setup before launching WireSock");
}

static void Check(bool success, string name)
{
    if (!success) throw new InvalidOperationException(name);
    Console.WriteLine($"PASS {name}");
}

static void Reject(Func<object> action, string error)
{
    try { action(); }
    catch (ConfigException e) when (e.Message == error) { Check(true, error); return; }
    throw new InvalidOperationException(error);
}

static void RejectAny(Func<object> action, params string[] errors)
{
    try { action(); }
    catch (ConfigException e) when (errors.Contains(e.Message, StringComparer.Ordinal))
    {
        Check(true, "Reject an out-of-range VLESS server port");
        return;
    }
    throw new InvalidOperationException("Reject an out-of-range VLESS server port");
}

sealed class FakeRunner(string? help = null, int helpExitCode = 0) : IProcessRunner
{
    public const string PinnedCliHelp = """
        wiresock-connect-cli Version 3.8.2.1
        Usage:
          list
            List available profiles
          connect <profile> [-log-level <error|warning|info|debug|all>] [-lac] [-network-lock <mode>] [-exit]
            Connect to the specified profile
            -lac                      enables virtual adapter mode (LAC)
            -network-lock <mode>      Network lock mode: enabled/on or disabled/off
            -exit                     application should exit after connection is established
          disconnect
          import <file-path>
          export <profile> <file-path>
          delete <profile>
          status
          reset-network-lock
        """;
    public List<string[]> Commands { get; } = [];
    private bool imported;
    private bool connected;
    private readonly string helpText = help ?? PinnedCliHelp;
    private readonly int HelpExitCode = helpExitCode;
    public Task<CommandResult> Run(string executable, IReadOnlyList<string> args, TimeSpan timeout,
        string? installerForSignature = null)
    {
        Commands.Add([.. args]);
        if (args.Count == 0) return Task.FromResult(new CommandResult(HelpExitCode, helpText));
        var result = args[0] switch
        {
            "status" => new(0, connected ? "Connection status: Connected" : "Status: Disconnected"),
            "list" => new CommandResult(0, imported ? "Available profiles:\n - RouteDesk_test" : "No profiles"),
            "import" => new(0, (imported = true).ToString()),
            "connect" => new(19, (connected = true).ToString()),
            "disconnect" => new(0, (connected = false).ToString()),
            "delete" => new(0, (imported = false).ToString()),
            "reset-network-lock" => new(0, "Reset complete"),
            _ => new(1, "Unsupported command")
        };
        return Task.FromResult(result);
    }
}

sealed class FakeTunnelAdapter(TunnelState connectResult = TunnelState.Connected) : ITunnelAdapter
{
    private TunnelStatus status = new(TunnelState.Disconnected);
    public Task<TunnelStatus> Status() => Task.FromResult(status);
    public Task Connect(string name, bool networkLock, bool virtualAdapter, string? fallbackConfigPath = null)
    {
        status = new(connectResult);
        return Task.CompletedTask;
    }
    public Task Disconnect()
    {
        status = new(TunnelState.Disconnected);
        return Task.CompletedTask;
    }
}
