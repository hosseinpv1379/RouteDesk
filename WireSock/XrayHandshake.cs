using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using RouteDesk.Core;

namespace RouteDesk.WireSock;

public enum HandshakeState { Success, Timeout, InvalidConfig, Failed, StartFailed }

public sealed record XrayHandshakeResult(HandshakeState State, long? Milliseconds = null, double? DownloadBits = null, long? InitialTlsMilliseconds = null);

/// <summary>Verify a TLS handshake through the actual outbound, without switching the system tunnel.</summary>
public static class XrayHandshake
{
    public const string Destination = "www.gstatic.com";

    public static Task<XrayHandshakeResult> MeasureAsync(string executable, XrayLinkConfig profile,
        Action<Process> attach, CancellationToken token) =>
        RunAsync(executable, profile, attach, new SslClientAuthenticationOptions { TargetHost = Destination },
            TimeSpan.FromSeconds(12), token);

    public const string DownloadHost = "speed.cloudflare.com";
    internal const int DownloadBytes = 5_000_000;

    public static Task<XrayHandshakeResult> DownloadAsync(string executable, XrayLinkConfig profile,
        Action<Process> attach, CancellationToken token) =>
        RunAsync(executable, profile, attach, new SslClientAuthenticationOptions { TargetHost = DownloadHost },
            TimeSpan.FromSeconds(30), token, download: true);

    // Reuse only the connected loopback socket. Never retry through the OS proxy or a direct connection.
    private static HttpClient RelayClient(TcpClient client, SslClientAuthenticationOptions tls, Action connected)
    {
        Stream? relay = client.GetStream();
        var handler = new SocketsHttpHandler
        {
            UseCookies = false, UseProxy = false, AllowAutoRedirect = false,
            SslOptions = tls, MaxResponseDrainSize = 0,
            ConnectCallback = (_, _) => ValueTask.FromResult(Interlocked.Exchange(ref relay, null)
                ?? throw new IOException("Relay already used")),
            PlaintextStreamFilter = (context, _) =>
            {
                connected();
                return ValueTask.FromResult(context.PlaintextStream);
            }
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private static async Task<XrayHandshakeResult> Delay(TcpClient client, SslClientAuthenticationOptions tls,
        CancellationToken ct, CancellationToken caller)
    {
        var clock = new Stopwatch();
        long? initial = null, best = null;
        using var http = RelayClient(client, tls, () => initial = Math.Max(1, clock.ElapsedMilliseconds));
        var target = new Uri($"https://{Destination}/generate_204");
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                clock.Restart();
                using var response = await http.GetAsync(target, HttpCompletionOption.ResponseHeadersRead, ct);
                if (response.StatusCode is not (HttpStatusCode.NoContent or HttpStatusCode.OK)) break;
                // Reject pages returned by a block screen or captive portal.
                await using var body = await response.Content.ReadAsStreamAsync(ct);
                if (await body.ReadAsync(new byte[1], ct) != 0) break;
                long elapsed = Math.Max(1, clock.ElapsedMilliseconds);
                best = Math.Min(best ?? long.MaxValue, elapsed);
                if (response.Headers.ConnectionClose == true) break;
            }
            catch (Exception e) when (best.HasValue && !caller.IsCancellationRequested &&
                e is HttpRequestException or IOException or OperationCanceledException)
            {
                // A failed keep-alive request does not invalidate a completed first sample.
                break;
            }
        }
        caller.ThrowIfCancellationRequested();
        return new(best.HasValue ? HandshakeState.Success : HandshakeState.Failed, best, InitialTlsMilliseconds: initial);
    }

    private static async Task<XrayHandshakeResult> Download(TcpClient client, SslClientAuthenticationOptions tls, CancellationToken ct)
    {
        var timer = new Stopwatch();
        using var http = RelayClient(client, tls, timer.Restart);
        using var response = await http.GetAsync($"https://{DownloadHost}/__down?bytes={DownloadBytes}",
            HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.OK ||
            response.Content.Headers.ContentLength is long length && length != DownloadBytes ||
            response.Content.Headers.ContentEncoding.Count != 0) return new(HandshakeState.Failed);
        await using var body = await response.Content.ReadAsStreamAsync(ct);
        byte[] buffer = new byte[32768];
        int remaining = DownloadBytes;
        while (remaining > 0)
        {
            int read = await body.ReadAsync(buffer.AsMemory(0, Math.Min(remaining, buffer.Length)), ct);
            if (read == 0) return new(HandshakeState.Failed);
            remaining -= read;
        }
        timer.Stop();
        if (timer.ElapsedTicks == 0 || await body.ReadAsync(buffer.AsMemory(0, 1), ct) != 0)
            return new(HandshakeState.Failed);
        return new(HandshakeState.Success, DownloadBits: DownloadBytes * 8d / timer.Elapsed.TotalSeconds);
    }

    internal static async Task<XrayHandshakeResult> RunAsync(string executable, XrayLinkConfig profile,
        Action<Process> attach, SslClientAuthenticationOptions tls, TimeSpan limit, CancellationToken token, bool download = false)
    {
        token.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(limit);
        var ct = deadline.Token;
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executable))!,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new System.Text.UTF8Encoding(false),
                ArgumentList = { "run", "-format", "json", "-c", "stdin:" }
            }
        };
        if (!download) new XrayResources(1, 1, 64).Apply(process.StartInfo);
        bool started = false;
        try
        {
            int port;
            using (var reservation = new TcpListener(IPAddress.Loopback, 0))
            {
                reservation.Start();
                port = ((IPEndPoint)reservation.LocalEndpoint).Port;
            }
            var json = XrayConfigBuilder.BuildHandshake(profile, port, download ? DownloadHost : Destination);
            started = process.Start();
            if (!started) return new(HandshakeState.StartFailed);
            attach(process);
            // Never store or log Xray output or put credentials on the command line.
            _ = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
            await process.StandardInput.WriteAsync(json.AsMemory(), ct);
            process.StandardInput.Close();

            while (true)
            {
                await Task.Delay(60, ct);
                if (process.HasExited) return new(HandshakeState.InvalidConfig);
                using var client = new TcpClient(AddressFamily.InterNetwork);
                try { await client.ConnectAsync(IPAddress.Loopback, port, ct); }
                catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionRefused) { continue; }
                client.NoDelay = true;
                if (download) return await Download(client, tls, ct);
                var result = await Delay(client, tls, ct, token);
                return process.HasExited ? new(HandshakeState.Failed) : result;
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new(HandshakeState.Timeout); }
        catch (ConfigException) { return new(HandshakeState.InvalidConfig); }
        catch (Win32Exception) { return new(HandshakeState.StartFailed); }
        catch (Exception e) when (e is IOException or SocketException or AuthenticationException or HttpRequestException)
        {
            token.ThrowIfCancellationRequested();
            return new(ct.IsCancellationRequested ? HandshakeState.Timeout : HandshakeState.Failed);
        }
        finally
        {
            if (started && !process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }
}
