#if ANDROID
using ZXing;
using ZXing.Common;
using ZXing.Net.Maui;
using ZXing.Net.Maui.Controls;
using FormatException = System.FormatException;

namespace AirFilter;

public partial class MainPage
{
    private async Task EnterAndroidConfigAsync()
    {
        var name = new Entry { Placeholder = T("Profile name (optional)", "نام کانفیگ (اختیاری)"), MaxLength = 80 };
        var config = new Editor { Placeholder = "VLESS · VMess · WireGuard · JSON", AutoSize = EditorAutoSizeOption.TextChanges, MaxLength = 500_000 };
        var layout = new VerticalStackLayout { Padding = 18, Spacing = 10, Children = { name, config } };
        var page = new ContentPage { BackgroundColor = Dark, Content = new ScrollView { Content = layout }, FlowDirection = FlowDirection };
        layout.Children.Add(Row(
            Action(T("Import", "وارد کردن"), async () =>
            {
                try
                {
                    await ImportAsync(config.Text ?? "", name.Text?.Trim());
                    await Navigation.PopModalAsync();
                }
                catch (Exception error)
                {
                    await page.DisplayAlertAsync(T("Could not import", "کانفیگ وارد نشد"), error.Message, T("OK", "باشه"));
                }
            }, primary: true),
            Action(T("Cancel", "لغو"), async () => await Navigation.PopModalAsync())));
        await Navigation.PushModalAsync(page);
    }

    private async Task ImportAndroidQrAsync()
    {
        var camera = T("Scan with camera", "اسکن با دوربین");
        var image = T("Open QR image", "باز کردن تصویر QR");
        var option = await DisplayActionSheetAsync(T("Import QR code", "وارد کردن کد QR"), T("Cancel", "لغو"), null, camera, image);
        if (option == image)
        {
            await WithProgressAsync(ImportAndroidQrImageAsync);
            return;
        }
        if (option != camera) return;
        var permission = await Permissions.RequestAsync<Permissions.Camera>();
        if (permission != PermissionStatus.Granted || !BarcodeScanning.IsSupported)
        {
            await DisplayAlertAsync(T("Camera unavailable", "دوربین در دسترس نیست"),
                T("Allow camera access or import an image.", "به دوربین دسترسی بده یا تصویر QR را وارد کن."), T("OK", "باشه"));
            return;
        }
        var qr = await ScanAndroidQrAsync();
        if (qr is not null) await WithProgressAsync(() => ImportAsync(qr));
    }

    private async Task<string?> ScanAndroidQrAsync()
    {
        var scanner = new CameraBarcodeReaderView
        {
            IsDetecting = true,
            Options = new BarcodeReaderOptions
            {
                Formats = BarcodeFormats.TwoDimensional, AutoRotate = true, Multiple = false,
            },
        };
        var hint = Text(T("Hold the QR inside the camera preview.", "کد QR را داخل تصویر دوربین نگه دار."), Quiet, 14);
        var layout = new Grid
        {
            Padding = 16, RowSpacing = 12,
            RowDefinitions = { new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto) },
        };
        layout.Add(scanner, 0, 0);
        layout.Add(hint, 0, 1);
        var page = new ContentPage { BackgroundColor = Dark, Content = layout };
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? config = null;
        var closing = false;
        layout.Add(Action(T("Cancel", "لغو"), async () => await Navigation.PopModalAsync()), 0, 2);
        page.Disappearing += (_, _) =>
        {
            closing = true;
            scanner.IsDetecting = false;
            completion.TrySetResult(config);
        };
        scanner.BarcodesDetected += (_, e) =>
        {
            var value = e.Results.FirstOrDefault(entry => entry.Format == ZXing.Net.Maui.BarcodeFormat.QrCode)?.Value;
            if (string.IsNullOrWhiteSpace(value)) return;
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                if (closing) return;
                try { _ = Profiles.Import(value); }
                catch (Exception error) when (error is FormatException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
                {
                    hint.Text = T("QR found, but it does not contain a supported VPN configuration.",
                        "QR خوانده شد، اما کانفیگ VPN پشتیبانی‌شده در آن نیست.");
                    return;
                }
                closing = true;
                scanner.IsDetecting = false;
                config = value;
                await Navigation.PopModalAsync();
            });
        };
        await Navigation.PushModalAsync(page);
        return await completion.Task;
    }

    private async Task ImportAndroidQrImageAsync()
    {
        var file = await FilePicker.Default.PickAsync(new PickOptions
        {
            PickerTitle = T("Open a QR image", "باز کردن تصویر QR"), FileTypes = FilePickerFileType.Images,
        });
        if (file is null) return;
        await using var stream = await file.OpenReadAsync();
        var text = await Task.Run(() =>
        {
            using var bitmap = global::Android.Graphics.BitmapFactory.DecodeStream(stream)
                ?? throw new FormatException("The selected file is not a readable image.");
            if ((long)bitmap.Width * bitmap.Height > 24_000_000)
                throw new FormatException("Crop the image around the QR code and try again.");
            var pixels = new int[bitmap.Width * bitmap.Height];
            bitmap.GetPixels(pixels, 0, bitmap.Width, 0, 0, bitmap.Width, bitmap.Height);
            var luminance = new byte[pixels.Length];
            for (var index = 0; index < pixels.Length; index++)
            {
                var pixel = pixels[index];
                luminance[index] = (byte)((((pixel >> 16) & 255) * 30 + ((pixel >> 8) & 255) * 59 + (pixel & 255) * 11) / 100);
            }
            var decoder = new BarcodeReaderGeneric
            {
                AutoRotate = true,
                Options = new DecodingOptions { TryHarder = true, TryInverted = true, PossibleFormats = [ZXing.BarcodeFormat.QR_CODE] },
            };
            return decoder.Decode(new PlanarYUVLuminanceSource(luminance, bitmap.Width, bitmap.Height,
                0, 0, bitmap.Width, bitmap.Height, false))?.Text
                ?? throw new FormatException("No QR code was found in this image.");
        });
        await ImportAsync(text);
    }
}
#endif
