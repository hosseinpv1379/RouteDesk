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

    // Cache only the protocol label for the lifetime of the profile. Never persist decrypted fields.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Profile, string> ProtocolLabels = new();

    public static string ProtocolLabel(Profile profile) => ProtocolLabels.GetValue(profile, static server =>
    {
        try
        {
            return ReadXray(server).Protocol switch
            {
                XrayProtocol.Vless => "VLESS",
                XrayProtocol.Vmess => "VMess",
                XrayProtocol.Hysteria => "Hysteria 2",
                XrayProtocol.Masque => "MASQUE",
                XrayProtocol.Http => "HTTP",
                XrayProtocol.Socks => "SOCKS",
                XrayProtocol.Trojan => "Trojan",
                XrayProtocol.Shadowsocks => "Shadowsocks",
                XrayProtocol.WireGuard => "WireGuard",
                _ => "Xray"
            };
        }
        catch (Exception e) when (e is ConfigException or CryptographicException or JsonException or FormatException)
        {
            return "—";
        }
    });

    public Task TestXray(Profile[] profiles, Action<Profile, XrayHandshakeResult> report, CancellationToken token, bool download = false) =>
        Execute("XrayHandshake", async () =>
        {
            if (!XrayReady) throw new WireSockException("XrayMissing");
            if (download && profiles.Length != 1) throw new ConfigException("SelectXrayServerFirst");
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
                        result = await Task.Run(() => download
                            ? XrayHandshake.DownloadAsync(XrayTunnel.Executable, ReadXray(profile), job.Add, token)
                            : XrayHandshake.MeasureAsync(XrayTunnel.Executable, ReadXray(profile), job.Add, token), token);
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
            var budget = XrayResources.Current(Settings.XrayResources, !Status.Offline);
            await Task.WhenAll(Enumerable.Range(0, Math.Min(budget.ProbeWorkers, profiles.Length)).Select(_ => Worker()));
            if (token.IsCancellationRequested) Notice = "HandshakeCancelled";
        });
}
