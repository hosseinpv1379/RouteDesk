using System;
using System.IO;
using System.Threading;
using System.Windows;
using RouteDesk.WireSock;
using Serilog;

namespace RouteDesk.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--offline-setup", var operation, var architecture])
            return OfflineInstallation.Run(operation, architecture).GetAwaiter().GetResult();

        if (args is [UpdateInstallation.PortableArgument, ..])
        {
            try { UpdateInstallation.ApplyPortable(args); }
            catch (Exception)
            {
                MessageBox.Show("Could not replace the portable RouteDesk executable.\nبه‌روزرسانی نسخهٔ قابل‌حمل انجام نشد.",
                    "RouteDesk", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            return 0;
        }

        using var mutex = new Mutex(true, "Local\\RouteDesk.Desktop", out bool firstInstance);
        if (!firstInstance)
        {
            MessageBox.Show("RouteDesk is already running. Open it from the notification area.", "RouteDesk");
            return 0;
        }
        try
        {
            var application = new Application();
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RouteDesk");
            var window = new MainWindow(new MainViewModel(folder), Array.Exists(args, value => value == "--tray"));
            application.Run(window);
        }
        catch (Exception)
        {
            MessageBox.Show("RouteDesk could not start. Check access to %LOCALAPPDATA%\\RouteDesk and its settings backup.\n\n" +
                "برنامه اجرا نشد. دسترسی به پوشهٔ تنظیمات و نسخهٔ پشتیبان را بررسی کنید.", "RouteDesk",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { Log.CloseAndFlush(); }
        return 0;
    }
}
