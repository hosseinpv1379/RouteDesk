using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RouteDesk.Core;
using RouteDesk.WireSock;

namespace RouteDesk.App;

internal sealed partial class MainViewModel
{
    private static XrayLinkConfig ReadXray(Profile profile) =>
        JsonSerializer.Deserialize<XrayLinkConfig>(Unprotect(profile.ProtectedConfig))
            ?? throw new ConfigException("BadXrayLink");

    public Task TestXray(Profile[] profiles, Action<Profile, XrayHandshakeResult> report, CancellationToken token) =>
        Execute("XrayHandshake", async () =>
        {
            if (!XrayReady) throw new WireSockException("XrayMissing");
            using var job = new XrayHost.KillOnCloseJob();
            // The queue and progress callbacks stay on the UI thread. Only the probes run in the pool.
            var queue = new Queue<Profile>(profiles);
            async Task Worker()
            {
                while (!token.IsCancellationRequested && queue.TryDequeue(out var profile))
                {
                    XrayHandshakeResult result;
                    try
                    {
                        result = await Task.Run(() => XrayHandshake.MeasureAsync(XrayTunnel.Executable,
                            ReadXray(profile), job.Add, token), token);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                    catch (Exception e) when (e is ConfigException or CryptographicException or JsonException or FormatException)
                    {
                        result = new(HandshakeState.InvalidConfig);
                    }
                    catch (Win32Exception) { result = new(HandshakeState.StartFailed); }
                    report(profile, result);
                }
            }
            await Task.WhenAll(Enumerable.Range(0, Math.Min(4, profiles.Length)).Select(_ => Worker()));
            if (token.IsCancellationRequested) Notice = "HandshakeCancelled";
        });
}
