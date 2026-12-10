using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ssmcp.Windows;

// Each lane is both a 60-second record and the status indicator for its target.
public sealed class HistoryStrip : Slider
{
    private const double Inset = 12;
    private const int ResponseMs = 360;
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background);
    private RouteHistory[] tracks = [];
    private long origin;
    private int focus;
    private Point down;
    private bool dragging;
    internal long? Probe => Value >= 0 ? null : origin + (long)(Value * 1000);
    internal event Action? Replayed;
    internal event Action<int>? Pick;

    public HistoryStrip()
    {
        Minimum = -RouteHistory.WindowMs / 1000d;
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
            InvalidateVisual();
        };
        IsVisibleChanged += (_, _) => Wake();
        Unloaded += (_, _) => timer.Stop();
        MouseEnter += (_, _) => InvalidateVisual();
        MouseLeave += (_, _) => InvalidateVisual();
        IsKeyboardFocusedChanged += (_, _) => InvalidateVisual();
        LostKeyboardFocus += (_, _) => ResetProbe();
        LostMouseCapture += (_, _) => ResetProbe();
    }

    internal void ResetProbe()
    {
        dragging = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        Value = 0;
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
        if (!IsVisible || Probe.HasValue)
        {
            timer.Stop();
            return;
        }

        long now = Environment.TickCount64;
        bool animate = SystemParameters.ClientAreaAnimation && tracks.Any(track =>
            track.Changes[^1].State == RouteState.Connecting ||
            (track.Changes[^1].State == RouteState.Online && now - track.Changes[^1].Time < ResponseMs));
        // Once all lanes span the full minute, the chart is static until a real event.
        bool scrolling = tracks.Any(track => now - track.Changes[^1].Time < RouteHistory.WindowMs);
        var interval = TimeSpan.FromMilliseconds(animate ? 33 : 250);
        if (timer.Interval != interval) timer.Interval = interval;
        timer.IsEnabled = animate || scrolling;
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        Value = 0;
        down = e.GetPosition(this);
        dragging = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        var x = e.GetPosition(this).X;
        if (!dragging && Math.Abs(x - down.X) < SystemParameters.MinimumHorizontalDragDistance) return;
        dragging = true;
        var fraction = Math.Clamp((x - Inset) / Math.Max(1, ActualWidth - 2 * Inset), 0, 1);
        Value = Minimum * (1 - fraction);
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var up = e.GetPosition(this);
        bool select = IsMouseCaptured && !dragging && IsMouseOver &&
            Math.Abs(up.X - down.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(up.Y - down.Y) < SystemParameters.MinimumVerticalDragDistance;
        ResetProbe();
        if (select && ActualHeight > 0 && tracks.Length > 0)
            Pick?.Invoke(Math.Clamp((int)(down.Y * tracks.Length / ActualHeight), 0, tracks.Length - 1));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.End || (e.Key == Key.Escape && (Probe.HasValue || IsMouseCaptured)))
        {
            ResetProbe();
            e.Handled = true;
        }
        else base.OnKeyDown(e);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 2 * Inset || ActualHeight <= 2 || tracks.Length == 0) return;
        var accent = (Brush)FindResource("Accent");
        var waiting = (Brush)FindResource("Waiting");
        var muted = (Brush)FindResource("Muted");
        var tick = new Pen((Brush)FindResource("Stroke"), 1);
        var connected = new Pen(focus == 0 ? muted : accent, 1.5);
        var retry = new Pen(waiting, 2.5) { DashStyle = new DashStyle([2, 1.5], 0) };
        var pending = new Pen(muted, 1.4) { DashStyle = DashStyles.Dot };
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));

        if (IsKeyboardFocused && !IsMouseCaptured)
            dc.DrawRoundedRectangle(null, new Pen(muted, 1), new Rect(1, 1, ActualWidth - 2, ActualHeight - 2), 5, 5);

        long now = Probe.HasValue ? origin : Environment.TickCount64;
        double span = ActualWidth - 2 * Inset;
        double X(double fraction) => Inset + span * fraction;
        double marker = X(1 - Value / Minimum);
        double lane = ActualHeight / tracks.Length;
        if (Probe.HasValue)
            dc.DrawLine(new Pen(muted, 1), new(marker, 5), new(marker, ActualHeight - 5));
        for (int i = 0; i < tracks.Length; i++)
        {
            double y = lane * (i + .5);
            bool selected = (focus & (1 << i)) != 0;
            dc.PushOpacity(focus == 0 || selected ? 1 : .32);
            for (int j = 0; j <= 12 && (IsMouseOver || IsKeyboardFocused || Probe.HasValue); j++)
            {
                double x = X(j / 12d);
                double size = j % 3 == 0 ? 5 : 2;
                dc.DrawLine(tick, new(x, y - size), new(x, y + size));
            }

            var track = tracks[i];
            if (!selected) dc.PushOpacity(.6);
            foreach (var segment in track.Segments(now))
            {
                var pen = segment.State switch
                {
                    RouteState.Online => connected,
                    RouteState.Retrying => retry,
                    _ => pending
                };
                dc.DrawLine(pen, new(X(segment.Start), y), new(X(segment.End), y));
            }

            if (!selected) dc.Pop();

            // Animation age belongs to the event, never to the row index or page.
            var last = track.Changes[^1];
            var state = Probe is long at ? track.At(at) : last.State;
            var center = new Point(marker, y);
            var ink = state switch
            {
                RouteState.Online => accent,
                RouteState.Retrying => waiting,
                _ => muted
            };
            if (state is not null)
            {
                dc.DrawEllipse((Brush)FindResource("Canvas"), null, center, 6, 6);
                if (state == RouteState.Online)
                    dc.DrawEllipse(ink, null, center, 4, 4);
                else if (state == RouteState.Stopping)
                    dc.DrawRectangle(ink, null, new Rect(marker - 3, y - 3, 6, 6));
                else
                    dc.DrawEllipse(null, new Pen(ink, 1.7), center, 4, 4);

                if (selected)
                    dc.DrawEllipse(null, new Pen(ink, 1), center, 9, 9);
                if (Probe is null && SystemParameters.ClientAreaAnimation)
                {
                    long age = now - last.Time;
                    if (state == RouteState.Connecting)
                    {
                        double angle = Math.Tau * (age % 1200) / 1200;
                        dc.DrawEllipse(ink, null, new(marker + 7 * Math.Cos(angle), y + 7 * Math.Sin(angle)), 1.6, 1.6);
                    }
                    else if (state == RouteState.Online && age < ResponseMs)
                    {
                        double t = (double)age / ResponseMs;
                        double radius = 5 + 6 * t * (2 - t);
                        dc.PushOpacity(1 - t);
                        dc.DrawEllipse(null, new Pen(ink, 1.5), center, radius, radius);
                        dc.Pop();
                    }
                }
            }
            dc.Pop();
        }
    }
}
