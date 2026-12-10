using System.Windows;
using System.Windows.Media;

namespace Ssmcp.Windows;

// One continuous S. Both terminals stay fixed as the strands turn through the middle.
public sealed class LinkMark : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        var ink = new LinearGradientBrush(Color.FromRgb(248, 252, 250), Color.FromRgb(112, 211, 186), 78);
        ink.Freeze();
        var pen = new Pen(ink, 1.2);
        var start = new Point(98, 21);
        var end = new Point(28, 65);
        for (int i = 0; i <= 9; i++)
        {
            double u = i / 9d;
            var curve = new StreamGeometry();
            using (var path = curve.Open())
            {
                path.BeginFigure(start, false, false);
                path.BezierTo(new(87 - 22*u, -6 + 13*u), new(27 + 26*u, 6 + 6*u), new(36 + 21*u, 30), true, true);
                path.BezierTo(new(42 + 10*u, 46), new(84 - 10*u, 40), new(90 - 21*u, 56), true, true);
                path.BezierTo(new(99 - 26*u, 80 - 6*u), new(39 + 22*u, 92 - 13*u), end, true, true);
            }
            dc.DrawGeometry(null, pen, curve);
        }
        dc.DrawEllipse(ink, null, start, 3, 3);
        dc.DrawEllipse(ink, null, end, 3, 3);
    }
}
