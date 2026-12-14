using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using RouteDesk.Core;
using RouteDesk.WireSock;

namespace RouteDesk.App;

internal sealed partial class MainWindow
{
    private bool preferXray;
    private Button connectionAction = null!;
    private TextBlock actionCaption = null!, barStatus = null!, barServer = null!, barMode = null!, barTraffic = null!;
    private Ellipse barDot = null!;
    private ProgressBar barProgress = null!;

    private ConnectionControl CurrentControl => ConnectionControl.Resolve(preferXray, vm.XrayActive,
        vm.Status.State, vm.Busy, vm.CanControlTunnel, preferXray ? vm.XrayReady : vm.Ready,
        preferXray ? vm.XrayReady : vm.SelectedEngineReady,
        preferXray ? vm.SelectedXray is not null : vm.Selected is not null,
        preferXray ? NeedsXrayRoutes : NeedsRoutes);

    private Task ToggleConnection()
    {
        var control = CurrentControl;
        if (!control.Enabled) return Task.CompletedTask;
        if (control.Action == "Check" && control.Xray && vm.Status.Offline && !vm.XrayReady)
        {
            Tell(vm.XrayArchitectureSupported ? "XrayMissing" : "UnsupportedXrayArchitecture");
            return Task.CompletedTask;
        }
        return control.Action switch
        {
            "Disconnect" => Act(vm.Disconnect, rebuild: page != "Xray"),
            "Connect" => control.Xray ? ConnectXrayWithConsent() : Act(vm.Connect),
            "Check" => Act(vm.Recheck),
            "MissingEngine" => page == "Home" ? Act(vm.Recheck) : Navigate("Home"),
            "ChooseProfile" => page == "Servers" ? ImportFile() : Navigate("Servers"),
            "ImportXrayLinks" => ImportXrayLinks(),
            "ChooseRoutes" => page == (control.Xray ? "XrayApps" : "Games")
                ? PickApps() : Navigate(control.Xray ? "XrayApps" : "Games"),
            _ => Task.CompletedTask
        };
    }

    private void BuildConnectionBar(DockPanel area)
    {
        var grid = new Grid { Margin = new Thickness(23, 12, 23, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        TextBlock Line(double size, Brush color, FontWeight weight)
        {
            var line = Text("", size, color, weight);
            line.TextWrapping = TextWrapping.NoWrap;
            line.TextTrimming = TextTrimming.CharacterEllipsis;
            return line;
        }
        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        var statusLine = new DockPanel();
        barDot = new Ellipse { Width = 9, Height = 9, Margin = new Thickness(0, 0, 9, 0) };
        statusLine.Children.Add(barDot);
        barStatus = Line(15, ink, FontWeights.SemiBold);
        AutomationProperties.SetLiveSetting(barStatus, AutomationLiveSetting.Polite);
        statusLine.Children.Add(barStatus);
        details.Children.Add(statusLine);
        barServer = Line(13, muted, FontWeights.Normal);
        barServer.Margin = new Thickness(0, 3, 0, 0);
        details.Children.Add(barServer);
        grid.Children.Add(details);

        connectionAction = MakeButton("Connect", ToggleConnection);
        connectionAction.MinWidth = 216;
        connectionAction.MaxWidth = 270;
        connectionAction.MinHeight = 54;
        connectionAction.Margin = new Thickness(0);
        connectionAction.Padding = new Thickness(22, 7, 22, 7);
        connectionAction.BorderThickness = new Thickness(2);
        AutomationProperties.SetAutomationId(connectionAction, "ConnectionToggle");
        AutomationProperties.SetAcceleratorKey(connectionAction, "Ctrl+Alt+G");
        var content = new StackPanel { Orientation = Orientation.Horizontal, IsHitTestVisible = false };
        content.Children.Add(new Path
        {
            Data = Geometry.Parse("M 7,4 A 9,9 0 1 0 17,4 M 12,1 L 12,11"),
            Stroke = Brushes.White, StrokeThickness = 2.3, StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round, Width = 24, Height = 24,
            Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center
        });
        actionCaption = Line(17, Brushes.White, FontWeights.SemiBold);
        actionCaption.VerticalAlignment = VerticalAlignment.Center;
        content.Children.Add(actionCaption);
        connectionAction.Content = content;
        Grid.SetColumn(connectionAction, 1);
        grid.Children.Add(connectionAction);

        var stats = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        barMode = Line(14, ink, FontWeights.SemiBold);
        barMode.TextAlignment = TextAlignment.Right;
        barTraffic = Line(12, muted, FontWeights.Normal);
        barTraffic.TextAlignment = TextAlignment.Right;
        barTraffic.Margin = new Thickness(0, 3, 0, 0);
        stats.Children.Add(barMode);
        stats.Children.Add(barTraffic);
        Grid.SetColumn(stats, 2);
        grid.Children.Add(stats);

        var footer = new Grid { Background = theme.Rail };
        footer.Children.Add(grid);
        barProgress = new ProgressBar { Height = 2, Background = theme.Line, Foreground = theme.Accent,
            BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        footer.Children.Add(barProgress);
        DockPanel.SetDock(footer, Dock.Bottom);
        area.Children.Add(footer);
    }

    private void UpdateConnectionBar(string stateKey, bool connected, bool transitional)
    {
        var control = CurrentControl;
        string engine = control.Xray ? "Xray" : "WireGuard";
        string action = vm.ConnectionOperation ?? control.Action;
        bool stopping = control.Action == "Disconnect" && action is not ("Connecting" or "Reconnecting");
        string label = L(action);
        actionCaption.Text = label;
        connectionAction.Style = stopping ? theme.DisconnectAction : theme.ConnectAction;
        connectionAction.IsEnabled = control.Enabled;
        AutomationProperties.SetName(connectionAction, label + " · " + engine);
        barProgress.IsIndeterminate = transitional || vm.ConnectionOperation is not null;
        barStatus.Text = engine + "  ·  " + L(vm.ConnectionOperation ?? stateKey);
        barDot.Fill = barProgress.IsIndeterminate ? theme.Warning : connected ? theme.Accent :
            vm.ConnectionPhase == TunnelConnectionPhase.Error ? theme.Alert : muted;
        var selected = control.Xray ? vm.SelectedXray : vm.Selected;
        bool active = control.Action == "Disconnect";
        barServer.Text = (active ? vm.ActiveProfileName : selected?.Name)
            ?? L(active ? "UnknownMetric" : control.Xray ? "XrayNoServer" : "NoProfile");
        barServer.ToolTip = barServer.Text;
        barMode.Text = (control.Xray ? vm.XrayRoutes.Mode : active ? vm.ActiveWireGuardMode : vm.Selected?.Mode) switch
        {
            SplitMode.Include => L("IncludeShort"),
            SplitMode.Exclude => L("ExcludeShort"),
            SplitMode.Full => L("FullShort"),
            _ => L("RoutingMode")
        };
        barMode.ToolTip = barMode.Text;
        UpdateTraffic();
        if (trayAction is not null)
        {
            trayAction.Text = label + " · " + engine;
            trayAction.Enabled = control.Enabled;
        }
    }

    private void UpdateTraffic()
    {
        bool online = vm.Status.State == TunnelState.Connected;
        var rate = vm.XrayActive ? vm.XrayRate : vm.CurrentRate;
        barTraffic.FlowDirection = FlowDirection.LeftToRight;
        barTraffic.Text = online && rate is { } sample
            ? $"↓ {Speed(sample.DownloadBits)}    ↑ {Speed(sample.UploadBits)}"
            : "Ctrl + Alt + G";
        if (online && vm.XrayActive && rate.HasValue)
        {
            var total = vm.XrayTotal;
            barTraffic.Text += "    ∑ " + Bytes(total.Received + total.Sent);
        }
        barTraffic.ToolTip = online && vm.XrayActive ? L("TunScope") : L("ConnectShortcut");
    }
}
