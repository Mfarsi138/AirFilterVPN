#if WINDOWS
using Drawing = System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace AirFilter;

sealed class WindowsConnectionIcons : IDisposable
{
    public WindowsConnectionIcons(string directory)
    {
        Directory.CreateDirectory(directory);
        DisconnectedPath = CreateIcon(directory, "idle", Drawing.Color.FromArgb(111, 145, 172));
        ConnectedPath = CreateIcon(directory, "connected", Drawing.Color.FromArgb(118, 223, 210));
        Disconnected = new Drawing.Icon(DisconnectedPath);
        Connected = new Drawing.Icon(ConnectedPath);
    }

    public string DisconnectedPath { get; }
    public string ConnectedPath { get; }
    public Drawing.Icon Disconnected { get; }
    public Drawing.Icon Connected { get; }

    public void Dispose()
    {
        Disconnected.Dispose();
        Connected.Dispose();
    }

    private static string CreateIcon(string directory, string state, Drawing.Color signal)
    {
        var path = Path.Combine(directory, $"airfilter-{state}-v1.ico");
        if (File.Exists(path)) return path;
        const int size = 64;
        using var bitmap = new Drawing.Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var baseFill = new Drawing.SolidBrush(Drawing.Color.FromArgb(16, 30, 45));
            using var rim = new Drawing.Pen(signal, 6);
            using var fan = new Drawing.SolidBrush(Drawing.Color.FromArgb(169, 191, 208));
            graphics.FillEllipse(baseFill, 3, 3, 58, 58);
            graphics.DrawEllipse(rim, 5, 5, 54, 54);
            for (var index = 0; index < 8; index++)
            {
                var heading = index * MathF.Tau / 8;
                Drawing.PointF At(float angle, float radius) =>
                    new(32 + MathF.Cos(angle) * radius, 32 + MathF.Sin(angle) * radius);
                graphics.FillPolygon(fan, [At(heading, 6), At(heading + .75f, 20), At(heading + .27f, 21)]);
            }
            using var center = new Drawing.SolidBrush(signal);
            graphics.FillEllipse(center, 26, 26, 12, 12);
        }
        using var png = new MemoryStream();
        bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png);
        var temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.ico");
        try
        {
            using (var writer = new BinaryWriter(File.Create(temporary)))
            {
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)1);
                writer.Write((byte)size);
                writer.Write((byte)size);
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write((int)png.Length);
                writer.Write(22);
                writer.Write(png.ToArray());
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
        return path;
    }
}
#endif
