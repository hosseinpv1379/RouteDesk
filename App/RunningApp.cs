using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using RouteDesk.Core;
using Drawing = System.Drawing;

namespace RouteDesk.App;

internal sealed record RunningApp(string Name, string ExecutablePath, BitmapSource Icon)
{
    public bool Matches(string query) => Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
        ExecutablePath.Contains(query, StringComparison.OrdinalIgnoreCase);

    public static RunningApp[] Read()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id != Environment.ProcessId && process.MainModule?.FileName is { } path && WireGuardConfig.ValidPath(path) &&
                        Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                        paths.Add(path);
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
        }

        var fallback = FallbackIcon;
        return paths.Select(path => new RunningApp(ReadName(path), path, ReadIcon(path) ?? fallback))
            .OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(app => app.ExecutablePath, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string ReadName(string path)
    {
        try
        {
            var description = FileVersionInfo.GetVersionInfo(path).FileDescription;
            return AppCatalog.RouteName(path, description);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception) { }
        return AppCatalog.RouteName(path);
    }

    internal static BitmapSource FallbackIcon { get; } = SnapshotIcon(Drawing.SystemIcons.Application);

    internal static BitmapSource? ReadIcon(string path)
    {
        try
        {
            using var icon = Drawing.Icon.ExtractAssociatedIcon(path);
            return icon is null ? null : SnapshotIcon(icon);
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or ExternalException)
        {
            return null;
        }
    }

    private static BitmapSource SnapshotIcon(Drawing.Icon icon)
    {
        var source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
        source.Freeze();
        return source;
    }
}
