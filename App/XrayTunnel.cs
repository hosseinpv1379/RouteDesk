using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RouteDesk.WireSock;
using RouteDesk.Core;
using CounterSample = RouteDesk.Core.CounterSample;

namespace RouteDesk.App;

/// <summary>
/// Runs the bundled Xray-core TUN for one session. Wintun needs administrator rights, so RouteDesk starts an elevated copy of
/// itself (<see cref="XrayHost"/>) that owns xray.exe. The host stops Xray when it is signaled or when this app exits.
/// </summary>
internal sealed class XrayTunnel : ITunnelAdapter, IDisposable
{
    public const string HostArgument = "--xray-host";
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(25);

    private readonly XrayResourceMode resources;
    private readonly string config;
    private readonly string adapterName;
    private readonly string workDirectory;
    private readonly EventWaitHandle stop;
    private readonly string stopName;
    private Process? host;

    public XrayTunnel(string config, Guid adapterId, string dataDirectory, XrayResourceMode resources)
    {
        this.resources = resources;
        this.config = config;
        adapterName = AdapterName(adapterId);
        // "Tunnel-" folders are removed on the next start if RouteDesk exits before cleaning up.
        workDirectory = Path.Combine(dataDirectory, $"Tunnel-{Guid.NewGuid():N}");
        stopName = $"Local\\RouteDesk.Xray.{Guid.NewGuid():N}";
        stop = new EventWaitHandle(false, EventResetMode.ManualReset, stopName);
    }

    public static string AdapterName(Guid adapterId) => $"RouteDeskXray-{adapterId:N}";
    public static string Folder => Path.Combine(AppContext.BaseDirectory, "xray");
    public static string Executable => Path.Combine(Folder, "xray.exe");

    /// <summary>True when the pinned xray.exe and wintun.dll from the x64 installer are present and unmodified.</summary>
    public static bool Installed => installed.Value;
    // Hashing the binaries once per run keeps UI refreshes cheap; the elevated host checks them again before each start.
    private static readonly Lazy<bool> installed =
        new(() => XrayPayload.Files.All(file => MatchesPin(Path.Combine(Folder, file.Key), file.Value)));

    internal static bool MatchesPin(string path, string sha256)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).Equals(sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }


    public async Task Connect(string name, bool networkLock, bool virtualAdapter, string? fallbackConfigPath = null)
    {
        if (!Installed) throw new WireSockException("XrayMissing");
        Directory.CreateDirectory(workDirectory);
        string configPath = Path.Combine(workDirectory, "config.json");
        try
        {
            await File.WriteAllTextAsync(configPath, config, new UTF8Encoding(false));
            await Task.Run(() => Validate(configPath));

            var info = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException("Missing executable path."))
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Folder
            };
            info.ArgumentList.Add(HostArgument);
            info.ArgumentList.Add(configPath);
            info.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            info.ArgumentList.Add(stopName);
            info.ArgumentList.Add(resources.ToString());
            try { host = await Task.Run(() => Process.Start(info)) ?? throw new WireSockException("XrayStartFailed"); }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223) { throw new WireSockException("XrayElevationDeclined"); }

            var deadline = DateTime.UtcNow + StartTimeout;
            while (await Task.Run(AdapterPresent) != true)
            {
                if (host.HasExited) throw new WireSockException("XrayStartFailed");
                if (DateTime.UtcNow > deadline)
                {
                    await Disconnect();
                    throw new WireSockException("XrayStartFailed");
                }
                await Task.Delay(100);
            }
        }
        finally
        {
            // Xray has read its configuration once the adapter exists; the credentials do not stay on disk.
            try { Directory.Delete(workDirectory, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task Validate(string configPath)
    {
        var info = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Folder,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string arg in new[] { "run", "-test", "-c", configPath }) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new WireSockException("XrayStartFailed");
        // Output can echo configuration values, so it is drained but never logged or shown.
        var output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        var error = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            throw new WireSockException("XrayConfigRejected");
        }
        await Task.WhenAll(output, error);
        if (process.ExitCode != 0) throw new WireSockException("XrayConfigRejected");
    }

    public async Task<TunnelStatus> Status()
    {
        if (host is not { HasExited: false }) return new(TunnelState.Disconnected);
        var present = await Task.Run(AdapterPresent);
        if (present == false)
        {
            await Task.Delay(150);
            present = await Task.Run(AdapterPresent);
        }
        return new(present switch { true => TunnelState.Connected, false => TunnelState.Disconnected, null => TunnelState.Unknown });
    }

    public async Task Disconnect()
    {
        stop.Set();
        if (host is { } process)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { throw new WireSockException("DisconnectFailed"); }
        }
        for (int attempt = 0; attempt < 20 && await Task.Run(AdapterPresent) == true; attempt++) await Task.Delay(250);
    }

    private NetworkInterface? adapter;

    public CounterSample? ReadCounters(TimeSpan timestamp)
    {
        if (adapter is not { } current) return null;
        try
        {
            var stats = current.GetIPStatistics();
            return new CounterSample(current.Id, new TrafficAmount(stats.BytesReceived, stats.BytesSent), timestamp);
        }
        catch (NetworkInformationException) { return null; }
    }

    private bool? AdapterPresent()
    {
        try
        {
            adapter = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(adapter =>
                adapter.Name.Equals(adapterName, StringComparison.OrdinalIgnoreCase) &&
                adapter.OperationalStatus is OperationalStatus.Up or OperationalStatus.Unknown);
            return adapter is not null;
        }
        catch (NetworkInformationException) { return null; }
    }

    public void Dispose()
    {
        stop.Set();
        stop.Dispose();
        host?.Dispose();
    }
}
