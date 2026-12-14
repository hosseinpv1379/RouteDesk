using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace RouteDesk.App;

internal sealed partial class MainWindow
{
    private Grid drawer = null!;
    private DockPanel workspace = null!;
    private Button menuToggle = null!;
    private Button closeMenu = null!;
    private TextBox? serverSearch;

    private Button ToolbarIcon(string key, string symbol, Func<Task> click)
    {
        var button = MakeButton(key, click);
        button.Style = theme.Navigation;
        button.Content = Glyph(symbol, 18, ink);
        button.ToolTip = L(key);
        button.Padding = new Thickness(9);
        button.Width = 40;
        return button;
    }

    private void ToggleDrawer(bool open)
    {
        drawer.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        workspace.IsEnabled = !open;
        if (open) closeMenu.Focus();
        else menuToggle.Focus();
    }

    private void ShellKeys(object sender, KeyEventArgs args)
    {
        if (drawer.IsVisible)
        {
            if (args.Key == Key.Escape) { ToggleDrawer(false); args.Handled = true; }
            return;
        }
        if (vm.Busy) return;
        if (args.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && serverSearch is not null)
        {
            serverSearch.Focus();
            serverSearch.SelectAll();
            args.Handled = true;
        }
        if ((args.Key == Key.System ? args.SystemKey : args.Key) == Key.G && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Alt))
        {
            args.Handled = true;
            if (!args.IsRepeat) _ = ToggleConnection();
        }
    }

    private bool WireGuardPage => page is "Home" or "Servers" or "Games";

    private void EngineTabs()
    {
        var tabs = Row();
        var destinations = XrayPage ? new[]
        {
            ("Xray", "Profiles", "\uE968"), ("Subscriptions", "Subscriptions", "\uE8EF"),
            ("XrayApps", "ChooseRoutes", "\uE71D")
        } : new[]
        {
            ("Home", "Home", "\uE80F"), ("Servers", "Profiles", "\uE968"), ("Games", "Games", "\uE7FC")
        };
        foreach (var (target, key, icon) in destinations)
        {
            var tab = MakeButton(key, () => Navigate(target));
            tab.Style = target == page ? theme.SelectedNavigation : theme.Navigation;
            tab.Content = IconLabel(icon, L(key), target == page ? theme.Accent : muted);
            tabs.Children.Add(tab);
        }
        body.Children.Add(tabs);
    }

    private DockPanel CreateShell()
    {
        var root = new Grid();
        Content = root;
        workspace = new DockPanel();
        root.Children.Add(workspace);
        var toolbar = new DockPanel { Margin = new Thickness(13, 6, 12, 6) };
        menuToggle = ToolbarIcon("OpenMenu", "\uE700", () => { ToggleDrawer(true); return Task.CompletedTask; });
        toolbar.Children.Add(menuToggle);
        var mark = new Image { Source = Icon, Width = 33, Height = 33, FlowDirection = FlowDirection.LeftToRight };
        toolbar.Children.Add(mark);
        var brand = Text("vipnetworkvpn", 19, ink, FontWeights.Bold);
        brand.FontFamily = new FontFamily("Segoe UI");
        brand.FlowDirection = FlowDirection.LeftToRight;
        brand.VerticalAlignment = VerticalAlignment.Center;
        brand.Margin = new Thickness(9, 0, 18, 0);
        toolbar.Children.Add(brand);
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        tools.Children.Add(ToolbarIcon("SwitchTheme", vm.Settings.LightTheme ? "\uE708" : "\uE706",
            () => Act(() => vm.Update(s => s.LightTheme = !s.LightTheme))));
        tools.Children.Add(ToolbarIcon("Settings", "\uE713", () => Navigate("Settings")));
        DockPanel.SetDock(tools, Dock.Right);
        toolbar.Children.Add(tools);
        var engines = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var (target, name) in new[] { ("Xray", "Xray"), ("Home", "WireGuard") })
        {
            if (target == "Xray" && !vm.XrayArchitectureSupported) continue;
            bool active = target == "Xray" ? preferXray : !preferXray;
            var engine = MakeButton(target, () => Navigate(target));
            engine.Content = name;
            engine.MinWidth = 100;
            engine.Style = active ? theme.SelectedNavigation : theme.Navigation;
            AutomationProperties.SetName(engine, name);
            engines.Children.Add(engine);
        }
        toolbar.Children.Add(engines);
        var bar = new Border { Background = theme.Rail, BorderBrush = theme.Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = toolbar };
        DockPanel.SetDock(bar, Dock.Top);
        workspace.Children.Add(bar);

        drawer = new Grid { Visibility = Visibility.Collapsed };
        root.Children.Add(drawer);
        var backdrop = new Border { Background = new SolidColorBrush(Color.FromArgb(105, 3, 10, 28)) };
        backdrop.MouseLeftButtonDown += (_, _) => ToggleDrawer(false);
        drawer.Children.Add(backdrop);
        var pane = new DockPanel { Width = 272, HorizontalAlignment = HorizontalAlignment.Left, Background = theme.Panel };
        KeyboardNavigation.SetTabNavigation(pane, KeyboardNavigationMode.Cycle);
        drawer.Children.Add(pane);
        var top = new DockPanel { Margin = new Thickness(13, 6, 12, 6) };
        closeMenu = ToolbarIcon("CloseMenu", "\uE711", () => { ToggleDrawer(false); return Task.CompletedTask; });
        top.Children.Add(closeMenu);
        var title = Text(L("OpenMenu"), 17, ink, FontWeights.SemiBold);
        title.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(title);
        DockPanel.SetDock(top, Dock.Top);
        pane.Children.Add(top);
        var version = Text($"vipnetworkvpn   ·   v{MainViewModel.AppVersion}", 12, muted);
        version.FlowDirection = FlowDirection.LeftToRight;
        version.Margin = new Thickness(21, 12, 21, 17);
        DockPanel.SetDock(version, Dock.Bottom);
        pane.Children.Add(version);
        var links = new StackPanel { Margin = new Thickness(12, 0, 12, 6) };
        pane.Children.Add(new ScrollViewer { Content = links, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        void Section(string text)
        {
            var label = Text(text, 12, muted, FontWeights.SemiBold);
            label.Margin = new Thickness(12, 14, 12, 4);
            links.Children.Add(label);
        }
        void Link(string target, string key, string symbol)
        {
            var button = MakeButton(key, () => Navigate(target));
            button.Content = IconLabel(symbol, L(key), page == target ? theme.Accent : ink);
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Style = page == target ? theme.SelectedNavigation : theme.Navigation;
            button.Margin = new Thickness(0, 1, 0, 1);
            links.Children.Add(button);
        }
        if (vm.XrayArchitectureSupported)
        {
            Section("Xray");
            Link("Xray", "Profiles", "\uE968");
            Link("Subscriptions", "Subscriptions", "\uE8EF");
            Link("XrayApps", "ChooseRoutes", "\uE71D");
        }
        Section("WireGuard");
        Link("Home", "Home", "\uE80F");
        Link("Servers", "Profiles", "\uE968");
        Link("Games", "Games", "\uE7FC");
        Section(L("Tools"));
        Link("Network", "Network", "\uE774");
        Link("Logs", "Logs", "\uE9D9");
        Link("Settings", "Settings", "\uE713");
        return workspace;
    }
}
