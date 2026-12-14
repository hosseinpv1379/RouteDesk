using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RouteDesk.Core;
using RouteDesk.WireSock;

namespace RouteDesk.App;

internal sealed class UpdateTransport : IDisposable
{
    private const int MetadataLimit = 1024 * 1024;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(45);
    private static readonly IPAddress[] ResolverAddresses =
        [IPAddress.Parse("1.1.1.1"), IPAddress.Parse("2606:4700:4700::1111")];
    private readonly HttpClient github;
    private readonly HttpClient? resolver;
    private readonly TunnelSample? tunnel;
    private readonly WireGuardConfig? config;

    public UpdateTransport(TunnelSample? tunnel = null, WireGuardConfig? config = null)
    {
        this.tunnel = tunnel;
        this.config = config;
        if (tunnel is not null)
            resolver = Client((_, token) => Connect(ResolverAddresses, 443, token));
        github = Client(tunnel is null ? null : ConnectToGitHub);
    }

    public async Task<UpdatePackage?> Check(Version current, string asset, CancellationToken token)
    {
        using var response = await github.GetAsync(GitHubRelease.LatestApi, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        return GitHubRelease.FindUpdate(document.RootElement, current, asset);
    }

    public async Task Download(UpdatePackage package, string destination, Action<double> report, CancellationToken token)
    {
        string checksum = package.Sha256 ?? await ReadManifest(package.Checksums, Path.GetFileName(destination), token)
            .ConfigureAwait(false);
        using var response = await GetAsset(package.Download, token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long length && length != package.Size)
            throw new InvalidDataException("Unexpected RouteDesk asset size.");

        await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, useAsync: true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[131072];
        long downloaded = 0;
        int lastPercent = -1;
        int lengthRead;
        while ((lengthRead = await Read(source, buffer, token).ConfigureAwait(false)) > 0)
        {
            downloaded += lengthRead;
            if (downloaded > package.Size) throw new InvalidDataException("Unexpected RouteDesk asset size.");
            await target.WriteAsync(buffer.AsMemory(0, lengthRead), token).ConfigureAwait(false);
            hash.AppendData(buffer, 0, lengthRead);
            int percent = (int)(100 * downloaded / package.Size);
            if (percent == lastPercent) continue;
            report(percent);
            lastPercent = percent;
        }

        if (downloaded != package.Size ||
            !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(checksum)))
            throw new InvalidDataException("RouteDesk asset checksum mismatch.");
    }

    private async Task<string> ReadManifest(Uri url, string asset, CancellationToken token)
    {
        using var response = await GetAsset(url, token).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var manifest = new MemoryStream();
        byte[] buffer = new byte[4096];
        int count;
        while ((count = await Read(stream, buffer, token).ConfigureAwait(false)) > 0)
        {
            if (manifest.Length + count > 64 * 1024) throw new InvalidDataException("Oversized checksums file.");
            manifest.Write(buffer, 0, count);
        }
        return GitHubRelease.ReadChecksum(Encoding.UTF8.GetString(manifest.ToArray()).TrimStart('\uFEFF'), asset);
    }

    private async Task<HttpResponseMessage> GetAsset(Uri url, CancellationToken token)
    {
        for (int redirect = 0; redirect <= 5; redirect++)
        {
            if (url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length != 0 ||
                url.IdnHost is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com"))
                throw new InvalidDataException("Unexpected GitHub download endpoint.");

            var response = await github.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return response;
            using (response)
            {
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
                    response.Headers.Location is not { } location)
                    throw new HttpRequestException("GitHub download failed.", null, response.StatusCode);

                url = new Uri(url, location);
            }
        }
        throw new InvalidDataException("Too many GitHub download redirects.");
    }

    private static HttpClient Client(Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? connect)
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ConnectCallback = connect,
            ConnectTimeout = TimeSpan.FromSeconds(25)
        })
        {
            Timeout = ReadTimeout,
            MaxResponseContentBufferSize = MetadataLimit
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("vipnetworkvpn-Update/1.0");
        return client;
    }

    private static async Task<int> Read(Stream stream, byte[] buffer, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(ReadTimeout);
        return await stream.ReadAsync(buffer.AsMemory(), deadline.Token).ConfigureAwait(false);
    }

    private async ValueTask<Stream> ConnectToGitHub(SocketsHttpConnectionContext context, CancellationToken token)
    {
        string host = context.DnsEndPoint.Host;
        foreach (var family in config!.InterfaceAddresses.Select(address => address.AddressFamily).Distinct())
        {
            string query = family == AddressFamily.InterNetwork ? "A" : "AAAA";
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://cloudflare-dns.com/dns-query?name={Uri.EscapeDataString(host)}&type={query}");
            request.Headers.Accept.ParseAdd("application/dns-json");
            using var response = await resolver!.SendAsync(request, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            if (!document.RootElement.TryGetProperty("Answer", out var answers)) continue;

            var destinations = new List<IPAddress>();
            foreach (var answer in answers.EnumerateArray())
            {
                if (IPAddress.TryParse(answer.GetProperty("data").GetString(), out var address) &&
                    address.AddressFamily == family)
                    destinations.Add(address);
            }
            try { return await Connect(destinations, context.DnsEndPoint.Port, token).ConfigureAwait(false); }
            catch (SocketException) when (!token.IsCancellationRequested) { }
        }
        throw new SocketException((int)SocketError.HostUnreachable);
    }

    private async ValueTask<Stream> Connect(IEnumerable<IPAddress> destinations, int port, CancellationToken token)
    {
        foreach (var address in destinations.Where(config!.CanProbe))
        {
            Socket? socket = null;
            try
            {
                token.ThrowIfCancellationRequested();
                socket = TunnelTelemetry.OpenBoundSocket(tunnel!.Properties, config.InterfaceAddresses, address.AddressFamily);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(8));
                await socket.ConnectAsync(new IPEndPoint(address, port), deadline.Token).ConfigureAwait(false);
                var stream = new NetworkStream(socket, ownsSocket: true);
                socket = null;
                return stream;
            }
            catch (SocketException) when (!token.IsCancellationRequested) { }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            finally { socket?.Dispose(); }
        }
        throw new SocketException((int)SocketError.HostUnreachable);
    }

    public void Dispose()
    {
        github.Dispose();
        resolver?.Dispose();
    }
}
