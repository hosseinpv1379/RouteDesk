using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using RouteDesk.Core;
using RouteDesk.WireSock;
using Ellipse = System.Windows.Shapes.Ellipse;
using Forms = System.Windows.Forms;

namespace RouteDesk.App;

internal sealed partial class MainWindow : Window
{
    private readonly MainViewModel vm;
    private readonly Forms.NotifyIcon tray;
    private readonly System.Drawing.Icon trayIcon;
    private readonly DispatcherTimer timer;
    private readonly bool startInTray;
    private string page = "Home";
    private DeskTheme theme = null!;
    private Brush ink => theme.Ink;
    private Brush muted => theme.Muted;
    private StackPanel body = null!;
    private TextBlock notification = null!;
    private TextBlock? state;
    private TextBlock? external;
    private Border noticeBar = null!;
    private Ellipse? statusDot;
    private TunnelDiagram? diagram;
    private TextBlock? latencyValue;
    private TextBlock? downloadValue;
    private TextBlock? uploadValue;
    private TextBlock? trafficValue;
    private TextBlock? recordedValue;
    private TextBlock? telemetryHint;
    private Button? enableAdapter;
    private StackPanel? trendPanel;
    private ThroughputTrend? trend;
    private Button? connectionAction;
    private Forms.ToolStripMenuItem? trayConnect;
    private Forms.ToolStripMenuItem? trayDisconnect;
    private Forms.ToolStripMenuItem? trayRestore;
    private int logLevel;
    private bool closingAfterDisconnect;
    private StackPanel? sessionHistoryHost;
    private Guid? renderedSessionId;
    private int renderedSessionCount = -1;

    public MainWindow(MainViewModel model, bool startInTray, bool initialize = true)
    {
        vm = model;
        if (vm.XrayReady && vm.Selected is null) page = "Xray";
        this.startInTray = startInTray;
        Title = "vipnetworkvpn";
        Width = 1120;
        Height = 760;
        MinWidth = DeskTokens.WindowMinWidth;
        MinHeight = DeskTokens.WindowMinHeight;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = LoadBitmap("Assets/vipnetworkvpn.png");
        using (var iconStream = OpenAsset("Assets/vipnetworkvpn.ico"))
        {
            trayIcon = new System.Drawing.Icon(iconStream, Forms.SystemInformation.SmallIconSize);
        }
        tray = new Forms.NotifyIcon { Icon = trayIcon, Text = "vipnetworkvpn", Visible = true };
        tray.DoubleClick += (_, _) => Reveal();
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        int ticks = 0;
        timer.Tick += (_, _) =>
        {
            _ = vm.SampleTelemetry();
            if (++ticks % 3 == 0)
            {
                _ = vm.Poll();
                _ = vm.MonitorGameProcesses();
            }
        };
        vm.Changed += UpdateLive;
        vm.XrayTrafficChanged += () => { if (IsVisible && XrayPage) UpdateXrayDetails(); };
        PreviewKeyDown += ShellKeys;

        Build();
        SourceInitialized += (_, _) => ApplyCaptionColors(this);
        Loaded += async (_, _) =>
        {
            if (this.startInTray) Hide();
            if (initialize) await Act(() => vm.Initialize(ConfirmInstall));
            timer.Start();
        };
        Closing += async (_, args) =>
        {
            if (closingAfterDisconnect)
            {
                vm.FlushTraffic();
                return;
            }
            if (vm.Busy)
            {
                args.Cancel = true;
                Tell("WorkingClose");
                return;
            }
            if (vm.HasManagedConnection)
            {
                args.Cancel = true;
                await Act(vm.Disconnect);
                if (vm.Status.Offline && !vm.HasManagedConnection)
                {
                    closingAfterDisconnect = true;
                    Close();
                }
                return;
            }
            vm.FlushTraffic();
        };
        Closed += (_, _) =>
        {
            timer.Stop();
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
            trayIcon.Dispose();
        };
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) Hide(); };
    }

    private string L(string key) => Labels.Render(key, vm.Persian);

    private static Uri ResourceUri(string relativePath)
    {
        string file = Path.Combine(AppContext.BaseDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(file)) return new Uri(file, UriKind.Absolute);
        string fallback = Path.GetFileName(relativePath);
        foreach (string candidate in new[] { relativePath, fallback })
        {
            try
            {
                using var stream = Application.GetResourceStream(new Uri(candidate, UriKind.Relative))?.Stream;
                if (stream is not null) return new Uri("pack://application:,,,/" + candidate, UriKind.Absolute);
            }
            catch (IOException) { }
        }
        throw new IOException("A required vipnetworkvpn resource is missing.");
    }

    private static Stream OpenAsset(string relativePath)
    {
        var uri = ResourceUri(relativePath);
        if (uri.IsFile) return File.OpenRead(uri.LocalPath);
        return Application.GetResourceStream(uri)?.Stream ?? throw new IOException("A required vipnetworkvpn resource is missing.");
    }

    private static BitmapImage LoadBitmap(string relativePath)
    {
        using var stream = OpenAsset(relativePath);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        return bitmap;
    }

    private static Uri FontResourceBase()
    {
        foreach (string candidate in new[] { "Assets/Fonts/vazirmatn-nl-regular.ttf", "vazirmatn-nl-regular.ttf" })
        {
            try
            {
                using var stream = Application.GetResourceStream(new Uri(candidate, UriKind.Relative))?.Stream;
                if (stream is not null)
                    return new Uri("pack://application:,,,/" + candidate[..(candidate.LastIndexOf('/') + 1)], UriKind.Absolute);
            }
            catch (IOException) { }
        }
        return new Uri("pack://application:,,,/Assets/Fonts/");
    }
    private void Build()
    {
        theme = new DeskTheme(vm.Settings.LightTheme);
        sessionHistoryHost = null;
        renderedSessionCount = -1;
        renderedSessionId = null;
        Background = theme.Canvas;
        Foreground = ink;
        FontFamily = new FontFamily(FontResourceBase(), DeskTokens.FontFallback);
        FlowDirection = vm.Persian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        ApplyCaptionColors(this);

        serverSearch = null;
        var area = CreateShell();
        notification = Text("", 13, muted);
        AutomationProperties.SetLiveSetting(notification, AutomationLiveSetting.Polite);
        noticeBar = Tile(notification, theme.Panel, new Thickness(14, 9, 14, 9));
        noticeBar.Margin = new Thickness(27, 0, 27, 14);
        DockPanel.SetDock(noticeBar, Dock.Bottom);
        area.Children.Add(noticeBar);

        xrayServer = xrayHint = null;
        state = null;
        external = null;
        connectionAction = null;
        statusDot = null;
        diagram = null;
        telemetryHint = null;
        trend = null;
        if (XrayPage && vm.XrayArchitectureSupported) XrayStatusBar(area);
        body = new StackPanel { Margin = new Thickness(20, 15, 20, 12), MaxWidth = 1450 };
        area.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        if (XrayPage || WireGuardPage) EngineTabs();
        else
        {
            var header = Text(L(page), 22, ink, FontWeights.SemiBold);
            header.Margin = new Thickness(0, 0, 0, 17);
            AutomationProperties.SetHeadingLevel(header, AutomationHeadingLevel.Level1);
            body.Children.Add(header);
        }
        switch (page)
        {
            case "Servers": Profiles(); break;
            case "Xray":
            case "Subscriptions":
            case "XrayApps": XrayTab(); break;
            case "Games": GamesAndApps(); break;
            case "Network": NetworkAnalyzer(); break;
            case "Logs": Activity(); break;
            case "Settings": Settings(); break;
            default: Home(); break;
        }
        BuildTray();
        UpdateLive();
    }

    private Task Navigate(string destination)
    {
        page = destination;
        Build();
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, (Action)(() =>
        {
            if (IsActive && page == destination)
                body.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }));
        return Task.CompletedTask;
    }

    private void Home()
    {
        if (!vm.Ready && !vm.XrayActive)
        {
            Onboarding();
            var card = Card();
            card.Children.Add(IconTile("\uE896"));
            Heading(card, "MissingEngine");
            Paragraph(card, L("InstallInfo"));
            card.Children.Add(Row(
                MakeButton("InstallNearby", () => Act(() => vm.Install(null, ConfirmInstall)), true),
                MakeButton("Local", LocalInstaller),
                MakeButton("Check", () => Act(vm.Recheck))
            ));
            var setupDetails = new StackPanel { Margin = new Thickness(0, 9, 0, 0) };
            Paragraph(setupDetails, L("SetupFiles"));
            Paragraph(setupDetails, L("Terms"));
            setupDetails.Children.Add(Row(MakeButton("Eula", () => OpenLink(Dependency.License))));
            card.Children.Add(new Expander { Header = L("SetupDetails"), Content = setupDetails, Foreground = muted });
            AddSessionHistory();
            return;
        }

        if (!vm.XrayActive && !vm.WireGuardProfiles.Any())
        {
            Onboarding();
            AddSessionHistory();
            return;
        }

        var hero = new Grid { ClipToBounds = true, MinHeight = 208 };
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) });
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.8, GridUnitType.Star) });
        var controls = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        hero.Children.Add(controls);
        var statusLabel = Text(L("ConnectionStatus"), 13, muted, FontWeights.SemiBold);
        controls.Children.Add(statusLabel);
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 13) };
        statusDot = new Ellipse { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 2, 10, 0) };
        statusRow.Children.Add(statusDot);
        state = Text("", 32, ink, FontWeights.SemiBold);
        statusRow.Children.Add(state);
        controls.Children.Add(statusRow);
        AutomationProperties.SetLiveSetting(state, AutomationLiveSetting.Polite);

        connectionAction = MakeButton("Connect", PrimaryAction, true);
        connectionAction.MinHeight = 46;
        connectionAction.MinWidth = 142;
        controls.Children.Add(Row(connectionAction, MakeButton("Check", () => Act(vm.Recheck))));
        var restore = MakeButton("Restore", () => Act(vm.Restore));
        restore.IsEnabled = vm.SupportsNetworkLockRestore;
        restore.Style = theme.Navigation;
        restore.HorizontalAlignment = HorizontalAlignment.Left;
        restore.Margin = new Thickness(-7, 0, 0, 0);
        controls.Children.Add(restore);
        if (vm.Selected?.Engine == ProfileEngine.WireGuard && vm.Status.Offline &&
            !vm.SelectedEngineReady && vm.ConnectionBlockReason is { } blockReason)
            Paragraph(controls, L(blockReason));
        if (vm.XrayActive) Paragraph(controls, L(XrayNoteKey));

        diagram = new TunnelDiagram(theme) { MinHeight = 140, IsHitTestVisible = false,
            FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(9, 0, 0, 0) };
        Grid.SetColumn(diagram, 1);
        hero.Children.Add(diagram);
        var heroCard = Tile(hero, theme.Hero, new Thickness(22, 16, 22, 16));
        heroCard.Margin = new Thickness(0, 0, 0, 13);
        body.Children.Add(heroCard);

        var metrics = new Grid();
        for (int i = 0; i < 3; i++)
            metrics.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Metric(metrics, 0, "\uE8A5", "Active", (vm.XrayActive ? vm.ActiveXrayName : vm.Selected?.Name) ?? L("NoProfile"));
        external = Metric(metrics, 1, "\uE774", "External", L("UnknownMetric"));
        external.FlowDirection = FlowDirection.LeftToRight;
        if ((vm.XrayActive ? vm.XrayRoutes.Mode : vm.Selected?.Mode) == SplitMode.Full)
            Metric(metrics, 2, "\uE968", "RoutingMode", L("FullShort"));
        else
            Metric(metrics, 2, "\uE968", "Count", (vm.XrayActive ? vm.XrayRoutes.Paths.Count : vm.Selected?.Paths.Count ?? 0).ToString());
        body.Children.Add(metrics);
        if (!vm.XrayActive) AddTelemetry();
        AddSessionHistory();
    }

    private void AddSessionHistory()
    {
        var card = Card(new Thickness(0, 13, 0, 0));
        Heading(card, "SessionHistory");
        Paragraph(card, L("SessionHistoryNote"));
        if (vm.RecentSessions.Count == 0)
        {
            sessionHistoryHost = new StackPanel();
            card.Children.Add(sessionHistoryHost);
            RefreshSessionHistory();
            return;
        }
        sessionHistoryHost = new StackPanel();
        card.Children.Add(sessionHistoryHost);
        RefreshSessionHistory();
    }

    private void RefreshSessionHistory()
    {
        if (sessionHistoryHost is null) return;
        var sessions = vm.RecentSessions;
        Guid? latestId = sessions.FirstOrDefault()?.Id;
        if (renderedSessionCount == sessions.Count && renderedSessionId == latestId) return;
        renderedSessionCount = sessions.Count;
        renderedSessionId = latestId;
        sessionHistoryHost.Children.Clear();
        if (sessions.Count == 0)
        {
            var empty = Text(L("NoSessionHistory"), 13, muted);
            empty.Margin = new Thickness(0, 3, 0, 0);
            sessionHistoryHost.Children.Add(empty);
            return;
        }
        foreach (var session in sessions)
        {
            var row = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            row.Children.Add(Text(session.ProfileName + " · " + session.StartedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
                13, ink, FontWeights.SemiBold));
            row.Children.Add(Text(string.Format(CultureInfo.CurrentCulture, L("SessionCompare"),
                SessionProbeText(session.Before), SessionProbeText(session.After)), 12, muted));
            string traffic = session.Traffic is { } amount
                ? Bytes(amount.Received + amount.Sent) : L("UnknownMetric");
            TimeSpan duration = session.EndedUtc >= session.StartedUtc ? session.EndedUtc - session.StartedUtc : TimeSpan.Zero;
            row.Children.Add(Text(string.Format(CultureInfo.CurrentCulture, L("SessionResult"),
                duration.ToString("hh\\:mm\\:ss", CultureInfo.InvariantCulture), traffic), 12, muted));
            sessionHistoryHost.Children.Add(row);
        }
    }

    private string SessionProbeText(TunnelProbeSummary? summary)
    {
        if (summary is null) return L("UnknownMetric");
        string average = summary.AverageMilliseconds is { } rtt ? Unit(rtt, "ms") : L("NoEndpointRepliesShort");
        string jitter = summary.JitterMilliseconds is { } value ? Unit(value, "ms") : L("UnknownMetric");
        return string.Format(CultureInfo.CurrentCulture, L("SessionProbeSummary"), average, jitter,
            summary.FailurePercent.ToString("0.#", CultureInfo.CurrentCulture));
    }

    private void Onboarding()
    {
        var card = Card();
        Heading(card, "GetStarted");
        bool installed = vm.Ready;
        bool imported = vm.Settings.Profiles.Any(profile => profile.Engine == ProfileEngine.WireGuard);
        bool gameSelected = vm.Settings.GamePreferences.Any(preference => preference.ProfileId is not null);
        foreach (var (done, key) in new[] { (installed, "StepInstall"), (imported, "StepImport"), (gameSelected, "StepChooseGame") })
        {
            var line = Text((done ? "✓  " : "○  ") + L(key), 14, done ? theme.Accent : ink,
                done ? FontWeights.SemiBold : FontWeights.Normal);
            line.Margin = new Thickness(0, 4, 0, 4);
            card.Children.Add(line);
        }
        card.Children.Add(Row(MakeButton("ImportProfile", () => Navigate("Servers")),
            MakeButton("ChooseGame", () => Navigate("Games"))));
    }

    private void AddTelemetry()
    {
        var card = Card(new Thickness(0, 13, 0, 0));
        Heading(card, "LiveTelemetry");
        var values = new Grid { Margin = new Thickness(0, 5, 0, 9) };
        for (int i = 0; i < 4; i++)
            values.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        latencyValue = TelemetryValue(values, 0, "TunnelRtt");
        downloadValue = TelemetryValue(values, 1, "DownloadRate");
        uploadValue = TelemetryValue(values, 2, "UploadRate");
        trafficValue = TelemetryValue(values, 3, "SessionTraffic");
        card.Children.Add(values);

        telemetryHint = Text("", 12, muted);
        card.Children.Add(telemetryHint);
        recordedValue = Text("", 12, muted);
        recordedValue.Margin = new Thickness(0, 5, 0, 0);
        card.Children.Add(recordedValue);
        enableAdapter = MakeButton("EnableAdapter", () => Act(vm.ReconnectWithVirtualAdapter));
        enableAdapter.HorizontalAlignment = HorizontalAlignment.Left;
        card.Children.Add(enableAdapter);

        trendPanel = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
        trendPanel.Children.Add(Text(L("TrendCaption"), 12, muted));
        trend = new ThroughputTrend(theme) { Height = 66, FlowDirection = FlowDirection.LeftToRight,
            Margin = new Thickness(0, 6, 0, 0), IsHitTestVisible = false };
        trendPanel.Children.Add(trend);
        card.Children.Add(trendPanel);
    }

    private TextBlock TelemetryValue(Grid grid, int column, string title)
    {
        var tile = new StackPanel { Margin = new Thickness(0, 0, column < 3 ? 8 : 0, 0) };
        tile.Children.Add(Text(L(title), 12, muted));
        var value = Text("—", 17, ink, FontWeights.SemiBold);
        value.Margin = new Thickness(0, 5, 0, 0);
        tile.Children.Add(value);
        Grid.SetColumn(tile, column);
        grid.Children.Add(tile);
        return value;
    }

    private bool NeedsRoutes => vm.Selected is { Mode: SplitMode.Include, Paths.Count: 0 };

    private string PrimaryKey => !vm.Status.Offline ? "Disconnect" : vm.Selected is null ? "ChooseProfile" :
        NeedsRoutes ? "ChooseRoutes" : "Connect";

    private Task PrimaryAction() => PrimaryKey switch
    {
        "ChooseProfile" => Navigate("Servers"),
        "ChooseRoutes" => Navigate("Games"),
        "Disconnect" => Act(vm.Disconnect),
        _ => Act(vm.Connect)
    };

    private string XrayNoteKey => !vm.XrayArchitectureSupported ? "UnsupportedXrayArchitecture" :
        !vm.XrayReady ? "XrayMissing" : "XrayUdpNote";

    private void Profiles()
    {
        var card = Card();
        card.Children.Add(Row(MakeButton("ImportFile", ImportFile, true), MakeButton("ImportText", ImportText)));
        if (!vm.WireGuardProfiles.Any())
        {
            card.Children.Add(EmptyState("\uE8A5", "NoProfile", "ImportHint"));
            return;
        }
        var list = MakeList(vm.WireGuardProfiles.ToArray(), 225);
        list.DisplayMemberPath = nameof(Profile.Name);
        list.SelectedItem = vm.Selected;
        list.SelectionChanged += async (_, _) =>
        {
            if (list.SelectedItem is Profile profile && !ReferenceEquals(profile, vm.Selected))
                await Act(() => vm.Select(profile));
        };
        card.Children.Add(list);
        if (vm.Selected is { } selected)
        {
            Paragraph(card, L(selected.Engine == ProfileEngine.WireGuard ? "EngineWireGuard" : "EngineXray"));
            if (selected.Engine == ProfileEngine.WireGuard && vm.SupportsFallbackConfig)
            {
                Heading(card, "FallbackConfig");
                Paragraph(card, L("FallbackConfigNote"));
                var candidates = vm.Settings.Profiles.Where(profile => profile.Engine == ProfileEngine.WireGuard &&
                    profile.Id != selected.Id).ToArray();
                var fallback = new ComboBox
                {
                    FlowDirection = vm.Persian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                    Background = theme.Panel,
                    Foreground = ink,
                    BorderBrush = theme.Line,
                    FontSize = 13,
                    Padding = new Thickness(10, 5, 10, 5),
                    MinHeight = 38,
                    Margin = new Thickness(0, 0, 0, 10),
                    SelectedValuePath = "Tag"
                };
                fallback.Items.Add(new ComboBoxItem { Content = L("NoFallback"), Tag = "" });
                foreach (var candidate in candidates)
                    fallback.Items.Add(new ComboBoxItem { Content = candidate.Name, Tag = candidate.Id.ToString("D") });
                fallback.SelectedValue = selected.FallbackProfileId?.ToString("D") ?? "";
                fallback.SelectionChanged += async (_, _) =>
                {
                    Guid? selectedId = Guid.TryParse(fallback.SelectedValue as string, out var value) ? value : null;
                    if (selectedId != selected.FallbackProfileId)
                        await Act(() => vm.SetFallbackProfile(selectedId));
                };
                AutomationProperties.SetName(fallback, L("FallbackConfig"));
                card.Children.Add(fallback);
            }
            else if (selected.Engine == ProfileEngine.WireGuard && selected.FallbackProfileId is not null)
            {
                Paragraph(card, L("FallbackUnsupported"));
                card.Children.Add(Row(MakeButton("ClearFallback", () => Act(() => vm.SetFallbackProfile(null)))));
            }
        }
        var export = MakeButton("Export", Export);
        export.IsEnabled = vm.Selected?.Engine == ProfileEngine.WireGuard;
        card.Children.Add(Row(MakeButton("Rename", Rename), export,
            MakeButton("Delete", async () =>
            {
                if (vm.Selected is not null && Confirm("DeleteConfirm")) await Act(vm.Delete);
            })));
        var quality = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        Paragraph(quality, L("EndpointQualityNote"));
        var probeResult = Text(L("UnknownMetric"), 13, muted);
        probeResult.Margin = new Thickness(0, 0, 0, 8);
        quality.Children.Add(probeResult);
        var probeRows = new StackPanel();
        quality.Children.Add(probeRows);
        quality.Children.Add(Row(MakeButton("TestAllServers", async () =>
        {
            probeResult.Text = L("ProbeRunning");
            probeResult.Foreground = muted;
            IReadOnlyList<ServerProbeReading> measurements;
            try { measurements = await vm.ProbeServers(); }
            catch (Exception e) when (e is SocketException or InvalidOperationException or ArgumentException)
            {
                probeResult.Text = L("NoEndpointReplies");
                return;
            }
            probeRows.Children.Clear();
            foreach (var measurement in measurements)
            {
                string average = measurement.Summary.AverageMilliseconds is double ms ? Unit(ms, "ms") : L("UnknownMetric");
                string jitterValue = measurement.Summary.JitterMilliseconds is double spread ? Unit(spread, "ms") : L("UnknownMetric");
                var line = Text(string.Format(CultureInfo.CurrentCulture, "{0} · {1} · {2} · {3}% {4}",
                    measurement.ProfileName, average, jitterValue,
                    measurement.Summary.FailurePercent.ToString("0.#", CultureInfo.CurrentCulture), L("Lost")), 13, ink);
                probeRows.Children.Add(line);
            }
            var best = measurements.Where(item => item.Summary.AverageMilliseconds is not null)
                .OrderBy(item => item.Summary.FailurePercent).ThenBy(item => item.Summary.AverageMilliseconds).FirstOrDefault();
            probeResult.Text = best is null ? L("NoEndpointReplies") : string.Format(CultureInfo.CurrentCulture,
                L("BestEndpoint"), best.ProfileName, Unit(best.Summary.AverageMilliseconds!.Value, "ms"),
                best.Summary.JitterMilliseconds is double jitter ? Unit(jitter, "ms") : L("UnknownMetric"),
                best.Summary.FailurePercent.ToString("0.#", CultureInfo.CurrentCulture));
            probeResult.Foreground = best is null ? muted : theme.Accent;
        }, true)));
        card.Children.Add(new Expander
        {
            Header = L("EndpointQuality"), Content = quality, Foreground = ink, Margin = new Thickness(0, 12, 0, 0)
        });
    }

    private void RoutingChoices(StackPanel card, SplitMode mode, bool xray)
    {
        Heading(card, "RoutingMode");
        string Description(SplitMode value) => L(value switch
        {
            SplitMode.Include => xray ? "XrayInclude" : "Include",
            SplitMode.Exclude => "Exclude",
            _ => xray ? "XrayFull" : "WireGuardFull"
        });
        var hint = Text(Description(mode), 14, muted);
        hint.Margin = new Thickness(0, 0, 0, 11);
        var options = Choices([L("IncludeShort"), L("ExcludeShort"), L("FullShort")], (int)mode,
            async pick =>
            {
                var next = (SplitMode)pick;
                if (vm.Busy || next == mode) return;
                hint.Text = Description(next);
                await Act(() => xray ? vm.SetXrayMode(next) : vm.SetMode(next),
                    rebuild: mode == SplitMode.Full || next == SplitMode.Full);
                if (!vm.IsError) mode = next;
            });
        options.IsEnabled = vm.Status.Offline && !vm.Busy;
        card.Children.Add(options);
        card.Children.Add(hint);
        if (!vm.Status.Offline) Paragraph(card, L("DisconnectForMode"));
    }

    private void GamesAndApps()
    {
        var card = Card();
        if (vm.Selected is not { } profile)
        {
            card.Children.Add(EmptyState("\uE968", "NoProfile", "GetStarted"));
            card.Children.Add(Row(MakeButton("ImportFile", ImportFile, true), MakeButton("ImportText", ImportText)));
            return;
        }
        Heading(card, "SelectedGameProfileRoutes");
        Paragraph(card, L("EngineWireGuard"));
        RoutingChoices(card, profile.Mode, false);
        if (profile.Mode == SplitMode.Full) return;

        InstalledGame[] detected = [];
        var discovery = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        Paragraph(discovery, L("GameDetectionNote"));
        var search = Input("", 36);
        AutomationProperties.SetName(search, L("SearchGames"));
        discovery.Children.Add(search);
        var gameList = new StackPanel();
        discovery.Children.Add(gameList);
        var scanStatus = Text(L("GameScan"), 12, muted);
        discovery.Children.Add(scanStatus);
        var refresh = MakeButton("Refresh", () => LoadInstalledGames(gameList, scanStatus, search.Text,
            games => { detected = games; if (!vm.Busy) vm.CacheInstalledGames(games); }));
        discovery.Children.Insert(2, Row(refresh));
        search.TextChanged += (_, _) => RenderGames(gameList, scanStatus, search.Text, detected);
        var expander = new Expander { Header = L("DetectedGames"), Content = discovery, Foreground = ink };
        bool loaded = false;
        expander.Expanded += async (_, _) =>
        {
            if (loaded) return;
            loaded = true;
            await LoadInstalledGames(gameList, scanStatus, search.Text, games => { detected = games; if (!vm.Busy) vm.CacheInstalledGames(games); });
        };

        var routes = Card();
        Heading(routes, "Count");
        routes.Children.Add(Row(MakeButton("ScanSystem", PickDetected, true), MakeButton("AddApp", PickApps),
            MakeButton("AddFolder", PickFolder), MakeButton("Running", PickRunning)));
        Paragraph(routes, L("Drop"));
        var list = RouteList(profile.Paths);
        AutomationProperties.SetName(list, L("Count"));
        list.FlowDirection = FlowDirection.LeftToRight;
        list.AllowDrop = true;
        list.DragOver += (_, args) =>
        {
            args.Effects = !vm.Busy && args.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            args.Handled = true;
        };
        list.Drop += async (_, args) =>
        {
            if (args.Data.GetData(DataFormats.FileDrop) is string[] paths) await Act(() => vm.AddPaths(paths));
        };
        routes.Children.Add(list);
        var remove = MakeButton("Remove", async () =>
        {
            if (list.SelectedItem is RouteItem entry) await Act(() => vm.RemovePath(entry.Location));
        });
        remove.IsEnabled = false;
        list.SelectionChanged += (_, _) => remove.IsEnabled = list.SelectedIndex >= 0;
        routes.Children.Add(Row(remove));
        Card().Children.Add(expander);
    }

    private async Task LoadInstalledGames(StackPanel host, TextBlock status, string query,
        Action<InstalledGame[]>? publish = null)
    {
        status.Text = L("GameScan");
        status.Visibility = Visibility.Visible;
        try
        {
            var games = await Task.Run(InstalledGames.Discover);
            if (page != "Games" || !host.IsLoaded) return;
            publish?.Invoke(games);
            RenderGames(host, status, query, games);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            host.Children.Clear();
            host.Children.Add(EmptyState("\uE783", "GameScanFailed", "TryAgain"));
            status.Visibility = Visibility.Collapsed;
        }
    }

    private void RenderGames(StackPanel host, TextBlock status, string query, InstalledGame[] games)
    {
        status.Visibility = Visibility.Visible;
        host.Children.Clear();
        var preferences = vm.Settings.GamePreferences.ToDictionary(item => item.Key, StringComparer.OrdinalIgnoreCase);
        var matches = games.Where(game => string.IsNullOrWhiteSpace(query) ||
                game.Name.Contains(query.Trim(), StringComparison.CurrentCultureIgnoreCase) ||
                game.Platform.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(game => preferences.TryGetValue(game.Key, out var item) && item.Favorite)
            .ThenBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

        if (matches.Length == 0)
        {
            host.Children.Add(EmptyState("\uE7FC", games.Length == 0 ? "NoGames" : "NoGameMatches", "AddGamesManually"));
            status.Text = games.Length == 0 ? L("NoGames") : L("NoGameMatches");
            return;
        }

        var templates = vm.WireGuardProfiles.ToArray();
        foreach (var game in matches)
        {
            preferences.TryGetValue(game.Key, out var preference);
            var item = new StackPanel();
            var top = new DockPanel();
            var favorite = MakeButton(preference?.Favorite == true ? "UnfavoriteGame" : "FavoriteGame",
                () => Act(() => vm.SetGameFavorite(game.Key, game.Name, preference?.Favorite != true), rebuild: true));
            DockPanel.SetDock(favorite, Dock.Right);
            top.Children.Add(favorite);
            var details = new StackPanel();
            details.Children.Add(Text(game.Name, 15, ink, FontWeights.SemiBold));
            details.Children.Add(Text(game.Platform, 12, muted));
            top.Children.Add(details);
            item.Children.Add(top);
            var folder = Input(game.InstallDirectory, 34);
            folder.IsReadOnly = true;
            folder.FlowDirection = FlowDirection.LeftToRight;
            AutomationProperties.SetName(folder, L("GameInstallFolder"));
            item.Children.Add(folder);

            var assigned = templates.FirstOrDefault(profile => profile.Id == preference?.ProfileId);
            if (templates.Length == 0)
                Paragraph(item, L("NoWireGuardForGame"));
            else if (assigned is not null)
            {
                Paragraph(item, $"{L("ChooseServer")} · {assigned.Name}");
                Toggle(item, "GameAutoLifecycle", preference?.AutoConnect == true,
                    enabled => vm.SetGameAutoLifecycle(game, enabled));
                item.Children.Add(Row(MakeButton("OpenGameProfile", () => Act(() => vm.Select(assigned)))));
            }
            else
            {
                var choice = new ComboBox
                {
                    ItemsSource = templates, DisplayMemberPath = nameof(Profile.Name),
                    SelectedIndex = -1, IsSynchronizedWithCurrentItem = false,
                    MinHeight = 34, MaxDropDownHeight = 180, Margin = new Thickness(0, 5, 0, 4)
                };
                AutomationProperties.SetName(choice, L("ChooseServer"));
                var prompt = Text(L("ChooseGameServer"), 13, muted);
                prompt.VerticalAlignment = VerticalAlignment.Center;
                prompt.Margin = new Thickness(10, 0, 30, 0);
                prompt.IsHitTestVisible = false;
                var picker = new Grid();
                picker.Children.Add(choice);
                picker.Children.Add(prompt);
                item.Children.Add(picker);
                var create = MakeButton("CreateGameProfile", () => choice.SelectedItem is Profile target
                    ? Act(() => vm.CreateGameProfile(game, target.Id)) : Task.CompletedTask, true);
                create.IsEnabled = false;
                choice.SelectionChanged += (_, _) =>
                {
                    create.IsEnabled = choice.SelectedItem is Profile;
                    prompt.Visibility = create.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
                };
                item.Children.Add(Row(create));
            }
            host.Children.Add(Tile(item, theme.Inset, new Thickness(13)));
        }
        status.Text = string.Format(CultureInfo.CurrentCulture, L("GameCount"), matches.Length);
    }

    private void NetworkAnalyzer()
    {
        var card = Card();
        Heading(card, "NetworkOverview");
        Paragraph(card, L("NetworkOverviewNote"));

        var endpointMetrics = new Grid();
        endpointMetrics.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        endpointMetrics.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var endpoint = Metric(endpointMetrics, 0, "\uE774", "WireGuardEndpoint",
            vm.SelectedEndpointHost ?? L("UnknownMetric"));
        endpoint.FlowDirection = FlowDirection.LeftToRight;
        endpoint.ToolTip = vm.SelectedEndpointHost;
        Metric(endpointMetrics, 1, "\uE9CA", "TunnelMtu",
            vm.TunnelMtu is int mtu ? mtu.ToString(CultureInfo.CurrentCulture) : L("UnknownMetric"));
        card.Children.Add(endpointMetrics);
        var endpointAddresses = Text(L("UnknownMetric"), 13, muted);
        endpointAddresses.FlowDirection = FlowDirection.LeftToRight;
        endpointAddresses.Margin = new Thickness(0, 0, 0, 12);
        Heading(card, "EndpointAddresses");
        card.Children.Add(endpointAddresses);
        card.Children.Add(Row(MakeButton("ResolveEndpoint", async () =>
        {
            if (vm.SelectedEndpointHost is not { Length: > 0 } host)
            {
                endpointAddresses.Text = L("UnknownMetric");
                return;
            }
            endpointAddresses.Text = L("ProbeRunning");
            try
            {
                var addresses = await Dns.GetHostAddressesAsync(host);
                endpointAddresses.Text = addresses.Length > 0 ? string.Join(" · ", addresses.Select(address => address.ToString())) : L("UnknownMetric");
            }
            catch (SocketException) { endpointAddresses.Text = L("EndpointResolveFailed"); }
        })));

        Heading(card, "TunnelDns");
        var dns = vm.SelectedTunnelDns;
        var dnsText = Text(dns.Count == 0 ? L("UnknownMetric") : string.Join(" · ", dns.Select(address => address.ToString())),
            14, dns.Count == 0 ? muted : ink);
        dnsText.FlowDirection = FlowDirection.LeftToRight;
        dnsText.Margin = new Thickness(0, 0, 0, 12);
        card.Children.Add(dnsText);

        Heading(card, "TunnelTargetProbe");
        Paragraph(card, L("TunnelTargetProbeNote"));
        var target = Input("", 36);
        target.FlowDirection = FlowDirection.LeftToRight;
        AutomationProperties.SetName(target, L("TargetIP"));
        card.Children.Add(target);
        var result = Text(L("UnknownMetric"), 13, muted);
        result.Margin = new Thickness(0, 6, 0, 4);
        card.Children.Add(result);
        card.Children.Add(Row(MakeButton("MeasureTarget", async () =>
        {
            if (!IPAddress.TryParse(target.Text.Trim(), out var address))
            {
                result.Text = L("BadTargetIP");
                result.Foreground = theme.Alert;
                return;
            }
            result.Text = L("ProbeRunning");
            result.Foreground = muted;
            try
            {
                var reading = await vm.ProbeTarget(address);
                result.Text = string.Format(CultureInfo.CurrentCulture, L("ProbeSummary"),
                    reading.Successes, reading.Attempts,
                    reading.AverageMilliseconds is double average ? Unit(average, "ms") : L("UnknownMetric"),
                    reading.JitterMilliseconds is double jitter ? Unit(jitter, "ms") : L("UnknownMetric"),
                    reading.FailurePercent.ToString("0.#", CultureInfo.CurrentCulture));
            }
            catch (WireSockException e)
            {
                result.Text = L(e.Message);
                result.Foreground = theme.Warning;
            }
        }, true)));
        Paragraph(card, L("NetworkReportPrivacy"));
        card.Children.Add(Row(MakeButton("ExportNetworkReport", ExportNetworkReport)));
    }

    private Task ExportNetworkReport()
    {
        var dialog = new SaveFileDialog
        {
            Title = L("ExportNetworkReport"),
            FileName = "vipnetworkvpn-network-report.txt",
            Filter = "Text report (*.txt)|*.txt",
            AddExtension = true,
            DefaultExt = ".txt"
        };
        return dialog.ShowDialog(this) == true ? Act(() => vm.WriteNetworkReport(dialog.FileName)) : Task.CompletedTask;
    }

    private void Activity()
    {
        var card = Card();
        Paragraph(card, L("LogHint"));
        var log = Input("", 290);
        log.IsReadOnly = true;
        AutomationProperties.SetName(log, L("Logs"));
        var empty = Text(L("NoActivity"), 13, muted);
        empty.Margin = new Thickness(0, 7, 0, 7);
        string Filter() => logLevel switch { 1 => " [INF] ", 2 => " [WRN] ", _ => "" };
        Task Reload()
        {
            try
            {
                log.Text = vm.ReadLogs(Filter());
                empty.Visibility = log.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                log.ScrollToEnd();
            }
            catch (IOException) { Tell("FileFailed"); }
            catch (UnauthorizedAccessException) { Tell("FileFailed"); }
            return Task.CompletedTask;
        }

        card.Children.Add(Choices([L("All"), L("Info"), L("Warning")], logLevel,
            pick => { logLevel = pick; return Reload(); }));
        card.Children.Add(empty);
        card.Children.Add(log);
        card.Children.Add(Row(MakeButton("Refresh", Reload), MakeButton("Copy", () =>
        {
            try { if (log.Text.Length > 0) Clipboard.SetText(log.Text); }
            catch (System.Runtime.InteropServices.ExternalException) { Tell("Unexpected"); }
            return Task.CompletedTask;
        }), MakeButton("ExportLogs", async () =>
        {
            var dialog = new SaveFileDialog { Filter = "Text (*.txt)|*.txt", FileName = "routedesk-activity.txt" };
            if (dialog.ShowDialog(this) == true) await Act(() => vm.WriteLogs(dialog.FileName, Filter()), false);
        })));
        _ = Reload();
    }

    private void Settings()
    {
        var appearance = Card();
        Heading(appearance, "Appearance");
        AutomationProperties.SetName(appearance, L("Appearance"));
        appearance.Children.Add(Choices(["فارسی", "English"], vm.Persian ? 0 : 1,
            pick => Act(() => vm.Update(s => s.Language = pick == 0 ? "fa" : "en"))));
        Toggle(appearance, "Light", vm.Settings.LightTheme, value => vm.Update(s => s.LightTheme = value), true);

        if (vm.XrayArchitectureSupported)
        {
            var resources = Card();
            Heading(resources, "XrayResources");
            resources.Children.Add(Choices([L("BalancedMode"), L("EconomyMode"), L("PerformanceMode")],
                (int)vm.Settings.XrayResources, pick => Act(() => vm.Update(s => s.XrayResources = (XrayResourceMode)pick))));
            var budget = XrayResources.Current(vm.Settings.XrayResources, !vm.Status.Offline);
            Paragraph(resources, string.Format(CultureInfo.CurrentCulture, L("ResourceHint"), budget.MemoryMiB,
                budget.Parallelism?.ToString(CultureInfo.CurrentCulture) ?? L("AutoCpu"), budget.ProbeWorkers));
        }

        var launch = Card();
        Heading(launch, "LaunchOptions");
        Toggle(launch, "Startup", vm.Settings.StartWithWindows, vm.SetStartup);
        Toggle(launch, "AutoConnect", vm.Settings.AutoConnect, value => vm.Update(s => s.AutoConnect = value));
        Toggle(launch, "AutoReconnect", vm.Settings.AutoReconnect, value => vm.Update(s => s.AutoReconnect = value));
        Paragraph(launch, L("ConnectShortcut"));

        var network = Card();
        Heading(network, "TunnelOptions");
        if (!vm.XrayActive)
        {
            if (vm.SupportsNetworkLock)
                Toggle(network, "KillSwitch", vm.Settings.KillSwitch, value => vm.Update(s => s.KillSwitch = value));
            else if (vm.Settings.KillSwitch)
            {
                Paragraph(network, L("NetworkLockUnsupported"));
                network.Children.Add(Row(MakeButton("DisableUnsupportedNetworkLock", () =>
                    Act(() => vm.Update(settings => settings.KillSwitch = false)))));
            }
            else if (vm.CliHelpInspected) Paragraph(network, L("NetworkLockUnavailable"));

            if (vm.SupportsVirtualAdapter)
                Toggle(network, "Adapter", vm.Settings.VirtualAdapter, value => vm.Update(s => s.VirtualAdapter = value));
            else if (vm.CliHelpInspected && vm.Settings.VirtualAdapter)
            {
                Paragraph(network, L("VirtualAdapterUnsupported"));
                network.Children.Add(Row(MakeButton("DisableUnsupportedAdapter", () =>
                    Act(() => vm.Update(settings => settings.VirtualAdapter = false)))));
            }
        }
        else
            Paragraph(network, L(XrayNoteKey));
        var restore = MakeButton("Restore", () => Act(vm.Restore));
        restore.IsEnabled = vm.SupportsNetworkLockRestore;
        network.Children.Add(Row(MakeButton("Check", () => Act(vm.Recheck)), restore));

        var updates = Card();
        Heading(updates, "AppUpdates");
        Paragraph(updates, string.Format(CultureInfo.CurrentCulture, L("UpdateInstalledVersion"), MainViewModel.AppVersion));
        updates.Children.Add(Row(MakeButton("CheckAppUpdate", CheckAppUpdate, true),
            MakeButton("GitHubReleases", () => OpenLink(GitHubRelease.ReleasesPage))));

        var storage = Card();
        Heading(storage, "AppData");
        var location = Input(vm.DataDirectory, 36);
        location.IsReadOnly = true;
        location.FlowDirection = FlowDirection.LeftToRight;
        AutomationProperties.SetName(location, L("AppDataPath"));
        storage.Children.Add(location);
        Paragraph(storage, L("AppDataSettings"));
        Paragraph(storage, L("AppDataBackupAndLogs"));
        storage.Children.Add(Row(MakeButton("OpenAppData", () => OpenLink(vm.DataDirectory)),
            MakeButton("Logs", () => Navigate("Logs"))));
        if (vm.Ready)
        {
            Paragraph(storage, L("AppDataWireSock"));
            string wireSockProfiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "WireSock Foundation", "WireSock Secure Connect", "Profiles");
            if (Directory.Exists(wireSockProfiles))
            {
                var profilesLocation = Input(wireSockProfiles, 36);
                profilesLocation.IsReadOnly = true;
                profilesLocation.FlowDirection = FlowDirection.LeftToRight;
                AutomationProperties.SetName(profilesLocation, L("AppDataWireSockPath"));
                storage.Children.Add(profilesLocation);
            }
        }
    }

    private void Toggle(StackPanel card, string key, bool current, Func<bool, Task> set, bool rebuild = false)
    {
        var toggle = new CheckBox { Content = Text(L(key), 14, ink), IsChecked = current, Foreground = ink,
            Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 3, 0, 4), FontSize = 14,
            MinHeight = 43, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
            Background = theme.Panel, BorderBrush = theme.Line, BorderThickness = new Thickness(1),
            Style = theme.Toggle, Cursor = Cursors.Hand };
        AutomationProperties.SetName(toggle, L(key));
        toggle.Click += async (_, _) => await Act(() => set(toggle.IsChecked == true), rebuild);
        card.Children.Add(toggle);
    }

    private void BuildTray()
    {
        tray.ContextMenuStrip?.Dispose();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(L("Open"), null, (_, _) => Reveal());
        trayConnect = new Forms.ToolStripMenuItem(L("Connect") + (XrayPage ? " · Xray" : " · WireGuard"), null,
            async (_, _) => { if (XrayPage) { Reveal(); await XrayPrimaryAction(); } else await Act(vm.Connect); });
        trayDisconnect = new Forms.ToolStripMenuItem(L("Disconnect"), null, async (_, _) => await Act(vm.Disconnect));
        menu.Items.Add(trayConnect);
        menu.Items.Add(trayDisconnect);
        var switchProfile = new Forms.ToolStripMenuItem(L("SwitchProfile"));
        foreach (var profile in vm.Settings.Profiles.Where(item => item.Engine == ProfileEngine.WireGuard))
        {
            var item = new Forms.ToolStripMenuItem(profile.Name) { Checked = profile.Id == vm.Selected?.Id };
            item.Click += async (_, _) => await Act(() => vm.Select(profile));
            switchProfile.DropDownItems.Add(item);
        }
        switchProfile.Enabled = switchProfile.DropDownItems.Count > 0;
        menu.Items.Add(switchProfile);
        trayRestore = new Forms.ToolStripMenuItem(L("Restore"), null, async (_, _) => await Act(vm.Restore));
        menu.Items.Add(trayRestore);
        menu.Items.Add(L("Exit"), null, (_, _) => Close());
        tray.ContextMenuStrip = menu;
    }

    private void UpdateLive()
    {
        bool connected = vm.Status.State == TunnelState.Connected;
        bool transitional = vm.ConnectionPhase is TunnelConnectionPhase.Connecting or TunnelConnectionPhase.Reconnecting or TunnelConnectionPhase.Disconnecting;
        string stateKey = vm.ConnectionPhase switch
        {
            TunnelConnectionPhase.Error => "ConnectionError",
            _ => vm.ConnectionPhase.ToString()
        };
        if (state is not null)
        {
            state.Text = L(stateKey);
            state.Foreground = connected ? theme.Accent : vm.ConnectionPhase == TunnelConnectionPhase.Error ? theme.Alert : transitional ? theme.Warning : ink;
        }
        if (statusDot is not null) statusDot.Fill = connected ? theme.Accent : vm.ConnectionPhase == TunnelConnectionPhase.Error ? theme.Alert : transitional ? theme.Warning : theme.Muted;
        if (diagram is not null) diagram.Connected = connected;
        if (external is not null)
        {
            external.Text = vm.Status.ExternalIp?.ToString() ?? L("UnknownMetric");
            external.ToolTip = vm.Status.ExternalIp?.ToString();
        }
        bool canConnect = XrayPage ? XrayCanConnect
            : !vm.Busy && vm.SelectedEngineReady && vm.Status.Offline && vm.Selected is not null && !NeedsRoutes;
        bool canDisconnect = !vm.Busy && vm.CanControlTunnel && !vm.Status.Offline;
        if (connectionAction is not null)
        {
            string action = XrayPage ? XrayActionKey : PrimaryKey;
            string label = L(action);
            if (!Equals(connectionAction.Content, label))
            {
                connectionAction.Content = label;
                AutomationProperties.SetName(connectionAction, label);
            }
            connectionAction.Style = action == "Disconnect" && connected ? theme.Secondary : theme.Primary;
            connectionAction.IsEnabled = XrayPage
                ? canConnect || (vm.XrayActive && canDisconnect) || (!vm.Busy && vm.Status.Offline && action is "ChooseRoutes" or "ImportXrayLinks")
                : canDisconnect || (!vm.Busy && vm.Status.Offline && (canConnect || action is "ChooseProfile" or "ChooseRoutes"));
        }
        if (XrayPage) UpdateXrayDetails();
        if (trayConnect is not null) trayConnect.Enabled = canConnect;
        if (trayDisconnect is not null) trayDisconnect.Enabled = canDisconnect;
        if (trayRestore is not null) trayRestore.Enabled = vm.SupportsNetworkLockRestore;
        tray.Text = "vipnetworkvpn · " + L(stateKey);
        notification.Text = vm.Busy ? L("Busy") :
            vm.Notice is { } notice ? L(notice) : "";
        notification.Foreground = vm.IsError ? theme.Alert : muted;
        noticeBar.Visibility = notification.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        body.IsEnabled = !vm.Busy;
        RefreshSessionHistory();
        UpdateTelemetry();
    }

    private void UpdateTelemetry()
    {
        if (telemetryHint is null) return;

        bool online = vm.Status.State == TunnelState.Connected;
        bool counters = online && vm.CountersAvailable;
        var rate = counters ? vm.CurrentRate : null;
        var latency = online ? vm.Latency : null;
        ShowValue(latencyValue!, latency is { } reply ? Unit(reply.Milliseconds, "ms") :
            online && vm.LatencyProbed ? L("RttNoReply") : L("UnknownMetric"));
        if (latency is { } reading)
            latencyValue!.ToolTip = string.Format(CultureInfo.CurrentCulture, L("RttDestination"),
                latencyValue.Text, reading.Destination);
        ShowValue(downloadValue!, rate is { } measured ? Speed(measured.DownloadBits) : L("UnknownMetric"));
        ShowValue(uploadValue!, rate is { } measuredUpload ? Speed(measuredUpload.UploadBits) : L("UnknownMetric"));
        var session = vm.SessionTraffic;
        bool showSession = vm.HasCounterBaseline;
        ShowValue(trafficValue!, showSession ? Bytes(session.Received + session.Sent) : L("UnknownMetric"));
        if (showSession)
            trafficValue!.ToolTip = string.Format(CultureInfo.CurrentCulture, L("TrafficBreakdown"),
                Bytes(session.Received), Bytes(session.Sent));

        telemetryHint.Text = L(!online ? "TelemetryOffline" : !vm.TracksConnection ? "TelemetryUnidentified" :
            counters ? "TelemetryScope" : vm.UsesVirtualAdapter ? "TelemetryAwaitingAdapter" : "TelemetryNeedsAdapter");
        if (counters && !vm.HasLatencyTarget)
            telemetryHint.Text += "\n" + L("RttNoTarget");
        var lifetime = vm.RecordedTraffic;
        recordedValue!.Text = lifetime == default ? "" :
            string.Format(CultureInfo.CurrentCulture, L("TrafficRecorded"),
                vm.MeasuredProfile ?? vm.Selected?.Name ?? "—", Bytes(lifetime.Received + lifetime.Sent));
        recordedValue.Visibility = recordedValue.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        enableAdapter!.Visibility = online && vm.TracksConnection && !vm.UsesVirtualAdapter
            ? Visibility.Visible : Visibility.Collapsed;
        bool hasTrend = counters && vm.RateHistory.Count(point => point.Rate is not null) > 1;
        trendPanel!.Visibility = hasTrend ? Visibility.Visible : Visibility.Collapsed;
        if (hasTrend) trend!.Refresh(vm.RateHistory);
    }

    private void ShowValue(TextBlock field, string value)
    {
        if (field.Text == value) return;
        field.Text = value;
        field.ToolTip = value == L("UnknownMetric") ? null : value;
    }

    private static string Unit(double value, string unit) =>
        string.Create(CultureInfo.InvariantCulture, $"{value:0.##} {unit}");

    private static string Speed(double bits) => bits switch
    {
        >= 1e9 => Unit(bits / 1e9, "Gb/s"),
        >= 1e6 => Unit(bits / 1e6, "Mb/s"),
        >= 1e3 => Unit(bits / 1e3, "kb/s"),
        _ => Unit(bits, "b/s")
    };

    private static string Bytes(long bytes) => bytes switch
    {
        >= 1L << 40 => Unit(bytes / (double)(1L << 40), "TiB"),
        >= 1L << 30 => Unit(bytes / (double)(1L << 30), "GiB"),
        >= 1L << 20 => Unit(bytes / (double)(1L << 20), "MiB"),
        >= 1L << 10 => Unit(bytes / (double)(1L << 10), "KiB"),
        _ => Unit(bytes, "B")
    };

    private async Task Act(Func<Task> work, bool rebuild = true)
    {
        if (vm.Busy) return;
        await work();
        if (rebuild || vm.IsError) Build();
        if (!IsVisible && vm.IsError && vm.Notice is { } notice)
            tray.ShowBalloonTip(3500, "vipnetworkvpn", L(notice), Forms.ToolTipIcon.Warning);
    }

    private void Reveal()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private async Task LocalInstaller()
    {
        var picker = new OpenFileDialog { Filter = "Windows installer (*.exe)|*.exe", InitialDirectory = AppContext.BaseDirectory };
        if (picker.ShowDialog(this) == true) await Act(() => vm.Install(picker.FileName, ConfirmInstall));
    }

    private bool ConfirmInstall(IReadOnlyList<InstallPackageInfo> packages)
    {
        if (!IsVisible) Reveal();
        string details = string.Join("\n\n", packages.Select(package =>
            $"{package.Product}\n{L("Publisher")}  {package.Publisher}\n{L("Size")}  {package.Bytes / 1048576d:0.00} MiB"));
        return MessageBox.Show(this,
            $"{L("InstallConsent")}\n\n{details}\n\n{L("Terms")}\n\n{Dependency.OfficialSite}\n{Dependency.License}",
            "vipnetworkvpn", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No,
            vm.Persian ? MessageBoxOptions.RtlReading : MessageBoxOptions.None) == MessageBoxResult.Yes;
    }

    private async Task ImportFile()
    {
        var dialog = new OpenFileDialog { Filter = "WireGuard (*.conf)|*.conf|All files (*.*)|*.*" };
        if (dialog.ShowDialog(this) != true) return;
        await Act(() => vm.Import(Path.GetFileNameWithoutExtension(dialog.FileName), () =>
        {
            if (new FileInfo(dialog.FileName).Length > 1024 * 1024) throw new ConfigException("BadField");
            return File.ReadAllText(dialog.FileName);
        }));
    }

    private async Task ImportText()
    {
        var dialog = Dialog("ImportText", 630, 520, out var fields);
        Heading(fields, "Name");
        var name = Input("", 36);
        name.MaxLength = 70;
        fields.Children.Add(name);
        Heading(fields, "Config");
        var config = Input("", 270);
        config.MaxLength = 1024 * 1024;
        fields.Children.Add(config);
        if (ConfirmDialog(dialog, fields)) await Act(() => vm.Import(name.Text, () => config.Text));
    }

    private async Task Rename()
    {
        if (vm.Selected is not { } profile) return;
        var dialog = Dialog("Rename", 450, 210, out var fields);
        Heading(fields, "Name");
        var name = Input(profile.Name, 36);
        name.MaxLength = 70;
        fields.Children.Add(name);
        if (ConfirmDialog(dialog, fields)) await Act(() => vm.Rename(name.Text));
    }

    private async Task Export()
    {
        if (vm.Selected is null || !Confirm("ExportWarning")) return;
        var dialog = new SaveFileDialog { Filter = "WireGuard (*.conf)|*.conf", FileName = "wireguard.conf" };
        if (dialog.ShowDialog(this) == true) await Act(() => vm.Export(dialog.FileName));
    }

    private async Task PickApps()
    {
        var dialog = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe", Multiselect = true };
        if (dialog.ShowDialog(this) == true) await Act(() => AddRoutes(dialog.FileNames));
    }

    private async Task PickFolder()
    {
        var dialog = new OpenFolderDialog { Multiselect = true };
        if (dialog.ShowDialog(this) == true) await Act(() => AddRoutes(dialog.FolderNames));
    }

    private bool Confirm(string key) => MessageBox.Show(this, L(key), "vipnetworkvpn", MessageBoxButton.YesNo,
        MessageBoxImage.Question, MessageBoxResult.No,
        vm.Persian ? MessageBoxOptions.RtlReading : MessageBoxOptions.None) == MessageBoxResult.Yes;

    private void Tell(string key) => MessageBox.Show(L(key), "vipnetworkvpn", MessageBoxButton.OK, MessageBoxImage.Information);
    private Task OpenLink(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { Tell("Unexpected"); }
        return Task.CompletedTask;
    }

    private Window Dialog(string key, int width, int height, out StackPanel fields)
    {
        fields = new StackPanel { Margin = new Thickness(22) };
        var dialog = new Window { Owner = this, Title = L(key), Content = fields, Width = width, Height = height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = theme.Canvas, Foreground = ink, FontFamily = FontFamily, FlowDirection = FlowDirection,
            ShowInTaskbar = false, UseLayoutRounding = true };
        dialog.SourceInitialized += (_, _) => ApplyCaptionColors(dialog);
        return dialog;
    }

    private bool ConfirmDialog(Window dialog, StackPanel fields)
    {
        AddDialogButtons(dialog, fields, "OK");
        return dialog.ShowDialog() == true;
    }

    private Button AddDialogButtons(Window dialog, StackPanel fields, string confirmLabel)
    {
        var ok = MakeButton(confirmLabel, () => { dialog.DialogResult = true; return Task.CompletedTask; }, true);
        ok.IsDefault = true;
        var cancel = MakeButton("Cancel", () => { dialog.DialogResult = false; return Task.CompletedTask; });
        cancel.IsCancel = true;
        fields.Children.Add(Row(ok, cancel));
        return ok;
    }

    private StackPanel Card(Thickness? margin = null)
    {
        var content = new StackPanel();
        var container = Tile(content, theme.Panel, new Thickness(19));
        container.Margin = margin ?? new Thickness(0, 0, 0, 13);
        body.Children.Add(container);
        return content;
    }

    private Border Tile(UIElement content, Brush background, Thickness padding) =>
        new() { Background = background, CornerRadius = new CornerRadius(DeskTokens.CardRadius), BorderBrush = theme.Line,
            BorderThickness = new Thickness(1), Padding = padding, Child = content };

    private Border IconTile(string glyph) => new()
    {
        Width = 36, Height = 36, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(10),
        Margin = new Thickness(0, 0, 0, 9), Background = theme.Surface, Child = Glyph(glyph, 16, theme.Accent)
    };

    private Border EmptyState(string glyph, string title, string description)
    {
        var content = new StackPanel { Margin = new Thickness(2) };
        content.Children.Add(IconTile(glyph));
        Heading(content, title);
        Paragraph(content, L(description));
        return Tile(content, theme.Inset, new Thickness(16));
    }

    private static TextBlock Text(string value, double size, Brush brush, FontWeight? weight = null) =>
        new() { Text = value, FontSize = size, Foreground = brush, FontWeight = weight ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap };

    private void Heading(StackPanel parent, string key)
    {
        var heading = Text(L(key), 18, ink, FontWeights.SemiBold);
        heading.Margin = new Thickness(0, 0, 0, 7);
        parent.Children.Add(heading);
    }

    private void Paragraph(StackPanel parent, string value)
    {
        var description = Text(value, 14, muted);
        description.LineHeight = 24;
        description.Margin = new Thickness(0, 0, 0, 11);
        parent.Children.Add(description);
    }

    private TextBlock Metric(Grid parent, int column, string glyph, string key, string value)
    {
        var stack = new StackPanel();
        stack.Children.Add(IconTile(glyph));
        stack.Children.Add(Text(L(key), 12, muted));
        var output = Text(value, 17, ink, FontWeights.SemiBold);
        output.Margin = new Thickness(0, 4, 0, 0);
        output.TextTrimming = TextTrimming.CharacterEllipsis;
        output.TextWrapping = TextWrapping.NoWrap;
        output.ToolTip = value != "—" ? value : null;
        stack.Children.Add(output);
        var tile = Tile(stack, theme.Panel, new Thickness(13));
        tile.Margin = new Thickness(0, 0, column < 2 ? 10 : 0, 0);
        Grid.SetColumn(tile, column);
        parent.Children.Add(tile);
        return output;
    }

    private static TextBlock Glyph(string glyph, double size, Brush ink) => new()
    {
        Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = size, Foreground = ink,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        FlowDirection = FlowDirection.LeftToRight, IsHitTestVisible = false
    };

    private static StackPanel IconLabel(string glyph, string label, Brush ink)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = Glyph(glyph, 16, ink);
        icon.Margin = new Thickness(0, 0, 10, 0);
        content.Children.Add(icon);
        content.Children.Add(Text(label, 14, ink, FontWeights.SemiBold));
        return content;
    }

    private Button MakeButton(string key, Func<Task> click, bool primary = false)
    {
        var button = new Button { Content = L(key), MinHeight = 39, FontWeight = FontWeights.SemiBold, FontSize = 14,
            Style = primary ? theme.Primary : theme.Secondary, BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(13, 6, 13, 6), Margin = new Thickness(0, 3, 7, 3), Cursor = Cursors.Hand };
        AutomationProperties.SetName(button, L(key));
        button.Click += async (_, _) =>
        {
            if (vm.Busy && key is not ("OK" or "Cancel")) return;
            await click();
        };
        return button;
    }

    private static WrapPanel Row(params UIElement[] elements)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 5, 0, 7) };
        foreach (var item in elements) row.Children.Add(item);
        return row;
    }

    private WrapPanel Choices(string[] choices, int selection, Func<int, Task> choose)
    {
        string group = Guid.NewGuid().ToString("N");
        var row = Row();
        for (int i = 0; i < choices.Length; i++)
        {
            int index = i;
            var option = new RadioButton { Content = choices[i], IsChecked = i == selection, GroupName = group,
                Style = theme.Choice, Background = theme.Inset, Foreground = ink, BorderBrush = theme.Line,
                BorderThickness = new Thickness(1), MinHeight = 37, Padding = new Thickness(12, 4, 12, 4),
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 4), Cursor = Cursors.Hand };
            option.Checked += async (_, _) => await choose(index);
            row.Children.Add(option);
        }
        return row;
    }

    private sealed record RouteItem(string Title, string Location);

    private ListBox RouteList(IEnumerable<string> paths)
    {
        var list = MakeList(paths.Select(path => new RouteItem(AppCatalog.RouteName(path), path)).ToArray(), 205);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding(nameof(RouteItem.Location)));
        var title = new FrameworkElementFactory(typeof(TextBlock));
        title.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        title.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        title.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(RouteItem.Title)));
        panel.AppendChild(title);
        var path = new FrameworkElementFactory(typeof(TextBlock));
        path.SetValue(TextBlock.FontSizeProperty, 11d);
        path.SetValue(TextBlock.ForegroundProperty, muted);
        path.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        path.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(RouteItem.Location)));
        panel.AppendChild(path);
        list.ItemTemplate = new DataTemplate(typeof(RouteItem)) { VisualTree = panel };
        return list;
    }

    private ListBox MakeList(System.Collections.IEnumerable values, int height) => new()
    {
        ItemsSource = values, Style = theme.List, ItemContainerStyle = theme.ListItem,
        Background = theme.Inset, Foreground = ink, BorderBrush = theme.Line, BorderThickness = new Thickness(1),
        Height = height, FontSize = 14, Padding = new Thickness(4), Margin = new Thickness(0, 5, 0, 8)
    };

    private TextBox Input(string value, int height)
    {
        bool multi = height > 80;
        return new TextBox { Text = value, Height = height, AcceptsReturn = multi, Style = theme.TextInput,
            FontFamily = FontFamily, FontSize = 14,
            FlowDirection = multi ? FlowDirection.LeftToRight : FlowDirection,
            Background = theme.Inset, Foreground = ink, BorderBrush = theme.Line, CaretBrush = ink,
            BorderThickness = new Thickness(1), Padding = new Thickness(9),
            Margin = new Thickness(0, 0, 0, 10), VerticalScrollBarVisibility = multi ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled };
    }

    private void ApplyCaptionColors(Window window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || SystemParameters.HighContrast) return;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        SetCaptionColor(handle, 35, theme.Rail);
        SetCaptionColor(handle, 36, ink);
    }

    private static void SetCaptionColor(IntPtr handle, int attribute, Brush brush)
    {
        var color = ((SolidColorBrush)brush).Color;
        int colorRef = color.R | (color.G << 8) | (color.B << 16);
        _ = DwmSetWindowAttribute(handle, attribute, ref colorRef, sizeof(int));
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
