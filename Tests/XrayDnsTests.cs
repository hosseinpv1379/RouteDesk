using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using RouteDesk.Core;

internal static class XrayDnsTests
{
    // Exercise the real DNS outbound with a local HTTP proxy acting as the resolver.
    // Replace only the TUN input with a loopback UDP socket. No admin rights or external DNS needed.
    public static async Task Run(string executable, Action<bool, string> check)
    {
        foreach (var mode in new[] { SplitMode.Exclude, SplitMode.Full })
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var token = timeout.Token;
            using var proxy = new TcpListener(IPAddress.Loopback, 0);
            proxy.Start();
            int port = ((IPEndPoint)proxy.LocalEndpoint).Port;
            var server = XrayLink.Parse($"http://127.0.0.1:{port}");
            var json = JsonNode.Parse(XrayConfigBuilder.Build(server, mode, [], Guid.NewGuid()))!;
            using var client = new UdpClient(AddressFamily.InterNetwork);
            int localPort;
            using (var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
                localPort = ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
            json["inbounds"]![0] = new JsonObject
            {
                ["protocol"] = "dokodemo-door", ["listen"] = "127.0.0.1", ["port"] = localPort, ["tag"] = "tun-in",
                ["settings"] = new JsonObject { ["address"] = "1.1.1.1", ["port"] = 53, ["network"] = "udp" }
            };
            using var process = Process.Start(new ProcessStartInfo(executable)
            {
                UseShellExecute = false, RedirectStandardInput = true,
                ArgumentList = { "run", "-format", "json", "-c", "stdin:" }
            })!;
            try
            {
                await process.StandardInput.WriteAsync(json.ToJsonString().AsMemory(), token);
                process.StandardInput.Close();
                var request = Convert.FromHexString("123401000001000000000000096C6F63616C686F73740000010001");
                var target = new IPEndPoint(IPAddress.Loopback, localPort);
                var accept = proxy.AcceptTcpClientAsync(token).AsTask();
                while (!accept.IsCompleted && !process.HasExited)
                {
                    await client.SendAsync(request, target, token);
                    await Task.WhenAny(accept, Task.Delay(150, token));
                }
                using var tunnel = await accept;
                var stream = tunnel.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true);
                string? line = await reader.ReadLineAsync(token);
                check(line?.StartsWith("CONNECT 1.1.1.1:53 ", StringComparison.Ordinal) == true,
                    $"{mode} sends DNS over the selected proxy");
                while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
                await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), token);
                var query = new byte[request.Length + 2];
                await stream.ReadExactlyAsync(query, token);
                check(query[1] == request.Length && query.AsSpan(4).SequenceEqual(request.AsSpan(2)),
                    $"{mode} forwards the DNS query with TCP framing");
                byte[] answer = [.. query, .. Convert.FromHexString("C00C000100010000003C00047F000001")];
                answer[1] = (byte)(answer.Length - 2);
                answer[4] = 0x81;
                answer[5] = 0x80;
                answer[9] = 1;
                await stream.WriteAsync(answer, token);
                var received = await client.ReceiveAsync(token);
                check(received.Buffer.AsSpan().SequenceEqual(answer.AsSpan(2)), $"{mode} returns DNS answers to the app");
            }
            finally
            {
                if (!process.HasExited) process.Kill();
                await process.WaitForExitAsync();
            }
        }
    }
}
