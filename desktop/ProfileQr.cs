#if WINDOWS
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using DrawingColor = System.Drawing.Color;
using DrawingFormat = System.Drawing.Imaging.ImageFormat;
using DrawingRectangle = System.Drawing.Rectangle;
#endif
using ZXing;
using ZXing.Common;
using ZXing.QrCode;
using ZXing.QrCode.Internal;
using FormatException = System.FormatException;

namespace AirFilter;

static class ProfileQr
{
#if WINDOWS
    private const int ImageLimit = 8192;

    public static string Read(Stream image)
    {
        using var source = System.Drawing.Image.FromStream(image, useEmbeddedColorManagement: false, validateImageData: true);
        if (source.Width > ImageLimit || source.Height > ImageLimit || (long)source.Width * source.Height > 32_000_000)
            throw new FormatException("The QR image is too large. Crop it around the code and try again.");
        using var bitmap = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(DrawingColor.White);
            graphics.DrawImageUnscaled(source, 0, 0);
        }
        var buffer = new byte[bitmap.Width * bitmap.Height * 4];
        var data = bitmap.LockBits(new DrawingRectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var rowSize = bitmap.Width * 4;
            for (var row = 0; row < bitmap.Height; row++)
                Marshal.Copy(IntPtr.Add(data.Scan0, row * data.Stride), buffer, row * rowSize, rowSize);
        }
        finally { bitmap.UnlockBits(data); }
        var pixels = new RGBLuminanceSource(buffer, bitmap.Width, bitmap.Height, RGBLuminanceSource.BitmapFormat.BGRA32);
        return CreateReader().Decode(pixels)?.Text
            ?? throw new FormatException("No QR code was found. Use a sharp image with the entire code visible.");
    }

    public static string? TryReadFrame(byte[] luminance, int width, int height)
    {
        var reader = CreateReader();
        var frame = new RGBLuminanceSource(luminance, width, height, RGBLuminanceSource.BitmapFormat.Gray8);
        var side = Math.Min(width, height) * 3 / 4;
        var center = frame.crop((width - side) / 2, (height - side) / 2, side, side);
        var result = reader.Decode(center) ?? reader.Decode(frame);
        if (result is not null || side > 640)
            return result?.Text;

        return reader.Decode(DoubleSize(center))?.Text;
    }

    private static LuminanceSource DoubleSize(LuminanceSource source)
    {
        var pixels = source.Matrix;
        var width = source.Width;
        var height = source.Height;
        var stride = width * 2;
        var enlarged = new byte[stride * height * 2];
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var nextRow = Math.Min(y + 1, height - 1) * width;
            var output = y * 2 * stride;
            for (var x = 0; x < width; x++)
            {
                var nextX = Math.Min(x + 1, width - 1);
                var topLeft = pixels[row + x];
                var topRight = pixels[row + nextX];
                var bottomLeft = pixels[nextRow + x];
                var bottomRight = pixels[nextRow + nextX];
                enlarged[output] = topLeft;
                enlarged[output + 1] = (byte)((topLeft + topRight) / 2);
                enlarged[output + stride] = (byte)((topLeft + bottomLeft) / 2);
                enlarged[output + stride + 1] = (byte)((topLeft + topRight + bottomLeft + bottomRight) / 4);
                output += 2;
            }
        }
        return new RGBLuminanceSource(enlarged, stride, height * 2, RGBLuminanceSource.BitmapFormat.Gray8);
    }

    private static BarcodeReaderGeneric CreateReader() => new()
    {
        AutoRotate = true,
        Options = new DecodingOptions
        {
            TryHarder = true, TryInverted = true, PossibleFormats = [BarcodeFormat.QR_CODE],
        },
    };
#endif

    public static byte[] Write(Profile profile)
    {
        var payload = Profiles.ExportQr(profile);
        var writer = new BarcodeWriterPixelData
        {
            Format = BarcodeFormat.QR_CODE,
            Options = new QrCodeEncodingOptions
            {
                Width = 900, Height = 900, Margin = 4, CharacterSet = "UTF-8", ErrorCorrection = ErrorCorrectionLevel.L,
            },
        };
        ZXing.Rendering.PixelData image;
        try { image = writer.Write(payload); }
        catch (WriterException error) { throw new FormatException("This configuration is too large for one QR code.", error); }
        using var png = new MemoryStream();
#if WINDOWS
        using var bitmap = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new DrawingRectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var rowSize = image.Width * 4;
            for (var row = 0; row < image.Height; row++)
                Marshal.Copy(image.Pixels, row * rowSize, IntPtr.Add(data.Scan0, row * data.Stride), rowSize);
        }
        finally { bitmap.UnlockBits(data); }
        bitmap.Save(png, DrawingFormat.Png);
#elif ANDROID
        using var bitmap = global::Android.Graphics.Bitmap.CreateBitmap(image.Width, image.Height,
            global::Android.Graphics.Bitmap.Config.Argb8888!)!;
        using var pixels = Java.Nio.ByteBuffer.Wrap(image.Pixels)!;
        bitmap.CopyPixelsFromBuffer(pixels);
        if (!bitmap.Compress(global::Android.Graphics.Bitmap.CompressFormat.Png!, 100, png))
            throw new IOException("Could not create the QR image.");
#endif
        return png.ToArray();
    }
}
