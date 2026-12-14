using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using RouteDesk.Core;
using RouteDesk.WireSock;

namespace RouteDesk.App;

internal sealed partial class MainViewModel
{
    private static readonly HttpClient SubscriptionClient = CreateSubscriptionClient();

    private static HttpClient CreateSubscriptionClient()
    {
        var client = new HttpClient(new HttpClientHandler { UseCookies = false, AutomaticDecompression = System.Net.DecompressionMethods.All });
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"vipnetworkvpn/{AppVersion}");
        return client;
    }

    public Task AddSubscription(string name, string url) => Execute("AddSubscription", async () =>
    {
        if (!XrayArchitectureSupported) throw new ConfigException("UnsupportedXrayArchitecture");
        var uri = XraySubscriptionParser.ValidateUrl(url);
        var subscription = new XraySubscription
        {
            Name = string.IsNullOrWhiteSpace(name) ? uri.Host : ValidateName(name),
            ProtectedUrl = Protect(uri.AbsoluteUri)
        };
        // The subscription is kept only after its first download succeeds.
        int skipped = await RefreshCore(subscription);
        Settings.Subscriptions.Add(subscription);
        Save();
        Notice = skipped > 0 ? "SubscriptionAddedSkipped" : "SubscriptionAdded";
    });

    public Task RefreshSubscription(XraySubscription subscription) => Execute("RefreshSubscription", async () =>
    {
        int skipped = await RefreshCore(subscription);
        Save();
        Notice = skipped > 0 ? "SubscriptionUpdatedSkipped" : "SubscriptionUpdated";
    });

    public Task RefreshAllSubscriptions() => Execute("RefreshSubscription", async () =>
    {
        int failed = 0, skipped = 0;
        foreach (var subscription in Settings.Subscriptions.ToArray())
        {
            try { skipped += await RefreshCore(subscription); }
            catch (Exception e) when (e is ConfigException or WireSockException or FormatException or System.Security.Cryptography.CryptographicException) { failed++; }
        }
        Save();
        if (failed > 0) throw new WireSockException("SubscriptionSomeFailed");
        Notice = skipped > 0 ? "SubscriptionUpdatedSkipped" : "SubscriptionUpdated";
    });

    public Task DeleteSubscription(XraySubscription subscription) => Execute("DeleteSubscription", () =>
    {
        Settings.Subscriptions.Remove(subscription);
        Settings.Profiles.RemoveAll(profile => profile.SubscriptionId == subscription.Id);
        if (SelectedXray is { } selected && !Settings.Profiles.Contains(selected))
            SelectXrayCore(XrayProfiles.FirstOrDefault());
        else
            Save();
    });

    /// <summary>Downloads the subscription and replaces its servers. Returns how many entries were skipped.</summary>
    private async Task<int> RefreshCore(XraySubscription subscription)
    {
        var content = await XraySubscriptionParser.DownloadAsync(SubscriptionClient, Unprotect(subscription.ProtectedUrl));
        // Prepare all protected profiles before replacing the old list. The caller saves once,
        // after the subscription, profiles and selection have all been updated.
        var replacements = content.Servers.Select(config => XrayProfile(config, subscription.Id)).ToArray();
        if (SelectedXray is null || SelectedXray.SubscriptionId == subscription.Id)
        {
            var previous = SelectedXray;
            SelectedXray = replacements.FirstOrDefault(profile => profile.Name == previous?.Name) ?? replacements[0];
            Settings.SelectedXrayId = SelectedXray.Id;
        }
        Settings.Profiles.RemoveAll(profile => profile.SubscriptionId == subscription.Id);
        Settings.Profiles.AddRange(replacements);
        subscription.Usage = content.Usage;
        subscription.UpdatedUtc = DateTimeOffset.UtcNow;
        subscription.ServerCount = replacements.Length;
        return content.Skipped;
    }
}
