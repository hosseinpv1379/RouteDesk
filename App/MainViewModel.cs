using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using RouteDesk.Core;
using RouteDesk.WireSock;
using Serilog;

namespace RouteDesk.App;

internal sealed partial class MainViewModel
{
    private readonly SettingsStore store;
    private readonly Dependency dependency;
    private readonly ProcessRunner runner = new();
    private readonly string dataDirectory;
    private readonly string logDirectory;
    private Cli? cli;
    private bool cliHelpInspected;
    private readonly TunnelConnectionStateMachine connectionState = new();
    private bool polling;
    private bool reconnectingAutomatically;
    private long manualConnectionVersion;
    private bool gameMonitorBusy;
    private InstalledGame[] installedGames = [];
    private Guid? gameManagedProfileId;
    private bool gameConnectSuppressed;
    private TunnelSessionRecord? activeSession;
    private XrayTunnel? xray;
    private long operationVersion;

    private static void CleanTunnelDirectory(string directory)
    {
        try { Directory.Delete(directory, recursive: true); }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The engine may still hold a file open. Startup retries all Tunnel-{guid} folders.
            Log.Warning("Temporary tunnel files could not be removed. Will retry at next startup");
        }
    }

    public MainViewModel(string dataDirectory)
    {
        connectionState.Changed += _ => Changed?.Invoke();
        this.dataDirectory = dataDirectory;
        logDirectory = Path.Combine(dataDirectory, "logs");
        Directory.CreateDirectory(dataDirectory);
        store = new SettingsStore(Path.Combine(dataDirectory, "settings.json"));
        Settings = store.Load();
        Log.Logger = new LoggerConfiguration().WriteTo.File(Path.Combine(logDirectory, "route-.log"),
            rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7,
            outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss zzz} [{Level:u3}] {Message:lj}{NewLine}").CreateLogger();
        foreach (var folder in Directory.EnumerateDirectories(dataDirectory, "Tunnel-*"))
        {
            if (Guid.TryParseExact(Path.GetFileName(folder)[7..], "N", out _))
                CleanTunnelDirectory(folder);
        }
        foreach (var folder in Directory.EnumerateDirectories(dataDirectory, "Update-*"))
        {
            if (Guid.TryParseExact(Path.GetFileName(folder)[7..], "N", out _) &&
                Directory.GetLastWriteTimeUtc(folder) < DateTime.UtcNow.AddDays(-7))
                DeleteUpdateDirectory(folder);
        }
        Settings.MigrateXraySettings();
        Selected = WireGuardProfiles.FirstOrDefault(p => p.Id == Settings.SelectedId) ?? WireGuardProfiles.FirstOrDefault();
        SelectedXray = XrayProfiles.FirstOrDefault(p => p.Id == Settings.SelectedXrayId) ?? XrayProfiles.FirstOrDefault();
        dependency = new Dependency(dataDirectory, runner);
    }

    public Settings Settings { get; }
    public string DataDirectory => dataDirectory;
    /// <summary>The selected WireGuard server.</summary>
    public Profile? Selected { get; private set; }
    public Profile? SelectedXray { get; private set; }
    public IEnumerable<Profile> WireGuardProfiles => Settings.Profiles.Where(p => p.Engine == ProfileEngine.WireGuard);
    public IEnumerable<Profile> XrayProfiles => Settings.Profiles.Where(p => p.Engine == ProfileEngine.Xray);
    public XrayRouting XrayRoutes => Settings.XrayRouting ??= new XrayRouting();
    public TunnelStatus Status { get; private set; } = new(TunnelState.Unknown);
    public TunnelConnectionPhase ConnectionPhase => connectionState.Phase;
    public bool Ready => cli is not null;
    public bool CliHelpInspected => cliHelpInspected;
    public bool SupportsCliConnection => cli?.Capabilities.CanConnect == true;
    public bool SupportsNetworkLock => CliHelpInspected && SupportsCliConnection && cli?.Capabilities.CanUseNetworkLock == true;
    public bool SupportsNetworkLockRestore => SupportsNetworkLock;
    public bool SupportsVirtualAdapter => CliHelpInspected && SupportsCliConnection && cli?.Capabilities.VirtualAdapter == true;
    public bool SupportsFallbackConfig => CliHelpInspected && SupportsCliConnection && cli?.Capabilities.CanUseFallbackConfig == true;
    public bool UnsupportedNetworkLockSaved => Settings.KillSwitch && !SupportsNetworkLock;
    public bool UnsupportedAdapterSaved => Settings.VirtualAdapter && !SupportsVirtualAdapter;
    public bool UnsupportedFallbackSaved => Selected?.FallbackProfileId is not null && !SupportsFallbackConfig;
    public string? ConnectionBlockReason => !CliHelpInspected || !SupportsCliConnection ? "CliHelpUnavailable" :
        UnsupportedNetworkLockSaved ? "NetworkLockUnsupported" :
        UnsupportedAdapterSaved ? "VirtualAdapterUnsupported" :
        UnsupportedFallbackSaved ? "FallbackUnsupported" :
        Selected?.FallbackProfileId is Guid fallbackId && !Settings.Profiles.Any(profile =>
            profile.Id == fallbackId && profile.Engine == ProfileEngine.WireGuard) ? "FallbackProfileMissing" : null;
    public bool SelectedEngineReady => Selected?.Engine switch
    {
        ProfileEngine.WireGuard => Ready && ConnectionBlockReason is null,
        ProfileEngine.Xray => XrayReady,
        _ => false
    };
    public bool XrayReady => XrayArchitectureSupported && XrayTunnel.Installed;
    public bool XrayActive => xray is not null;
    public string? ActiveProfileName => activeSession?.ProfileName ?? MeasuredProfile;
    public string? ActiveXrayName => XrayActive ? ActiveProfileName : null;
    public string? ConnectionOperation { get; private set; }
    /// <summary>A disconnect is possible when either engine reports an active tunnel.</summary>
    public bool CanControlTunnel => XrayActive || cli?.Capabilities.Disconnect == true;
    public bool XrayArchitectureSupported => OperatingSystem.IsWindows() &&
        RuntimeInformation.OSArchitecture == Architecture.X64 && RuntimeInformation.ProcessArchitecture == Architecture.X64;
    public bool Busy { get; private set; }
    public bool HasManagedConnection => XrayActive || activeSession is not null;
    public string? Notice { get; private set; }
    public bool IsError { get; private set; }
    public bool Persian => Settings.Language == "fa";
    public event Action? Changed;

    public async Task Initialize(Func<IReadOnlyList<InstallPackageInfo>, bool> approve)
    {
        await Execute("CheckEngine", async () =>
        {
            if (Settings.GamePreferences.Any(p => p.AutoConnect && p.ProfileId is not null))
            {
                try { CacheInstalledGames(await Task.Run(InstalledGames.Discover)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            }
            await Detect();
            if (Ready)
                await AutoConnectIfConfigured();
            else if (!XrayReady || Selected is not null)
                await InstallCore(null, approve);
        });
    }

    private Task Detect() => Detect(waitForService: false);

    private async Task Detect(bool waitForService)
    {
        // Checking WireSock would prematurely close an active Xray session in the history.
        if (xray is not null) await ObserveXray();
        if (xray is null) await DetectWireSock(waitForService);
    }

    private async Task ObserveXray()
    {
        if (xray is null) return;
        var tunnel = xray;
        long version = operationVersion;
        var status = await tunnel.Status();
        if (tunnel != xray || version != operationVersion) return;
        if (status.Offline)
        {
            tunnel.Dispose();
            xray = null;
        }
        SetStatus(status);
    }

    private async Task DetectWireSock(bool waitForService)
    {
        SetStatus(new(TunnelState.Unknown));
        cliHelpInspected = false;
        for (int attempt = 0; attempt < (waitForService ? 5 : 1); attempt++)
        {
            var installed = dependency.Detect();
            cli = installed is { } info && info.Version >= Dependency.MinimumVersion ? new Cli(info.CliPath, runner) : null;
            if (cli is not null)
            {
                try
                {
                    await cli.InspectHelp();
                    cliHelpInspected = true;
                }
                catch (Exception e) when (e is WireSockException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
                {
                    Notice = "CliHelpUnavailable";
                    return;
                }

                if (!cli.Capabilities.CanConnect)
                {
                    Notice = "CliHelpUnavailable";
                    if (cli.Capabilities.Status)
                    {
                        try { SetStatus(await cli.Status(waitForService ? TimeSpan.FromSeconds(3) : null)); }
                        catch (WireSockException e) when (e.Message == "CliTimeout") { }
                    }
                    return;
                }

                try { SetStatus(await cli.Status(waitForService ? TimeSpan.FromSeconds(3) : null)); }
                catch (WireSockException e) when (waitForService && e.Message == "CliTimeout") { }
                if (Status.State != TunnelState.Unknown)
                {
                    if (Status.Offline && Settings.PendingUpdateProfileId is not null)
                        await ClearInterruptedUpdate(cli);
                    await RecoverTelemetry();
                    return;
                }
            }
            else if (installed is null && XrayReady)
                SetStatus(new(TunnelState.NotConnected));
            if (waitForService && attempt < 4) await Task.Delay(TimeSpan.FromSeconds(1));
        }
    }

    public async Task Poll()
    {
        if (Busy || polling || (cli is null && xray is null)) return;
        polling = true;
        long version = operationVersion;
        try
        {
            if (xray is not null)
            {
                bool wasConnected = activeSession is not null;
                await ObserveXray();
                if (wasConnected && Status.Offline && !Busy && version == operationVersion)
                {
                    // Reconnecting would need another administrator prompt, so an Xray drop is reported instead.
                    Notice = "XrayStopped";
                    IsError = true;
                    Changed?.Invoke();
                }
                return;
            }
            if (cli is null) return;
            var status = await cli.Status();
            if (!Busy && version == operationVersion && status != Status)
            {
                bool lostConnection = (Status.State is TunnelState.Connected or TunnelState.Reconnecting) &&
                    (status.State is TunnelState.Disconnected or TunnelState.NotConnected);
                SetStatus(status);
                Changed?.Invoke();
                await RecoverTelemetry();
                if (lostConnection && Settings.AutoReconnect) _ = AutoReconnectWithBackoff();
            }
        }
        catch (Exception)
        {
            if (!Busy && version == operationVersion && Status.State != TunnelState.Unknown)
            {
                SetStatus(new(TunnelState.Unknown));
                Changed?.Invoke();
            }
        }
        finally { polling = false; }
    }

    private async Task AutoReconnectWithBackoff()
    {
        if (reconnectingAutomatically) return;
        long intent = manualConnectionVersion;
        var target = Selected;
        reconnectingAutomatically = true;
        try
        {
            foreach (int delaySeconds in new[] { 1, 2, 4, 8, 16, 30 })
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds));
                if (intent != manualConnectionVersion || target != Selected || XrayActive ||
                    !Settings.AutoReconnect || !Status.Offline || !SelectedEngineReady) return;
                await Execute("AutoReconnect", ConnectCore);
                if (Status.State == TunnelState.Connected) return;
            }
        }
        finally { reconnectingAutomatically = false; }
    }

    public Task Recheck() => Execute("CheckEngine", Detect);

    public Task Install(string? localFile, Func<IReadOnlyList<InstallPackageInfo>, bool> approve) =>
        Execute("EngineInstall", () => InstallCore(localFile, approve));

    private async Task InstallCore(string? localFile, Func<IReadOnlyList<InstallPackageInfo>, bool> approve)
    {
        var result = await dependency.Install(localFile, approve);
        if (result is null) { Notice = "InstallDeclined"; return; }
        if (result is 3010 or 1641) { Notice = "RebootRequired"; return; }
        if (result != 0) throw new WireSockException("SetupFailed");
        await Detect(waitForService: true);
        Notice = Ready && Status.State != TunnelState.Unknown ? "Installed" : "CheckService";
        await AutoConnectIfConfigured();
    }

    private Task AutoConnectIfConfigured() =>
        Settings.AutoConnect && SelectedEngineReady && Status.Offline ? ConnectCore() : Task.CompletedTask;

    public Task Connect() => Execute("Connect", ConnectCore);
    public Task ReconnectWithVirtualAdapter() => Execute("Connect", async () =>
    {
        if (!SupportsVirtualAdapter) throw new WireSockException("VirtualAdapterUnsupported");
        if (activeTelemetry is not { UsesVirtualAdapter: false } active || Status.State != TunnelState.Connected) return;
        Settings.VirtualAdapter = true;
        Save();
        await DisconnectWireGuard(RequireCli());
        await ConnectCore(active.Profile);
    });

    public Task Disconnect() => Execute("Disconnect", async () =>
    {
        if (xray is { } tunnel)
        {
            TunnelStatus confirmed;
            try { confirmed = await connectionState.Disconnect(tunnel); }
            catch
            {
                await ObserveXray();
                throw;
            }
            tunnel.Dispose();
            xray = null;
            SetStatus(confirmed);
            Notice = "Disconnected";
            return;
        }
        var client = RequireCli();
        if (gameManagedProfileId is not null) gameConnectSuppressed = true;
        await DisconnectWireGuard(client);
        if (Status.Offline && Settings.PendingUpdateProfileId is not null)
            await ClearInterruptedUpdate(client);
        Notice = "Disconnected";
    });

    private async Task DisconnectWireGuard(Cli client)
    {
        try { SetStatus(await connectionState.Disconnect(client)); }
        catch
        {
            await RefreshAfterFailure(client);
            throw;
        }
    }

    private async Task RefreshAfterFailure(Cli client)
    {
        try { SetStatus(await client.Status()); }
        catch (Exception e) when (e is WireSockException or System.ComponentModel.Win32Exception or IOException)
        {
            SetStatus(new(TunnelState.Unknown));
        }
    }

    public Task Restore() => Execute("RestoreInternet", async () =>
    {
        if (!SupportsNetworkLockRestore) throw new WireSockException("NetworkLockUnsupported");
        await RequireCli().ResetNetworkLock();
        Notice = "ResetSent";
    });

    private Task ConnectCore() => ConnectCore(RequireProfile());

    private async Task ConnectCore(Profile profile)
    {
        if (profile.Engine == ProfileEngine.Xray)
        {
            await ConnectXray(profile);
            return;
        }
        if (xray is not null) throw new WireSockException("CheckOrDisconnect");
        EnsureConnectCapabilities(profile);
        var client = RequireCli();
        var parsed = WireGuardConfig.Parse(Unprotect(profile.ProtectedConfig));
        var config = parsed.Render(profile.Mode, profile.Paths);
        if (profile.Mode == SplitMode.Full) parsed = WireGuardConfig.Parse(config);
        SetStatus(await client.Status());
        if (!Status.Offline) throw new WireSockException("CheckOrDisconnect");
        var beforeTask = Task.Run(() => ProbeEndpoint(parsed.EndpointHost, attempts: 1, timeoutMilliseconds: 350));

        if (Settings.ManagedProfiles.Contains(profile.Id))
            await client.Delete(profile.WireSockName);
        else
        {
            if (await client.HasProfile(profile.WireSockName)) throw new WireSockException("NameCollision");
            Settings.ManagedProfiles.Add(profile.Id);
            Save();
        }

        await ImportWireSockProfile(client, profile.WireSockName, config);

        string? fallbackPath = null;
        string? fallbackDirectory = null;
        if (profile.FallbackProfileId is Guid fallbackId)
        {
            var fallback = Settings.Profiles.First(candidate => candidate.Id == fallbackId &&
                candidate.Engine == ProfileEngine.WireGuard);
            var fallbackConfig = WireGuardConfig.Parse(Unprotect(fallback.ProtectedConfig))
                .Render(profile.Mode == SplitMode.Full ? SplitMode.Full : fallback.Mode, fallback.Paths);
            fallbackDirectory = Path.Combine(dataDirectory, $"Tunnel-{Guid.NewGuid():N}");
            Directory.CreateDirectory(fallbackDirectory);
            fallbackPath = Path.Combine(fallbackDirectory, fallback.WireSockName + ".conf");
            try { await File.WriteAllTextAsync(fallbackPath, fallbackConfig, new UTF8Encoding(false)); }
            catch
            {
                CleanTunnelDirectory(fallbackDirectory);
                throw;
            }
        }

        bool virtualAdapter = Settings.VirtualAdapter;
        bool networkLock = Settings.KillSwitch;
        // Endpoint telemetry must not hold up the actual connection or count a late reply as pre-tunnel.
        var (endpointAddress, beforeProbe) = beforeTask.IsCompletedSuccessfully ? await beforeTask : (null, null);
        try { SetStatus(await connectionState.Connect(client, profile.WireSockName, networkLock, virtualAdapter, fallbackPath)); }
        catch
        {
            await RefreshAfterFailure(client);
            throw;
        }
        finally
        {
            if (fallbackDirectory is not null && Directory.Exists(fallbackDirectory))
                CleanTunnelDirectory(fallbackDirectory);
        }
        if (Status.State == TunnelState.Connected)
        {
            activeTelemetry = new(profile, parsed, virtualAdapter, allowSharedName: virtualAdapter, networkLock);
            activeSession = new TunnelSessionRecord
            {
                ProfileName = profile.Name,
                EndpointHost = parsed.EndpointHost ?? "",
                StartedUtc = DateTimeOffset.UtcNow,
                Before = beforeProbe
            };
            if (endpointAddress is not null) _ = RecordAfterProbe(activeSession, endpointAddress);
        }
        Notice = "Connected";
    }

    public Task ConnectXray() => Execute("Connect", () =>
        ConnectXray(SelectedXray ?? throw new ConfigException("SelectXrayServerFirst")));

    public Task AcceptXrayUdpRisk() => Execute("AcceptXrayRisk", () =>
    {
        Settings.XrayUdpRiskAccepted = true;
        Save();
    });

    private async Task ConnectXray(Profile profile)
    {
        if (!XrayArchitectureSupported) throw new ConfigException("UnsupportedXrayArchitecture");
        if (!XrayTunnel.Installed) throw new WireSockException("XrayMissing");
        if (!Settings.XrayUdpRiskAccepted) throw new ConfigException("XrayRiskNotAccepted");
        if (xray is not null) throw new WireSockException("CheckOrDisconnect");
        if (cli is not null && !(await cli.Status()).Offline) throw new WireSockException("CheckOrDisconnect");

        var link = await Task.Run(() => ReadXray(profile));
        var adapterId = Guid.NewGuid();
        var mode = XrayRoutes.Mode;
        var paths = XrayRoutes.Paths.ToArray();
        var config = await Task.Run(() => XrayConfigBuilder.Build(link, mode, paths, adapterId,
            path => !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Directory.Exists(path)));
        var tunnel = new XrayTunnel(config, adapterId, dataDirectory, Settings.XrayResources);
        xrayTraffic = new TrafficMeasurement();
        XrayRate = null;
        xray = tunnel;
        try { SetStatus(await connectionState.Connect(tunnel, profile.WireSockName, networkLock: false, virtualAdapter: true)); }
        catch (Exception error)
        {
            await ObserveXray();
            if (error is not WireSockException { Message: "ConnectFailed" } || Status.State != TunnelState.Connected) throw;
        }
        if (Status.State == TunnelState.Connected)
            activeSession = new TunnelSessionRecord { ProfileName = profile.Name, StartedUtc = DateTimeOffset.UtcNow };
        Notice = "Connected";
    }

    private void EnsureConnectCapabilities(Profile profile)
    {
        if (!cliHelpInspected || !SupportsCliConnection) throw new WireSockException("CliHelpUnavailable");
        if (Settings.KillSwitch && !SupportsNetworkLock) throw new WireSockException("NetworkLockUnsupported");
        if (Settings.VirtualAdapter && !SupportsVirtualAdapter) throw new WireSockException("VirtualAdapterUnsupported");
        if (profile.FallbackProfileId is not null && !SupportsFallbackConfig)
            throw new WireSockException("FallbackUnsupported");
        if (profile.FallbackProfileId is Guid id && !Settings.Profiles.Any(candidate =>
                candidate.Id == id && candidate.Engine == ProfileEngine.WireGuard))
            throw new WireSockException("FallbackProfileMissing");
    }

    private async Task ImportWireSockProfile(Cli client, string name, string config)
    {
        string directory = Path.Combine(dataDirectory, $"Tunnel-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            string target = Path.Combine(directory, name + ".conf");
            await File.WriteAllTextAsync(target, config, new UTF8Encoding(false));
            await client.Import(name, target);
        }
        finally { CleanTunnelDirectory(directory); }
    }

    public Task Import(string name, Func<string> read) => Execute("ImportProfile", () =>
    {
        var config = WireGuardConfig.Parse(read());
        var profile = new Profile { Name = ValidateName(name), ProtectedConfig = Protect(config.Render()) };
        Settings.Profiles.Add(profile);
        SelectCore(profile);
        Notice = config.RemovedHooks ? "HooksRemoved" : "ProfileSaved";
    });

    public Task ImportXrayFile(string file) => Execute("ImportProfile", async () =>
    {
        await using var stream = File.OpenRead(file);
        if (stream.Length > XraySubscriptionParser.MaxBytes) throw new ConfigException("BadSubscription");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        ImportXrayCore(await reader.ReadToEndAsync());
    });

    public Task ImportXray(string links) => Execute("ImportProfile", () => ImportXrayCore(links));

    private void ImportXrayCore(string links)
    {
        if (!XrayArchitectureSupported) throw new ConfigException("UnsupportedXrayArchitecture");
        var content = XraySubscriptionParser.ParseImport(links);
        var profiles = content.Servers.Select(config => XrayProfile(config, null)).ToArray();
        Settings.Profiles.AddRange(profiles);
        SelectXrayCore(profiles[0]);
        Notice = content.Skipped > 0 ? "XrayLinksSkipped" : "XrayProfileSaved";
    }

    private Profile XrayProfile(XrayLinkConfig config, Guid? subscriptionId) => new()
    {
        Name = ValidateName(config.Name),
        Engine = ProfileEngine.Xray,
        ProtectedConfig = Protect(JsonSerializer.Serialize(config)),
        SubscriptionId = subscriptionId
    };

    public Task SelectXray(Profile? profile) => Execute("SelectProfile", () => SelectXrayCore(profile));

    private void SelectXrayCore(Profile? profile)
    {
        SelectedXray = profile is { Engine: ProfileEngine.Xray } ? profile : null;
        Settings.SelectedXrayId = SelectedXray?.Id;
        Save();
    }

    public Task DeleteXray(Profile profile) => Execute("DeleteProfile", () =>
    {
        Settings.Profiles.Remove(profile);
        if (Settings.Subscriptions.FirstOrDefault(item => item.Id == profile.SubscriptionId) is { } subscription)
            subscription.ServerCount = XrayProfiles.Count(item => item.SubscriptionId == subscription.Id);
        if (ReferenceEquals(profile, SelectedXray)) SelectXrayCore(XrayProfiles.FirstOrDefault());
        else Save();
    });

    public Task AddXrayPaths(IEnumerable<string> paths) => Execute("AddPaths", () =>
    {
        if (!XrayArchitectureSupported) throw new ConfigException("UnsupportedXrayArchitecture");
        var additions = paths.Select(path =>
        {
            bool directory = Directory.Exists(path);
            if (!directory && (!File.Exists(path) || !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)))
                throw new ConfigException("BadXrayPath");
            return XrayProcessPath.CanonicalizeExisting(path, directory);
        }).ToArray();
        XrayRoutes.Paths = XrayRoutes.Paths.Union(additions, StringComparer.Ordinal).ToList();
        Save();
    });

    public Task RemoveXrayPath(string path) => Execute("RemovePath", () => { XrayRoutes.Paths.Remove(path); Save(); });
    public Task SetXrayMode(SplitMode mode) => ChangeMode(mode, true);

    public Task Select(Profile? profile) => Execute("SelectProfile", () => SelectCore(profile));

    private void SelectCore(Profile? profile)
    {
        if (profile is { Engine: ProfileEngine.Xray })
        {
            SelectXrayCore(profile);
            return;
        }
        Selected = profile;
        Settings.SelectedId = profile?.Id;
        Save();
    }

    public Task Rename(string name) => Execute("RenameProfile", () =>
    {
        RequireProfile().Name = ValidateName(name);
        Save();
    });

    public Task SetFallbackProfile(Guid? fallbackProfileId) => Execute("SetFallbackProfile", () =>
    {
        var profile = RequireProfile();
        if (fallbackProfileId == profile.Id) throw new ConfigException("FallbackMustDiffer");
        if (fallbackProfileId is Guid id && !Settings.Profiles.Any(candidate =>
                candidate.Id == id && candidate.Engine == ProfileEngine.WireGuard))
            throw new ConfigException("FallbackProfileMissing");
        profile.FallbackProfileId = fallbackProfileId;
        Save();
    });

    public Task Delete() => Execute("DeleteProfile", async () =>
    {
        var profile = RequireProfile();
        if (Settings.ManagedProfiles.Contains(profile.Id))
        {
            var client = RequireCli();
            if (!(await client.Status()).Offline) throw new WireSockException("CheckOrDisconnect");
            await client.Delete(profile.WireSockName);
            Settings.ManagedProfiles.Remove(profile.Id);
        }
        foreach (var candidate in Settings.Profiles)
            if (candidate.FallbackProfileId == profile.Id) candidate.FallbackProfileId = null;
        Settings.Profiles.Remove(profile);
        SelectCore(WireGuardProfiles.FirstOrDefault());
    });

    public Task Export(string file) => Execute("ExportProfile", () =>
    {
        var profile = RequireProfile();
        if (profile.Engine != ProfileEngine.WireGuard) throw new ConfigException("XrayExportUnsupported");
        var config = WireGuardConfig.Parse(Unprotect(profile.ProtectedConfig));
        var text = profile.Mode == SplitMode.Include && profile.Paths.Count == 0 ? config.Render() :
            config.Render(profile.Mode, profile.Paths);
        File.WriteAllText(file, text, new UTF8Encoding(false));
        Notice = "Exported";
    });

    public Task AddPaths(IEnumerable<string> paths) => Execute("AddPaths", () =>
    {
        var profile = RequireProfile();
        var additions = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (additions.Any(path => !WireGuardConfig.ValidPath(path) ||
            !(Directory.Exists(path) || (File.Exists(path) && Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)))))
            throw new ConfigException("BadPath");
        foreach (var path in additions)
            if (!profile.Paths.Contains(path, StringComparer.OrdinalIgnoreCase)) profile.Paths.Add(path);
        Save();
    });

    public Task RemovePath(string path) => Execute("RemovePath", () => { RequireProfile().Paths.Remove(path); Save(); });
    public Task SetMode(SplitMode mode) => ChangeMode(mode, false);

    private Task ChangeMode(SplitMode mode, bool xrayMode) => Execute("SplitMode", async () =>
    {
        if (!Status.Offline) throw new ConfigException("DisconnectForMode");
        var profile = xrayMode ? null : RequireProfile();
        var previous = profile?.Mode ?? XrayRoutes.Mode;
        if (previous == mode) return;
        void Apply(SplitMode value)
        {
            if (profile is null) XrayRoutes.Mode = value;
            else profile.Mode = value;
        }
        Apply(mode);
        try { await Task.Run(Save); }
        catch { Apply(previous); throw; }
    });
    public Task Update(Action<Settings> update) => Execute("UpdateSettings", () => { update(Settings); Save(); });

    public Task SetGameFavorite(string key, string name, bool favorite) => Execute("GameFavorite", () =>
    {
        var preference = GamePreferenceFor(key, name);
        preference.Favorite = favorite;
        Save();
    });

    public Task SetGameAutoLifecycle(InstalledGame game, bool enabled) => Execute("GameAutoLifecycle", () =>
    {
        var preference = GamePreferenceFor(game.Key, game.Name, game.InstallDirectory, game.Executables);
        preference.AutoConnect = enabled;
        Save();
    });

    public void CacheInstalledGames(InstalledGame[] games)
    {
        installedGames = games;
        bool changed = false;
        foreach (var game in games)
        {
            var preference = Settings.GamePreferences.FirstOrDefault(item => item.Key == game.Key);
            if (preference is null) continue;
            if (preference.InstallDirectory != game.InstallDirectory ||
                !preference.Executables.SequenceEqual(game.Executables, StringComparer.OrdinalIgnoreCase))
            {
                preference.InstallDirectory = game.InstallDirectory;
                preference.Executables = game.Executables.ToList();
                changed = true;
            }
        }
        if (changed) Save();
    }

    public async Task MonitorGameProcesses()
    {
        if (XrayActive || Busy || gameMonitorBusy || !Ready || installedGames.Length == 0) return;
        gameMonitorBusy = true;
        try
        {
            long version = operationVersion;
            var enabled = Settings.GamePreferences.Where(p => p.AutoConnect && p.ProfileId is not null)
                .Select(p => p.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var watched = installedGames.Where(g => enabled.Contains(g.Key)).ToArray();
            InstalledGame? game;
            try { game = watched.Length == 0 ? null : await Task.Run(() => FindRunningGame(watched)); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return; }
            if (version != operationVersion || XrayActive || Busy) return;
            bool running = game is not null;
            if (gameConnectSuppressed)
            {
                if (!running) gameConnectSuppressed = false;
                return;
            }
            if (gameManagedProfileId is not null)
            {
                if (!running && Status.State == TunnelState.Connected)
                    await Execute("GameAutoDisconnect", async () =>
                    {
                        await DisconnectWireGuard(RequireCli());
                        gameManagedProfileId = null;
                        Notice = "GameAutoDisconnected";
                    });
                else if (Status.Offline) gameManagedProfileId = null;
                return;
            }
            if (game is null || !Status.Offline) return;
            var gamePreference = Settings.GamePreferences.First(item =>
                item.Key.Equals(game.Key, StringComparison.OrdinalIgnoreCase) && item.AutoConnect);
            var profile = Settings.Profiles.FirstOrDefault(item => item.Id == gamePreference.ProfileId && item.Engine == ProfileEngine.WireGuard);
            if (profile is null) return;
            await Execute("GameAutoConnect", async () =>
            {
                SelectCore(profile);
                await ConnectCore(profile);
                if (Status.State == TunnelState.Connected) gameManagedProfileId = profile.Id;
            });
        }
        finally { gameMonitorBusy = false; }
    }

    private static InstalledGame? FindRunningGame(InstalledGame[] watched)
    {
        var names = watched.SelectMany(game => game.Executables)
            .Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (names.Contains(process.ProcessName) && process.MainModule?.FileName is { } path)
                        running.Add(path);
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            }
        }
        return watched.FirstOrDefault(game => game.Executables.Any(running.Contains));
    }

    public Task CreateGameProfile(InstalledGame game, Guid templateId) => Execute("CreateGameProfile", () =>
    {
        var preference = GamePreferenceFor(game.Key, game.Name, game.InstallDirectory, game.Executables);
        var existing = Settings.Profiles.FirstOrDefault(profile => profile.Id == preference.ProfileId &&
            profile.Engine == ProfileEngine.WireGuard);
        if (existing is not null)
        {
            SelectCore(existing);
            Notice = "GameProfileOpened";
            return;
        }

        if (game.Executables.Length == 0 || !Directory.Exists(game.InstallDirectory))
            throw new ConfigException("GameInstallMissing");
        var template = Settings.Profiles.FirstOrDefault(profile => profile.Id == templateId &&
            profile.Engine == ProfileEngine.WireGuard) ?? throw new ConfigException("SelectProfileFirst");
        var profile = new Profile
        {
            Name = AppCatalog.GameProfileName(game.Name, template.Name),
            Engine = ProfileEngine.WireGuard,
            ProtectedConfig = template.ProtectedConfig,
            Mode = SplitMode.Include,
            Paths = [game.InstallDirectory]
        };
        Settings.Profiles.Add(profile);
        preference.ProfileId = profile.Id;
        SelectCore(profile);
        Notice = "GameProfileCreated";
    });

    private GamePreference GamePreferenceFor(string key, string name, string? installDirectory = null,
        IEnumerable<string>? executables = null)
    {
        var preference = Settings.GamePreferences.FirstOrDefault(item => item.Key == key);
        if (preference is not null)
        {
            preference.Name = name;
            if (installDirectory is not null) preference.InstallDirectory = installDirectory;
            if (executables is not null) preference.Executables = executables.ToList();
            return preference;
        }

        preference = new GamePreference { Key = key, Name = name, InstallDirectory = installDirectory ?? "",
            Executables = executables?.ToList() ?? [] };
        Settings.GamePreferences.Add(preference);
        return preference;
    }

    public Task SetStartup(bool enabled) => Update(settings =>
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (enabled)
            key.SetValue("RouteDesk", $"\"{Environment.ProcessPath}\" --tray");
        else
            key.DeleteValue("RouteDesk", throwOnMissingValue: false);
        settings.StartWithWindows = enabled;
    });

    public string ReadLogs(string filter)
    {
        if (!Directory.Exists(logDirectory)) return "";
        var all = new List<string>();
        foreach (string file in Directory.EnumerateFiles(logDirectory, "route-*.log").Order())
        {
            using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                if (line.Contains(" [INF] ", StringComparison.Ordinal) || line.Contains(" [WRN] ", StringComparison.Ordinal))
                    all.Add(line);
            }
        }
        return string.Join(Environment.NewLine, all.Where(line => filter.Length == 0 || line.Contains(filter, StringComparison.Ordinal)).TakeLast(500));
    }

    public Task WriteLogs(string file, string filter) =>
        Execute("ExportLogs", () => File.WriteAllText(file, ReadLogs(filter), new UTF8Encoding(false)));

    private void Save() => store.Save(Settings);
    private Profile RequireProfile() => Selected ?? throw new ConfigException("SelectProfileFirst");
    private Cli RequireCli() => cli ?? throw new WireSockException("InstallFirst");
    private static string ValidateName(string name) => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= 70
        ? name.Trim() : throw new ConfigException("BadName");

    private static string Protect(string config)
    {
        var bytes = Encoding.UTF8.GetBytes(config);
        try { return Convert.ToBase64String(ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static string Unprotect(string protectedConfig)
    {
        var bytes = ProtectedData.Unprotect(Convert.FromBase64String(protectedConfig), null, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private Task Execute(string operation, Action action) =>
        Execute(operation, () => { action(); return Task.CompletedTask; });

    private async Task Execute(string operation, Func<Task> action)
    {
        if (Busy) return;
        operationVersion++;
        if (operation is "Connect" or "Disconnect" or "GameAutoConnect" or "GameAutoDisconnect")
            manualConnectionVersion++;
        ConnectionOperation = operation switch
        {
            "Connect" or "GameAutoConnect" => "Connecting",
            "AutoReconnect" => "Reconnecting",
            "Disconnect" or "GameAutoDisconnect" => "Disconnecting",
            _ => null
        };
        Busy = true;
        IsError = false;
        Notice = null;
        Changed?.Invoke();
        try
        {
            await action();
            Log.Information("{Activity}", SafeActivityLog.Format(operation, succeeded: true));
        }
        catch (Exception e)
        {
            IsError = true;
            Notice = e switch
            {
                ConfigException or WireSockException => e.Message,
                CryptographicException or FormatException => "ReadSecretFailed",
                System.ComponentModel.Win32Exception { NativeErrorCode: 1223 } => "InstallDeclined",
                UnauthorizedAccessException or IOException => "FileFailed",
                _ => "Unexpected"
            };
            // Only fixed operation and error codes are logged. Native output, exceptions and configs are excluded.
            Log.Warning("{Activity}", SafeActivityLog.Format(operation, succeeded: false));
        }
        finally
        {
            ConnectionOperation = null;
            Busy = false;
            Changed?.Invoke();
        }
    }
}
