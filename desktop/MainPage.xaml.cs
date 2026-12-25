using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace AirFilter;

public partial class MainPage : ContentPage
{
#if ANDROID
    private static readonly Color Ink = Color.FromArgb("#EDF3F8");
    private static readonly Color Quiet = Color.FromArgb("#B7CAD7");
    private static readonly Color Sky = Color.FromArgb("#84D4F4");
    private static readonly Color Dark = Color.FromArgb("#102237");
    private static readonly Color Panel = Color.FromArgb("#152C43");
    private static readonly Color Line = Color.FromArgb("#34546E");
#else
    private static readonly Color Ink = Color.FromArgb("#EAF2F8");
    private static readonly Color Quiet = Color.FromArgb("#ABC1D3");
    private static readonly Color Sky = Color.FromArgb("#84D4F4");
    private static readonly Color Dark = Color.FromArgb("#101E2D");
    private static readonly Color Panel = Color.FromArgb("#1A2C3F");
    private static readonly Color Line = Color.FromArgb("#34506A");
#endif
    private readonly string settingsFile = Path.Combine(FileSystem.Current.AppDataDirectory, "profiles.json");
#if ANDROID
    private readonly AndroidTunnel vpn = new();
#else
    private readonly SingBox vpn = new(Path.Combine(AppContext.BaseDirectory, "engine", "sing-box.exe"));
#endif
    private readonly Settings settings;
    private readonly Dictionary<string, TestResult> results = [];
    private sealed record TestResult(int? Milliseconds, string? Error, bool CanRemove);
    private readonly HashSet<string> runningTriggerApps = new(StringComparer.OrdinalIgnoreCase);
    private readonly VerticalStackLayout profileRows = new() { Spacing = 6 };
    private readonly HashSet<string> expandedSections = [];
#if WINDOWS
    private readonly LoadingRing loadingRing = new();
    private readonly GraphicsView activity = new()
    {
        WidthRequest = 30, HeightRequest = 30, HorizontalOptions = LayoutOptions.Center,
    };
#else
    private readonly ActivityIndicator activity = new() { Color = Sky, HeightRequest = 20 };
#endif
    private readonly Turbine rotor = new();
#if WINDOWS
    private readonly Windows.UI.ViewManagement.UISettings motion = new();
#endif
    private readonly GraphicsView turbine = new() { WidthRequest = 178, HeightRequest = 178 };
    private readonly Label currentProfile = new() { FontSize = 13, TextColor = Quiet, HorizontalTextAlignment = TextAlignment.Center };
    private readonly Label status = new() { FontSize = 21, FontAttributes = FontAttributes.Bold, HorizontalTextAlignment = TextAlignment.Center };
    private readonly Label feedback = new() { FontSize = 13, TextColor = Quiet, HorizontalTextAlignment = TextAlignment.Center };
    private readonly Label speed = new() { FontSize = 13, TextColor = Quiet, HorizontalTextAlignment = TextAlignment.Center };
    private Button connect = null!;
#if WINDOWS
    private Button power = null!;
#endif
    private VerticalStackLayout tools = null!;
    private IDispatcherTimer? monitor;
    private IDispatcherTimer? trafficTimer;
    private IDispatcherTimer? animation;
    private long animationTime;
    private TunnelTraffic? previousTraffic;
    private (double Download, double Upload)? rates;
    private Profile? activeProfile;
    private TurbinePhase? transition;
    private bool busy;
    private bool connected;
    private bool closing;
    private bool windowVisible = true;

    public MainPage()
    {
        turbine.Drawable = rotor;
        try { settings = Settings.Load(settingsFile); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
        {
            settings = new();
            feedback.Text = "Saved profiles could not be loaded.";
        }
        feedback.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == Label.TextProperty.PropertyName) feedback.IsVisible = !string.IsNullOrWhiteSpace(feedback.Text);
        };
        feedback.IsVisible = !string.IsNullOrWhiteSpace(feedback.Text);
        BuildPage();
        Loaded += (_, _) =>
        {
            monitor ??= Dispatcher.CreateTimer();
            monitor.Interval = TimeSpan.FromSeconds(2);
            monitor.Tick -= MonitorApps;
            monitor.Tick += MonitorApps;
            monitor.Start();
            if (trafficTimer is null)
            {
                trafficTimer = Dispatcher.CreateTimer();
                trafficTimer.Interval = TimeSpan.FromSeconds(1);
                trafficTimer.Tick += (_, _) => UpdateTraffic();
                trafficTimer.Start();
            }
#if ANDROID
            MainActivity.ConfigurationOpened -= ImportOpenedConfiguration;
            MainActivity.ConfigurationOpened += ImportOpenedConfiguration;
            if (MainActivity.TakeConfiguration() is { } imported) ImportOpenedConfiguration(imported);
#endif
        };
    }

#if ANDROID
    private async void ImportOpenedConfiguration(string text)
    {
        if (busy)
        {
            await DisplayAlertAsync(T("AirFilter is busy", "AirFilter در حال انجام کار است"),
                T("Open the configuration again after the current operation finishes.", "بعد از پایان کار جاری دوباره فایل را باز کن."),
                T("OK", "باشه"));
            return;
        }
        if (await DisplayAlertAsync(T("Import configuration?", "کانفیگ وارد شود؟"),
                T("Add the VPN profile from the selected file.", "کانفیگ VPN را از فایل انتخاب‌شده اضافه کن."),
                T("Import", "وارد کردن"), T("Cancel", "لغو")))
            await WithProgressAsync(() => ImportAsync(text));
    }
#endif

    public async Task StopBeforeCloseAsync()
    {
        closing = true;
        monitor?.Stop();
        trafficTimer?.Stop();
        animation?.Stop();
        StopPeerServer();
        while (busy) await Task.Delay(100);
#if WINDOWS
        await vpn.ShutdownAsync();
#else
        await vpn.StopAsync();
#endif
    }

    private Profile? Selected => settings.Profiles.Find(profile => profile.Id == settings.Selected);
    internal string T(string english, string persian) => settings.Persian ? persian : english;
    internal bool IsPersian => settings.Persian;
    internal bool TrayIsConnected => connected;
    internal bool TrayIsBusy => busy;
    internal IReadOnlyList<Profile> TrayProfiles => settings.Profiles;
    internal string? TrayProfileId => activeProfile?.Id ?? settings.Selected;
    internal string TraySpeed => !connected ? T("Disconnected", "قطع")
        : rates is { } sample ? $"↓ {FormatRate(sample.Download)}   ↑ {FormatRate(sample.Upload)}"
        : T("Measuring speed…", "در حال اندازه‌گیری سرعت…");
    internal event Action? TrayStateChanged;

    internal void SetWindowVisible(bool visible)
    {
        windowVisible = visible;
        if (!visible) animation?.Stop();
        else SetPhase(rotor.Phase);
    }

    internal Task DisconnectFromTrayAsync() => connected ? WithProgressAsync(StopVpnAsync) : Task.CompletedTask;

    private void BuildPage()
    {
#if ANDROID
        AndroidTunnel.UpdateAutomaticConnection(settings);
#endif
        if (Content is ScrollView)
        {
            tools.Children.Remove(profileRows);
            if (turbine.Parent is ContentView imageHost) imageHost.Content = null;
            if (status.Parent is VerticalStackLayout connectionHost)
            {
                connectionHost.Children.Remove(status);
                connectionHost.Children.Remove(speed);
                connectionHost.Children.Remove(activity);
                connectionHost.Children.Remove(feedback);
                connectionHost.Children.Remove(currentProfile);
            }
        }
        BackgroundColor = Dark;
        FlowDirection = settings.Persian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        var title = Text("AirFilter", Ink, 26, bold: true);
        var connection = new VerticalStackLayout { Spacing = 9, HorizontalOptions = LayoutOptions.Fill, VerticalOptions = LayoutOptions.Center };
        connect = Action("", () => WithProgressAsync(ConnectAsync), primary: true);
        var picture = new ContentView { Content = turbine, HorizontalOptions = LayoutOptions.Center };
#if ANDROID || WINDOWS
#if WINDOWS
        power = Action("", () => WithProgressAsync(ConnectAsync), primary: true);
        var turbineButton = power;
        turbine.InputTransparent = true;
#else
        var turbineButton = connect;
#endif
        turbineButton.BackgroundColor = Colors.Transparent;
        turbineButton.TextColor = Colors.Transparent;
        turbineButton.BorderWidth = 0;
        turbineButton.Padding = 0;
        turbineButton.CornerRadius = 89;
        var turbineControl = new Grid { WidthRequest = 178, HeightRequest = 178, HorizontalOptions = LayoutOptions.Center };
        turbineControl.Add(picture);
        turbineControl.Add(turbineButton);
        connection.Children.Add(turbineControl);
#else
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await WithProgressAsync(ConnectAsync);
        picture.GestureRecognizers.Add(tap);
        connection.Children.Add(picture);
#endif
        connection.Children.Add(status);
#if ANDROID
        connection.Children.Add(currentProfile);
#endif
        connection.Children.Add(speed);
#if !ANDROID
        connection.Children.Add(connect);
#endif
        connection.Children.Add(activity);
        connection.Children.Add(feedback);
        var connectionPanel = new Border
        {
            Stroke = Line, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = OperatingSystem.IsAndroid() ? 28 : 20 },
            BackgroundColor = Panel, Padding = new Thickness(18, 14), Content = connection,
        };
#if ANDROID
        connectionPanel.Background = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb("#213F59"), 0), new(Dark, 1),
        }, new Point(0, 0), new Point(0, 1));
#endif

        tools = new VerticalStackLayout { Spacing = 13 };
        var profileHeader = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        profileHeader.Add(Text(T("Profiles", "کانفیگ‌ها"), Ink, 23, bold: true), 0);
        var add = Action("+", ImportOptionsAsync, primary: true);
        add.FontSize = 21;
        add.WidthRequest = 46;
        SemanticProperties.SetDescription(add, T("Add configuration", "افزودن کانفیگ"));
        profileHeader.Add(add, 1);
        tools.Children.Add(profileHeader);
        tools.Children.Add(profileRows);
        tools.Children.Add(Section("latency", T("Latency tests", "تست تأخیر"), new VerticalStackLayout
        {
            Spacing = 9,
            Children =
            {
                Row(Action(T("Test all", "تست همه"), () => WithProgressAsync(TestAllAsync)),
                    Action(T("Remove failed", "حذف ناموفق‌ها"), RemoveFailedAsync)),
            }
        }));
        tools.Children.Add(Section("apps", T("App routing", "مسیریابی برنامه‌ها"), AppRoutingSection()));
        tools.Children.Add(Section("advanced", T("Advanced settings", "تنظیمات پیشرفته"), AdvancedSection()));
        var body = new VerticalStackLayout { Padding = new Thickness(16, 13), Spacing = 12, MaximumWidthRequest = 460 };
        body.Children.Add(title);
        body.Children.Add(connectionPanel);
        body.Children.Add(tools);
        Content = new ScrollView { Content = body };
        RefreshProfiles();
        RefreshConnection();
    }

    private void RefreshProfiles()
    {
        profileRows.Children.Clear();
        if (settings.Profiles.Count == 0)
            profileRows.Children.Add(Text(T("Import a server to connect.", "برای اتصال یک سرور وارد کن."), Quiet, 14));
        foreach (var profile in settings.Profiles)
        {
            var selected = profile.Id == settings.Selected;
            var caption = profile.Name + "   " + profile.Protocol.ToUpperInvariant();
            if (settings.DefaultProfile == profile.Id) caption += T("   • Default", "   • پیش‌فرض");
            if (results.TryGetValue(profile.Id, out var result)) caption += result.Milliseconds is int ms ? $"   • {ms} ms" : T("   • Failed", "   • ناموفق");
            var choose = Action(caption, () => ChooseProfileAsync(profile.Id), primary: selected);
            choose.HorizontalOptions = LayoutOptions.Fill;
#if ANDROID
            choose.CornerRadius = 14;
            choose.BorderColor = selected ? Sky : Line;
            choose.BackgroundColor = selected ? Color.FromArgb("#213F59") : Panel;
            choose.TextColor = Ink;
#endif
            var edit = Action("⋯", () => ProfileOptionsAsync(profile));
            SemanticProperties.SetDescription(edit, T("Profile options", "گزینه‌های کانفیگ"));
            var line = new Grid { ColumnSpacing = 7, ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
            line.Add(choose, 0);
            line.Add(edit, 1);
            profileRows.Children.Add(line);
            if (result?.Error is { } error) profileRows.Children.Add(Text(error, Quiet, 12));
        }
    }

    private View AppRoutingSection()
    {
        var content = new VerticalStackLayout { Spacing = 8 };
        content.Children.Add(Text(T("Apps listed here bypass VLESS, VMess, and WireGuard connections.",
            "برنامه‌های این فهرست برای اتصال‌های VLESS، VMess و WireGuard مستقیم وصل می‌شوند."), Quiet, 13));
        AddAppList(content, settings.DirectApps);
#if ANDROID
        content.Children.Add(Action(T("Choose apps", "انتخاب برنامه‌ها"), () => ManageAndroidAppsAsync(settings.DirectApps, triggers: false)));
#else
        content.Children.Add(Action(T("Add app to bypass", "افزودن برنامه به اتصال مستقیم"), () => PickAppAsync(settings.DirectApps)));
#endif
        return content;
    }

    private View AdvancedSection()
    {
#if WINDOWS
        var version = Environment.ProcessPath is { } executable
            ? FileVersionInfo.GetVersionInfo(executable).ProductVersion ?? AppInfo.Current.VersionString
            : AppInfo.Current.VersionString;
#else
        var version = AppInfo.Current.VersionString;
#endif
        const string repository = "github.com/Mfarsi138/AirFilterVPN";
        var github = Action(repository, () => Launcher.Default.OpenAsync(new Uri($"https://{repository}")));
        github.FlowDirection = FlowDirection.LeftToRight;

        var language = Action(settings.Persian ? "English" : "فارسی", () =>
        {
            settings.Persian = !settings.Persian;
            settings.Save(settingsFile);
            BuildPage();
            return Task.CompletedTask;
        });
        return new VerticalStackLayout
        {
            Spacing = 9,
            Children =
            {
                Row(Text(T("Language", "زبان"), Ink, 14), language),
                Option(T("Select the fastest server", "انتخاب سریع‌ترین سرور"), settings.AutoPick, value => settings.AutoPick = value),
                Section("auto", T("Automatic connection", "اتصال خودکار"), AutoConnectSection()),
                Section("ips", T("Whitelist", "فهرست سفید"), DirectIpsSection()),
                Section("share", T("VPN sharing", "اشتراک VPN"), SharingSection()),
                Row(Text(T("Version", "نسخه"), Ink, 14), Text(version, Quiet, 14)),
                github,
            },
        };
    }

    private VpnShare? sharing;
    private Label? shareStatus;

    private View SharingSection()
    {
        var content = new VerticalStackLayout { Spacing = 8 };
        shareStatus = Text("", Quiet, 13);
        content.Children.Add(shareStatus);
        AddPeerControls(content);
        content.Children.Add(Text(T("Turn on Wi-Fi hotspot or USB tethering in your system settings first. Connect the other device and set its HTTP or SOCKS5 proxy to the address below. This shares proxy-compatible traffic.",
            "ابتدا هات‌اسپات Wi-Fi یا USB tethering را در تنظیمات سیستم روشن کن. دستگاه دیگر را وصل کن و پراکسی HTTP یا SOCKS5 آن را روی آدرس زیر تنظیم کن. ترافیک سازگار با پراکسی به اشتراک گذاشته می‌شود."), Quiet, 13));
        if (sharing is { } share)
        {
            var manualDetails = new VerticalStackLayout { Spacing = 8 };
            manualDetails.Children.Add(Text($"{T("Address", "آدرس")}  {share.Address}:{share.Port}", Ink, 14));
            manualDetails.Children.Add(Text($"{T("Username", "نام کاربری")}  {VpnShare.Username}", Ink, 14));
            manualDetails.Children.Add(Text($"{T("Password", "رمز عبور")}  {share.Password}", Ink, 14));
            manualDetails.Children.Add(Action(T("Copy proxy details", "کپی مشخصات پراکسی"), () =>
                Clipboard.Default.SetTextAsync($"{share.Address}:{share.Port}\n{VpnShare.Username}\n{share.Password}")));
            content.Children.Add(Section("shareManual", T("Manual proxy details", "مشخصات پراکسی دستی"), manualDetails));
        }
        content.Children.Add(Action(sharing is null ? T("Enable VPN sharing", "فعال‌کردن اشتراک VPN") : T("Disable VPN sharing", "غیرفعال‌کردن اشتراک VPN"), async () =>
        {
            if (vpn.IsConnected)
            {
                await DisplayAlertAsync(T("Disconnect first", "ابتدا قطع کن"),
                    T("Disconnect AirFilter before changing VPN sharing. The proxy stops when the VPN disconnects.",
                      "پیش از تغییر اشتراک VPN، اتصال AirFilter را قطع کن. پراکسی هنگام قطع VPN متوقف می‌شود."), T("OK", "باشه"));
                return;
            }
            if (sharing is not null)
            {
                sharing = null;
                BuildPage();
                return;
            }

            var addresses = VpnShare.LocalAddresses();
            var manual = T("Enter gateway IP manually", "وارد کردن IP درگاه");
            var cancel = T("Cancel", "لغو");
            var choices = addresses.Select(entry => $"{entry.Name} · {entry.Address}").Append(manual).ToArray();
            var selected = await DisplayActionSheetAsync(T("Choose hotspot or USB address", "آدرس هات‌اسپات یا USB"), cancel, null, choices);
            if (selected is null || selected == cancel) return;
            var address = selected == manual
                ? await DisplayPromptAsync(T("Gateway IPv4", "IPv4 درگاه"), T("Enter the IP of this device on the shared network.", "IP این دستگاه در شبکهٔ اشتراکی را وارد کن."), T("OK", "باشه"), cancel, keyboard: Keyboard.Text)
                : addresses[Array.IndexOf(choices, selected)].Address;
            if (address is null) return;
            var portText = await DisplayPromptAsync(T("Proxy port", "پورت پراکسی"), T("Port used by your other devices.", "پورت اتصال دستگاه‌های دیگر."), T("Enable", "فعال‌سازی"), cancel, initialValue: VpnShare.DefaultPort.ToString(), keyboard: Keyboard.Numeric);
            if (portText is null) return;
            if (!int.TryParse(portText, out var port)) throw new FormatException(T("Invalid proxy port.", "پورت پراکسی نامعتبر است."));
            sharing = VpnShare.Create(address, port);
            BuildPage();
        }));
#if WINDOWS
        content.Children.Add(Action(T("Open Mobile Hotspot settings", "تنظیمات هات‌اسپات ویندوز"), () => Launcher.Default.OpenAsync(new Uri("ms-settings:network-mobilehotspot"))));
#elif ANDROID
        content.Children.Add(Action(T("Open hotspot and tethering settings", "تنظیمات هات‌اسپات و USB"), () =>
        {
            using var intent = new global::Android.Content.Intent("android.settings.TETHER_SETTINGS");
            try { Platform.CurrentActivity?.StartActivity(intent); }
            catch (global::Android.Content.ActivityNotFoundException)
            {
                using var fallback = new global::Android.Content.Intent(global::Android.Provider.Settings.ActionWirelessSettings);
                Platform.CurrentActivity?.StartActivity(fallback);
            }
            return Task.CompletedTask;
        }));
#endif
        UpdateShareStatus();
        UpdatePairingCode();
        return content;
    }

    private VpnShare? activeShare;

    private void UpdateShareStatus()
    {
        if (shareStatus is null) return;
        shareStatus.Text = vpn.IsConnected && activeShare is not null
            ? T("Proxy sharing active", "اشتراک پراکسی فعال است")
            : sharing is not null ? T("Ready: connect manually to start sharing.", "آماده: برای آغاز اشتراک، دستی وصل شو.")
            : T("VPN sharing off", "اشتراک VPN خاموش است");
    }

    private View DirectIpsSection()
    {
        var content = new VerticalStackLayout { Spacing = 8 };
        content.Children.Add(Text(T("Whitelisted websites, IP ranges and countries connect directly. Applies when reconnecting with VLESS, VMess or WireGuard.",
            "سایت‌ها، بازه‌های IP و کشورهای فهرست سفید مستقیم وصل می‌شوند. در اتصال بعدی با VLESS، VMess یا WireGuard اعمال می‌شود."), Quiet, 13));
        foreach (var rule in settings.DirectIps)
        {
            var label = Text(Whitelist.Label(rule), Ink, 13);
            label.LineBreakMode = LineBreakMode.WordWrap;
            var remove = Action(T("Remove", "حذف"), () =>
            {
                settings.DirectIps.Remove(rule);
                Save();
                BuildPage();
                return Task.CompletedTask;
            });
            var row = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
            row.Add(label, 0, 0);
            row.Add(remove, 1, 0);
            content.Children.Add(row);
        }
        content.Children.Add(Action(T("Add whitelist rule", "افزودن به فهرست سفید"), async () =>
        {
            var website = T("Website / URL", "سایت / نشانی");
            var ip = T("IP address / range", "آدرس / بازهٔ IP");
            var country = T("Country", "کشور");
            var cancel = T("Cancel", "لغو");
            var kind = await DisplayActionSheetAsync(T("Add whitelist rule", "افزودن به فهرست سفید"), cancel, null, website, ip, country);
            if (kind != website && kind != ip && kind != country) return;
            var hint = kind == website ? "example.com or https://example.com/page"
                : kind == ip ? "192.168.1.0/24 or 192.168.1.10-192.168.1.30"
                : T("Country name or ISO code, e.g. Iran or IR", "نام انگلیسی کشور یا کد آن، مانند Iran یا IR");
            var input = await DisplayPromptAsync(kind, hint, T("Add", "افزودن"), cancel, keyboard: Keyboard.Text);
            if (input is null) return;
            try
            {
                var rule = kind == website ? Whitelist.Website(input) : kind == ip ? Whitelist.AddressRule(input) : Whitelist.CountryRule(input);
                if (settings.DirectIps.Contains(rule)) return;
                settings.DirectIps.Add(rule);
                Save();
                BuildPage();
            }
            catch (FormatException error)
            {
                await DisplayAlertAsync(T("Invalid whitelist rule", "قانون نامعتبر"), error.Message, T("OK", "باشه"));
            }
        }));
        return content;
    }


    private View AutoConnectSection()
    {
        var content = new VerticalStackLayout { Spacing = 8 };
        var defaultProfile = settings.Profiles.Find(profile => profile.Id == settings.DefaultProfile);
        content.Children.Add(Text(T("Default profile", "کانفیگ پیش‌فرض") + "  " + (defaultProfile?.Name ?? "—"), Quiet, 14));
        content.Children.Add(Action(T("Use selected profile as default", "انتخاب کانفیگ فعلی به‌عنوان پیش‌فرض"), () =>
        {
            if (Selected is not null) { settings.DefaultProfile = Selected.Id; settings.Save(settingsFile); BuildPage(); }
            return Task.CompletedTask;
        }));
        AddAppList(content, settings.TriggerApps);
#if ANDROID
        content.Children.Add(Action(T("Choose trigger apps", "انتخاب برنامه‌های اتصال خودکار"), () => ManageAndroidAppsAsync(settings.TriggerApps, triggers: true)));
#else
        content.Children.Add(Action(T("Add app to auto-connect", "افزودن برنامه به اتصال خودکار"), () => PickAppAsync(settings.TriggerApps)));
#endif
#if ANDROID
        content.Children.Add(Option(T("Enable automatic connection", "فعال‌کردن اتصال خودکار"), settings.AndroidAutoConnect, enabled =>
        {
            settings.AndroidAutoConnect = enabled;
            AndroidTunnel.UpdateAutomaticConnection(settings);
        }));
        content.Children.Add(Action(T("Open Accessibility settings", "باز کردن تنظیمات دسترسی‌پذیری"), () =>
        {
            using var intent = new global::Android.Content.Intent(global::Android.Provider.Settings.ActionAccessibilitySettings);
            Platform.CurrentActivity?.StartActivity(intent);
            return Task.CompletedTask;
        }));
        content.Children.Add(Text(T("Connect once to grant VPN permission, then enable AirFilter in Accessibility settings.",
            "یک بار دستی وصل شو تا مجوز VPN را بدهی. بعد AirFilter را در تنظیمات دسترسی‌پذیری فعال کن."), Quiet, 12));
#else
        content.Children.Add(Text(T("Keep AirFilter open. VLESS, VMess, and WireGuard require administrator permission.",
            "AirFilter را باز نگه دار. VLESS، VMess و WireGuard به دسترسی مدیر نیاز دارند."), Quiet, 12));
#endif
        return content;
    }

    private void AddAppList(VerticalStackLayout content, List<string> list)
    {
        foreach (var path in list)
        {
            content.Children.Add(Row(Text(Path.GetFileName(path), Quiet, 13),
                Action(T("Remove", "حذف"), () => { list.Remove(path); settings.Save(settingsFile); BuildPage(); return Task.CompletedTask; })));
        }
    }

#if !ANDROID
    private async Task PickAppAsync(List<string> list)
    {
        var chosen = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = T("Choose a Windows app (.exe)", "انتخاب برنامهٔ ویندوز") });
        if (chosen is null) return;
        if (!chosen.FullPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            feedback.Text = T("Choose an executable ending in .exe.", "یک فایل اجرایی با پسوند exe انتخاب کن.");
            return;
        }
        if (!list.Contains(chosen.FullPath, StringComparer.OrdinalIgnoreCase)) list.Add(chosen.FullPath);
        settings.Save(settingsFile);
        BuildPage();
    }
#endif

    private async void MonitorApps(object? sender, EventArgs e)
    {
#if WINDOWS
        if (transition is not null) return;
#endif
#if ANDROID
        if (connected && !vpn.IsConnected && transition is null) AndroidTunnel.RecordUnexpectedStop();
#endif
        if (connected != vpn.IsConnected) RefreshConnection();
        if (await MonitorPeerAsync()) return;
#if WINDOWS
        var profile = settings.Profiles.Find(item => item.Id == settings.DefaultProfile);
        if (closing || busy || profile is null || settings.TriggerApps.Count == 0 ||
            (!WindowsVpn.IsNative(profile) && !SingBox.IsAdministrator())) return;
        var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in settings.TriggerApps.Select(Path.GetFileNameWithoutExtension).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is { } path && settings.TriggerApps.Contains(path, StringComparer.OrdinalIgnoreCase))
                        current.Add(path);
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
        }
        var newlyOpened = current.Except(runningTriggerApps, StringComparer.OrdinalIgnoreCase).Any();
        runningTriggerApps.Clear();
        runningTriggerApps.UnionWith(current);
        if (newlyOpened && !vpn.IsConnected)
            await WithProgressAsync(() => StartVpnAsync(profile, shareManually: false));
#else
        await Task.CompletedTask;
#endif
    }

    private async Task ConnectAsync()
    {
        if (vpn.IsConnected) { await StopVpnAsync(); return; }
        if (Selected is not { } profile) return;
#if !ANDROID
        if (!OperatingSystem.IsWindows()) throw new NotSupportedException("The VPN connection is currently available on Windows.");
        if (await Task.Run(SingBox.HasOtherVpnRoute))
            throw new InvalidOperationException(T("Another VPN is active. Disconnect it before connecting AirFilter.",
                "یک VPN دیگر فعال است. برای اتصال AirFilter ابتدا آن را قطع کن."));
#endif
        await StartVpnAsync(profile);
    }

    internal Task ChooseProfileAsync(string id) => WithProgressAsync(async () =>
    {
        var profile = settings.Profiles.Find(item => item.Id == id);
        if (profile is null) return;
        if (!vpn.IsConnected)
        {
            settings.Selected = id;
            Save();
            return;
        }
        var previous = activeProfile;
        if (previous?.Id == id) return;
        await vpn.ValidateAsync(profile);
        await StopVpnAsync();
        try { await StartVpnAsync(profile); }
        catch (Exception switchFailure)
        {
            if (previous is null) throw;
            try
            {
                if (vpn.IsConnected) await StopVpnAsync();
                await StartVpnAsync(previous);
            }
            catch (Exception restoreFailure)
            {
                throw new InvalidOperationException($"{switchFailure.Message} {restoreFailure.Message}", switchFailure);
            }
            throw;
        }
    });

    private async Task StartVpnAsync(Profile profile, bool shareManually = true)
    {
        var requestedShare = shareManually && profile.Protocol != "socks" ? sharing : null;
        transition = TurbinePhase.Connecting;
        RefreshConnection();
        try
        {
#if WINDOWS
            await Task.Run(() => vpn.StartAsync(profile, settings.DirectApps, settings.DirectIps, requestedShare));
#else
            await vpn.StartAsync(profile, settings.DirectApps, settings.DirectIps, requestedShare);
#endif
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            throw new InvalidOperationException(T("Windows administrator approval was canceled.", "تأیید دسترسی مدیر ویندوز لغو شد."), error);
        }
        activeShare = requestedShare;
        activeProfile = profile;
        if (profile.Protocol != "socks") settings.Selected = profile.Id;
        if (requestedShare is not null)
        {
            try { StartPeerServer(requestedShare); }
            catch (Exception error) { feedback.Text = T("Automatic pairing unavailable. ", "جفت‌سازی خودکار در دسترس نیست. ") + error.Message; }
        }
        Save();
    }

    private async Task StopVpnAsync()
    {
        if (activeProfile?.Protocol == "socks") peerPaused = true;
        StopPeerServer();
        transition = TurbinePhase.Disconnecting;
        RefreshConnection();
#if WINDOWS
        await Task.Run(vpn.StopAsync);
#else
        await vpn.StopAsync();
#endif
        activeProfile = null;
        previousTraffic = null;
        rates = null;
    }

    private async Task ImportClipboardAsync()
    {
#if WINDOWS
        await WithProgressAsync(ImportClipboardAsyncCore);
#else
        await WithProgressAsync(async () => await ImportAsync(await Clipboard.Default.GetTextAsync() ?? ""));
#endif
    }

    private async Task ImportFileAsync()
    {
        await WithProgressAsync(async () =>
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = T("Open a config file", "باز کردن فایل کانفیگ") });
            if (file is null) return;
            await using var stream = await file.OpenReadAsync();
            if (stream.CanSeek && stream.Length > 500_000) throw new FormatException("The selected configuration is too large.");
            using var reader = new StreamReader(stream);
            var buffer = new char[500_001];
            var length = await reader.ReadBlockAsync(buffer, 0, buffer.Length);
            await ImportAsync(new string(buffer, 0, length));
        });
    }

    private async Task ImportAsync(string source, string? name = null)
    {
        var profiles = Profiles.Import(source);
        if (profiles.Length == 1 && !string.IsNullOrWhiteSpace(name)) profiles[0] = profiles[0] with { Name = name };
        foreach (var profile in profiles) await vpn.ValidateAsync(profile);
        settings.Profiles.AddRange(profiles);
        settings.Selected ??= profiles[0].Id;
        Save();
    }

    private async Task ImportWindowsVpnAsync()
    {
        var entries = await WindowsVpn.ListAsync();
        var settingsLabel = T("Open Windows VPN settings", "باز کردن تنظیمات VPN ویندوز");
        var labels = entries.Select((entry, index) => $"{index + 1}. {entry.Name} · {entry.Protocol.ToUpperInvariant()}").ToArray();
        var choice = await DisplayActionSheetAsync(T("Windows VPN (L2TP / PPTP)", "VPN ویندوز (L2TP / PPTP)"),
            T("Cancel", "لغو"), null, [.. labels, settingsLabel]);
        if (choice == settingsLabel)
        {
            await Launcher.Default.OpenAsync(new Uri("ms-settings:network-vpn"));
            return;
        }
        var index = Array.IndexOf(labels, choice);
        if (index < 0) return;
        var entry = entries[index];
        var profile = settings.Profiles.Find(item => WindowsVpn.IsNative(item)
            && WindowsVpn.FromProfile(item) is var existing && existing.Name == entry.Name && existing.AllUsers == entry.AllUsers);
        var saved = new Profile(profile?.Id ?? Guid.NewGuid().ToString("N"), entry.Name, entry.Protocol, JsonSerializer.Serialize(entry));
        if (profile is null) settings.Profiles.Add(saved);
        else settings.Profiles[settings.Profiles.IndexOf(profile)] = saved;
        if (!vpn.IsConnected) settings.Selected = saved.Id;
        Save();
    }

    private async Task WindowsVpnOptionsAsync(Profile profile)
    {
        var edit = T("Open Windows VPN settings", "باز کردن تنظیمات VPN ویندوز");
        var remove = T("Remove from AirFilter", "حذف از AirFilter");
        var choice = await DisplayActionSheetAsync(profile.Name, T("Cancel", "لغو"), null, edit, remove);
        if (choice == edit) await Launcher.Default.OpenAsync(new Uri("ms-settings:network-vpn"));
        if (choice == remove && await DisplayAlertAsync(T("Remove from AirFilter?", "از AirFilter حذف شود؟"),
                profile.Name, remove, T("Cancel", "لغو")))
            Remove(profile);
    }

    private async Task TestAllAsync()
    {
        if (vpn.IsConnected)
        {
            feedback.Text = T("Disconnect before testing servers.", "برای تست سرورها اول VPN را قطع کن.");
            return;
        }
        var snapshot = settings.Profiles.Where(profile => !WindowsVpn.IsNative(profile)).ToArray();
        if (snapshot.Length == 0)
        {
            feedback.Text = T("Latency tests require a VLESS, VMess, or WireGuard profile.",
                "تست تأخیر به کانفیگ VLESS، VMess یا WireGuard نیاز دارد.");
            return;
        }
        var otherVpn = OperatingSystem.IsWindows() && SingBox.HasOtherVpnRoute();
        results.Clear();
        RefreshProfiles();
        foreach (var profile in snapshot)
        {
            feedback.Text = T("Testing ", "در حال آزمایش ") + profile.Name;
            try { results[profile.Id] = new(await vpn.ProbeAsync(profile), null, false); }
            catch (ProbeUnreachableException)
            {
                results[profile.Id] = new(null, T("No HTTPS test endpoint responded.", "هیچ‌کدام از مقصدهای تست HTTPS پاسخ ندادند."), !otherVpn);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or FormatException or Win32Exception)
            {
                results[profile.Id] = new(null, ex.Message, false);
            }
            RefreshProfiles();
        }
        var successful = results.Where(item => item.Value.Milliseconds.HasValue).OrderBy(item => item.Value.Milliseconds).ToArray();
        if (settings.AutoPick && successful.FirstOrDefault() is { Key: { } fastest })
            settings.Selected = fastest;
        Save();
        feedback.Text = successful.Length == 0
            ? otherVpn ? T("All tests failed while another VPN was active. Disconnect it and retry.",
                "همهٔ تست‌ها با VPN دیگری که فعال است ناموفق بودند. آن را قطع کن و دوباره تست کن.")
                : T("All tests failed. See the reason below each profile.", "همهٔ تست‌ها ناموفق بودند. علت زیر هر کانفیگ آمده است.")
            : T($"{successful.Length} of {snapshot.Length} profiles responded.", $"تعداد {successful.Length} از {snapshot.Length} کانفیگ پاسخ دادند.");
    }

    private async Task RemoveFailedAsync()
    {
        var failed = settings.Profiles.Where(profile => results.TryGetValue(profile.Id, out var value) && value.CanRemove).ToArray();
        if (failed.Length == 0) return;
        if (await DisplayAlertAsync(T("Remove failed profiles?", "کانفیگ‌های ناموفق حذف شوند؟"),
                T($"Remove {failed.Length} profiles from this test?", $"تعداد {failed.Length} کانفیگ از این تست حذف شوند؟"),
                T("Remove", "حذف"), T("Cancel", "لغو")))
            foreach (var profile in failed) Remove(profile);
    }

    private async Task EditAsync(Profile profile)
    {
        if (busy) return;
        var (server, port) = Profiles.Address(profile);
        var nameBox = new Entry { Text = profile.Name, Placeholder = T("Profile name", "نام کانفیگ") };
        var serverBox = new Entry { Text = server, Placeholder = T("Server", "آدرس سرور") };
        var portBox = new Entry { Text = port, Placeholder = T("Port", "پورت"), Keyboard = Keyboard.Numeric };
        var jsonBox = new Editor { Text = profile.ServerJson, IsVisible = false, HeightRequest = 250, FontFamily = "Consolas" };
        var layout = new VerticalStackLayout { Padding = 24, Spacing = 10, Children = { nameBox, serverBox, portBox, jsonBox } };
        layout.Children.Add(Action(T("Settings / JSON", "تنظیمات / JSON"), () =>
        {
            jsonBox.IsVisible = !jsonBox.IsVisible;
            serverBox.IsVisible = portBox.IsVisible = !jsonBox.IsVisible;
            return Task.CompletedTask;
        }));
        var editor = new ContentPage { Title = T("Edit profile", "ویرایش کانفیگ"), Content = new ScrollView { Content = layout } };
        layout.Children.Add(Row(Action(T("Save", "ذخیره"), async () =>
        {
            try
            {
                var updated = Profiles.Edit(profile, nameBox.Text ?? "", serverBox.Text ?? "", portBox.Text ?? "", jsonBox.Text ?? "", jsonBox.IsVisible);
                await vpn.ValidateAsync(updated);
                settings.Profiles[settings.Profiles.IndexOf(profile)] = updated;
                results.Remove(profile.Id);
                Save();
                await Navigation.PopModalAsync();
            }
            catch (Exception ex) { await editor.DisplayAlertAsync(T("Could not save", "ذخیره انجام نشد"), ex.Message, T("OK", "باشه")); }
        }, primary: true), Action(T("Cancel", "لغو"), async () => await Navigation.PopModalAsync())));
        layout.Children.Add(Action(T("Delete profile", "حذف کانفیگ"), async () =>
        {
            if (!await ConfirmDeleteAsync(profile, editor)) return;
            Remove(profile);
            await Navigation.PopModalAsync();
        }));
        await Navigation.PushModalAsync(editor);
    }

    private Task<bool> ConfirmDeleteAsync(Profile profile, Page? owner = null) =>
        (owner ?? this).DisplayAlertAsync(T("Delete profile?", "کانفیگ حذف شود؟"), profile.Name,
            T("Delete", "حذف"), T("Cancel", "لغو"));

    private void Remove(Profile profile)
    {
        settings.Profiles.Remove(profile);
        results.Remove(profile.Id);
        if (settings.Selected == profile.Id) settings.Selected = settings.Profiles.FirstOrDefault()?.Id;
        if (settings.DefaultProfile == profile.Id) settings.DefaultProfile = null;
        Save();
    }

    private void Save()
    {
#if ANDROID
        AndroidTunnel.UpdateAutomaticConnection(settings);
#endif
        settings.Save(settingsFile);
        RefreshProfiles();
        RefreshConnection();
    }

    private async Task WithProgressAsync(Func<Task> action)
    {
        if (closing || busy) return;
        busy = true;
        feedback.Text = "";
        tools.IsEnabled = false;
        RefreshConnection();
        try { await action(); }
        catch (Exception ex) { feedback.Text = ex.Message; }
        finally
        {
            busy = false;
            transition = null;
            tools.IsEnabled = true;
            RefreshConnection();
        }
    }

    private void RefreshConnection()
    {
        connected = vpn.IsConnected;
        currentProfile.Text = (activeProfile ?? Selected)?.Name ?? T("No profile selected", "کانفیگی انتخاب نشده");
        if (!connected && transition is null)
        {
            activeProfile = null;
            activeShare = null;
            if (peerServer is not null) StopPeerServer();
        }
        var phase = transition ?? (connected ? TurbinePhase.Connected : TurbinePhase.Disconnected);
        SetPhase(phase);
        status.TextColor = phase == TurbinePhase.Disconnected ? Ink : rotor.Signal;
        status.Text = phase switch
        {
            TurbinePhase.Connecting => T("Connecting…", "در حال اتصال…"),
            TurbinePhase.Disconnecting => T("Disconnecting…", "در حال قطع اتصال…"),
            TurbinePhase.Connected => T("Connected", "متصل"),
            _ => busy ? T("Working…", "در حال انجام…") : T("Disconnected", "قطع"),
        };
        connect.Text = connected ? T("Disconnect", "قطع اتصال") : T("Connect", "اتصال");
        connect.IsEnabled = !busy && (connected || Selected is not null);
#if ANDROID
        connect.IsVisible = connect.IsEnabled;
        SemanticProperties.SetDescription(connect, connect.Text);
#elif WINDOWS
        power.IsVisible = connect.IsEnabled;
        SemanticProperties.SetDescription(power, connect.Text);
#else
        SemanticProperties.SetDescription(turbine, connect.Text);
#endif
#if WINDOWS
        activity.Drawable ??= loadingRing;
        SemanticProperties.SetDescription(activity, T("Operation in progress", "در حال انجام عملیات"));
        activity.IsVisible = busy && phase != TurbinePhase.Connecting;
#else
        activity.IsRunning = busy && phase != TurbinePhase.Connecting;
        activity.IsVisible = activity.IsRunning;
#endif
        UpdateShareStatus();
        UpdatePairingCode();
        UpdateSpeedText();
    }

    private void SetPhase(TurbinePhase phase)
    {
        var changed = rotor.Phase != phase;
        rotor.Phase = phase;
        if (changed) turbine.Invalidate();
        if (!windowVisible || closing) return;
        if (animation is null)
        {
            animation = Dispatcher.CreateTimer();
            animation.Interval = TimeSpan.FromMilliseconds(16);
            animation.Tick += (_, _) =>
            {
                var now = Stopwatch.GetTimestamp();
                var elapsed = (float)Math.Min(.05, Stopwatch.GetElapsedTime(animationTime, now).TotalSeconds);
                animationTime = now;
                var motionEnabled = AnimationsEnabled();
                var animating = rotor.Advance(elapsed, motionEnabled);
#if WINDOWS
                if (activity.IsVisible && motionEnabled)
                {
                    loadingRing.Advance(elapsed);
                    activity.Invalidate();
                    animating = true;
                }
#endif
                if (!animating) animation.Stop();
                turbine.Invalidate();
            };
        }
        if (!animation.IsRunning && (busy || changed || phase == TurbinePhase.Connected || phase == TurbinePhase.Connecting))
        {
            animationTime = Stopwatch.GetTimestamp();
            animation.Start();
        }
    }

    private bool AnimationsEnabled()
    {
#if WINDOWS
        return motion.AnimationsEnabled;
#elif ANDROID
        return Android.Animation.ValueAnimator.AreAnimatorsEnabled();
#else
        return true;
#endif
    }

    private void UpdateTraffic()
    {
#if WINDOWS
        if (transition is not null) return;
#endif
        if (connected != vpn.IsConnected) RefreshConnection();
        var sample = vpn.GetTraffic();
        rates = sample is { } now && previousTraffic is { } previous ? now.RatesSince(previous) : null;
        previousTraffic = sample;
        UpdateSpeedText();
    }

    private void UpdateSpeedText()
    {
        speed.IsVisible = !OperatingSystem.IsAndroid() && connected;
        speed.Text = TraySpeed;
        TrayStateChanged?.Invoke();
    }

    private static string FormatRate(double bytes) => bytes >= 1_000_000 ? $"{bytes / 1_000_000:0.0} MB/s"
        : bytes >= 1_000 ? $"{bytes / 1_000:0.0} KB/s" : $"{bytes:0} B/s";

    private View Section(string id, string title, View content)
    {
        content.IsVisible = expandedSections.Contains(id);
        var toggle = Action(title, () => Task.CompletedTask);
        toggle.Text = title + (content.IsVisible ? "  ▴" : "  ▾");
        toggle.Clicked += (_, _) =>
        {
            content.IsVisible = !content.IsVisible;
            if (content.IsVisible) expandedSections.Add(id);
            else expandedSections.Remove(id);
            toggle.Text = title + (content.IsVisible ? "  ▴" : "  ▾");
        };
        toggle.HorizontalOptions = LayoutOptions.Fill;
        return new VerticalStackLayout { Spacing = 7, Children = { toggle, content } };
    }

    private View Option(string title, bool value, Action<bool> update)
    {
        var toggle = new CheckBox { IsChecked = value, Color = Sky };
        SemanticProperties.SetDescription(toggle, title);
        toggle.CheckedChanged += (_, e) => { update(e.Value); settings.Save(settingsFile); };
        return Row(toggle, Text(title, Ink, 13));
    }

    private Button Action(string label, Func<Task> command, bool primary = false)
    {
        var button = new Button
        {
            Text = label, TextColor = primary ? Dark : Ink, BackgroundColor = primary ? Sky : Panel,
            BorderColor = primary ? Sky : Line, BorderWidth = 1, CornerRadius = 8,
            Padding = new Thickness(13, 9), MinimumHeightRequest = 37,
        };
        button.Clicked += async (_, _) =>
        {
            try { await command(); }
            catch (Exception ex) { feedback.Text = ex.Message; }
        };
        return button;
    }

    private static HorizontalStackLayout Row(params View[] views)
    {
        var row = new HorizontalStackLayout { Spacing = 8 };
        foreach (var view in views) row.Children.Add(view);
        return row;
    }

    private static Label Text(string text, Color color, double size, bool bold = false) => new()
    {
        Text = text, TextColor = color, FontSize = size, FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None,
        VerticalOptions = LayoutOptions.Center,
    };
}
