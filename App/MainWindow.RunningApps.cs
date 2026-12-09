using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace RouteDesk.App;

internal sealed partial class MainWindow
{
    private async Task PickRunning()
    {
        var dialog = Dialog("Running", 740, 535, out var fields);
        var search = Input("", 36);
        Heading(fields, "SearchRunning");
        AutomationProperties.SetName(search, L("SearchRunning"));
        fields.Children.Add(search);

        var apps = Array.Empty<RunningApp>();
        var list = MakeList(apps, 315);
        list.SelectionMode = SelectionMode.Extended;
        list.FlowDirection = FlowDirection.LeftToRight;
        list.ItemTemplate = RunningAppTemplate();
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, L("Running"));
        fields.Children.Add(list);

        var status = Text(L("LoadingRunning"), 12, muted);
        status.MinHeight = 19;
        fields.Children.Add(status);
        var add = AddDialogButtons(dialog, fields, "AddSelectedApps");
        add.IsEnabled = false;

        var selected = new HashSet<RunningApp>();
        bool loaded = false;
        bool refreshing = false;

        void UpdateStatus()
        {
            add.IsEnabled = selected.Count > 0;
            string message = apps.Length == 0 ? L("NoRunning") : list.Items.Count == 0 ? L("NoRunningMatches") : "";
            string count = selected.Count > 0
                ? string.Format(CultureInfo.CurrentCulture, L("RunningSelected"), selected.Count) : "";
            status.Text = string.Join("  ·  ", new[] { message, count }.Where(text => text.Length > 0));
        }

        void Filter()
        {
            if (!loaded) return;
            string query = search.Text.Trim();
            var matches = apps.Where(app => app.Matches(query)).ToArray();
            refreshing = true;
            list.UnselectAll();
            list.ItemsSource = matches;
            foreach (var app in matches.Where(selected.Contains))
                list.SelectedItems.Add(app);
            refreshing = false;
            UpdateStatus();
        }

        search.TextChanged += (_, _) => Filter();
        list.SelectionChanged += (_, change) =>
        {
            if (refreshing) return;
            selected.ExceptWith(change.RemovedItems.Cast<RunningApp>());
            selected.UnionWith(change.AddedItems.Cast<RunningApp>());
            UpdateStatus();
        };
        dialog.Loaded += async (_, _) =>
        {
            search.Focus();
            try { apps = await Task.Run(RunningApp.Read); }
            catch (Win32Exception)
            {
                if (dialog.IsVisible) status.Text = L("Unexpected");
                return;
            }
            if (!dialog.IsVisible) return;
            loaded = true;
            Filter();
        };

        if (dialog.ShowDialog() == true)
            await Act(() => vm.AddPaths(apps.Where(selected.Contains).Select(app => app.ExecutablePath).ToArray()));
    }

    private DataTemplate RunningAppTemplate()
    {
        var row = new FrameworkElementFactory(typeof(DockPanel));
        row.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(RunningApp.ExecutablePath)));
        var icon = new FrameworkElementFactory(typeof(Image));
        icon.SetValue(DockPanel.DockProperty, Dock.Left);
        icon.SetValue(FrameworkElement.WidthProperty, 28d);
        icon.SetValue(FrameworkElement.HeightProperty, 28d);
        icon.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 12, 0));
        icon.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        icon.SetBinding(Image.SourceProperty, new Binding(nameof(RunningApp.Icon)));
        row.AppendChild(icon);

        var caption = new FrameworkElementFactory(typeof(StackPanel));
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(RunningApp.Name)));
        caption.AppendChild(name);
        var path = new FrameworkElementFactory(typeof(TextBlock));
        path.SetValue(TextBlock.FontSizeProperty, 11d);
        path.SetValue(TextBlock.ForegroundProperty, muted);
        path.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        path.SetBinding(TextBlock.TextProperty, new Binding(nameof(RunningApp.ExecutablePath)));
        caption.AppendChild(path);
        row.AppendChild(caption);
        return new DataTemplate(typeof(RunningApp)) { VisualTree = row };
    }
}
