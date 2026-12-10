using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Ssmcp.Windows;

public sealed class ConnectionField : FrameworkElement
{
    private static readonly DependencyProperty MomentProperty = DependencyProperty.Register(
        "Moment", typeof(double), typeof(ConnectionField),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty PositionProperty = DependencyProperty.Register(
        "Position", typeof(double), typeof(ConnectionField),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty TracingProperty = DependencyProperty.Register(
        "Tracing", typeof(double), typeof(ConnectionField),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private BitmapSource[] layers = [];
    private DrawingImage[] sketch = [];
    private CancellationTokenSource? projection;
    private RouteState?[] states = [];
    private RouteState?[] before = [];
    private int traced, previousTrace;
    private bool replay;

    internal event Action<int>? Pick;

    public ConnectionField()
    {
        SizeChanged += (_, _) => Rebuild();
        Loaded += (_, _) => Rebuild();
        Unloaded += (_, _) => projection?.Cancel();
        MouseMove += (_, e) => Cursor = BranchAt(e.GetPosition(this)) < 0 ? Cursors.Arrow : Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            int index = BranchAt(e.GetPosition(this));
            if (index >= 0) Pick?.Invoke(index);
        };
    }

    internal void Show(RouteState?[] next, int trace, bool history)
    {
        bool layout = next.Length != states.Length;
        bool change = !next.SequenceEqual(states);
        if (layout || traced != trace)
        {
            previousTrace = layout ? 0 : traced;
            traced = trace;
            BeginAnimation(TracingProperty, !layout && IsVisible && !history && SystemParameters.ClientAreaAnimation
                ? new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(255))
                {
                    FillBehavior = FillBehavior.Stop,
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                } : null);
        }
        bool resuming = replay && !history;
        if (layout && (next.Length == 0 || states.Length == 0))
        {
            var from = (double)GetValue(PositionProperty);
            double to = next.Length == 0 ? 0 : 1;
            SetValue(PositionProperty, to);
            BeginAnimation(PositionProperty, IsVisible && SystemParameters.ClientAreaAnimation
                ? new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(510))
                {
                    FillBehavior = FillBehavior.Stop,
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
                } : null);
        }
        replay = history;
        if (change)
        {
            before = layout ? new RouteState?[next.Length] : states;
            states = next;
        }
        if (layout) Rebuild();
        if (resuming) BeginAnimation(MomentProperty, null);
        else if (change) Sweep();
        InvalidateVisual();
    }

    private void Sweep()
    {
        if (replay || !IsVisible || !SystemParameters.ClientAreaAnimation)
        {
            BeginAnimation(MomentProperty, null);
            return;
        }
        BeginAnimation(MomentProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(690))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        });
    }

    private async void Rebuild()
    {
        projection?.Cancel();
        if (!IsLoaded || ActualWidth < 2 || ActualHeight < 2) return;
        var count = states.Length;
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        dpi = Math.Min(dpi, Math.Min(1440 / ActualWidth, 810 / ActualHeight));
        int w = Math.Max(80, (int)Math.Round(ActualWidth * dpi));
        int h = Math.Max(80, (int)Math.Round(ActualHeight * dpi));
        if (layers.Length == count * 2 + 1 && layers[0].PixelWidth == w && layers[0].PixelHeight == h)
        {
            projection = null;
            return;
        }
        if (sketch.Length != count && layers.Length != count * 2 + 1)
            sketch = FiberRenderer.Sketch(w, h, count);
        using var work = new CancellationTokenSource();
        projection = work;
        var token = work.Token;
        try
        {
            await Task.Delay(65, token);
            var frame = await Task.Run(() => FiberRenderer.Project(w, h, count, token), token);
            if (token.IsCancellationRequested) return;
            layers = frame;
            sketch = [];
            InvalidateVisual();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (projection == work) projection = null;
        }
    }

    // Read the overlapping strands at the pointer, rather than assigning a rectangular hit box.
    private int BranchAt(Point point)
    {
        if (states.Length == 0 ||
            point.X < ActualWidth * .49 || point.X >= ActualWidth || point.Y < 0 || point.Y >= ActualHeight) return -1;
        if (point.X >= ActualWidth - 26)
        {
            int row = Math.Min(states.Length - 1, (int)(point.Y * states.Length / ActualHeight));
            return states[row] is not null && Math.Abs(point.Y - ActualHeight * (row + .5) / states.Length) <= 16
                ? row : -1;
        }
        if (layers.Length != states.Length * 2 + 1)
        {
            for (int i = 0; i < Math.Min(states.Length, sketch.Length); i++)
                if (states[i] is not null && sketch[i].Drawing is DrawingGroup group &&
                    group.Children.OfType<GeometryDrawing>().Skip(1).Any(d => d.Geometry.StrokeContains(
                        new Pen(Brushes.White, 12), new Point(point.X * sketch[i].Width / ActualWidth,
                        point.Y * sketch[i].Height / ActualHeight)))) return i;
            return -1;
        }
        var frame = layers[0];
        int x = (int)(point.X * frame.PixelWidth / ActualWidth);
        int y = (int)(point.Y * frame.PixelHeight / ActualHeight);
        var area = new Int32Rect(x, Math.Clamp(y - 7, 0, frame.PixelHeight - 15), 1, 15);
        int best = -1, score = 30;
        var sample = new byte[60];
        for (int i = 0; i < states.Length; i++)
        {
            if (states[i] is null) continue;
            layers[i + 1].CopyPixels(area, sample, 4, 0);
            int sum = 0;
            for (int j = 3; j < sample.Length; j += 4) sum += sample[j];
            if (sum > score) { best = i; score = sum; }
        }
        return best;
    }

    // Keep the projected shell round while its anchor travels to the left.
    // A new set of lanes may still be rendering on a worker thread.
    private Rect ShellBounds()
    {
        var frame = layers[0];
        var source = FiberRenderer.Measure(frame.PixelWidth, frame.PixelHeight, layers.Length == 1 ? 0 : 1);
        var target = FiberRenderer.Measure(ActualWidth, ActualHeight, (double)GetValue(PositionProperty));
        double scale = target.Radius / source.Radius;
        return new Rect(target.X - source.X * scale, (ActualHeight - frame.PixelHeight * scale) * .5,
            frame.PixelWidth * scale, frame.PixelHeight * scale);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var bounds = new Rect(RenderSize);
        dc.DrawRectangle(Brushes.Transparent, null, bounds);
        var p = (double)GetValue(MomentProperty);
        bool detailed = layers.Length == states.Length * 2 + 1;
        var progress = (double)GetValue(TracingProperty);
        double Mix(double a, double b) => a + (b - a) * progress;
        dc.PushOpacity(Mix(previousTrace == 0 ? 1 : .44, traced == 0 ? 1 : .44));
        if (layers.Length > 0) dc.DrawImage(layers[0], ShellBounds());
        dc.Pop();
        for (int i = 0; i < states.Length; i++)
        {
            if (states[i] is not { } state) continue;
            bool live = state == RouteState.Online;
            bool was = (previousTrace & (1 << i)) != 0;
            bool active = (traced & (1 << i)) != 0;
            double focusLevel = Mix(previousTrace == 0 || was ? 1 : .17, traced == 0 || active ? 1 : .17);
            double strength = Mix(was ? 1 : 0, active ? 1 : 0);
            if (detailed && strength > 0)
            {
                dc.PushOpacity(strength);
                dc.DrawImage(layers[states.Length + 1 + i], ShellBounds());
                dc.Pop();
            }
            if (!detailed && i >= sketch.Length) continue;
            ImageSource image = detailed ? layers[i + 1] : sketch[i];
            var end = new Point(ActualWidth - 10 * ActualWidth / image.Width,
                                ActualHeight * (i + .5) / states.Length);
            double step = before[i] == state || replay ? 1 : p;
            double open = live ? step : before[i] == RouteState.Online ? 1 - step : 0;
            dc.PushOpacity(focusLevel);
            if (open < 1)
            {
                // The two broken ends taper off independently as the gap opens.
                double gap = .076 * (1 - open);
                var mask = new LinearGradientBrush { StartPoint = new(0, .5), EndPoint = new(1, .5) };
                mask.GradientStops.Add(new(Colors.White, .824 - gap));
                mask.GradientStops.Add(new(Colors.Transparent, .824 - gap * .43));
                mask.GradientStops.Add(new(Colors.Transparent, .824 + gap * .43));
                mask.GradientStops.Add(new(Colors.White, .824 + gap));
                dc.PushOpacityMask(mask);
                dc.PushOpacity(.28 + .72 * open);
                dc.DrawImage(image, bounds);
                dc.Pop();
                dc.Pop();
            }
            else dc.DrawImage(image, bounds);
            if (live && step < 1)
            {
                double front = .36 + .72 * step;
                var light = new LinearGradientBrush { StartPoint = new(0, .5), EndPoint = new(1, .5) };
                light.GradientStops.Add(new(Colors.Transparent, front - .26));
                light.GradientStops.Add(new(Colors.White, front - .06));
                light.GradientStops.Add(new(Colors.Transparent, front));
                dc.PushOpacityMask(light);
                dc.DrawImage(image, bounds);
                dc.Pop();
            }
            var ink = (Brush)FindResource(live ? "Accent" : state == RouteState.Retrying ? "Waiting" : "Muted");
            if (live)
                dc.DrawEllipse(ink, null, end, 3.6, 3.6);
            else
                dc.DrawEllipse(null, new Pen(ink, 1.5), end, 4, 4);
            if (strength > 0 || step < 1)
            {
                var radius = 8 + 7 * (1 - step);
                dc.PushOpacity(Math.Max(strength * .73, 1 - step));
                dc.DrawEllipse(null, new Pen(ink, 1), end, radius, radius);
                dc.Pop();
            }
            dc.Pop();
        }
    }
}
