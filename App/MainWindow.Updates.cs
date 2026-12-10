using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using RouteDesk.Core;
using RouteDesk.WireSock;

namespace RouteDesk.App;

internal sealed partial class MainWindow
{
    private async Task CheckAppUpdate()
    {
        var picker = Dialog("AppUpdates", 560, 315, out var fields);
        picker.SizeToContent = SizeToContent.Height;
        Heading(fields, "UpdateRouteChoice");
        if (vm.Status.State == TunnelState.Connected)
            Paragraph(fields, L("UpdateConnectionPause"));

        Profile? via = null;
        var profiles = new ComboBox
        {
            ItemsSource = vm.Settings.Profiles.Where(profile => profile.Engine == ProfileEngine.WireGuard).ToArray(),
            DisplayMemberPath = nameof(Profile.Name),
            SelectedItem = vm.Selected,
            MinHeight = 34,
            Margin = new Thickness(0, 0, 0, 7),
            MaxDropDownHeight = 230
        };
        if (profiles.SelectedIndex < 0 && profiles.Items.Count > 0) profiles.SelectedIndex = 0;
        AutomationProperties.SetName(profiles, L("UpdateProfile"));
        if (vm.Ready && profiles.Items.Count > 0)
        {
            Heading(fields, "UpdateProfile");
            fields.Children.Add(profiles);
        }

        var direct = MakeButton("UpdateDirect", () => { picker.DialogResult = true; return Task.CompletedTask; }, true);
        var tunneled = MakeButton("UpdateWireGuard", () =>
        {
            via = profiles.SelectedItem as Profile;
            if (via is not null) picker.DialogResult = true;
            return Task.CompletedTask;
        });
        tunneled.IsEnabled = vm.Ready && profiles.SelectedItem is Profile;
        profiles.SelectionChanged += (_, _) => tunneled.IsEnabled = vm.Ready && profiles.SelectedItem is Profile;
        var cancel = MakeButton("Cancel", () => { picker.DialogResult = false; return Task.CompletedTask; });
        cancel.IsCancel = true;
        fields.Children.Add(Row(direct, tunneled, cancel));
        if (picker.ShowDialog() != true) return;

        using var cancellation = new CancellationTokenSource();
        var operation = Dialog("AppUpdates", 540, 230, out var progressFields);
        operation.SizeToContent = SizeToContent.Height;
        string route = via is null ? L("UpdateDirect") : $"{L("UpdateWireGuard")} · {via.Name}";
        Paragraph(progressFields, route);
        var message = Text(L("UpdateChecking"), 14, ink);
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        progressFields.Children.Add(message);
        var bar = new ProgressBar
        {
            Height = 8, Maximum = 100, IsIndeterminate = true, Foreground = theme.Accent,
            Background = theme.Inset, Margin = new Thickness(0, 10, 0, 6), FlowDirection = FlowDirection.LeftToRight
        };
        AutomationProperties.SetName(bar, L("UpdateDownloading"));
        progressFields.Children.Add(bar);
        var stop = MakeButton("Cancel", () => { cancellation.Cancel(); return Task.CompletedTask; });
        stop.Click += (_, _) => stop.IsEnabled = false;
        stop.IsCancel = true;
        progressFields.Children.Add(Row(stop));

        bool finished = false;
        PreparedAppUpdate? prepared = null;
        operation.Closing += (_, args) =>
        {
            if (finished) return;
            args.Cancel = true;
            cancellation.Cancel();
            stop.IsEnabled = false;
        };
        operation.Loaded += async (_, _) =>
        {
            var progress = new Progress<AppUpdateProgress>(state =>
            {
                if (finished) return;
                bar.IsIndeterminate = state.Percent is null;
                bar.Value = state.Percent ?? 0;
                message.Text = state.Percent is double percent
                    ? $"{L(state.Label)}  {percent:0}%" : L(state.Label);
            });
            try
            {
                prepared = await vm.DownloadUpdate(via, package => ConfirmAppUpdate(operation, package), progress, cancellation.Token);
            }
            finally
            {
                finished = true;
                operation.Close();
            }
        };
        operation.ShowDialog();
        if (prepared is not null && await vm.LaunchUpdate(prepared)) Close();
    }

    private bool ConfirmAppUpdate(Window owner, UpdatePackage package) =>
        MessageBox.Show(owner, string.Format(CultureInfo.CurrentCulture, L("UpdateConfirm"), package.Version, Bytes(package.Size)),
            L("AppUpdates"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes,
            vm.Persian ? MessageBoxOptions.RtlReading : MessageBoxOptions.None) == MessageBoxResult.Yes;
}
