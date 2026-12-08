using System;
using System.Windows;
using System.Windows.Media;

namespace RouteDesk.App;

internal sealed class TunnelDiagram(DeskTheme theme) : FrameworkElement
{
    private bool connected;
    public bool Connected
    {
        get => connected;
        set
        {
            if (value == connected) return;
            connected = value;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double scale = Math.Min(ActualWidth / 218, ActualHeight / 185);
        if (scale <= 0) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        dc.PushTransform(new TranslateTransform(center.X, center.Y));
        dc.PushTransform(new ScaleTransform(scale, scale));

        var faint = new Pen(theme.Line, 1);
        for (int y = -76; y <= 76; y += 19)
            for (int x = -95; x <= 95; x += 19)
                dc.DrawEllipse(theme.Line, null, new Point(x, y), 1.15, 1.15);

        dc.DrawEllipse(null, faint, new Point(0, 0), 71, 71);
        dc.DrawEllipse(null, faint, new Point(0, 0), 54, 54);

        var route = new Pen(Connected ? theme.Accent : theme.Muted, 1.7)
            { DashStyle = Connected ? DashStyles.Solid : DashStyles.Dash };
        var signal = Connected ? theme.Accent : theme.Muted;
        var source = new Point(-84, 28);
        var target = new Point(84, -28);
        dc.DrawLine(route, source, new Point(-30, 0));
        dc.DrawLine(route, new Point(30, 0), target);
        dc.DrawEllipse(theme.Panel, new Pen(signal, 1.5), source, 6, 6);
        dc.DrawEllipse(theme.Panel, new Pen(signal, 1.5), target, 6, 6);
        dc.DrawEllipse(theme.Inset, new Pen(signal, 1.5), new Point(0, 0), 30, 30);

        var stroke = new Pen(signal, 2.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawLine(stroke, new Point(-11, 0), new Point(11, 0));
        dc.DrawLine(stroke, new Point(3, -7), new Point(11, 0));
        dc.DrawLine(stroke, new Point(3, 7), new Point(11, 0));
        dc.Pop();
        dc.Pop();
    }
}
