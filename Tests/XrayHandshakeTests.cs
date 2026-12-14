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
        names.AddDnsName(XrayHandshake.DownloadHost);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        foreach (string scenario in new[] { "success", "blocked", "closed", "wrong certificate", "timeout", "cancel", "download", "redirect", "short" })
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var cancel = new CancellationTokenSource();
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var profile = XrayLink.Parse($"http://127.0.0.1:{port}");
            bool download = scenario is "download" or "redirect" or "short";
            var host = download ? XrayHandshake.DownloadHost : XrayHandshake.Destination;
            var options = new SslClientAuthenticationOptions { TargetHost = host };
            if (scenario is "success" or "blocked" or "closed" || download)
                options.RemoteCertificateValidationCallback = (_, peer, _, _) => certificate.Equals(peer);
            int pid = 0;
            var probe = XrayHandshake.RunAsync(executable, profile, process => pid = process.Id, options,
                TimeSpan.FromSeconds(scenario == "timeout" ? 2 : 6), cancel.Token, download);
            try
            {
                using var socket = await listener.AcceptTcpClientAsync(timeout.Token);
                var stream = socket.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true);
                string? line = await reader.ReadLineAsync(timeout.Token);
                if (line?.StartsWith("CONNECT " + host + ":443 ", StringComparison.Ordinal) != true)
                    throw new InvalidOperationException("Probe did not use the configured proxy");
                while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
                if (scenario == "cancel") cancel.Cancel();
                if (download || scenario is "success" or "wrong certificate" or "blocked" or "closed")
                {
                    if (scenario == "success") await Task.Delay(350, timeout.Token);
                    await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), timeout.Token);
                    using var tls = new SslStream(stream, leaveInnerStreamOpen: true);
                    try
                    {
                        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, timeout.Token);
                    }
                    catch (Exception e) when (scenario == "wrong certificate" && e is IOException or AuthenticationException) { }
                    if (scenario is "success" or "blocked" or "closed")
                    {
                        using var requests = new StreamReader(tls, leaveOpen: true);
                        for (int i = 0; i < (scenario == "success" ? 2 : 1); i++)
                        {
                            if (await requests.ReadLineAsync(timeout.Token) != "GET /generate_204 HTTP/1.1")
                                throw new InvalidOperationException("Bad delay test request");
                            while (await requests.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
                            string response = scenario switch
                            {
                                "blocked" => "HTTP/1.1 200 OK\r\nContent-Length: 4\r\n\r\ndeny",
                                "closed" => "HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n",
                                _ => "HTTP/1.1 204 No Content\r\n\r\n"
                            };
                            await tls.WriteAsync(System.Text.Encoding.ASCII.GetBytes(response), timeout.Token);
                        }
                    }
                    if (download)
                    {
                        using var http = new StreamReader(tls, leaveOpen: true);
                        if (await http.ReadLineAsync(timeout.Token) != $"GET /__down?bytes={XrayHandshake.DownloadBytes} HTTP/1.1")
                            throw new InvalidOperationException("Unexpected test request");
                        while (await http.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
                        string headers = scenario switch
                        {
                            "redirect" => "HTTP/1.1 302 Found\r\nLocation: /other\r\nContent-Length: 0",
                            "short" => "HTTP/1.1 200 OK\r\nContent-Length: 0",
                            _ => $"HTTP/1.1 200 OK\r\nContent-Length: {XrayHandshake.DownloadBytes}"
                        };
                        await tls.WriteAsync(System.Text.Encoding.ASCII.GetBytes(headers + "\r\n\r\n"), timeout.Token);
                        if (scenario == "download") await tls.WriteAsync(new byte[XrayHandshake.DownloadBytes], timeout.Token);
                    }
                }
                var result = await probe;
                check(scenario switch
                {
                    "download" => result is { State: HandshakeState.Success, DownloadBits: > 0, Milliseconds: null },
                    "redirect" or "short" => result is { State: HandshakeState.Failed, DownloadBits: null },
                    "success" => result is { State: HandshakeState.Success, Milliseconds: > 0, InitialTlsMilliseconds: >= 300 }
                        && result.Milliseconds < result.InitialTlsMilliseconds,
                    "closed" => result is { State: HandshakeState.Success, Milliseconds: > 0 },
                    "blocked" => result is { State: HandshakeState.Failed, Milliseconds: null, InitialTlsMilliseconds: > 0 },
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
