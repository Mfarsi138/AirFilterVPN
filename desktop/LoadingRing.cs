#if WINDOWS
namespace AirFilter;

sealed class LoadingRing : IDrawable
{
    private static readonly Color Sky = Color.FromArgb("#84D4F4");
    private float angle = -MathF.PI / 2;

    public void Advance(float seconds) => angle = (angle + seconds * MathF.Tau / 1.1f) % MathF.Tau;

    public void Draw(ICanvas canvas, RectF bounds)
    {
        var center = bounds.Center;
        var radius = Math.Min(bounds.Width, bounds.Height) / 2 - 4;
        if (radius <= 0) return;
        canvas.StrokeColor = Sky.WithAlpha(.52f);
        canvas.StrokeSize = 2.4f;
        canvas.DrawCircle(center.X, center.Y, radius);
        canvas.FillColor = Sky;
        canvas.FillCircle(center.X + MathF.Cos(angle) * radius, center.Y + MathF.Sin(angle) * radius, 2.4f);
    }
}
#endif
