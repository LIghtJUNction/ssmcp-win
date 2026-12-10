using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Ssmcp.Windows;

// One time axis per route. Nothing is drawn for time before the first observation.
public sealed class RouteSignal : FrameworkElement
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(RouteState), typeof(RouteSignal),
        new FrameworkPropertyMetadata(RouteState.Connecting, Changed));

    public static readonly DependencyProperty HistoryProperty = DependencyProperty.Register(
        nameof(History), typeof(RouteHistory), typeof(RouteSignal),
        new FrameworkPropertyMetadata(null, Changed));

    private static readonly DependencyProperty PulseProperty = DependencyProperty.Register(
        "Pulse", typeof(double), typeof(RouteSignal),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Pen Tick = Line("#384046", 1);
    private static readonly Pen Idle = Line("#929FAB", 1.5);
    private static readonly Pen Online = Line("#83E5C1", 2);
    private static readonly Pen Retry = Line("#F4BC77", 2);
    private static readonly DispatcherTimer Clock = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 100 : 1000)
    };
    private static readonly HashSet<RouteSignal> Moving = [];

    public RouteState State
    {
        get => (RouteState)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    public RouteHistory? History
    {
        get => (RouteHistory?)GetValue(HistoryProperty);
        set => SetValue(HistoryProperty, value);
    }

    static RouteSignal()
    {
        Clock.Tick += (_, _) =>
        {
            foreach (var signal in Moving.ToArray())
            {
                signal.InvalidateVisual();
                signal.UpdateClock();
            }
        };
    }

    public RouteSignal()
    {
        Loaded += (_, _) => UpdateClock();
        IsVisibleChanged += (_, _) => { InvalidateVisual(); UpdateClock(); };
        Unloaded += (_, _) => Detach();
        ToolTip = "最近 60 秒";
        System.Windows.Controls.ToolTipService.SetInitialShowDelay(this, 150);
    }

    private void Detach()
    {
        Moving.Remove(this);
        if (Moving.Count == 0) Clock.Stop();
    }

    private void UpdateClock()
    {
        if (!IsVisible || !IsLoaded || History is null ||
            Environment.TickCount64 - History.Changes[^1].Time >= RouteHistory.WindowMs)
        {
            Detach();
            return;
        }
        Moving.Add(this);
        if (!Clock.IsEnabled) Clock.Start();
    }

    private static void Changed(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var signal = (RouteSignal)sender;
        signal.UpdateClock();
        signal.InvalidateVisual();
        if (e.Property == StateProperty && signal.IsVisible && signal.IsLoaded && SystemParameters.ClientAreaAnimation)
            signal.BeginAnimation(PulseProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(390))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var fraction = Math.Clamp((e.GetPosition(this).X - 5) / Math.Max(1, ActualWidth - 14), 0, 1);
        var age = (long)Math.Round((1 - fraction) * RouteHistory.WindowMs);
        var state = History?.At(Environment.TickCount64 - age);
        ToolTip = state is null ? "尚无记录" : $"{DateTime.Now.AddMilliseconds(-age):HH:mm:ss}  {RouteHistory.Describe(state.Value)}";
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (RenderSize.Width < 24 || History is null) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var now = Environment.TickCount64;
        var width = RenderSize.Width - 14;
        var mid = RenderSize.Height / 2;
        double X(long time) => 5 + width * Math.Clamp(1 - (double)(now - time) / RouteHistory.WindowMs, 0, 1);
        double Y(RouteState state) => state switch
        {
            RouteState.Online => mid - 8,
            RouteState.Retrying => mid + 8,
            _ => mid,
        };
        static Pen ColorFor(RouteState state) => state switch
        {
            RouteState.Online => Online,
            RouteState.Retrying => Retry,
            _ => Idle,
        };

        for (int i = 0; i <= 30; i++)
        {
            double x = 5 + i * width / 30;
            double height = i % 5 == 0 ? 4 : 1;
            dc.DrawLine(Tick, new(x, mid - height), new(x, mid + height));
        }

        var changes = History.Changes;
        for (int i = 0; i < changes.Count; i++)
        {
            var item = changes[i];
            long end = i + 1 < changes.Count ? changes[i + 1].Time : now;
            if (end <= now - RouteHistory.WindowMs) continue;
            double x = X(item.Time), y = Y(item.State);
            var pen = ColorFor(item.State);
            if (i > 0 && item.Time > now - RouteHistory.WindowMs)
                dc.DrawLine(pen, new(x, Y(changes[i - 1].State)), new(x, y));
            dc.DrawLine(pen, new(x, y), new(X(end), y));
        }
        var head = new Point(X(now), Y(State));
        var ink = ColorFor(State);
        double pulse = SystemParameters.ClientAreaAnimation ? (double)GetValue(PulseProperty) : 1;
        dc.PushOpacity(0.13 + (1 - pulse) * 0.32);
        dc.DrawEllipse(ink.Brush, null, head, 6 + pulse * 2, 6 + pulse * 2);
        dc.Pop();
        if (State == RouteState.Online)
            dc.DrawEllipse(ink.Brush, null, head, 3.5, 3.5);
        else
            dc.DrawEllipse(null, ink, head, 3.5, 3.5);
    }

    private static Pen Line(string color, double thickness)
    {
        var pen = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)), thickness);
        pen.Freeze();
        return pen;
    }
}
