using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RouteDesk.Core;
using RouteDesk.WireSock;
using Serilog;

namespace RouteDesk.App;

internal sealed record AppUpdateProgress(string Label, double? Percent = null);
internal sealed record PreparedAppUpdate(UpdateInstallation Installation, string File);

internal sealed partial class MainViewModel
{
    public static Version AppVersion
    {
        get
        {
            var version = typeof(MainViewModel).Assembly.GetName().Version!;
            return new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
        }
    }

    public async Task<PreparedAppUpdate?> DownloadUpdate(Profile? via, Func<UpdatePackage, bool> approve,
        IProgress<AppUpdateProgress> progress, CancellationToken token)
    {
        PreparedAppUpdate? prepared = null;
        string? staging = null;
        await Execute("AppUpdate", async () =>
        {
            try
            {
                var installation = UpdateInstallation.Current();
                prepared = await WithUpdateRoute(via, async transport =>
                {
                    progress.Report(new("UpdateChecking"));
                    var package = await transport.Check(AppVersion, installation.AssetName, token);
                    if (package is null)
                    {
                        Notice = "UpdateCurrent";
                        return null;
                    }
                    token.ThrowIfCancellationRequested();
                    if (!approve(package))
                    {
                        Notice = "UpdateCancelled";
                        return null;
                    }

                    staging = Path.Combine(dataDirectory, $"Update-{Guid.NewGuid():N}");
                    Directory.CreateDirectory(staging);
                    string target = Path.Combine(staging, installation.AssetName);
                    progress.Report(new("UpdateDownloading", 0));
                    await transport.Download(package, target,
                        percent => progress.Report(new("UpdateDownloading", percent)), token);
                    return new PreparedAppUpdate(installation, target);
                }, progress, token);
                token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                prepared = null;
                Notice = "UpdateCancelled";
            }
            catch (Exception e) when (e is HttpRequestException or SocketException or NetworkInformationException or OperationCanceledException)
            {
                throw new WireSockException(via is null ? "UpdateDirectFailed" : "UpdateTunnelFailed");
            }
            catch (Exception e) when (e is InvalidDataException or JsonException or KeyNotFoundException)
            {
                throw new WireSockException("UpdateInvalid");
            }
            finally
            {
                if (prepared is null && staging is not null) DeleteUpdateDirectory(staging);
            }
        });
        return prepared;
    }

    public async Task<bool> LaunchUpdate(PreparedAppUpdate update)
    {
        bool started = false;
        await Execute("AppUpdate", async () =>
        {
            try
            {
                await update.Installation.Start(update.File);
                started = true;
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 1223)
            {
                Notice = "UpdateCancelled";
            }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException)
            {
                throw new WireSockException("UpdateLaunchFailed");
            }
            finally
            {
                if (!started) DeleteUpdateDirectory(Path.GetDirectoryName(update.File)!);
            }
        });
        return started;
    }

    private async Task<PreparedAppUpdate?> WithUpdateRoute(Profile? via, Func<UpdateTransport, Task<PreparedAppUpdate?>> download,
        IProgress<AppUpdateProgress> progress, CancellationToken token)
    {
        if (via?.Engine == ProfileEngine.Xray) throw new WireSockException("XrayUpdateRouteUnsupported");
        // The installer replaces the running xray.exe, so an Xray session must end first.
        if (xray is not null) throw new WireSockException("XrayDisconnectBeforeUpdate");
        var client = via is null ? cli : RequireCli();
        if (client is null)
        {
            using var direct = new UpdateTransport();
            return await download(direct);
        }

        SetStatus(await client.Status());
        if (Status.State == TunnelState.Connected) await RecoverTelemetry();
        if (!Status.Offline && (Status.State != TunnelState.Connected || activeTelemetry is null))
            throw new WireSockException("UpdateUnmanagedTunnel");

        var previous = activeTelemetry;
        var config = via is null ? null : WireGuardConfig.Parse(Unprotect(via.ProtectedConfig));
        string? temporary = null;
        string? text = null;
        if (config is not null)
        {
            string executable = Environment.ProcessPath ?? throw new WireSockException("UpdateTunnelFailed");
            text = config.Render(SplitMode.Include, [executable]);
        }

        bool attemptedTemporaryConnect = false;
        try
        {
            token.ThrowIfCancellationRequested();
            if (previous is not null)
            {
                progress.Report(new("UpdateSwitchingRoute"));
                await client.Disconnect();
                SetStatus(new(TunnelState.Disconnected));
            }

            if (config is null)
            {
                using var direct = new UpdateTransport();
                return await download(direct);
            }

            progress.Report(new("UpdateConnectingTunnel"));
            await DeleteStoredUpdateProfile(client);
            var id = Guid.NewGuid();
            string name = UpdateProfileName(id);
            if (await client.HasProfile(name)) throw new WireSockException("NameCollision");
            temporary = name;
            Settings.PendingUpdateProfileId = id;
            Save();
            await ImportWireSockProfile(client, name, text!);
            token.ThrowIfCancellationRequested();
            attemptedTemporaryConnect = true;
            await client.Connect(name, Settings.KillSwitch || previous?.NetworkLock == true, virtualAdapter: true);
            SetStatus(await client.Status());
            if (Status.State != TunnelState.Connected) throw new WireSockException("UpdateTunnelFailed");
            using var transport = new UpdateTransport(await WaitForUpdateAdapter(name, config, token), config);
            return await download(transport);
        }
        finally
        {
            if (temporary is not null || previous is not null)
            {
                progress.Report(new("UpdateRestoringRoute"));
                try { await RestoreUpdateRoute(client, temporary, attemptedTemporaryConnect, previous); }
                catch (Exception e) when (e is WireSockException or Win32Exception or IOException)
                {
                    throw new WireSockException("UpdateRestoreFailed");
                }
            }
        }
    }

    private static async Task<TunnelSample> WaitForUpdateAdapter(string name, WireGuardConfig config, CancellationToken token)
    {
        for (int attempt = 0; attempt < 12; attempt++)
        {
            token.ThrowIfCancellationRequested();
            var sample = await Task.Run(() => TunnelTelemetry.Read(name, config.InterfaceAddresses, allowSharedName: true), token);
            if (sample is not null) return sample;
            await Task.Delay(TimeSpan.FromMilliseconds(500), token);
        }
        throw new WireSockException("UpdateTunnelFailed");
    }

    private async Task RestoreUpdateRoute(Cli client, string? temporary, bool attemptedTemporaryConnect, ActiveTelemetry? previous)
    {
        try
        {
            if (attemptedTemporaryConnect && !(await client.Status()).Offline)
                await client.Disconnect();
            if (temporary is not null) await DeleteStoredUpdateProfile(client);
        }
        finally
        {
            SetStatus(await client.Status());
            if (previous is not null && Status.Offline)
            {
                try { await client.Connect(previous.Profile.WireSockName, previous.NetworkLock, previous.UsesVirtualAdapter); }
                finally { SetStatus(await client.Status()); }
                if (Status.State != TunnelState.Connected) throw new WireSockException("UpdateRestoreFailed");
                activeTelemetry = new(previous.Profile, previous.Config, previous.UsesVirtualAdapter,
                    previous.AllowSharedName, previous.NetworkLock);
            }
            if (attemptedTemporaryConnect && (previous is null ? !Status.Offline : activeTelemetry is null))
                throw new WireSockException("UpdateRestoreFailed");
        }
    }

    private static string UpdateProfileName(Guid id) => $"RouteDesk_Update_{id:N}";

    private async Task DeleteStoredUpdateProfile(Cli client)
    {
        if (Settings.PendingUpdateProfileId is not Guid id) return;
        await client.Delete(UpdateProfileName(id));
        Settings.PendingUpdateProfileId = null;
        Save();
    }

    private async Task ClearInterruptedUpdate(Cli client)
    {
        try { await DeleteStoredUpdateProfile(client); }
        catch (Exception e) when (e is WireSockException or Win32Exception or IOException or UnauthorizedAccessException)
        {
            Log.Warning("Could not remove the temporary update profile");
        }
    }

    private static void DeleteUpdateDirectory(string directory)
    {
        try { Directory.Delete(directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
