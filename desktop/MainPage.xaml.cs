using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace AirFilter;

public partial class MainPage : ContentPage
{
    private static readonly Color Ink = Color.FromArgb("#EAF2F8");
    private static readonly Color Quiet = Color.FromArgb("#ABC1D3");
    private static readonly Color Sky = Color.FromArgb("#84D4F4");
    private static readonly Color Dark = Color.FromArgb("#101E2D");
    private static readonly Color Panel = Color.FromArgb("#1A2C3F");
    private static readonly Color Line = Color.FromArgb("#34506A");
    private readonly string settingsFile = Path.Combine(FileSystem.Current.AppDataDirectory, "profiles.json");
    private readonly SingBox vpn = new(Path.Combine(AppContext.BaseDirectory, "engine", "sing-box.exe"));
    private readonly Settings settings;
    private readonly Dictionary<string, TestResult> results = [];
    private sealed record TestResult(int? Milliseconds, string? Error, bool CanRemove);
    private readonly HashSet<string> runningTriggerApps = new(StringComparer.OrdinalIgnoreCase);
    private readonly VerticalStackLayout profileRows = new() { Spacing = 6 };
    private readonly HashSet<string> expandedSections = [];
    private readonly ActivityIndicator activity = new() { Color = Sky, HeightRequest = 20 };
    private readonly Turbine rotor = new();
#if WINDOWS
    private readonly Windows.UI.ViewManagement.UISettings motion = new();
#endif
    private readonly GraphicsView turbine = new() { WidthRequest = 178, HeightRequest = 178 };
    private readonly Label status = new() { FontSize = 21, FontAttributes = FontAttributes.Bold, HorizontalTextAlignment = TextAlignment.Center };
    private readonly Label feedback = new() { FontSize = 13, TextColor = Quiet, HorizontalTextAlignment = TextAlignment.Center };
    private readonly Label speed = new() { FontSize = 13, TextColor = Quiet, HorizontalTextAlignment = TextAlignment.Center };
    private Button connect = null!;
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
    private bool startupConnect = Environment.GetCommandLineArgs().Contains("--connect");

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
        Loaded += async (_, _) =>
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
            if (startupConnect)
            {
                startupConnect = false;
                await WithProgressAsync(ConnectAsync);
            }
        };
    }

    public async Task StopBeforeCloseAsync()
    {
        closing = true;
        monitor?.Stop();
        trafficTimer?.Stop();
        animation?.Stop();
        while (busy) await Task.Delay(100);
        await vpn.StopAsync();
    }

    private Profile? Selected => settings.Profiles.Find(profile => profile.Id == settings.Selected);
    internal string T(string english, string persian) => settings.Persian ? persian : english;
    internal bool IsPersian => settings.Persian;
    internal bool TrayIsConnected => vpn.IsConnected;
    internal bool TrayIsBusy => busy;
    internal IReadOnlyList<Profile> TrayProfiles => settings.Profiles;
    internal string? TrayProfileId => activeProfile?.Id ?? settings.Selected;
    internal string TraySpeed => !vpn.IsConnected ? T("Disconnected", "قطع")
        : rates is { } sample ? $"↓ {FormatRate(sample.Download)}   ↑ {FormatRate(sample.Upload)}"
        : T("Measuring speed…", "در حال اندازه‌گیری سرعت…");
    internal event Action? TrayStateChanged;
    internal event Func<Task>? ExitRequested;

    internal void SetWindowVisible(bool visible)
    {
        windowVisible = visible;
        if (!visible) animation?.Stop();
        else SetPhase(rotor.Phase);
    }

    internal Task DisconnectFromTrayAsync() => vpn.IsConnected ? WithProgressAsync(StopVpnAsync) : Task.CompletedTask;

    private void BuildPage()
    {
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
            }
        }
        BackgroundColor = Dark;
        FlowDirection = settings.Persian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        var title = Text("AirFilter", Ink, 26, bold: true);
        var connection = new VerticalStackLayout { Spacing = 9, HorizontalOptions = LayoutOptions.Fill, VerticalOptions = LayoutOptions.Center };
        connect = Action("", () => WithProgressAsync(ConnectAsync), primary: true);
        var picture = new ContentView { Content = turbine, HorizontalOptions = LayoutOptions.Center };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await WithProgressAsync(ConnectAsync);
        picture.GestureRecognizers.Add(tap);
        connection.Children.Add(picture);
        connection.Children.Add(status);
        connection.Children.Add(speed);
        connection.Children.Add(connect);
        connection.Children.Add(activity);
        connection.Children.Add(feedback);
        var connectionPanel = new Border
        {
            Stroke = Line, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 20 },
            BackgroundColor = Panel, Padding = new Thickness(18, 14), Content = connection,
        };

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
        content.Children.Add(Action(T("Add app to bypass", "افزودن برنامه به اتصال مستقیم"), () => PickAppAsync(settings.DirectApps)));
        return content;
    }

    private View AdvancedSection()
    {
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
                Section("ips", T("IP addresses outside VPN", "آدرس‌های IP خارج از VPN"), DirectIpsSection()),
            },
        };
    }

    private View DirectIpsSection()
    {
        var content = new VerticalStackLayout { Spacing = 8 };
        content.Children.Add(Text(T("Changes apply the next time you connect with VLESS, VMess, or WireGuard.",
            "تغییرات در اتصال بعدی با VLESS، VMess یا WireGuard اعمال می‌شود."), Quiet, 13));
        foreach (var ip in settings.DirectIps)
            content.Children.Add(Row(Text(ip, Ink, 13), Action(T("Remove", "حذف"), () =>
            {
                settings.DirectIps.Remove(ip);
                settings.Save(settingsFile);
                BuildPage();
                return Task.CompletedTask;
            })));
        content.Children.Add(Action(T("Add IP address", "افزودن آدرس IP"), async () =>
        {
            var input = await DisplayPromptAsync(T("IP address outside VPN", "آدرس IP خارج از VPN"),
                T("Enter one IPv4 or IPv6 address.", "یک آدرس IPv4 یا IPv6 وارد کن."),
                T("Add", "افزودن"), T("Cancel", "لغو"), keyboard: Keyboard.Text);
            if (input is null) return;
            if (input.Contains('%') || !IPAddress.TryParse(input.Trim(), out var address))
            {
                await DisplayAlertAsync(T("Invalid IP address", "آدرس IP نامعتبر"),
                    T("Enter one IPv4 or IPv6 address.", "یک آدرس IPv4 یا IPv6 وارد کن."), T("OK", "باشه"));
                return;
            }
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            var ip = address.ToString();
            if (settings.DirectIps.Contains(ip)) return;
            settings.DirectIps.Add(ip);
            settings.Save(settingsFile);
            BuildPage();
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
        content.Children.Add(Action(T("Add app to auto-connect", "افزودن برنامه به اتصال خودکار"), () => PickAppAsync(settings.TriggerApps)));
        content.Children.Add(Text(T("Keep AirFilter open. VLESS, VMess, and WireGuard require administrator permission.",
            "AirFilter را باز نگه دار. VLESS، VMess و WireGuard به دسترسی مدیر نیاز دارند."), Quiet, 12));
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

    private async void MonitorApps(object? sender, EventArgs e)
    {
        if (connected != vpn.IsConnected) RefreshConnection();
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
            await WithProgressAsync(() => StartVpnAsync(profile));
    }

    private async Task ConnectAsync()
    {
        if (vpn.IsConnected) { await StopVpnAsync(); return; }
        if (Selected is not { } profile) return;
        if (!OperatingSystem.IsWindows()) throw new NotSupportedException("The VPN connection is currently available on Windows.");
        if (SingBox.HasOtherVpnRoute())
            throw new InvalidOperationException(T("Another VPN is active. Disconnect it before connecting AirFilter.",
                "یک VPN دیگر فعال است. برای اتصال AirFilter ابتدا آن را قطع کن."));
        if (!WindowsVpn.IsNative(profile) && !SingBox.IsAdministrator())
        {
            Save();
            transition = TurbinePhase.Connecting;
            RefreshConnection();
            try { await SingBox.RelaunchElevatedAsync(); }
            catch (Win32Exception error) when (error.NativeErrorCode == 1223)
            {
                throw new InvalidOperationException(T("Windows administrator approval was canceled.", "تأیید دسترسی مدیر ویندوز لغو شد."), error);
            }
            if (ExitRequested is { } exit) _ = exit();
            else Application.Current?.Quit();
            return;
        }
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

    private async Task StartVpnAsync(Profile profile)
    {
        transition = TurbinePhase.Connecting;
        RefreshConnection();
        await vpn.StartAsync(profile, settings.DirectApps, settings.DirectIps);
        activeProfile = profile;
        settings.Selected = profile.Id;
        Save();
    }

    private async Task StopVpnAsync()
    {
        transition = TurbinePhase.Disconnecting;
        RefreshConnection();
        await vpn.StopAsync();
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

    private async Task ImportAsync(string source)
    {
        var profiles = Profiles.Import(source);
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
        var otherVpn = SingBox.HasOtherVpnRoute();
        foreach (var profile in snapshot)
        {
            feedback.Text = T("Testing ", "در حال آزمایش ") + profile.Name;
            try { results[profile.Id] = new(await vpn.ProbeAsync(profile), null, false); }
            catch (ProbeUnreachableException)
            {
                results[profile.Id] = new(null, T("Neither HTTPS test endpoint responded.", "هیچ‌کدام از مقصدهای تست HTTPS پاسخ ندادند."), !otherVpn);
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
            if (!await editor.DisplayAlertAsync(T("Delete profile?", "کانفیگ حذف شود؟"), profile.Name, T("Delete", "حذف"), T("Cancel", "لغو"))) return;
            Remove(profile);
            await Navigation.PopModalAsync();
        }));
        await Navigation.PushModalAsync(editor);
    }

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
        if (!connected && transition is null) activeProfile = null;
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
        SemanticProperties.SetDescription(turbine, connect.Text);
        activity.IsRunning = busy;
        activity.IsVisible = busy;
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
                if (!rotor.Advance(elapsed, AnimationsEnabled())) animation.Stop();
                turbine.Invalidate();
            };
        }
        if (!animation.IsRunning && (changed || phase == TurbinePhase.Connected || phase == TurbinePhase.Connecting))
        {
            animationTime = Stopwatch.GetTimestamp();
            animation.Start();
        }
    }

    private bool AnimationsEnabled()
    {
#if WINDOWS
        return motion.AnimationsEnabled;
#else
        return true;
#endif
    }

    private void UpdateTraffic()
    {
        if (connected != vpn.IsConnected) RefreshConnection();
        var sample = vpn.GetTraffic();
        rates = sample is { } now && previousTraffic is { } previous ? now.RatesSince(previous) : null;
        previousTraffic = sample;
        UpdateSpeedText();
    }

    private void UpdateSpeedText()
    {
        speed.IsVisible = vpn.IsConnected;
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
