using System.Windows;
using System.Windows.Media;
using static System.Math;

namespace Ssmcp.Windows;

// Small vector studies of the same filament as the publishing view.
// Draw once per page. A section switch reveals the new silhouette.
public sealed class SectionMark : FrameworkElement
{
    public string Shape { get; set; } = "";

    protected override void OnRender(DrawingContext dc)
    {
        var ink = new LinearGradientBrush(Color.FromRgb(249, 235, 222), Color.FromRgb(255, 73, 24), 34);
        ink.GradientStops.Add(new(Color.FromRgb(255, 133, 89), .58));
        ink.Freeze();
        var stroke = new Pen(ink, .9);
        var scale = Min(ActualWidth / 176, ActualHeight / 134);
        dc.PushTransform(new ScaleTransform(scale, scale));
        for (int i = 0; i <= 32; i++)
        {
            double t = i / 32d;
            var line = new StreamGeometry();
            using (var path = line.Open())
            {
                for (int j = 0; j <= 112; j++)
                {
                    double u = j / 112d, a = u * Tau, f = t * PI;
                    var point = Shape switch
                    {
                        "Resources" => new Point(86 + 75 * Cos(a),
                            65 + (t - .5) * 77 + 17 * Sin(a) + 10 * Sin(2 * a + f)),
                        "Accounts" => new Point(84 + 63 * Cos(a + f) * Cos(f) - 43 * Sin(a + f) * Sin(f),
                            67 + 58 * Cos(a + f) * Sin(f) + 20 * Sin(a + f) * Cos(f)),
                        "Config" => new Point(8 + 155 * u,
                            37 + 61 * t + 26 * Sin(u * Tau + 2.8 * t) * Sin(u * PI)),
                        _ => new Point(9 + 88 * t + 56 * Sin(u * PI), 15 + u * 103 + 8 * Cos(f + u * PI))
                    };
                    if (j == 0) path.BeginFigure(point, false, false);
                    else path.LineTo(point, true, true);
                }
            }
            line.Freeze();
            dc.PushOpacity(.45 + .36 * Cos(1.5 * t));
            dc.DrawGeometry(null, stroke, line);
            dc.Pop();
        }
        dc.Pop();
    }
}
