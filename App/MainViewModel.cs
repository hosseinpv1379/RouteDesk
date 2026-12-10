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
    private readonly TunnelConnectionStateMachine connectionState = new();
    private bool polling;
    private long operationVersion;

    public MainViewModel(string dataDirectory)
    {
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
                Directory.Delete(folder, recursive: true);
        }
        foreach (var folder in Directory.EnumerateDirectories(dataDirectory, "Update-*"))
        {
            if (Guid.TryParseExact(Path.GetFileName(folder)[7..], "N", out _) &&
                Directory.GetLastWriteTimeUtc(folder) < DateTime.UtcNow.AddDays(-7))
                DeleteUpdateDirectory(folder);
        }
        Selected = Settings.Profiles.FirstOrDefault(p => p.Id == Settings.SelectedId) ?? Settings.Profiles.FirstOrDefault();
        dependency = new Dependency(dataDirectory, runner);
    }

    public Settings Settings { get; }
    public string DataDirectory => dataDirectory;
    public Profile? Selected { get; private set; }
    public TunnelStatus Status { get; private set; } = new(TunnelState.Unknown);
    public TunnelConnectionPhase ConnectionPhase => connectionState.Phase;
    public bool Ready => cli is not null;
    public bool SelectedEngineReady => Selected?.Engine == ProfileEngine.WireGuard && Ready;
    public bool XrayArchitectureSupported => OperatingSystem.IsWindows() &&
        RuntimeInformation.OSArchitecture == Architecture.X64 && RuntimeInformation.ProcessArchitecture == Architecture.X64;
    public bool Busy { get; private set; }
    public string? Notice { get; private set; }
    public bool IsError { get; private set; }
    public bool Persian => Settings.Language == "fa";
    public event Action? Changed;

    public async Task Initialize(Func<IReadOnlyList<InstallPackageInfo>, bool> approve)
    {
        await Execute("CheckEngine", async () =>
        {
            await Detect();
            if (Ready)
                await AutoConnectIfConfigured();
            else if (Selected?.Engine != ProfileEngine.Xray)
                await InstallCore(null, approve);
        });
    }

    private Task Detect() => Detect(waitForService: false);

    private async Task Detect(bool waitForService)
    {
        SetStatus(new(TunnelState.Unknown));
        for (int attempt = 0; attempt < (waitForService ? 5 : 1); attempt++)
        {
            var installed = dependency.Detect();
            cli = installed is { } info && info.Version >= Dependency.MinimumVersion ? new Cli(info.CliPath, runner) : null;
            if (cli is not null)
            {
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
            if (waitForService && attempt < 4) await Task.Delay(TimeSpan.FromSeconds(1));
        }
    }

    public async Task Poll()
    {
        if (Busy || polling || cli is null) return;
        polling = true;
        long version = operationVersion;
        try
        {
            var status = await cli.Status();
            if (!Busy && version == operationVersion && status != Status)
            {
                SetStatus(status);
                Changed?.Invoke();
                await RecoverTelemetry();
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
        Settings.AutoConnect && Selected is { Engine: ProfileEngine.WireGuard } && Status.Offline ? ConnectCore() : Task.CompletedTask;

    public Task Connect() => Execute("Connect", ConnectCore);
    public Task ReconnectWithVirtualAdapter() => Execute("Connect", async () =>
    {
        if (activeTelemetry is not { UsesVirtualAdapter: false } active || Status.State != TunnelState.Connected) return;
        Settings.VirtualAdapter = true;
        Save();
        await connectionState.Disconnect(RequireCli());
        SetStatus(new(TunnelState.Disconnected));
        await ConnectCore(active.Profile);
    });

    public Task Disconnect() => Execute("Disconnect", async () =>
    {
        var client = RequireCli();
        await connectionState.Disconnect(client);
        SetStatus(await client.Status());
        if (Status.Offline && Settings.PendingUpdateProfileId is not null)
            await ClearInterruptedUpdate(client);
        Notice = "Disconnected";
    });
    public Task Restore() => Execute("RestoreInternet", async () =>
    {
        await RequireCli().ResetNetworkLock();
        Notice = "ResetSent";
    });

    private Task ConnectCore() => ConnectCore(RequireProfile());

    private async Task ConnectCore(Profile profile)
    {
        if (profile.Engine == ProfileEngine.Xray) throw new ConfigException("XrayTunnelBlocked");
        var client = RequireCli();
        var parsed = WireGuardConfig.Parse(Unprotect(profile.ProtectedConfig));
        var config = parsed.Render(profile.Mode, profile.Paths);
        SetStatus(await client.Status());
        if (!Status.Offline) throw new WireSockException("CheckOrDisconnect");

        if (Settings.ManagedProfiles.Contains(profile.Id))
            await client.Delete(profile.WireSockName);
        else
        {
            if (await client.HasProfile(profile.WireSockName)) throw new WireSockException("NameCollision");
            Settings.ManagedProfiles.Add(profile.Id);
            Save();
        }

        await ImportWireSockProfile(client, profile.WireSockName, config);

        bool virtualAdapter = Settings.VirtualAdapter;
        bool networkLock = Settings.KillSwitch;
        try { await connectionState.Connect(client, profile.WireSockName, networkLock, virtualAdapter); }
        finally { SetStatus(await client.Status()); }
        if (Status.State == TunnelState.Connected)
            activeTelemetry = new(profile, parsed, virtualAdapter, allowSharedName: virtualAdapter, networkLock);
        Notice = "Connected";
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
        finally { Directory.Delete(directory, recursive: true); }
    }

    public Task Import(string name, Func<string> read) => Execute("ImportProfile", () =>
    {
        var config = WireGuardConfig.Parse(read());
        var profile = new Profile { Name = ValidateName(name), ProtectedConfig = Protect(config.Render()) };
        Settings.Profiles.Add(profile);
        SelectCore(profile);
        Notice = config.RemovedHooks ? "HooksRemoved" : "ProfileSaved";
    });

    public Task ImportVless(string link) => Execute("ImportProfile", () =>
    {
        if (!XrayArchitectureSupported) throw new ConfigException("UnsupportedXrayArchitecture");
        var config = XrayLink.Parse(link);
        var profile = new Profile
        {
            Name = ValidateName(config.Name),
            Engine = ProfileEngine.Xray,
            ProtectedConfig = Protect(JsonSerializer.Serialize(config))
        };
        Settings.Profiles.Add(profile);
        SelectCore(profile);
        Notice = "XrayProfileSaved";
    });

    public Task Select(Profile? profile) => Execute("SelectProfile", () => SelectCore(profile));

    private void SelectCore(Profile? profile)
    {
        Selected = profile;
        Settings.SelectedId = profile?.Id;
        Save();
    }

    public Task Rename(string name) => Execute("RenameProfile", () =>
    {
        RequireProfile().Name = ValidateName(name);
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
        Settings.Profiles.Remove(profile);
        SelectCore(Settings.Profiles.FirstOrDefault());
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
        var additions = paths.ToArray();
        if (profile.Engine == ProfileEngine.Xray)
        {
            if (!XrayArchitectureSupported) throw new ConfigException("UnsupportedXrayArchitecture");
            for (int index = 0; index < additions.Length; index++)
            {
                string path = additions[index];
                bool directory = Directory.Exists(path);
                if (!directory && (!File.Exists(path) || !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)))
                    throw new ConfigException("BadXrayPath");
                additions[index] = XrayProcessPath.CanonicalizeExisting(path, directory);
            }
            additions = additions.Distinct(StringComparer.Ordinal).ToArray();
        }
        else
        {
            additions = additions.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (additions.Any(path => !WireGuardConfig.ValidPath(path) ||
                !(Directory.Exists(path) || (File.Exists(path) && Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)))))
                throw new ConfigException("BadPath");
        }
        foreach (var path in additions)
            if (!profile.Paths.Contains(path, profile.Engine == ProfileEngine.Xray
                ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase)) profile.Paths.Add(path);
        Save();
    });

    public Task RemovePath(string path) => Execute("RemovePath", () => { RequireProfile().Paths.Remove(path); Save(); });
    public Task SetMode(SplitMode mode) => Execute("SplitMode", () => { RequireProfile().Mode = mode; Save(); });
    public Task Update(Action<Settings> update) => Execute("UpdateSettings", () => { update(Settings); Save(); });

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
        Busy = true;
        IsError = false;
        Notice = null;
        Changed?.Invoke();
        try
        {
            await action();
            Log.Information("Operation {Operation} finished", operation);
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
            Log.Warning("Operation {Operation} returned {Code}", operation, Notice);
        }
        finally
        {
            Busy = false;
            Changed?.Invoke();
        }
    }
}
