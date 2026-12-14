using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using RouteDesk.Core;
using RouteDesk.WireSock;

internal static class XrayHandshakeTests
{
    // A local HTTP proxy terminates the CONNECT request itself. No traffic leaves the machine.
    public static async Task Run(string executable, Action<bool, string> check)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + XrayHandshake.Destination, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(XrayHandshake.Destination);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        foreach (string scenario in new[] { "success", "wrong certificate", "timeout", "cancel" })
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var cancel = new CancellationTokenSource();
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var profile = XrayLink.Parse($"http://127.0.0.1:{port}");
            var options = new SslClientAuthenticationOptions { TargetHost = XrayHandshake.Destination };
            if (scenario == "success")
                options.RemoteCertificateValidationCallback = (_, peer, _, _) => certificate.Equals(peer);
            int pid = 0;
            var probe = XrayHandshake.RunAsync(executable, profile, process => pid = process.Id, options,
                TimeSpan.FromSeconds(scenario == "timeout" ? 2 : 6), cancel.Token);
            try
            {
                using var socket = await listener.AcceptTcpClientAsync(timeout.Token);
                var stream = socket.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true);
                string? line = await reader.ReadLineAsync(timeout.Token);
                if (line?.StartsWith("CONNECT " + XrayHandshake.Destination + ":443 ", StringComparison.Ordinal) != true)
                    throw new InvalidOperationException("Probe did not use the configured proxy");
                while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
                if (scenario == "cancel") cancel.Cancel();
                if (scenario is "success" or "wrong certificate")
                {
                    await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), timeout.Token);
                    using var tls = new SslStream(stream, leaveInnerStreamOpen: true);
                    try
                    {
                        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, timeout.Token);
                    }
                    catch (Exception e) when (scenario == "wrong certificate" && e is IOException or AuthenticationException) { }
                }
                var result = await probe;
                check(scenario switch
                {
                    "success" => result is { State: HandshakeState.Success, Milliseconds: > 0 },
                    "wrong certificate" => result is { State: HandshakeState.Failed, Milliseconds: null },
                    "timeout" => result.State == HandshakeState.Timeout,
                    _ => false
                }, "Xray TLS probe: " + scenario);
            }
            catch (OperationCanceledException) when (scenario == "cancel" && cancel.IsCancellationRequested)
            {
                check(probe.IsCanceled, "Cancel an in-flight Xray handshake");
            }
            finally
            {
                cancel.Cancel();
                try { await probe; } catch (OperationCanceledException) { }
            }
            bool stopped;
            try { using var child = System.Diagnostics.Process.GetProcessById(pid); stopped = child.HasExited; }
            catch (ArgumentException) { stopped = true; }
            check(pid != 0 && stopped, "Stop temporary Xray after " + scenario);
        }
    }
}
