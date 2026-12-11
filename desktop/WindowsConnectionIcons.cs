#if WINDOWS
using Drawing = System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using LineCap = System.Drawing.Drawing2D.LineCap;
using LinearGradientBrush = System.Drawing.Drawing2D.LinearGradientBrush;

namespace AirFilter;

sealed class WindowsConnectionIcons : IDisposable
{
    public WindowsConnectionIcons(string directory)
    {
        Directory.CreateDirectory(directory);
        DisconnectedPath = CreateIcon(directory, "idle-v2", Drawing.Color.FromArgb(132, 212, 244));
        ConnectedPath = CreateIcon(directory, "connected-v3", Drawing.Color.SpringGreen, connected: true);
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

    private static string CreateIcon(string directory, string versionedState, Drawing.Color signal, bool connected = false)
    {
        var path = Path.Combine(directory, $"airfilter-{versionedState}.ico");
        if (File.Exists(path)) return path;
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
        var frames = sizes.Select(size => RenderIconFrame(size, signal, connected)).ToArray();
        var temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.ico");
        try
        {
            using (var writer = new BinaryWriter(File.Create(temporary)))
            {
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)sizes.Length);
                var offset = 6 + 16 * sizes.Length;
                for (var index = 0; index < sizes.Length; index++)
                {
                    var dimension = sizes[index] == 256 ? (byte)0 : (byte)sizes[index];
                    writer.Write(dimension);
                    writer.Write(dimension);
                    writer.Write((ushort)0);
                    writer.Write((ushort)1);
                    writer.Write((ushort)32);
                    writer.Write(frames[index].Length);
                    writer.Write(offset);
                    offset += frames[index].Length;
                }
                foreach (var frame in frames) writer.Write(frame);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
        return path;
    }

    private static byte[] RenderIconFrame(int size, Drawing.Color signal, bool connected)
    {
        using var bitmap = new Drawing.Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.ScaleTransform(size / 108f, size / 108f);
            using var shell = new LinearGradientBrush(new Drawing.Rectangle(2, 2, 104, 104),
                Drawing.Color.FromArgb(111, 145, 172), Drawing.Color.FromArgb(12, 27, 44), 65f);
            using var well = new Drawing.SolidBrush(Drawing.Color.FromArgb(7, 21, 35));
            using var rim = new Drawing.Pen(signal, 3.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var steel = new Drawing.SolidBrush(Drawing.Color.FromArgb(134, 165, 187));
            using var silver = new Drawing.SolidBrush(Drawing.Color.FromArgb(183, 202, 215));
            graphics.FillEllipse(shell, 2, 2, 104, 104);
            graphics.FillEllipse(well, 10, 10, 88, 88);
            if (connected)
            {
                rim.Width = 6;
                graphics.DrawEllipse(rim, 6, 6, 96, 96);
            }
            else graphics.DrawArc(rim, 6, 6, 96, 96, -134, 88);

            var bladeCount = size < 32 ? 8 : 16;
            using var blade = new GraphicsPath();
            // Widen the original Android blade for tiny taskbar and tray icons.
            blade.AddBezier(58.8f, 46.32f, 59.76f, 34.8f, 69.36f, 19.92f, 73.2f, 17.04f);
            blade.AddBezier(73.2f, 17.04f, 65.04f, 12.72f, 58.8f, 12.72f, size < 32 ? 44f : 53.04f, 15.6f);
            blade.AddBezier(size < 32 ? 44f : 53.04f, 15.6f, 45.84f, 24.72f, 43.92f, 38.16f, 50.16f, 45.84f);
            blade.CloseFigure();
            using var rotate = new Matrix();
            rotate.RotateAt(360f / bladeCount, new Drawing.PointF(54, 54));
            for (var index = 0; index < bladeCount; index++)
            {
                graphics.FillPath(index % 2 == 0 ? steel : silver, blade);
                blade.Transform(rotate);
            }

            graphics.FillEllipse(well, 39, 39, 30, 30);
            rim.Width = 4;
            graphics.DrawArc(rim, 45, 45, 18, 18, -48, 276);
            graphics.DrawLine(rim, 54, 43, 54, 52);
        }
        using var png = new MemoryStream();
        bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png);
        return png.ToArray();
    }
}
#endif
