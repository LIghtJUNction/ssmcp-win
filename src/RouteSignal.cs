using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Ssmcp.Windows;

public enum RouteState
{
    Connecting,
    Online,
    Retrying,
    Stopping,
}

public sealed class RouteSignal : FrameworkElement
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(RouteState), typeof(RouteSignal),
        new FrameworkPropertyMetadata(RouteState.Connecting, StateChanged));

    private static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        "Progress", typeof(double), typeof(RouteSignal),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Pen Quiet = Line("#C5B9A9", 1);
    private static readonly Pen Copper = Line("#B94B27");
    private static readonly Pen Green = Line("#366851");
    private static readonly Brush Paper = Paint("#F5F1E8");
    private RouteState previous;

    public RouteState State
    {
        get => (RouteState)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    private static void StateChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var signal = (RouteSignal)sender;
        signal.previous = (RouteState)args.OldValue;
        if (!signal.IsLoaded || !SystemParameters.ClientAreaAnimation)
        {
            signal.BeginAnimation(ProgressProperty, null);
            signal.InvalidateVisual();
            return;
        }

        signal.BeginAnimation(ProgressProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(
            signal.State == RouteState.Online ? 440 : 260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        });
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        var left = new Point(7, RenderSize.Height / 2);
        var right = new Point(Math.Max(7, RenderSize.Width - 7), left.Y);
        if (right.X - left.X < 16)
            return;
        var middle = (left.X + right.X) / 2;
        var progress = SystemParameters.ClientAreaAnimation ? (double)GetValue(ProgressProperty) : 1;

        if (State != RouteState.Retrying)
            drawing.DrawLine(Quiet, left, right);

        if (State == RouteState.Online)
        {
            var end = left.X + (right.X - left.X) * progress;
            drawing.DrawLine(Green, left, new Point(end, left.Y));
            if (progress < 1)
                drawing.DrawEllipse(Green.Brush, null, new Point(end, left.Y), 3, 3);
        }
        else if (State == RouteState.Retrying)
        {
            var gap = 8 * progress;
            var relaySide = new Point(middle + gap, left.Y);
            drawing.DrawLine(Quiet, relaySide, right);
            drawing.DrawLine(Copper, left, new Point(middle - gap, left.Y));
            if (previous == RouteState.Online && progress < 1)
            {
                drawing.PushOpacity(1 - progress);
                drawing.DrawLine(Green, relaySide, right);
                drawing.Pop();
            }
            drawing.DrawLine(Copper, new Point(middle - gap, left.Y - 3), new Point(middle - gap, left.Y + 3));
        }
        else if (State == RouteState.Connecting)
        {
            drawing.DrawLine(Copper, left, new Point(left.X + (middle - left.X) * progress, left.Y));
        }
        else if (previous == RouteState.Online && progress < 1)
        {
            drawing.DrawLine(Green, left, new Point(right.X - (right.X - left.X) * progress, left.Y));
        }

        drawing.DrawEllipse(State == RouteState.Online ? Green.Brush : Copper.Brush, null, left, 3, 3);
        drawing.DrawEllipse(State == RouteState.Online && progress > 0.98 ? Green.Brush : Paper,
            State == RouteState.Online ? Green : Quiet, right, 3.5, 3.5);
    }

    private static SolidColorBrush Paint(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    private static Pen Line(string color, double thickness = 1.7)
    {
        var pen = new Pen(Paint(color), thickness);
        pen.Freeze();
        return pen;
    }
}
