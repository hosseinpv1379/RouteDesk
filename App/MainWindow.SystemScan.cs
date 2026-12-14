using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using RouteDesk.Core;

namespace RouteDesk.App;

internal sealed record DetectedAppRow(DetectedApp App, string Name, string Detail, string Folder, bool Routed, BitmapSource Icon)
{
    public bool Matches(string query, AppCategory? category) =>
        (category is null || App.Category == category) &&
        (query.Length == 0 || Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
         Folder.Contains(query, StringComparison.OrdinalIgnoreCase));
}

internal sealed partial class MainWindow
{
    private async Task PickDetected()
    {
        var dialog = Dialog("ScanSystem", 760, 690, out var fields);
        Paragraph(fields, L("ScanSystemNote"));
        AppCategory? category = null;
        var search = Input("", 36);
        AutomationProperties.SetName(search, L("SearchDetected"));
        fields.Children.Add(search);

        var rows = Array.Empty<DetectedAppRow>();
        var list = MakeList(rows, 300);
        list.SelectionMode = SelectionMode.Extended;
        list.FlowDirection = FlowDirection.LeftToRight;
        list.ItemTemplate = DetectedAppTemplate();
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, L("ScanSystem"));
        fields.Children.Add(list);

        var status = Text(L("ScanningSystem"), 12, muted);
        status.MinHeight = 19;
        fields.Children.Add(status);
        var selectAll = MakeButton("SelectAllShown", () =>
        {
            list.SelectAll();
            return Task.CompletedTask;
        });
        selectAll.IsEnabled = false;
        fields.Children.Add(Row(selectAll));
        var add = AddDialogButtons(dialog, fields, "AddSelectedFolders");
        add.IsEnabled = false;

        var selected = new HashSet<DetectedAppRow>();
        bool loaded = false;
        bool refreshing = false;

        void UpdateStatus()
        {
            add.IsEnabled = selected.Count > 0;
            selectAll.IsEnabled = list.Items.Count > 0;
            string message = rows.Length == 0 ? L("NoDetectedApps") : list.Items.Count == 0 ? L("NoDetectedMatches")
                : string.Format(CultureInfo.CurrentCulture, L("DetectedCount"), list.Items.Count);
            string count = selected.Count > 0
                ? string.Format(CultureInfo.CurrentCulture, L("RunningSelected"), selected.Count) : "";
            status.Text = string.Join("  ·  ", new[] { message, count }.Where(text => text.Length > 0));
        }

        void Filter()
        {
            if (!loaded) return;
            string query = search.Text.Trim();
            var matches = rows.Where(row => row.Matches(query, category)).ToArray();
            refreshing = true;
            list.UnselectAll();
            list.ItemsSource = matches;
            foreach (var row in matches.Where(selected.Contains)) list.SelectedItems.Add(row);
            refreshing = false;
            UpdateStatus();
        }

        fields.Children.Insert(fields.Children.IndexOf(search), Choices(
            [L("CategoryAll"), L("CategoryGame"), L("CategorySocial"), L("CategoryAI")], 0, pick =>
            {
                category = pick == 0 ? null : (AppCategory)(pick - 1);
                Filter();
                return Task.CompletedTask;
            }));
        search.TextChanged += (_, _) => Filter();
        list.SelectionChanged += (_, change) =>
        {
            if (refreshing) return;
            selected.ExceptWith(change.RemovedItems.Cast<DetectedAppRow>());
            // Folders already in the list are shown for reference but not added again.
            selected.UnionWith(change.AddedItems.Cast<DetectedAppRow>().Where(row => !row.Routed));
            UpdateStatus();
        };
        dialog.Loaded += async (_, _) =>
        {
            search.Focus();
            var routed = CurrentRoutes.ToArray();
            (DetectedApp App, BitmapSource Icon)[] apps;
            // Icons are read on the scan thread; ReadIcon returns frozen bitmaps that the UI thread can use.
            try
            {
                apps = await Task.Run(() => SystemScan.Run()
                    .Select(app => (App: app, Icon: (app.Icon is { } file ? RunningApp.ReadIcon(file) : null) ?? RunningApp.FallbackIcon))
                    .ToArray());
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                if (dialog.IsVisible) status.Text = L("ScanSystemFailed");
                return;
            }
            if (!dialog.IsVisible) return;
            rows = apps.Select(item =>
            {
                var app = item.App;
                bool covered = AppCatalog.IsCovered(app.Folder, routed);
                string detail = L("Category" + app.Category) + " · " + L("Source" + app.Source) +
                    (covered ? " · " + L("AlreadyRouted") : "");
                return new DetectedAppRow(app, AppCatalog.RouteName(app.Folder, app.Name), detail, app.Folder, covered, item.Icon);
            }).ToArray();
            loaded = true;
            Filter();
        };

        if (dialog.ShowDialog() == true && selected.Count > 0)
            await Act(() => AddRoutes(selected.Select(row => row.Folder).ToArray()));
    }

    private DataTemplate DetectedAppTemplate()
    {
        var row = new FrameworkElementFactory(typeof(DockPanel));
        row.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 3, 2, 3));
        row.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(DetectedAppRow.Folder)));
        var icon = new FrameworkElementFactory(typeof(Image));
        icon.SetValue(DockPanel.DockProperty, Dock.Left);
        icon.SetValue(FrameworkElement.WidthProperty, 32d);
        icon.SetValue(FrameworkElement.HeightProperty, 32d);
        icon.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 12, 0));
        icon.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        icon.SetBinding(Image.SourceProperty, new Binding(nameof(DetectedAppRow.Icon)));
        row.AppendChild(icon);
        var caption = new FrameworkElementFactory(typeof(StackPanel));
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(DetectedAppRow.Name)));
        caption.AppendChild(name);
        var detail = new FrameworkElementFactory(typeof(TextBlock));
        detail.SetValue(TextBlock.FontSizeProperty, 11d);
        detail.SetValue(TextBlock.ForegroundProperty, muted);
        detail.SetBinding(TextBlock.TextProperty, new Binding(nameof(DetectedAppRow.Detail)));
        caption.AppendChild(detail);
        var folder = new FrameworkElementFactory(typeof(TextBlock));
        folder.SetValue(TextBlock.FontSizeProperty, 11d);
        folder.SetValue(TextBlock.ForegroundProperty, muted);
        folder.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        folder.SetBinding(TextBlock.TextProperty, new Binding(nameof(DetectedAppRow.Folder)));
        caption.AppendChild(folder);
        row.AppendChild(caption);
        return new DataTemplate(typeof(DetectedAppRow)) { VisualTree = row };
    }
}
