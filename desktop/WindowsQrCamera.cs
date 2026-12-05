#if WINDOWS
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using Windows.Security.Cryptography;

namespace AirFilter;

static class WindowsQrCamera
{
    public static async Task<string?> ScanAsync(Microsoft.UI.Xaml.Window window, Func<string, string, string> text)
    {
        var groups = await MediaFrameSourceGroup.FindAllAsync();
        var group = groups.FirstOrDefault(entry => entry.SourceInfos.Any(IsColorCamera));
        if (group is null)
            throw new InvalidOperationException(text("Windows did not find an available webcam.", "ویندوز وب‌کم در دسترس پیدا نکرد."));

        using var capture = new MediaCapture();
        await capture.InitializeAsync(new MediaCaptureInitializationSettings
        {
            SourceGroup = group,
            StreamingCaptureMode = StreamingCaptureMode.Video,
            SharingMode = MediaCaptureSharingMode.SharedReadOnly,
            MemoryPreference = MediaCaptureMemoryPreference.Cpu,
        });
        var source = capture.FrameSources.Values.Where(value => IsColorCamera(value.Info))
            .OrderBy(value => value.Info.MediaStreamType == MediaStreamType.VideoPreview ? 0 : 1)
            .FirstOrDefault() ?? throw new InvalidOperationException(text("The selected camera has no video stream.", "این دوربین جریان تصویری ندارد."));
        using var reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
        var start = await reader.StartAsync();
        if (start != MediaFrameReaderStartStatus.Success)
            throw new InvalidOperationException(text($"The camera could not start ({start}).", $"دوربین شروع به کار نکرد ({start})."));

        var bitmapSource = new SoftwareBitmapSource();
        var preview = new Microsoft.UI.Xaml.Controls.Image
        {
            Width = 342, Height = 256, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform, Source = bitmapSource,
        };
        var message = new TextBlock
        {
            Text = text("Starting camera…", "در حال راه‌اندازی دوربین…"),
            TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap,
        };
        var layout = new StackPanel { Spacing = 10, Children = { preview, message } };
        var dialog = new ContentDialog
        {
            XamlRoot = window.Content.XamlRoot,
            Title = text("Scan configuration QR", "اسکن QR کانفیگ"),
            CloseButtonText = text("Cancel", "لغو"),
            Content = layout,
            RequestedTheme = ElementTheme.Dark,
        };
        string? decoded = null;
        var rendering = false;
        var showing = true;
        var decoding = false;
        var hasPreview = false;
        var nextScan = 0L;
        var timer = window.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(125);
        timer.Tick += async (_, _) =>
        {
            if (rendering || !showing) return;
            rendering = true;
            try
            {
                using var frame = reader.TryAcquireLatestFrame();
                using var pixels = frame?.VideoMediaFrame?.SoftwareBitmap;
                if (pixels is null) return;
                using var converted = SoftwareBitmap.Convert(pixels, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
                await bitmapSource.SetBitmapAsync(converted);
                if (!hasPreview)
                {
                    hasPreview = true;
                    message.Text = text("Hold the QR steady inside the preview. It scans automatically.",
                        "کد QR را ثابت در تصویر نگه دار. اسکن خودکار انجام می‌شود.");
                }
                var now = Environment.TickCount64;
                if (!showing || decoding || now < nextScan) return;
                nextScan = now + 280;
                using var gray = SoftwareBitmap.Convert(pixels, BitmapPixelFormat.Gray8);
                var size = checked((uint)(gray.PixelWidth * gray.PixelHeight));
                var buffer = new Windows.Storage.Streams.Buffer(size) { Length = size };
                gray.CopyToBuffer(buffer);
                CryptographicBuffer.CopyToByteArray(buffer, out var luminance);
                _ = ScanFrameAsync(luminance, gray.PixelWidth, gray.PixelHeight);
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
            {
                timer.Stop();
                message.Text = text("Camera preview stopped. Close the scanner and try again.", "پیش‌نمایش دوربین متوقف شد. اسکنر را ببند و دوباره امتحان کن.");
            }
            finally { rendering = false; }
        };

        async Task ScanFrameAsync(byte[] luminance, int width, int height)
        {
            decoding = true;
            try
            {
                var qr = await Task.Run(() => ProfileQr.TryReadFrame(luminance, width, height));
                if (!showing || qr is null) return;
                _ = Profiles.Import(qr);
                decoded = qr;
                dialog.Hide();
            }
            catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException or ArgumentException)
            {
                if (showing)
                    message.Text = text("QR found, but it does not contain a supported VPN configuration.",
                        "QR خوانده شد، اما کانفیگ VPN پشتیبانی‌شده در آن نیست.");
            }
            finally { decoding = false; }
        }

        void CloseWhenHidden(object sender, WindowVisibilityChangedEventArgs args)
        {
            if (!args.Visible && showing) dialog.Hide();
        }

        try
        {
            dialog.Closing += (_, _) => showing = false;
            window.VisibilityChanged += CloseWhenHidden;
            timer.Start();
            await dialog.ShowAsync();
            return decoded;
        }
        finally
        {
            showing = false;
            timer.Stop();
            window.VisibilityChanged -= CloseWhenHidden;
            await reader.StopAsync();
        }
    }

    private static bool IsColorCamera(MediaFrameSourceInfo info) => info.SourceKind == MediaFrameSourceKind.Color &&
        info.MediaStreamType is MediaStreamType.VideoPreview or MediaStreamType.VideoRecord;
}
#endif
