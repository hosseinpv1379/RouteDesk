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
    private bool XrayPage => page is "Xray" or "XrayApps" or "Subscriptions";

    private bool NeedsXrayRoutes => vm.XrayRoutes is { Mode: SplitMode.Include, Paths.Count: 0 };

    private bool XrayCanConnect => !vm.Busy && vm.XrayReady && vm.Status.Offline && vm.SelectedXray is not null && !NeedsXrayRoutes;

    /// <summary>Routes picked in the app pickers go to the list of the page they were opened from.</summary>
    private Task AddRoutes(IReadOnlyList<string> paths) => XrayPage ? vm.AddXrayPaths(paths) : vm.AddPaths(paths);

    private IReadOnlyList<string> CurrentRoutes => XrayPage ? vm.XrayRoutes.Paths : vm.Selected?.Paths ?? (IReadOnlyList<string>)Array.Empty<string>();

    private void XrayTab()
    {
        if (!vm.XrayArchitectureSupported)
        {
            Card().Children.Add(EmptyState("\uE7BA", "XrayTab", "UnsupportedXrayArchitecture"));
            return;
        }

        switch (page)
        {
            case "Subscriptions": XraySubscriptions(); break;
            case "XrayApps": XrayRoutesCard(); break;
            default: XrayServers(); break;
        }
    }

    private string XrayActionKey => vm.XrayActive ? "Disconnect" :
        vm.SelectedXray is null ? "ImportXrayLinks" : NeedsXrayRoutes ? "ChooseRoutes" : "Connect";

    private void XrayStatusBar(DockPanel area)
    {
        var strip = new DockPanel { Margin = new Thickness(22, 10, 16, 10) };
        connectionAction = MakeButton("Connect", XrayPrimaryAction, true);
        connectionAction.MinWidth = 142;
        connectionAction.MinHeight = 44;
        DockPanel.SetDock(connectionAction, Dock.Right);
        strip.Children.Add(connectionAction);
        var check = ToolbarIcon("Check", "\uE72C", () => Act(vm.Recheck));
        DockPanel.SetDock(check, Dock.Right);
        strip.Children.Add(check);
        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var line = new DockPanel();
        statusDot = new Ellipse { Width = 9, Height = 9, Margin = new Thickness(0, 0, 9, 0) };
        line.Children.Add(statusDot);
        state = Text("", 16, ink, FontWeights.SemiBold);
        AutomationProperties.SetLiveSetting(state, AutomationLiveSetting.Polite);
        line.Children.Add(state);
        xrayServer = Text("", 14, muted);
        xrayServer.VerticalAlignment = VerticalAlignment.Center;
        xrayServer.TextWrapping = TextWrapping.NoWrap;
        xrayServer.TextTrimming = TextTrimming.CharacterEllipsis;
        xrayServer.Margin = new Thickness(14, 0, 0, 0);
        line.Children.Add(xrayServer);
        details.Children.Add(line);
        xrayHint = Text("", 13, muted);
        details.Children.Add(xrayHint);
        strip.Children.Add(details);
        var bar = new Border { Background = theme.Panel, BorderBrush = theme.Line, BorderThickness = new Thickness(0, 1, 0, 0), Child = strip };
        DockPanel.SetDock(bar, Dock.Bottom);
        area.Children.Add(bar);
    }

    private TextBlock? xrayServer, xrayHint;

    private void UpdateXrayDetails()
    {
        if (xrayServer is null || xrayHint is null) return;
        string? name = vm.ActiveXrayName ?? vm.SelectedXray?.Name;
        xrayServer.Text = name is null ? L("XrayNoServer")
            : string.Format(CultureInfo.CurrentCulture, L("XraySelectedServer"), name);
        xrayHint.Text = !vm.XrayReady ? L("XrayMissing") : vm.XrayActive ? L("XrayReconnectNote")
            : !vm.Status.Offline ? L(vm.Status.State == RouteDesk.WireSock.TunnelState.Connected ? "XrayWireGuardActive" : "CheckOrDisconnect")
            : vm.SelectedXray is null ? "" : NeedsXrayRoutes ? L("XrayChooseApps") : L(vm.XrayRoutes.Mode switch { SplitMode.Include => "XrayInclude", SplitMode.Exclude => "Exclude", _ => "FullShort" });
        if (vm.XrayActive && vm.XrayRate is { } rate)
        {
            var total = vm.XrayTotal;
            xrayHint.Text = $"{L("TunTraffic")}   ↓ {Speed(rate.DownloadBits)}    ↑ {Speed(rate.UploadBits)}    ∑ {Bytes(total.Received + total.Sent)}";
        }
        xrayHint.ToolTip = vm.XrayActive ? L("TunScope") : null;
        xrayHint.Visibility = xrayHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private Task XrayPrimaryAction()
    {
        if (vm.XrayActive) return Act(vm.Disconnect, rebuild: page != "Xray");
        if (!vm.Status.Offline) return Task.CompletedTask;
        if (vm.SelectedXray is null) return ImportXrayLinks();
        if (NeedsXrayRoutes) return page == "XrayApps" ? PickApps() : Navigate("XrayApps");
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
        await Act(vm.ConnectXray, rebuild: page != "Xray");
    }

    private readonly Dictionary<Guid, double> downloads = new();
    private readonly Dictionary<Guid, XrayHandshakeResult> handshakeResults = new();

    private string HandshakeText(XrayHandshakeResult result) => result.State switch
    {
        HandshakeState.Success => string.Format(CultureInfo.CurrentCulture, L("HandshakeSuccess"), result.Milliseconds),
        HandshakeState.Timeout => L("HandshakeTimeout"),
        HandshakeState.InvalidConfig => L("HandshakeInvalid"),
        HandshakeState.StartFailed => L("HandshakeStartFailed"),
        _ => L("HandshakeFailed")
    };

    private Task RunHandshakes(Profile[] profiles, TextBlock summary, bool download = false)
    {
        if (profiles.Length == 0 || vm.Busy) return Task.CompletedTask;
        using var cancellation = new CancellationTokenSource();
        string title = download ? "DownloadTest" : "HandshakeTitle";
        var dialog = Dialog(title, 530, 230, out var fields);
        dialog.SizeToContent = SizeToContent.Height;
        var message = Text(L(title), 15, ink, FontWeights.SemiBold);
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        fields.Children.Add(message);
        var bar = new ProgressBar
        {
            Maximum = profiles.Length, Height = 8, Foreground = theme.Accent, Background = theme.Inset,
            FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(0, 12, 0, 12)
        };
        AutomationProperties.SetName(bar, L(title));
        fields.Children.Add(bar);
        var latest = Text(profiles.Length == 1 ? profiles[0].Name : "", 14, muted);
        fields.Children.Add(latest);
        var cancel = MakeButton("Cancel", () => { cancellation.Cancel(); return Task.CompletedTask; });
        cancel.IsCancel = true;
        fields.Children.Add(Row(cancel));
        bool finished = false;
        int completed = 0, successes = 0;
        if (download) bar.IsIndeterminate = true;
        string ProgressText() => download ? L("DownloadRunning") : string.Format(CultureInfo.CurrentCulture, L("HandshakeProgress"),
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
                if (download) downloads.Remove(profile.Id);
                else handshakeResults.Remove(profile.Id);
            }
            message.Text = ProgressText();
            try
            {
                await vm.TestXray(profiles, (profile, result) =>
                {
                    if (!download) handshakeResults[profile.Id] = result;
                    else if (result.DownloadBits is double measured) downloads[profile.Id] = measured;
                    if (result.State == HandshakeState.Success) successes++;
                    bar.Value = ++completed;
                    message.Text = ProgressText();
                    latest.Text = profile.Name + "  ·  " + (result.DownloadBits is double bits ? Speed(bits) :
                        download && result.State == HandshakeState.Failed ? L("DownloadFailed") : HandshakeText(result));
                    if (result.InitialTlsMilliseconds is long tls)
                        latest.Text += "  ·  " + string.Format(CultureInfo.CurrentCulture, L("InitialTls"), tls);
                }, cancellation.Token, download);
                summary.Text = vm.IsError ? "" : cancellation.IsCancellationRequested ? L("HandshakeCancelled") : profiles.Length == 1 && completed == 1 ? latest.Text : ProgressText();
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
        if (result.InitialTlsMilliseconds is long tls)
            row.ToolTip = string.Format(CultureInfo.CurrentCulture, L("InitialTls"), tls);
        AutomationProperties.SetLiveSetting(row, AutomationLiveSetting.Polite);
        row.Foreground = result.State == HandshakeState.Success ? theme.Accent : theme.Alert;
    }

    private static Grid ServerLine()
    {
        var line = new Grid();
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(45) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(122) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        return line;
    }

    private TextBlock ServerCell(Grid grid, int column, string value, bool heading = false)
    {
        var cell = Text(value, heading ? 12 : 14, heading || column == 0 ? muted : ink,
            heading || column == 1 ? FontWeights.SemiBold : FontWeights.Normal);
        cell.TextWrapping = TextWrapping.NoWrap;
        cell.TextTrimming = TextTrimming.CharacterEllipsis;
        cell.VerticalAlignment = VerticalAlignment.Center;
        cell.Margin = new Thickness(0, 0, 9, 0);
        if (!heading && column is 1 or 3) cell.ToolTip = value;
        Grid.SetColumn(cell, column);
        grid.Children.Add(cell);
        return cell;
    }

    private void XrayServers()
    {
        var card = Card();
        var servers = vm.XrayProfiles.ToArray();
        var ids = servers.Select(server => server.Id).ToHashSet();
        foreach (var id in handshakeResults.Keys.Where(id => !ids.Contains(id)).ToArray()) handshakeResults.Remove(id);
        foreach (var id in downloads.Keys.Where(id => !ids.Contains(id)).ToArray()) downloads.Remove(id);
        var actions = Row(MakeButton("AddSubscription", AddSubscription, true),
            MakeButton("ImportXrayLinks", ImportXrayLinks), MakeButton("ImportXrayFile", ImportXrayFile));
        if (servers.Length == 0)
        {
            var empty = new StackPanel { Margin = new Thickness(20, 40, 20, 45), HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 510 };
            empty.Children.Add(new Image { Source = Icon, Width = 66, Height = 66, FlowDirection = FlowDirection.LeftToRight });
            var welcome = Text(L("WelcomeServers"), 22, ink, FontWeights.SemiBold);
            welcome.TextAlignment = TextAlignment.Center;
            welcome.Margin = new Thickness(0, 15, 0, 6);
            empty.Children.Add(welcome);
            var hint = Text(L("XrayImportHint"), 14, muted);
            hint.TextAlignment = TextAlignment.Center;
            hint.Margin = new Thickness(0, 0, 0, 16);
            empty.Children.Add(hint);
            actions.HorizontalAlignment = HorizontalAlignment.Center;
            empty.Children.Add(actions);
            card.Children.Add(empty);
            return;
        }

        var tools = new DockPanel();
        tools.Children.Add(actions);
        var search = serverSearch = Input("", 38);
        search.Margin = new Thickness(12, 5, 0, 7);
        search.Padding = new Thickness(10, 6, 10, 6);
        search.VerticalContentAlignment = VerticalAlignment.Center;
        search.ToolTip = L("SearchServers");
        AutomationProperties.SetName(search, L("SearchServers"));
        var searchBox = new Grid { MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Stretch };
        var placeholder = Text(L("SearchServers"), 13, muted);
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.Margin = new Thickness(24, 0, 10, 0);
        placeholder.IsHitTestVisible = false;
        searchBox.Children.Add(search);
        searchBox.Children.Add(placeholder);
        tools.Children.Add(searchBox);
        card.Children.Add(tools);

        var names = vm.Settings.Subscriptions.ToDictionary(item => item.Id, item => item.Name);
        string Group(Profile profile) => profile.SubscriptionId is Guid id && names.TryGetValue(id, out string? title)
            ? title : L("Manual");
        var labels = new Dictionary<Guid, string>();
        var indices = servers.Select((p, i) => (p.Id, Index: i + 1)).ToDictionary(x => x.Id, x => x.Index);
        var groups = new ComboBox { MinWidth = 140, MaxWidth = 240, VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(groups, L("ServerGroup"));
        groups.Items.Add(new ComboBoxItem { Content = L("AllGroups") });
        groups.Items.Add(new ComboBoxItem { Content = L("Manual"), Tag = Guid.Empty });
        foreach (var pair in names)
            groups.Items.Add(new ComboBoxItem { Content = pair.Value, Tag = pair.Key });
        groups.SelectedItem = groups.Items.Cast<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, serverGroup)) ?? groups.Items[0];
        serverGroup = (Guid?)((ComboBoxItem)groups.SelectedItem).Tag;
        var sorting = new ComboBox
        {
            ItemsSource = new[] { L("OriginalOrder"), L("ByDelay"), L("ByName"), L("ByDownload") },
            SelectedIndex = serverOrder, MinWidth = 145, Margin = new Thickness(10, 0, 10, 0),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(sorting, L("OrderServers"));
        var filters = Row(groups, sorting);
        card.Children.Add(filters);
        var groupUsage = new StackPanel();
        card.Children.Add(groupUsage);
        void RefreshGroupUsage()
        {
            groupUsage.Children.Clear();
            if (vm.Settings.Subscriptions.FirstOrDefault(item => item.Id == serverGroup) is { } subscription)
                ShowUsage(groupUsage, subscription.Usage);
        }
        RefreshGroupUsage();
        var header = ServerLine();
        header.Margin = new Thickness(20, 9, 20, 5);
        ServerCell(header, 0, "#", true);
        ServerCell(header, 1, L("ServerName"), true);
        ServerCell(header, 2, L("Protocol"), true);
        ServerCell(header, 3, L("ServerGroup"), true);
        ServerCell(header, 4, L("Delay"), true);
        ServerCell(header, 5, L("DownloadRate"), true);
        card.Children.Add(header);

        Grid RenderRow(Profile profile)
        {
            var line = ServerLine();
            ServerCell(line, 0, indices[profile.Id].ToString(CultureInfo.CurrentCulture));
            ServerCell(line, 1, profile.Name);
            ServerCell(line, 2, labels.GetValueOrDefault(profile.Id, "…")).Foreground = theme.Accent;
            ServerCell(line, 3, Group(profile)).Foreground = muted;
            var result = ServerCell(line, 4, "—");
            if (handshakeResults.TryGetValue(profile.Id, out var previous)) SetHandshakeRow(result, previous);
            ServerCell(line, 5, downloads.TryGetValue(profile.Id, out var bits) ? Speed(bits) : "—");
            return line;
        }
        var list = new ServerList(RenderRow)
        {
            Style = theme.List, ItemContainerStyle = theme.ListItem, Background = theme.Inset, Foreground = ink,
            BorderBrush = theme.Line, BorderThickness = new Thickness(1), FontSize = 14, Padding = new Thickness(4),
            Margin = new Thickness(0, 5, 0, 8), Height = 245
        };
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        void SizeList() => list.Height = Math.Clamp(ActualHeight - 515 - groupUsage.ActualHeight, 155, 700);
        void Resize(object? sender, SizeChangedEventArgs args) => SizeList();
        groupUsage.SizeChanged += Resize;
        list.Loaded += (_, _) => { SizeList(); SizeChanged += Resize; };
        list.Unloaded += (_, _) => SizeChanged -= Resize;
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, L("XrayServers"));
        card.Children.Add(list);
        var summary = Text("", 13, muted, FontWeights.SemiBold);
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        Profile[] matches = [];
        bool filtering = false;
        var count = Text("", 13, muted);
        count.VerticalAlignment = VerticalAlignment.Center;
        Button single = null!, speed = null!, batch = null!, best = null!, delete = null!;

        void Filter()
        {
            string query = search.Text.Trim();
            placeholder.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var visible = servers.Where(p => (serverGroup is null || (p.SubscriptionId ?? Guid.Empty) == serverGroup)
                && (query.Length == 0 || p.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                    || Group(p).Contains(query, StringComparison.CurrentCultureIgnoreCase)
                    || labels.GetValueOrDefault(p.Id, "").Contains(query, StringComparison.OrdinalIgnoreCase)));
            matches = (serverOrder switch
            {
                1 => visible.OrderBy(p => XrayServerSelection.Delay(p, handshakeResults)),
                2 => visible.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase),
                3 => visible.OrderByDescending(p => downloads.GetValueOrDefault(p.Id)),
                _ => visible
            }).ToArray();
            filtering = true;
            list.ItemsSource = matches;
            list.SelectedItem = matches.Contains(vm.SelectedXray) ? vm.SelectedXray : null;
            filtering = false;
            count.Text = matches.Length == 0 ? L("NoServerMatch") :
                string.Format(CultureInfo.CurrentCulture, L("ServerCount"), matches.Length, servers.Length);
            single.IsEnabled = speed.IsEnabled = vm.XrayReady && list.SelectedIndex >= 0;
            delete.IsEnabled = list.SelectedIndex >= 0;
            batch.IsEnabled = vm.XrayReady && matches.Length > 0;
            batch.Content = L(matches.Length == servers.Length ? "HandshakeAll" : "TestVisible");
            AutomationProperties.SetName(batch, (string)batch.Content);
            best.IsEnabled = XrayServerSelection.Best(matches, handshakeResults) is not null;
            if (list.SelectedItem is { } selected) list.ScrollIntoView(selected);
        }
        async Task Test(Profile[] targets, bool download = false)
        {
            await RunHandshakes(targets, summary, download);
            Filter();
        }
        single = MakeButton("HandshakeOne", () => list.SelectedItem is Profile profile
            ? Test([profile]) : Task.CompletedTask, true);
        speed = MakeButton("DownloadTest", () => list.SelectedItem is Profile profile && Confirm("DownloadConfirm")
            ? Test([profile], download: true) : Task.CompletedTask);
        batch = MakeButton("HandshakeAll", () => Test(matches));
        single.ToolTip = batch.ToolTip = L("HandshakeNote");
        best = MakeButton("PickLowest", () =>
        {
            if (XrayServerSelection.Best(matches, handshakeResults) is { } winner)
            {
                list.SelectedItem = winner;
                list.ScrollIntoView(winner);
                summary.Text = winner.Name + "  ·  " + HandshakeText(handshakeResults[winner.Id]);
            }
            return Task.CompletedTask;
        });
        best.ToolTip = L("PickLowestHint");
        filters.Children.Add(best);
        delete = MakeButton("Delete", async () =>
        {
            if (list.SelectedItem is Profile profile && Confirm("DeleteConfirm"))
                await Act(() => vm.DeleteXray(profile));
        });
        var bottom = new DockPanel();
        DockPanel.SetDock(count, Dock.Right);
        bottom.Children.Add(count);
        bottom.Children.Add(Row(single, batch, speed, delete));
        card.Children.Add(bottom);
        card.Children.Add(summary);
        groups.SelectionChanged += (_, _) =>
        {
            serverGroup = (Guid?)(groups.SelectedItem as ComboBoxItem)?.Tag;
            RefreshGroupUsage();
            Filter();
        };
        sorting.SelectionChanged += (_, _) => { serverOrder = sorting.SelectedIndex; Filter(); };
        search.TextChanged += (_, _) => Filter();
        list.SelectionChanged += async (_, _) =>
        {
            if (filtering) return;
            single.IsEnabled = speed.IsEnabled = vm.XrayReady && list.SelectedIndex >= 0;
            delete.IsEnabled = list.SelectedIndex >= 0;
            if (list.SelectedItem is Profile profile && !ReferenceEquals(profile, vm.SelectedXray))
                await Act(() => vm.SelectXray(profile), rebuild: false);
        };
        Filter();
        _ = LoadProtocols();

        async Task LoadProtocols()
        {
            var protocols = await Task.Run(() => servers.ToDictionary(p => p.Id, MainViewModel.ProtocolLabel));
            if (!ReferenceEquals(search, serverSearch)) return;
            labels = protocols;
            Filter();
        }
    }

    private Guid? serverGroup;
    private int serverOrder;

    // WPF only creates visuals for visible rows, even with several large subscriptions.
    private sealed class ServerList(Func<Profile, Grid> render) : ListBox
    {
        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            base.PrepareContainerForItemOverride(element, item);
            if (element is ListBoxItem row && item is Profile profile)
            {
                row.Content = render(profile);
                AutomationProperties.SetName(row, profile.Name);
            }
        }
    }

    private void XraySubscriptions()
    {
        var card = Card();
        var actions = Row(MakeButton("AddSubscription", AddSubscription, true));
        if (vm.Settings.Subscriptions.Count > 1) actions.Children.Add(MakeButton("UpdateAll", () => Act(vm.RefreshAllSubscriptions)));
        card.Children.Add(actions);
        if (vm.Settings.Subscriptions.Count == 0) Paragraph(card, L("SubscriptionNote"));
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
            ShowUsage(card, subscription.Usage);
        }
    }

    private void ShowUsage(StackPanel panel, SubscriptionUsage? usage)
    {
        if (usage is null)
        {
            Paragraph(panel, L("QuotaMissing"));
            return;
        }
        string Amount(long? value) => value is long bytes ? "\u2066" + Bytes(bytes) + "\u2069" : "—";
        var expired = usage.ExpiresUtc <= DateTimeOffset.UtcNow;
        bool exhausted = usage.Remaining == 0;
        var color = expired || exhausted ? theme.Alert : theme.Accent;
        string label = string.Format(CultureInfo.CurrentCulture, L("QuotaUsed"), Amount(usage.Used),
            usage.Total == 0 ? L("QuotaOpen") : Amount(usage.Total), Amount(usage.Remaining));
        if (exhausted) label += " · " + L("QuotaExhausted");
        panel.Children.Add(Text(label, 14, color, FontWeights.SemiBold));
        if (usage.Total is > 0 && usage.Used is long used)
        {
            var progress = new ProgressBar
            {
                Height = 7, Maximum = 100, Value = Math.Min(100, 100d * used / usage.Total.Value),
                Foreground = color, Background = theme.Inset, Margin = new Thickness(0, 7, 0, 6)
            };
            AutomationProperties.SetName(progress, label);
            panel.Children.Add(progress);
        }
        string details = string.Format(CultureInfo.CurrentCulture, L("QuotaDetails"), Amount(usage.Download), Amount(usage.Upload));
        if (usage.ExpiresUtc is { } expiry)
            details += " · " + string.Format(CultureInfo.CurrentCulture, L(expired ? "QuotaExpired" : "QuotaExpires"),
                expiry.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
        Paragraph(panel, details);
    }

    private void XrayRoutesCard()
    {
        var routes = vm.XrayRoutes;
        var card = Card();
        Paragraph(card, L("XrayAppsNote"));
        RoutingChoices(card, routes.Mode, true);
        if (routes.Mode == SplitMode.Full) return;
        card.Children.Add(Row(MakeButton("ScanSystem", PickDetected, true), MakeButton("AddApp", PickApps),
            MakeButton("AddFolder", PickFolder), MakeButton("Running", PickRunning)));
        Paragraph(card, L("Drop"));
        var list = RouteList(routes.Paths);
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
            if (list.SelectedItem is RouteItem entry) await Act(() => vm.RemoveXrayPath(entry.Location));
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
