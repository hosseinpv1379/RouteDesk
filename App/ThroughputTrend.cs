using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using RouteDesk.Core;

namespace RouteDesk.App;

internal sealed class ThroughputTrend(DeskTheme theme) : FrameworkElement
{
    private IReadOnlyCollection<RatePoint> points = Array.Empty<RatePoint>();

    public void Refresh(IReadOnlyCollection<RatePoint> history)
    {
        points = history;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (points.Count < 2 || ActualWidth < 10 || ActualHeight < 10) return;

        double width = ActualWidth - 2;
        double height = ActualHeight - 2;
        var grid = new Pen(theme.Line, 1);
        for (int i = 0; i <= 3; i++)
            dc.DrawLine(grid, new Point(1, 1 + height * i / 3), new Point(width + 1, 1 + height * i / 3));
        for (int i = 0; i <= 6; i++)
            dc.DrawLine(grid, new Point(1 + width * i / 6, 1), new Point(1 + width * i / 6, height + 1));

        double max = Math.Max(1, points.Max(point => Math.Max(point.Rate?.DownloadBits ?? 0, point.Rate?.UploadBits ?? 0)));
        var end = points.Last().Time;
        DrawSeries(dc, new Pen(theme.Accent, 2), rate => rate.DownloadBits, end, width, height, max);
        DrawSeries(dc, new Pen(theme.Muted, 1.5) { DashStyle = DashStyles.Dash },
            rate => rate.UploadBits, end, width, height, max);
    }

    private void DrawSeries(DrawingContext dc, Pen pen, Func<TrafficRate, double> getRate, TimeSpan end,
        double width, double height, double max)
    {
        Point? previous = null;
        foreach (var point in points)
        {
            if (point.Rate is not { } rate)
            {
                previous = null;
                continue;
            }

            var next = new Point(1 + width * Math.Clamp(1 - (end - point.Time).TotalSeconds / 45, 0, 1),
                1 + height * (1 - getRate(rate) / max));
            if (previous is { } start) dc.DrawLine(pen, start, next);
            previous = next;
        }
    }
}
