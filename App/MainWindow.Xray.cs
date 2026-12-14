using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Shapes;
using RouteDesk.Core;
using RouteDesk.WireSock;

namespace RouteDesk.App;

// The Xray tab has its own servers, subscriptions, app list and connect button, separate from WireGuard.
internal sealed partial class MainWindow
{
    private bool XrayPage => page == "Xray";

    private bool NeedsXrayRoutes => vm.XrayRoutes is { Mode: SplitMode.Include, Paths.Count: 0 };

    private bool XrayCanConnect => !vm.Busy && vm.XrayReady && vm.Status.Offline && vm.SelectedXray is not null && !NeedsXrayRoutes;

    /// <summary>Routes picked in the app pickers go to the list of the page they were opened from.</summary>
    private Task AddRoutes(IReadOnlyList<string> paths) => XrayPage ? vm.AddXrayPaths(paths) : vm.AddPaths(paths);

    private IReadOnlyList<string> CurrentRoutes => XrayPage ? vm.XrayRoutes.Paths : vm.Selected?.Paths ?? (IReadOnlyList<string>)Array.Empty<string>();

    private void XrayTab()
    {
        if (!vm.XrayArchitectureSupported)
        {
            var unsupported = Card();
            unsupported.Children.Add(EmptyState("", "XrayTab", "UnsupportedXrayArchitecture"));
            return;
        }

        var hero = new StackPanel();
        hero.Children.Add(Text(L("ConnectionStatus"), 13, muted, FontWeights.SemiBold));
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 13) };
        statusDot = new Ellipse { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 10, 0) };
        statusRow.Children.Add(statusDot);
        state = Text("", 30, ink, FontWeights.SemiBold);
        AutomationProperties.SetLiveSetting(state, AutomationLiveSetting.Polite);
        statusRow.Children.Add(state);
        hero.Children.Add(statusRow);
        connectionAction = MakeButton("Connect", XrayPrimaryAction, true);
        connectionAction.MinHeight = 46;
        connectionAction.MinWidth = 142;
        hero.Children.Add(Row(connectionAction, MakeButton("Check", () => Act(vm.Recheck))));
        xrayServer = Text("", 13, muted);
        xrayHint = Text("", 13, muted);
        hero.Children.Add(xrayServer);
        hero.Children.Add(xrayHint);
        Paragraph(hero, L(XrayNoteKey));
        var heroCard = Tile(hero, theme.Hero, new Thickness(22, 16, 22, 16));
        heroCard.Margin = new Thickness(0, 0, 0, 13);
        body.Children.Add(heroCard);

        XrayServers();
        XraySubscriptions();
        XrayRoutesCard();
    }

    private TextBlock? xrayServer, xrayHint;

    private void UpdateXrayDetails()
    {
        if (xrayServer is null || xrayHint is null) return;
        string? name = vm.ActiveXrayName ?? vm.SelectedXray?.Name;
        xrayServer.Text = name is null ? L("XrayNoServer")
            : string.Format(CultureInfo.CurrentCulture, L("XraySelectedServer"), name);
        xrayHint.Text = vm.XrayActive ? L("XrayReconnectNote")
            : !vm.Status.Offline ? L(vm.Status.State == RouteDesk.WireSock.TunnelState.Connected ? "XrayWireGuardActive" : "CheckOrDisconnect")
            : NeedsXrayRoutes ? L("XrayChooseApps") : "";
        xrayHint.Visibility = xrayHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private Task XrayPrimaryAction()
    {
        if (vm.XrayActive) return Act(vm.Disconnect);
        return XrayCanConnect ? ConnectXrayWithConsent() : Task.CompletedTask;
    }

    private async Task ConnectXrayWithConsent()
    {
        if (!vm.Settings.XrayUdpRiskAccepted)
        {
            if (!Confirm("XrayUdpRisk")) return;
            await Act(vm.AcceptXrayUdpRisk, rebuild: false);
            if (!vm.Settings.XrayUdpRiskAccepted) return;
        }
        await Act(vm.ConnectXray);
    }

    private readonly Dictionary<Guid, XrayHandshakeResult> handshakeResults = new();

    private string HandshakeText(XrayHandshakeResult result) => result.State switch
    {
        HandshakeState.Success => string.Format(CultureInfo.CurrentCulture, L("HandshakeSuccess"), result.Milliseconds),
        HandshakeState.Timeout => L("HandshakeTimeout"),
        HandshakeState.InvalidConfig => L("HandshakeInvalid"),
        HandshakeState.StartFailed => L("HandshakeStartFailed"),
        _ => L("HandshakeFailed")
    };

    private Task RunHandshakes(Profile[] profiles, Dictionary<Guid, TextBlock> rows, TextBlock summary)
    {
        if (profiles.Length == 0 || vm.Busy) return Task.CompletedTask;
        using var cancellation = new CancellationTokenSource();
        var dialog = Dialog("HandshakeTitle", 530, 230, out var fields);
        dialog.SizeToContent = SizeToContent.Height;
        var message = Text(L("HandshakeTitle"), 15, ink, FontWeights.SemiBold);
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        fields.Children.Add(message);
        var bar = new ProgressBar
        {
            Maximum = profiles.Length, Height = 8, Foreground = theme.Accent, Background = theme.Inset,
            FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 12, 0, 12)
        };
        AutomationProperties.SetName(bar, L("HandshakeTitle"));
        fields.Children.Add(bar);
        var latest = Text(profiles.Length == 1 ? profiles[0].Name : "", 14, muted);
        fields.Children.Add(latest);
        var cancel = MakeButton("Cancel", () => { cancellation.Cancel(); return Task.CompletedTask; });
        cancel.IsCancel = true;
        fields.Children.Add(Row(cancel));
        bool finished = false;
        int completed = 0, successes = 0;
        string ProgressText() => string.Format(CultureInfo.CurrentCulture, L("HandshakeProgress"),
            completed, profiles.Length, successes);
        dialog.Closing += (_, args) =>
        {
            if (finished) return;
            args.Cancel = true;
            cancellation.Cancel();
            cancel.IsEnabled = false;
        };
        dialog.Loaded += async (_, _) =>
        {
            foreach (var profile in profiles)
            {
                handshakeResults.Remove(profile.Id);
                rows[profile.Id].Text = "";
            }
            message.Text = ProgressText();
            try
            {
                await vm.TestXray(profiles, (profile, result) =>
                {
                    handshakeResults[profile.Id] = result;
                    if (result.State == HandshakeState.Success) successes++;
                    bar.Value = ++completed;
                    message.Text = ProgressText();
                    latest.Text = profile.Name + "  ·  " + HandshakeText(result);
                    SetHandshakeRow(rows[profile.Id], result);
                }, cancellation.Token);
                summary.Text = vm.IsError ? "" : profiles.Length == 1 && completed == 1 ? latest.Text : ProgressText();
            }
            finally
            {
                finished = true;
                dialog.Close();
            }
        };
        dialog.ShowDialog();
        return Task.CompletedTask;
    }

    private void SetHandshakeRow(TextBlock row, XrayHandshakeResult result)
    {
        row.Text = HandshakeText(result);
        AutomationProperties.SetLiveSetting(row, AutomationLiveSetting.Polite);
        row.Foreground = result.State == HandshakeState.Success ? theme.Accent : theme.Alert;
    }

    private void XrayServers()
    {
        var card = Card();
        Heading(card, "XrayServers");
        card.Children.Add(Row(MakeButton("AddSubscription", AddSubscription, true),
            MakeButton("ImportXrayLinks", ImportXrayLinks), MakeButton("ImportXrayFile", ImportXrayFile)));
        var servers = vm.XrayProfiles.ToArray();
        var ids = servers.Select(server => server.Id).ToHashSet();
        foreach (var id in handshakeResults.Keys.Where(id => !ids.Contains(id)).ToArray()) handshakeResults.Remove(id);
        if (servers.Length == 0)
        {
            card.Children.Add(EmptyState("", "XrayNoServers", "XrayImportHint"));
            return;
        }
        var names = vm.Settings.Subscriptions.ToDictionary(item => item.Id, item => item.Name);
        var rows = new Dictionary<Guid, TextBlock>();
        var list = MakeList(servers.Select(profile =>
        {
            string label = profile.SubscriptionId is Guid id && names.TryGetValue(id, out string? group)
                ? profile.Name + "  ·  " + group : profile.Name;
            var panel = new WrapPanel();
            var result = Text("", 13, muted, FontWeights.SemiBold);
            result.Margin = new Thickness(0, 0, 10, 0);
            rows[profile.Id] = result;
            if (handshakeResults.TryGetValue(profile.Id, out var previous)) SetHandshakeRow(result, previous);
            panel.Children.Add(result);
            panel.Children.Add(Text(label, 14, ink));
            var item = new ListBoxItem { Content = panel, Tag = profile };
            AutomationProperties.SetName(item, label);
            return item;
        }).ToArray(), 240);
        list.SelectedIndex = Array.FindIndex(servers, profile => ReferenceEquals(profile, vm.SelectedXray));
        list.SelectionChanged += async (_, _) =>
        {
            if (list.SelectedItem is ListBoxItem { Tag: Profile profile } && !ReferenceEquals(profile, vm.SelectedXray))
                await Act(() => vm.SelectXray(profile), rebuild: false);
        };
        AutomationProperties.SetName(list, L("XrayServers"));
        card.Children.Add(list);
        var delete = MakeButton("Delete", async () =>
        {
            if (list.SelectedItem is ListBoxItem { Tag: Profile profile } && Confirm("DeleteConfirm"))
                await Act(() => vm.DeleteXray(profile));
        });
        var summary = Text("", 14, ink, FontWeights.SemiBold);
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        var single = MakeButton("HandshakeOne", () => vm.SelectedXray is { } selected
            ? RunHandshakes([selected], rows, summary) : Task.CompletedTask, true);
        var all = MakeButton("HandshakeAll", () => RunHandshakes(servers, rows, summary));
        single.IsEnabled = all.IsEnabled = vm.XrayReady;
        card.Children.Add(Row(single, all, delete));
        card.Children.Add(summary);
        Paragraph(card, L("HandshakeNote"));
    }

    private void XraySubscriptions()
    {
        if (vm.Settings.Subscriptions.Count == 0) return;
        var card = Card(new Thickness(0, 13, 0, 0));
        Heading(card, "Subscriptions");
        foreach (var subscription in vm.Settings.Subscriptions.ToArray())
        {
            var line = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var buttons = Row(MakeButton("Update", () => Act(() => vm.RefreshSubscription(subscription))),
                MakeButton("Delete", async () =>
                {
                    if (Confirm("DeleteSubscriptionConfirm")) await Act(() => vm.DeleteSubscription(subscription));
                }));
            DockPanel.SetDock(buttons, Dock.Right);
            line.Children.Add(buttons);
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(Text(subscription.Name, 14, ink, FontWeights.SemiBold));
            string updated = subscription.UpdatedUtc is { } time
                ? time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : L("UnknownMetric");
            info.Children.Add(Text(string.Format(CultureInfo.CurrentCulture, L("SubscriptionInfo"), subscription.ServerCount, updated), 12, muted));
            line.Children.Add(info);
            card.Children.Add(line);
        }
        if (vm.Settings.Subscriptions.Count > 1) card.Children.Add(Row(MakeButton("UpdateAll", () => Act(vm.RefreshAllSubscriptions))));
    }

    private void XrayRoutesCard()
    {
        var routes = vm.XrayRoutes;
        var card = Card(new Thickness(0, 13, 0, 0));
        Heading(card, "XrayApps");
        Paragraph(card, L("XrayAppsNote"));
        card.Children.Add(Choices([L("IncludeShort"), L("ExcludeShort")], (int)routes.Mode,
            pick => Act(() => vm.SetXrayMode((SplitMode)pick))));
        Paragraph(card, L(routes.Mode == SplitMode.Include ? "Include" : "Exclude"));
        card.Children.Add(Row(MakeButton("ScanSystem", PickDetected, true), MakeButton("AddApp", PickApps),
            MakeButton("AddFolder", PickFolder), MakeButton("Running", PickRunning)));
        Paragraph(card, L("Drop"));
        var list = MakeList(routes.Paths, 170);
        AutomationProperties.SetName(list, L("XrayApps"));
        list.FlowDirection = FlowDirection.LeftToRight;
        list.AllowDrop = true;
        list.DragOver += (_, args) =>
        {
            args.Effects = !vm.Busy && args.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            args.Handled = true;
        };
        list.Drop += async (_, args) =>
        {
            if (args.Data.GetData(DataFormats.FileDrop) is string[] paths) await Act(() => vm.AddXrayPaths(paths));
        };
        card.Children.Add(list);
        var remove = MakeButton("Remove", async () =>
        {
            if (list.SelectedItem is string path) await Act(() => vm.RemoveXrayPath(path));
        });
        remove.IsEnabled = false;
        list.SelectionChanged += (_, _) => remove.IsEnabled = list.SelectedIndex >= 0;
        card.Children.Add(Row(remove));
    }

    private async Task ImportXrayFile()
    {
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Xray (*.json, *.jsonc, *.txt)|*.json;*.jsonc;*.txt|All files (*.*)|*.*"
        };
        if (picker.ShowDialog(this) == true) await Act(() => vm.ImportXrayFile(picker.FileName));
    }

    private async Task ImportXrayLinks()
    {
        var dialog = Dialog("ImportXrayLinks", 680, 460, out var fields);
        Paragraph(fields, L("XrayLinksNote"));
        Paragraph(fields, L("XrayLinkPrivacy"));
        var links = Input("", 180);
        links.MaxLength = XraySubscriptionParser.MaxBytes;
        links.TextWrapping = TextWrapping.Wrap;
        links.FlowDirection = FlowDirection.LeftToRight;
        fields.Children.Add(links);
        if (ConfirmDialog(dialog, fields)) await Act(() => vm.ImportXray(links.Text));
    }

    private async Task AddSubscription()
    {
        var dialog = Dialog("AddSubscription", 630, 390, out var fields);
        Paragraph(fields, L("SubscriptionNote"));
        Heading(fields, "Name");
        var name = Input("", 36);
        name.MaxLength = 70;
        fields.Children.Add(name);
        Heading(fields, "SubscriptionUrl");
        var url = Input("", 36);
        url.MaxLength = 2048;
        url.FlowDirection = FlowDirection.LeftToRight;
        fields.Children.Add(url);
        if (ConfirmDialog(dialog, fields)) await Act(() => vm.AddSubscription(name.Text, url.Text));
    }
}
