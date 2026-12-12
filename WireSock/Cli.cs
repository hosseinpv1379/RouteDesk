using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace RouteDesk.WireSock;

public sealed class WireSockException(string message) : Exception(message);
public record CommandResult(int ExitCode, string Output);
public enum TunnelState { Unknown, NotConnected, Connecting, Connected, Reconnecting, Disconnecting, Disconnected, Error }
public record TunnelStatus(TunnelState State, IPAddress? ExternalIp = null)
{
    public bool Offline => State is TunnelState.NotConnected or TunnelState.Disconnected;
}

public sealed record CliCapabilities(bool Connect, bool Disconnect, bool Status, bool Import, bool Delete,
    bool List, bool Export, bool ResetNetworkLock, bool NetworkLock, bool VirtualAdapter, bool Exit,
    bool FallbackConfig)
{
    public static CliCapabilities None { get; } = new(false, false, false, false, false, false, false,
        false, false, false, false, false);

    public bool CanConnect => Connect && Disconnect && Status && Import && Delete && List && Exit;
    public bool CanUseNetworkLock => NetworkLock && ResetNetworkLock;
    public bool CanUseFallbackConfig => FallbackConfig;

    public static CliCapabilities Parse(string help)
    {
        bool Command(string name) => Regex.IsMatch(help, $@"(?im)^\s*{Regex.Escape(name)}\b");
        string connectUsage = Regex.Match(help, @"(?im)^\s*connect\b[^\r\n]*").Value;
        bool ConnectFlag(string name) => Regex.IsMatch(connectUsage,
            $@"(?<![A-Za-z0-9_-])-{Regex.Escape(name)}(?![A-Za-z0-9_-])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        bool fallback = Regex.IsMatch(connectUsage,
            @"(?<![A-Za-z0-9_-])-fallback-config\s+(?:<[^>]+>|\S+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return new CliCapabilities(Command("connect"), Command("disconnect"), Command("status"),
            Command("import"), Command("delete"), Command("list"), Command("export"),
            Command("reset-network-lock"), ConnectFlag("network-lock"), ConnectFlag("lac"), ConnectFlag("exit"),
            fallback);
    }
}

public interface IProcessRunner
{
    Task<CommandResult> Run(string executable, IReadOnlyList<string> args, TimeSpan timeout,
        string? installerForSignature = null);
}

public sealed class ProcessRunner : IProcessRunner
{
    public async Task<CommandResult> Run(string executable, IReadOnlyList<string> args, TimeSpan timeout,
        string? installerForSignature = null)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        if (installerForSignature is not null) info.Environment["ROUTEDESK_SIGNED_INSTALLER"] = installerForSignature;
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new WireSockException("CliUnavailable");
        using var timer = new CancellationTokenSource(timeout);
        var output = process.StandardOutput.ReadToEndAsync(timer.Token);
        var error = process.StandardError.ReadToEndAsync(timer.Token);
        try
        {
            await process.WaitForExitAsync(timer.Token);
            var results = await Task.WhenAll(output, error);
            return new CommandResult(process.ExitCode, results[0] + "\n" + results[1]);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            throw new WireSockException("CliTimeout");
        }
    }
}

public sealed partial class Cli(string executable, IProcessRunner runner) : ITunnelAdapter
{
    public CliCapabilities Capabilities { get; private set; } = CliCapabilities.None;

    private Task<CommandResult> Run(params string[] args) =>
        runner.Run(executable, args, TimeSpan.FromSeconds(15));

    public async Task InspectHelp()
    {
        Capabilities = CliCapabilities.None;
        var result = await runner.Run(executable, [], TimeSpan.FromSeconds(15));
        if (string.IsNullOrWhiteSpace(result.Output))
            throw new WireSockException("CliHelpUnavailable");
        Capabilities = CliCapabilities.Parse(result.Output);
    }

    private static void Require(bool capability)
    {
        if (!capability) throw new WireSockException("CliHelpUnsupported");
    }

    public Task<TunnelStatus> Status() => Status(null);

    public async Task<TunnelStatus> Status(TimeSpan? timeout)
    {
        Require(Capabilities.Status);
        return ParseStatus((await runner.Run(executable, ["status"], timeout ?? TimeSpan.FromSeconds(15))).Output);
    }

    public static TunnelStatus ParseStatus(string output)
    {
        var matches = StateExpression().Matches(output);
        if (matches.Count == 0) return new(TunnelState.Unknown);
        var states = matches.Select(m => Enum.Parse<TunnelState>(
            m.Groups[1].Value.Replace(" ", "").Replace("\t", ""), ignoreCase: true)).Distinct().ToArray();
        if (states.Length != 1) return new(TunnelState.Unknown);
        IPAddress? address = null;
        var match = IpExpression().Match(output);
        if (states[0] == TunnelState.Connected)
            _ = IPAddress.TryParse(match.Groups[1].Value.Trim('[', ']'), out address);
        return new(states[0], address);
    }

    public async Task<bool> HasProfile(string name)
    {
        Require(Capabilities.List);
        var result = await Run("list");
        if (result.ExitCode != 0) throw new WireSockException("ProfileListFailed");
        return Regex.IsMatch(result.Output, $@"(?<![A-Za-z0-9_]){Regex.Escape(name)}(?![A-Za-z0-9_])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public async Task Import(string name, string file)
    {
        Require(Capabilities.Import);
        await Run("import", file);
        if (!await HasProfile(name)) throw new WireSockException("ImportFailed");
    }

    public async Task Delete(string name)
    {
        Require(Capabilities.Delete);
        if (!await HasProfile(name)) return;
        await Run("delete", name);
        if (await HasProfile(name)) throw new WireSockException("DeleteFailed");
    }

    public async Task Connect(string name, bool networkLock, bool virtualAdapter, string? fallbackConfigPath = null)
    {
        Require(Capabilities.CanConnect);
        if (networkLock) Require(Capabilities.CanUseNetworkLock);
        if (virtualAdapter) Require(Capabilities.VirtualAdapter);
        if (fallbackConfigPath is not null)
        {
            Require(Capabilities.CanUseFallbackConfig);
            if (!Path.IsPathFullyQualified(fallbackConfigPath)) throw new WireSockException("BadFallbackPath");
        }
        List<string> args = ["connect", name];
        if (Capabilities.Exit) args.Add("-exit");
        if (Capabilities.NetworkLock)
        {
            args.Add("-network-lock");
            args.Add(networkLock ? "on" : "off");
        }
        if (virtualAdapter) args.Add("-lac");
        if (fallbackConfigPath is not null)
        {
            args.Add("-fallback-config");
            args.Add(fallbackConfigPath);
        }
        try { await runner.Run(executable, args, TimeSpan.FromSeconds(35)); }
        catch (WireSockException e) when (e.Message == "CliTimeout") { }
        await WaitFor(status => status.State is TunnelState.Connected or TunnelState.Error, "ConnectFailed");
        if ((await Status()).State != TunnelState.Connected) throw new WireSockException("ConnectFailed");
    }

    public async Task Disconnect()
    {
        Require(Capabilities.Disconnect);
        await Run("disconnect");
        await WaitFor(status => status.Offline, "DisconnectFailed");
    }

    public async Task ResetNetworkLock()
    {
        Require(Capabilities.CanUseNetworkLock);
        var result = await Run("reset-network-lock");
        if (result.ExitCode != 0 || FailureExpression().IsMatch(result.Output))
            throw new WireSockException("RestoreFailed");
    }

    private async Task WaitFor(Func<TunnelStatus, bool> predicate, string error)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            if (predicate(await Status())) return;
            await Task.Delay(750);
        } while (timer.Elapsed < TimeSpan.FromSeconds(12));
        throw new WireSockException(error);
    }

    [GeneratedRegex(@"^[ \t]*(?:(?:Current (?:connection )?status|(?:Connection |Tunnel )?(?:Status|State))[ \t]*[:=][ \t]*)?(Not[ \t]*Connected|Connecting|Reconnecting|Connected|Disconnecting|Disconnected|Error)\b(?:[ \t]*\r?$|[ \t]*[,;(.]|[ \t]+(?:to|from)\b)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex StateExpression();

    [GeneratedRegex(@"(?:External (?:IP(?: address)?|address)|Public IP(?: address)?)\s*[:=]\s*([0-9a-f:.\[\]]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IpExpression();

    [GeneratedRegex(@"\b(?:failed|denied|exception|error)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FailureExpression();
}
