using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Reel.Avalonia.Samples.Daylight;

// A single Avalonia transition drives the switch, sky and landscape. No recording code here.
internal sealed class DaylightSwitch : ToggleButton
{
    public static Rect TrackBounds { get; } = new(330, 104, 180, 88);

    private static readonly StyledProperty<double> NightProperty = AvaloniaProperty.Register<DaylightSwitch, double>("Night");

    private static readonly Geometry Crescent = Geometry.Parse("M -2,-16 A 16,16 0 1 0 16,2 A 14,14 0 0 1 -2,-16 Z");
    private static readonly Geometry Spark = Geometry.Parse("M 0,-8 Q 1,-1 6,0 Q 1,1 0,8 Q -1,1 -6,0 Q -1,-1 0,-8 Z");
    private static readonly Geometry Fir = Geometry.Parse("M 0,-65 L 10,-38 5,-40 15,-19 9,-21 19,0 -19,0 -9,-21 -15,-19 -5,-40 -10,-38 Z");
    private static readonly Geometry Cloud = Geometry.Parse("M 0,0 Q 1,-13 21,-12 C 29,-48 79,-42 84,-20 Q 107,-22 112,-7 Q 137,-8 139,0 Z");

    private static readonly Geometry FarPeaks = Geometry.Parse("M0,124 L90,163 150,124 239,187 284,169 410,228 457,218 565,174 627,191 790,90 840,116 V242 H0 Z");
    private static readonly Geometry NearPeaks = Geometry.Parse("M0,182 L118,97 263,213 331,225 394,240 H527 L723,139 754,156 840,111 V243 H0 Z");
    private static readonly Geometry Shadows = Geometry.Parse("M0,182 L118,97 82,175 133,224 H0 Z M723,139 L740,175 789,204 840,122 V241 H714 Z");
    private static readonly Geometry Snow = Geometry.Parse("M60,139 L118,97 176,143 131,126 119,139 96,129 Z M674,165 L723,139 754,156 733,155 712,162 704,157 Z");
    private static readonly Geometry Foothills = Geometry.Parse("M0,145 Q76,157 165,198 T349,237 L412,242 H0 Z M478,242 Q638,211 699,197 T840,163 V242 Z");
    private static readonly Geometry Shore = Geometry.Parse("M0,208 Q140,213 289,254 H0 Z M549,256 Q705,214 840,221 V256 Z");
    private static readonly Geometry Gable = Geometry.Parse("M675,242 V211 L698,187 722,211 V242 Z");
    private static readonly Geometry Wall = Geometry.Parse("M722,242 V211 H759 V242 Z");
    private static readonly Geometry Roof = Geometry.Parse("M665,215 L696,182 H741 L766,215 H718 L697,193 677,215 Z");
    private static readonly Geometry Bank = Geometry.Parse("M0,243 Q193,266 336,330 H0 Z M508,330 Q697,257 840,247 V330 Z");

    static DaylightSwitch() => AffectsRender<DaylightSwitch>(NightProperty);

    public DaylightSwitch()
    {
        Transitions =
        [
            new DoubleTransition
            {
                Property = NightProperty,
                Duration = TimeSpan.FromMilliseconds(1360),
                Easing = new SineEaseInOut()
            }
        ];
        IsCheckedChanged += (_, _) => SetValue(NightProperty, IsChecked == true ? 1d : 0d);
    }

    public override void Render(DrawingContext context)
    {
        var night = GetValue(NightProperty);
        DrawSky(context, night);
        DrawLandscape(context, night);
        DrawTrack(context, night);
    }

    private static void DrawSky(DrawingContext context, double night)
    {
        Color Sky(string day, string dusk, string dark) =>
            night < 0.5 ? Mix(day, dusk, night * 2) : Mix(dusk, dark, night * 2 - 1);

        var sky = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft,
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new(Sky("#6CBFFB", "#A265C7", "#171952"), 0),
                new(Sky("#FFE19C", "#FF9570", "#9377E9"), 0.9)
            ]
        };
        context.FillRectangle(sky, new Rect(0, 0, 840, 242));

        var light = Brush.Parse("#FFFCE5");
        var sunX = 624 - 152 * night;
        var sunY = 91 + 470 * Math.Pow(night, 1.6);
        Dot(context, Brush.Parse("#2AFFE498"), sunX, sunY, 102);
        Dot(context, Brush.Parse("#62FFEC99"), sunX, sunY, 71);
        Dot(context, Brush.Parse("#FFD05F"), sunX, sunY, 51);
        Dot(context, Brush.Parse("#FFF6A0"), sunX, sunY - 4, 48);

        var moonX = 370 - 154 * night;
        var moonY = 83 + 490 * Math.Pow(1 - night, 1.6);
        Dot(context, Brush.Parse("#14D7E9FF"), moonX, moonY, 83);
        Dot(context, Brush.Parse("#20D7E9FF"), moonX, moonY, 62);
        Shape(context, Crescent, light, moonX, moonY, 2.6);
        Shape(context, Spark, light, moonX + 20, moonY - 21, 1.4);

        using (context.PushOpacity(night * night))
        {
            foreach (var (x, y) in new[] { (62, 61), (143, 32), (301, 103), (342, 44), (539, 80), (647, 46), (760, 88) })
            {
                Shape(context, Spark, light, x, y);
            }
            for (var i = 1; i < 45; i++)
            {
                Dot(context, light, i * 241 % 838, 3 + i * i * 37 % 149, i % 2 + 0.45);
            }
        }

        using (context.PushOpacity(1 - night))
        {
            Shape(context, Cloud, light, 30 - night * 85, 75, 1.16);
            Shape(context, Cloud, light, 235 - night * 65, 126, 0.52);
            Shape(context, Cloud, light, 407 + night * 78, 49, 0.67);
            Shape(context, Cloud, light, 623 + night * 95, 121, 1.13);
        }
    }

    private static void DrawLandscape(DrawingContext context, double night)
    {
        SolidColorBrush Paint(string day, string dark) => new(Mix(day, dark, night));

        context.DrawGeometry(Paint("#B7B2DF", "#7661CD"), null, FarPeaks);
        context.DrawGeometry(Paint("#888AD3", "#5146A8"), null, NearPeaks);
        context.DrawGeometry(Paint("#6773B6", "#3D388B"), null, Shadows);
        context.DrawGeometry(Paint("#FFFADD", "#A49AF2"), null, Snow);
        context.DrawGeometry(Paint("#56ADAC", "#353177"), null, Foothills);

        context.FillRectangle(Paint("#76D4D3", "#6565BA"), new Rect(0, 242, 840, 88));
        var shimmer = Paint("#B6FEE8", "#9E9AFF");
        for (var i = 0; i < 27; i++)
        {
            context.FillRectangle(shimmer, new Rect(118 + i * 109 % 601, 247 + i * i * 37 % 73, 7 + i * 53 % 34, 2), 1);
        }

        var reflection = Paint("#FFF6B8", "#D4D9FF");
        using (context.PushOpacity(Math.Abs(1 - 2 * night)))
        {
            for (var i = 0; i < 9; i++)
            {
                var x = 549 - 280 * night + i * 17 % 44;
                context.FillRectangle(reflection, new Rect(x, 247 + i * 7, 44 - i * 4, 3), 2);
            }
        }

        var forest = Paint("#287D82", "#28265F");
        foreach (var (x, size) in new[] { (47, 1.27), (90, 1), (147, 0.71), (172, 0.84), (202, 0.5), (604, 0.39), (628, 0.8), (758, 1.2), (788, 1.71) })
        {
            Shape(context, Fir, forest, x, 244, size);
        }
        context.DrawGeometry(forest, null, Shore);

        // Lakeside cabin. The lamp comes on as the sky darkens.
        context.DrawGeometry(Paint("#FFDB96", "#805EA4"), null, Gable);
        context.DrawGeometry(Paint("#DC795F", "#553772"), null, Wall);
        context.FillRectangle(Paint("#984653", "#372755"), new Rect(725, 169, 11, 17));
        context.DrawGeometry(Paint("#E95F45", "#372755"), null, Roof);
        var lamp = new SolidColorBrush(Mix("#354368", "#FFE37D", Math.Clamp(night * 5 - 2, 0, 1)));
        Dot(context, lamp, 697.5, 207, 3.5);
        context.FillRectangle(lamp, new Rect(692, 217, 11, 25));
        context.FillRectangle(lamp, new Rect(731, 220, 16, 12));
        context.FillRectangle(forest, new Rect(738, 220, 2, 12));

        var near = Paint("#174765", "#171638");
        context.DrawGeometry(near, null, Bank);
        Shape(context, Fir, near, 16, 264, 2.81);
        Shape(context, Fir, near, 72, 284, 1.72);
        Shape(context, Fir, near, 120, 296, 1.05);
        Shape(context, Fir, near, 788, 282, 1.34);
        Shape(context, Fir, near, 839, 282, 2.54);
    }

    private static void DrawTrack(DrawingContext context, double night)
    {
        SolidColorBrush Paint(string day, string dark) => new(Mix(day, dark, night));

        var thumb = 374 + 92 * Math.Clamp(1.5 * night - 0.25, 0, 1);
        context.FillRectangle(Brush.Parse("#30323163"), new Rect(329, 109, 182, 90), 45);
        context.FillRectangle(Paint("#29437B", "#212045"), TrackBounds, 44);
        context.FillRectangle(Paint("#466CA2", "#323064"), new Rect(332, 109, 176, 81), 41);
        Dot(context, Brush.Parse("#44110E40"), thumb, 151, 38);
        Dot(context, Brushes.White, thumb, 148, 37);
        var amber = Paint("#FF991F", "#948DC8");
        Dot(context, amber, 374, 148, 12);
        var center = new Point(374, 148);
        var ray = new Pen(amber, 4, lineCap: PenLineCap.Round);
        for (var i = 0; i < 8; i++)
        {
            var angle = i * Math.PI / 4 + night;
            var axis = new Vector(Math.Cos(angle), Math.Sin(angle));
            context.DrawLine(ray, center + 18 * axis, center + 22 * axis);
        }
        var lilac = Paint("#BCE1FF", "#6556D9");
        Shape(context, Crescent, lilac, 466, 148, 1.22);
        Shape(context, Spark, lilac, 476, 137, 0.85);
    }

    private static void Shape(DrawingContext context, Geometry shape, IBrush brush, double x, double y, double scale = 1)
    {
        using var transform = context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x, y));
        context.DrawGeometry(brush, null, shape);
    }

    private static void Dot(DrawingContext context, IBrush brush, double x, double y, double r) =>
        context.DrawEllipse(brush, null, new Point(x, y), r, r);

    private static Color Mix(string day, string dark, double t)
    {
        var a = Color.Parse(day);
        var b = Color.Parse(dark);
        byte Blend(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
        return Color.FromRgb(Blend(a.R, b.R), Blend(a.G, b.G), Blend(a.B, b.B));
    }
}
