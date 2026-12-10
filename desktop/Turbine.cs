namespace AirFilter;

enum TurbinePhase { Disconnected, Connecting, Connected, Disconnecting }

sealed class Turbine : IDrawable
{
    private static readonly Color Amber = Color.FromArgb("#FFC78A");
    private static readonly Color Mint = Color.FromArgb("#76DFD2");
    private static readonly Color Steel = Color.FromArgb("#6F91AC");
    private static readonly Color Rim = Color.FromArgb("#3C526A");
    private static readonly Color Highlight = Color.FromArgb("#BCD0E0");
    private static readonly Color Well = Color.FromArgb("#071523");
    private static readonly Color Tick = Color.FromArgb("#8196A9");
    private static readonly Color Housing = Color.FromArgb("#172C43");
    private static readonly Color Blade = Color.FromArgb("#829CB0");
    private static readonly Color BladeEdge = Color.FromArgb("#CCE0EB");
    private static readonly Color Hub = Color.FromArgb("#243E56");
    private static readonly Color HubLight = Color.FromArgb("#506F88");
    private static readonly PathF BladeShape = CreateBlade();
    private float velocity;
    private float angle;
#if WINDOWS
    private static readonly Color BladeLight = Color.FromArgb("#B7CAD7");
    private static readonly Color Ice = Color.FromArgb("#84D4F4");
    private float sweep;
#endif

    public TurbinePhase Phase { get; set; }
    public Color Signal => Phase switch
    {
        TurbinePhase.Connecting or TurbinePhase.Disconnecting => Amber,
        TurbinePhase.Connected => Mint,
        _ => Steel,
    };

    public bool Advance(float seconds, bool motionEnabled)
    {
        var target = Phase switch { TurbinePhase.Connecting => 65f, TurbinePhase.Connected => 145f, _ => 0f };
        if (!motionEnabled)
        {
            velocity = 0;
#if WINDOWS
            sweep = 0;
#endif
            return false;
        }
        velocity += (target - velocity) * (1f - MathF.Exp(-seconds * 2.4f));
        if (target == 0 && MathF.Abs(velocity) < .1f) { velocity = 0; return false; }
        angle = (angle + velocity * seconds) % 360f;
#if WINDOWS
        if (Phase == TurbinePhase.Connecting) sweep = (sweep + seconds * 240f) % 360f;
#endif
        return true;
    }

    public void Draw(ICanvas canvas, RectF bounds)
    {
        var radius = Math.Min(bounds.Width, bounds.Height) / 2f - 2f;
        if (radius <= 0) return;
        canvas.SaveState();
        canvas.Translate(bounds.Center.X, bounds.Center.Y);
        canvas.Scale(radius, radius);
#if WINDOWS
        if (Phase is TurbinePhase.Connecting or TurbinePhase.Connected)
            Circle(canvas, Signal.WithAlpha(.26f), .985f, .025f);
        canvas.Scale(.93f, .93f);
#endif
        FillCircle(canvas, Housing, 1);
        Circle(canvas, Highlight, .965f, .012f);
        Circle(canvas, Rim, .905f, .075f);
        FillCircle(canvas, Well, .855f);
        canvas.StrokeColor = Tick;
        canvas.StrokeSize = .008f;
        for (var index = 0; index < 48; index++)
        {
            canvas.DrawLine(0, -.945f, 0, -.915f);
            canvas.Rotate(7.5f);
        }
        canvas.StrokeLineCap = LineCap.Round;
        canvas.StrokeColor = Signal;
        canvas.StrokeSize = .024f;
        canvas.DrawArc(-.988f, -.988f, 1.976f, 1.976f, 48, 132, true, false);
#if WINDOWS
        if (Phase == TurbinePhase.Connecting)
        {
            canvas.SaveState();
            canvas.Rotate(sweep);
            DrawSweep(canvas, 75, 182, .034f, .25f);
            DrawSweep(canvas, 75, 151, .029f, .55f);
            DrawSweep(canvas, 75, 114, .025f, 1f);
            canvas.RestoreState();
        }
        else if (Phase == TurbinePhase.Connected)
        {
            Circle(canvas, Mint.WithAlpha(.65f), 1.034f, .018f);
        }
#endif

        canvas.SaveState();
        canvas.Rotate(angle);
        for (var index = 0; index < 16; index++)
        {
            canvas.FillColor = Blade;
#if WINDOWS
            if (index % 2 == 1) canvas.FillColor = BladeLight;
#endif
            canvas.FillPath(BladeShape);
            canvas.StrokeColor = BladeEdge.WithAlpha(.27f);
            canvas.StrokeSize = .008f;
            canvas.DrawPath(BladeShape);
            canvas.Rotate(22.5f);
        }
        canvas.RestoreState();

        FillCircle(canvas, Hub, .205f);
        FillCircle(canvas, HubLight, .164f);
        Circle(canvas, Highlight, .205f, .008f);
#if WINDOWS
        canvas.StrokeColor = Phase == TurbinePhase.Disconnected ? Ice : Signal;
#else
        canvas.StrokeColor = Signal;
#endif
        if (OperatingSystem.IsAndroid())
        {
            canvas.StrokeSize = .027f;
            canvas.StrokeLineCap = LineCap.Round;
            canvas.DrawArc(-.105f, -.105f, .21f, .21f, 135, 45, true, false);
            canvas.DrawLine(0, -.138f, 0, -.015f);
        }
        else
        {
            canvas.StrokeSize = .026f;
            var power = new PathF();
            power.MoveTo(-.061f, -.075f);
            power.CurveTo(-.095f, -.05f, -.1f, .01f, -.079f, .054f);
            power.CurveTo(-.047f, .113f, .047f, .113f, .079f, .054f);
            power.CurveTo(.1f, .01f, .095f, -.05f, .061f, -.075f);
            canvas.DrawPath(power);
            canvas.DrawLine(0, -.115f, 0, -.012f);
        }
        canvas.RestoreState();
    }

#if WINDOWS
    private static void DrawSweep(ICanvas canvas, float start, float end, float width, float opacity)
    {
        const float radius = 1.045f;
        canvas.StrokeColor = Amber.WithAlpha(opacity);
        canvas.StrokeSize = width;
        canvas.DrawArc(-radius, -radius, 2 * radius, 2 * radius, start, end, false, false);
    }
#endif

    private static void FillCircle(ICanvas canvas, Color color, float radius)
    {
        canvas.FillColor = color;
        canvas.FillCircle(0, 0, radius);
    }

    private static void Circle(ICanvas canvas, Color color, float radius, float width)
    {
        canvas.StrokeColor = color;
        canvas.StrokeSize = width;
        canvas.DrawCircle(0, 0, radius);
    }

    private static PathF CreateBlade()
    {
        var blade = new PathF();
        blade.MoveTo(.10f, -.16f);
        blade.CurveTo(.12f, -.40f, .32f, -.71f, .40f, -.77f);
        blade.CurveTo(.23f, -.86f, .10f, -.86f, -.02f, -.80f);
        blade.CurveTo(-.17f, -.61f, -.21f, -.33f, -.08f, -.17f);
        blade.Close();
        return blade;
    }
}
