using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ssmcp.Windows;

public sealed class HistoryStrip : Slider
{
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(250)
    };
    private RouteHistory[] tracks = [];
    private long origin;
    private int focus;
    internal long? Probe => Value >= 0 ? null : origin + (long)(Value * 1000);
    internal event Action? Replayed;

    public HistoryStrip()
    {
        Minimum = -60;
        Maximum = 0;
        SmallChange = 1;
        LargeChange = 10;
        Template = null;
        FocusVisualStyle = null;
        Cursor = Cursors.SizeWE;
        timer.Tick += (_, _) => { InvalidateVisual(); Wake(); };
        ValueChanged += (_, e) =>
        {
            if (e.OldValue == 0) origin = Environment.TickCount64;
            Replayed?.Invoke();
            Wake();
            InvalidateVisual();
        };
        IsVisibleChanged += (_, _) => Wake();
        Unloaded += (_, _) => timer.Stop();
        LostKeyboardFocus += (_, _) => Value = 0;
        LostMouseCapture += (_, _) => Value = 0;
    }

    internal void SetRoutes(RouteHistory[] routes, int trace)
    {
        tracks = routes;
        focus = trace;
        Wake();
        InvalidateVisual();
    }

    private void Wake()
    {
        timer.IsEnabled = IsVisible && Probe is null &&
            tracks.Any(track => Environment.TickCount64 - track.Changes[^1].Time < RouteHistory.WindowMs);
    }

    private void Scrub(MouseEventArgs e)
        => Value = Math.Clamp((e.GetPosition(this).X - 8) / Math.Max(1, ActualWidth - 16), 0, 1) * 60 - 60;

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        CaptureMouse();
        Scrub(e);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured) Scrub(e);
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        Value = 0;
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Escape or Key.End) Value = 0;
        else base.OnKeyDown(e);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 16) return;
        var brush = (Brush)FindResource("Accent");
        var tick = new Pen((Brush)FindResource("Stroke"), 1);
        var marker = new Pen(brush, 1.4);
        var ink = new Pen((Brush)FindResource("Muted"), 1.3);
        var warm = new Pen((Brush)FindResource("Waiting"), 3.5);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var now = Probe is null ? Environment.TickCount64 : origin;
        double span = ActualWidth - 16;
        double X(long time) => 8 + span * Math.Clamp(1 + (time - now) / 60000d, 0, 1);
        for (int i = 0; i <= 60; i++)
        {
            double x = 8 + span * i / 60;
            dc.DrawLine(i % 10 == 0 ? ink : tick, new(x, 3), new(x, i % 10 == 0 ? 11 : 7));
        }
        for (int i = 0; i < tracks.Length; i++)
        {
            var changes = tracks[i].Changes;
            var y = 17 + i * 8;
            dc.PushOpacity(focus == 0 || (focus & (1 << i)) != 0 ? 1 : .28);
            for (int j = 0; j < changes.Count; j++)
            {
                var a = X(changes[j].Time);
                var b = X(j + 1 < changes.Count ? changes[j + 1].Time : now);
                if (b <= a) continue;
                var pen = changes[j].State switch
                {
                    RouteState.Online => ink,
                    RouteState.Retrying => warm,
                    _ => tick
                };
                dc.DrawLine(pen, new(a, y), new(b, y));
            }
            dc.Pop();
        }
        var position = 8 + span * (1 + Value / 60);
        dc.DrawLine(marker, new(position, 1), new(position, 45));
        var size = IsKeyboardFocused ? 4 : 3;
        dc.DrawEllipse(brush, null, new(position, 4), size, size);
    }
}
