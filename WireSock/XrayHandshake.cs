using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using RouteDesk.Core;

namespace RouteDesk.WireSock;

public enum HandshakeState { Success, Timeout, InvalidConfig, Failed, StartFailed }

public sealed record XrayHandshakeResult(HandshakeState State, long? Milliseconds = null);

/// <summary>Verify a TLS handshake through the actual outbound, without switching the system tunnel.</summary>
public static class XrayHandshake
{
    public const string Destination = "www.gstatic.com";

    public static Task<XrayHandshakeResult> MeasureAsync(string executable, XrayLinkConfig profile,
        Action<Process> attach, CancellationToken token) =>
        RunAsync(executable, profile, attach, new SslClientAuthenticationOptions { TargetHost = Destination },
            TimeSpan.FromSeconds(12), token);

    internal static async Task<XrayHandshakeResult> RunAsync(string executable, XrayLinkConfig profile,
        Action<Process> attach, SslClientAuthenticationOptions tls, TimeSpan limit, CancellationToken token)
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
        bool started = false;
        try
        {
            int port;
            using (var reservation = new TcpListener(IPAddress.Loopback, 0))
            {
                reservation.Start();
                port = ((IPEndPoint)reservation.LocalEndpoint).Port;
            }
            var json = XrayConfigBuilder.BuildHandshake(profile, port, Destination);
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
                using var stream = new SslStream(client.GetStream());
                var timer = Stopwatch.StartNew();
                await stream.AuthenticateAsClientAsync(tls, ct);
                timer.Stop();
                if (process.HasExited) return new(HandshakeState.Failed);
                return new(HandshakeState.Success, Math.Max(1, timer.ElapsedMilliseconds));
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new(HandshakeState.Timeout); }
        catch (ConfigException) { return new(HandshakeState.InvalidConfig); }
        catch (Win32Exception) { return new(HandshakeState.StartFailed); }
        catch (Exception e) when (e is IOException or SocketException or AuthenticationException)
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
