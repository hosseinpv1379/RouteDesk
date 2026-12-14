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
            : vm.SelectedXray is null ? "" : NeedsXrayRoutes ? L("XrayChooseApps") : L(vm.XrayRoutes.Mode == SplitMode.Include ? "Include" : "Exclude");
        xrayHint.Visibility = xrayHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private Task XrayPrimaryAction()
    {
        if (vm.XrayActive) return Act(vm.Disconnect);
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
                rows[profile.Id].Text = "—";
                rows[profile.Id].Foreground = muted;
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

    private static Grid ServerLine()
    {
        var line = new Grid();
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(45) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(122) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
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
        var rows = new Dictionary<Guid, TextBlock>();
        var searchable = new Dictionary<Guid, string>();
        var protocols = new Dictionary<Guid, TextBlock>();
        var header = ServerLine();
        header.Margin = new Thickness(20, 9, 20, 5);
        ServerCell(header, 0, "#", true);
        ServerCell(header, 1, L("ServerName"), true);
        ServerCell(header, 2, L("Protocol"), true);
        ServerCell(header, 3, L("ServerGroup"), true);
        ServerCell(header, 4, L("Delay"), true);
        card.Children.Add(header);

        var items = servers.Select((profile, index) =>
        {
            string group = profile.SubscriptionId is Guid id && names.TryGetValue(id, out string? title) ? title : L("Manual");
            var line = ServerLine();
            ServerCell(line, 0, (index + 1).ToString(CultureInfo.CurrentCulture));
            ServerCell(line, 1, profile.Name);
            var protocol = ServerCell(line, 2, "…");
            protocol.Foreground = theme.Accent;
            protocols[profile.Id] = protocol;
            ServerCell(line, 3, group).Foreground = muted;
            var result = ServerCell(line, 4, "—");
            rows[profile.Id] = result;
            if (handshakeResults.TryGetValue(profile.Id, out var previous)) SetHandshakeRow(result, previous);
            var item = new ListBoxItem { Content = line, Tag = profile };
            searchable[profile.Id] = $"{profile.Name}  {group}";
            AutomationProperties.SetName(item, searchable[profile.Id]);
            return item;
        }).ToArray();
        var list = MakeList(items, 275);
        void SizeList() => list.Height = Math.Clamp(ActualHeight - 475, 170, 700);
        void Resize(object? sender, SizeChangedEventArgs args) => SizeList();
        list.Loaded += (_, _) => { SizeList(); SizeChanged += Resize; };
        list.Unloaded += (_, _) => SizeChanged -= Resize;
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, L("XrayServers"));
        card.Children.Add(list);
        var summary = Text("", 13, muted, FontWeights.SemiBold);
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        var single = MakeButton("HandshakeOne", () => list.SelectedItem is ListBoxItem { Tag: Profile profile }
            ? RunHandshakes([profile], rows, summary) : Task.CompletedTask, true);
        var all = MakeButton("HandshakeAll", () => RunHandshakes(servers, rows, summary));
        all.IsEnabled = vm.XrayReady;
        single.ToolTip = all.ToolTip = L("HandshakeNote");
        var delete = MakeButton("Delete", async () =>
        {
            if (list.SelectedItem is ListBoxItem { Tag: Profile profile } && Confirm("DeleteConfirm"))
                await Act(() => vm.DeleteXray(profile));
        });
        var count = Text("", 13, muted);
        count.VerticalAlignment = VerticalAlignment.Center;
        var bottom = new DockPanel();
        DockPanel.SetDock(count, Dock.Right);
        bottom.Children.Add(count);
        bottom.Children.Add(Row(single, all, delete));
        card.Children.Add(bottom);
        card.Children.Add(summary);

        bool filtering = false;
        void Filter()
        {
            string query = search.Text.Trim();
            placeholder.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            filtering = true;
            var matches = items.Where(item => searchable[((Profile)item.Tag).Id].Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
            list.ItemsSource = matches;
            list.SelectedItem = matches.FirstOrDefault(item => ReferenceEquals(item.Tag, vm.SelectedXray));
            filtering = false;
            count.Text = matches.Length == 0 ? L("NoServerMatch") :
                string.Format(CultureInfo.CurrentCulture, L("ServerCount"), matches.Length, servers.Length);
            single.IsEnabled = vm.XrayReady && list.SelectedIndex >= 0;
            delete.IsEnabled = list.SelectedIndex >= 0;
            if (list.SelectedItem is { } selected) list.ScrollIntoView(selected);
        }
        search.TextChanged += (_, _) => Filter();
        list.SelectionChanged += async (_, _) =>
        {
            if (filtering) return;
            single.IsEnabled = vm.XrayReady && list.SelectedIndex >= 0;
            delete.IsEnabled = list.SelectedIndex >= 0;
            if (list.SelectedItem is ListBoxItem { Tag: Profile profile } && !ReferenceEquals(profile, vm.SelectedXray))
                await Act(() => vm.SelectXray(profile), rebuild: false);
        };
        Filter();
        _ = LoadProtocols();

        async Task LoadProtocols()
        {
            var labels = await Task.Run(() => servers.Select(MainViewModel.ProtocolLabel).ToArray());
            if (!ReferenceEquals(search, serverSearch)) return;
            for (int i = 0; i < servers.Length; i++)
            {
                Guid id = servers[i].Id;
                protocols[id].Text = labels[i];
                searchable[id] += "  " + labels[i];
                AutomationProperties.SetName(items[i], searchable[id]);
            }
            if (search.Text.Length != 0) Filter();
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
        }
    }

    private void XrayRoutesCard()
    {
        var routes = vm.XrayRoutes;
        var card = Card();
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
