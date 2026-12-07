namespace AirFilter;

public partial class MainPage
{
    private async Task ImportOptionsAsync()
    {
        var clipboard = T("From clipboard", "از کلیپ‌بورد");
        var file = T("From file", "از فایل");
        var qr = T("QR code", "کد QR");
#if WINDOWS
        var native = T("Windows VPN (L2TP / PPTP)", "VPN ویندوز (L2TP / PPTP)");
        var choice = await DisplayActionSheetAsync(T("Add configuration", "افزودن کانفیگ"), T("Cancel", "لغو"), null, clipboard, qr, file, native);
        if (choice == native) await ImportWindowsVpnAsync();
        if (choice == qr) await ImportQrAsync();
#elif ANDROID
        var manual = T("Enter configuration", "وارد کردن دستی کانفیگ");
        var choice = await DisplayActionSheetAsync(T("Add configuration", "افزودن کانفیگ"), T("Cancel", "لغو"), null, clipboard, qr, file, manual);
        if (choice == qr) await ImportAndroidQrAsync();
        if (choice == manual) await EnterAndroidConfigAsync();
#else
        var choice = await DisplayActionSheetAsync(T("Add configuration", "افزودن کانفیگ"), T("Cancel", "لغو"), null, clipboard, file);
#endif
        if (choice == clipboard) await ImportClipboardAsync();
        if (choice == file) await ImportFileAsync();
    }

    private async Task ProfileOptionsAsync(Profile profile)
    {
        if (WindowsVpn.IsNative(profile)) { await WindowsVpnOptionsAsync(profile); return; }
        var edit = T("Edit", "ویرایش");
#if WINDOWS
        var export = T("Export QR", "خروجی QR");
        var choice = await DisplayActionSheetAsync(profile.Name, T("Cancel", "لغو"), null, edit, export);
        if (choice == export) await ShowQrAsync(profile);
#else
        var choice = await DisplayActionSheetAsync(profile.Name, T("Cancel", "لغو"), null, edit);
#endif
        if (choice == edit) await EditAsync(profile);
    }

#if WINDOWS
    private Microsoft.UI.Xaml.Window NativeWindow => Window?.Handler?.PlatformView as Microsoft.UI.Xaml.Window
        ?? throw new InvalidOperationException("The AirFilter window is unavailable.");

    private async Task ImportQrAsync()
    {
        var image = T("Open QR image", "باز کردن تصویر QR");
        var clipboard = T("Paste QR image", "چسباندن تصویر QR");
        var camera = T("Use camera", "استفاده از دوربین");
        var choice = await DisplayActionSheetAsync(T("Import QR code", "وارد کردن کد QR"), T("Cancel", "لغو"), null, image, clipboard, camera);
        if (choice == image) await WithProgressAsync(ImportQrImageAsync);
        if (choice == clipboard) await WithProgressAsync(ImportClipboardAsyncCore);
        if (choice == camera) await WithProgressAsync(ImportCameraQrAsync);
    }

    private async Task ImportQrImageAsync()
    {
        var pictures = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
        {
            [DevicePlatform.WinUI] = new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff" },
        });
        var file = await FilePicker.Default.PickAsync(new PickOptions
        {
            PickerTitle = T("Open a QR image", "باز کردن تصویر QR"), FileTypes = pictures,
        });
        if (file is null) return;
        await using var stream = await file.OpenReadAsync();
        await ImportAsync(await Task.Run(() => ProfileQr.Read(stream)));
    }

    private async Task ImportClipboardAsyncCore()
    {
        var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
        if (content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Bitmap))
        {
            var bitmap = await content.GetBitmapAsync();
            using var random = await bitmap.OpenReadAsync();
            using var stream = random.AsStreamForRead();
            await ImportAsync(await Task.Run(() => ProfileQr.Read(stream)));
            return;
        }
        await ImportAsync(await Clipboard.Default.GetTextAsync() ?? "");
    }

    private async Task ImportCameraQrAsync()
    {
        try
        {
            if (await WindowsQrCamera.ScanAsync(NativeWindow, T) is { } config)
                await ImportAsync(config);
        }
        catch (Exception error) when (error.HResult == unchecked((int)0x80070005))
        {
            if (await DisplayAlertAsync(T("Camera access denied", "دسترسی دوربین رد شد"),
                T("In Windows Camera settings, turn on Camera access and Let desktop apps access your camera.",
                    "در تنظیمات دوربین ویندوز، Camera access و Let desktop apps access your camera را روشن کن."),
                T("Open Camera settings", "باز کردن تنظیمات دوربین"), T("Cancel", "لغو")))
                await Launcher.Default.OpenAsync(new Uri("ms-settings:privacy-webcam"));
        }
    }

    private async Task ShowQrAsync(Profile profile)
    {
        var png = await Task.Run(() => ProfileQr.Write(profile));
        var layout = new VerticalStackLayout
        {
            Padding = new Thickness(18), Spacing = 13, MaximumWidthRequest = 510,
            Children =
            {
                Text(T("Configuration QR", "کد QR کانفیگ"), Ink, 21, bold: true),
                Text(profile.Name, Quiet, 14),
                new Image
                {
                    Source = ImageSource.FromStream(() => new MemoryStream(png, writable: false)),
                    HeightRequest = 316, WidthRequest = 316, HorizontalOptions = LayoutOptions.Center,
                },
                Text(T("Anyone with this QR can import the configuration.", "هر کسی این QR را داشته باشد می‌تواند کانفیگ را وارد کند."), Quiet, 12),
            },
        };
        var preview = new ContentPage
        {
            Title = T("Export QR", "خروجی QR"), BackgroundColor = Dark, FlowDirection = this.FlowDirection,
            Content = new ScrollView { Content = layout },
        };
        layout.Children.Add(Row(
            Action(T("Save PNG", "ذخیرهٔ PNG"), async () => await SaveQrAsync(png, profile.Protocol), primary: true),
            Action(T("Close", "بستن"), async () => await Navigation.PopModalAsync())));
        await Navigation.PushModalAsync(preview);
    }

    private async Task SaveQrAsync(byte[] png, string protocol)
    {
        var picker = new Windows.Storage.Pickers.FileSavePicker
        {
            SuggestedFileName = $"AirFilter-{protocol}-qr",
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary,
        };
        picker.FileTypeChoices.Add("PNG image", [".png"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(NativeWindow));
        var file = await picker.PickSaveFileAsync();
        if (file is not null) await Windows.Storage.FileIO.WriteBytesAsync(file, png);
    }
#endif
}
