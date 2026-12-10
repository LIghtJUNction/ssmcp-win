using System.Windows.Media;
using System.Windows.Media.Imaging;
using static System.Math;

namespace Ssmcp.Windows;

// The light is illustrative. Only the number of branches and their state encode data.
internal sealed class FiberRenderer
{
    private readonly int width, height;
    private readonly float[] pearl, copper;

    private FiberRenderer(int width, int height)
    {
        this.width = width;
        this.height = height;
        pearl = new float[width * height];
        copper = new float[width * height];
    }

    private void Point(double x, double y, double white, double orange)
    {
        if (x < 0 || x >= width - 1 || y < 0 || y >= height - 1) return;
        int i = (int)y * width + (int)x;
        var u = (float)(x - (int)x);
        var v = (float)(y - (int)y);
        void Add(int k, float intensity)
        {
            pearl[k] += intensity * (float)white;
            copper[k] += intensity * (float)orange;
        }
        Add(i, (1 - u) * (1 - v));
        Add(i + 1, u * (1 - v));
        Add(i + width, (1 - u) * v);
        Add(i + width + 1, u * v);
    }

    internal static (double X, double Radius) Measure(double width, double height, double position)
        => (width * (.494 - .187 * position), Min(width * (.44 - .132 * position), height * .471));

    // Geometry is generated off the UI thread once per size and topology.
    // The shell and each outgoing strand bundle are separate compositing layers.
    internal static BitmapSource[] Project(int width, int height, int count, CancellationToken cancel)
    {
        var raster = new FiberRenderer(width, height);
        var layers = new BitmapSource[count * 2 + 1];
        var (cx, r) = Measure(width, height, count == 0 ? 0 : 1);
        raster.Shell(r, cx, cancel);
        layers[0] = raster.Finish();
        for (int k = 0; k < count; k++)
        {
            cancel.ThrowIfCancellationRequested();
            Array.Clear(raster.pearl);
            Array.Clear(raster.copper);
            raster.Branch(r, cx, k, count);
            layers[k + 1] = raster.Finish();
            // A narrow group of the original filaments stays lit when tracing this branch.
            Array.Clear(raster.pearl);
            Array.Clear(raster.copper);
            raster.Shell(r, cx, cancel, 12 + k * 26);
            layers[count + 1 + k] = raster.Finish();
        }
        return layers;
    }

    private void Shell(double r, double cx, CancellationToken cancel, int? highlight = null)
    {
        double cy = height * .5;
        const int strands = 117;
        int steps = (int)(r * 10);
        for (int i = 0; i < strands; i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (highlight is int center && Abs(i - center) > 8) continue;
            var u = (double)i / (strands - 1);
            var f = u * Tau;
            double weight = highlight is not null ? .82 : i % 11 == 0 ? .9 : .29 + .115 * Cos(f * 7);
            for (int j = 0; j < steps; j++)
            {
                var a = Tau * j / steps;
                double q = f + a;
                double radius = .7 + .24 * Cos(3 * a + q);
                double x = radius * Cos(a) + .15 * Sin(2 * a + f);
                double y = radius * Sin(a);
                double z = .53 * Sin(2 * a + f) + .17 * Cos(a);
                var px = .83 * x + .48 * z;
                var py = .86 * y + .4 * z - .11 * x;
                var depth = .75 * z - .4 * x - .28 * y;
                double light = weight * (.25 + .8 * Pow(.5 + .5 * Cos(2 * a + f * .75 + .1), 2))
                    * Max(.1, .75 + depth);
                double heat = Clamp(.55 + px * .8 + py * .39 + .32 * Sin(f * 1.5 + a), 0, 1);
                if (highlight.HasValue) heat = .42 + heat * .53;
                Point(cx + r * px, cy + r * py, light * (1 - heat), light * heat);
            }
        }
    }

    private readonly record struct Filament(double Height, double Radius, double Lane, double Fraction)
    {
        public double At(double t)
        {
            double phase = Fraction * Tau;
            double offset = .04 + Lane * .27 + (Fraction - .5) * .27;
            var s = t * t * t * (10 + t * (-15 + 6 * t));
            var y = Height * (.5 + Lane * s) + Radius * offset * (1 - s);
            y += Radius * (1 - t) * (.28 * Sin(t * 6.5 + .3 + Lane * 4 + Fraction * 1.2)
                + .21 * Cos(t * 9 + phase + Lane * 2.7));
            return y + Radius * Sin(t * PI) * (.07 * Cos(phase * 2 + t * 5 + Lane) + Lane * .08);
        }
    }

    // Immediate vector paths while a new topology is being rasterized. Both renders
    // sample exactly the same filaments, including the socket at the right edge.
    internal static DrawingImage[] Sketch(int w, int h, int count)
    {
        var (cx, r) = Measure(w, h, 1);
        var images = new DrawingImage[count];
        var line = new LinearGradientBrush(Color.FromArgb(0, 255, 93, 45), Color.FromArgb(177, 255, 100, 52), 0d);
        line.GradientStops.Add(new(Color.FromArgb(114, 255, 112, 75), .4));
        var pen = new Pen(line, Max(1, h / 440d));
        for (int k = 0; k < count; k++)
        {
            var lane = (k + .5) / count - .5;
            double start = cx + (.22 + lane * .14) * r;
            var group = new DrawingGroup();
            using (var dc = group.Open())
            {
                dc.DrawRectangle(Brushes.Transparent, null, new(0, 0, w, h));
                for (int i = 0; i <= 60; i += 6)
                {
                    var strand = new Filament(h, r, lane, i / 62d);
                    var curve = new StreamGeometry();
                    using (var path = curve.Open())
                    {
                        path.BeginFigure(new(start, strand.At(0)), false, false);
                        for (int j = 1; j <= 70; j++)
                        {
                            double t = j / 70d;
                            path.LineTo(new(start + (w - 10 - start) * t, strand.At(t)), true, true);
                        }
                    }
                    dc.DrawGeometry(null, pen, curve);
                }
            }
            images[k] = new DrawingImage(group);
            images[k].Freeze();
        }
        return images;
    }

    private void Branch(double r, double cx, int k, int count)
    {
        var lane = (k + .5) / count - .5;
        double start = cx + (.22 + lane * .14) * r;
        int samples = (int)((width - start) * 1.6);
        for (int i = 0; i < 63; i++)
        {
            double f = i / 62.0;
            double power = i % 13 == 0 ? 1.13 : .22;
            var strand = new Filament(height, r, lane, f);
            for (int j = 0; j < samples; j++)
            {
                double t = (double)j / samples;
                var x = start + (width - 10 - start) * t;
                var intensity = power * Min(1, t * 5) * (.66 + .36 * Cos(f * Tau + t * 4)) * (1 - .82 * Pow(t, 7));
                Point(x, strand.At(t), intensity * (1 - f) * .33, intensity * (f + .25));
            }
        }
    }

    private BitmapSource Finish()
    {
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pearl.Length; i++)
        {
            float w = pearl[i], a = copper[i];
            if (a + w <= 0) continue;
            static byte Map(float value) => (byte)(250 * (1 - MathF.Exp(-value)));
            pixels[i * 4] = Map(.99f * w + .046f * a);
            pixels[i * 4 + 1] = Map(1.02f * w + .21f * a);
            pixels[i * 4 + 2] = Map(1.06f * w + 1.6f * a);
            pixels[i * 4 + 3] = pixels[i * 4 + 2];
        }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        image.Freeze();
        return image;
    }
}
