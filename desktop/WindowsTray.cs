#if WINDOWS
using Microsoft.UI.Windowing;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace AirFilter;

sealed class WindowsTray : IDisposable
{
    private readonly MainPage page;
    private readonly Forms.NotifyIcon icon;
    private readonly Forms.ContextMenuStrip menu = new();
    private readonly WindowsConnectionIcons icons;
    private readonly AppWindow window;
    private readonly WindowsTaskbarStatus taskbar;
    private readonly Forms.ToolStripMenuItem rates = new() { Enabled = false };
    private readonly Forms.ToolStripMenuItem open = new();
    private readonly Forms.ToolStripMenuItem disconnect = new();
    private readonly Forms.ToolStripMenuItem profiles = new();
    private readonly Forms.ToolStripMenuItem exit = new();

    private bool? connectedIcon;

    public WindowsTray(MainPage page, AppWindow window, Action show, Func<Task> close)
    {
        this.page = page;
        this.window = window;
        taskbar = new WindowsTaskbarStatus(Microsoft.UI.Win32Interop.GetWindowFromWindowId(window.Id));
        window.Changed += OnWindowChanged;
        icons = new WindowsConnectionIcons(Path.Combine(FileSystem.Current.CacheDirectory, "connection-icons"));
        menu.Items.AddRange([open, rates, new Forms.ToolStripSeparator(), disconnect, profiles,
            new Forms.ToolStripSeparator(), exit]);
        open.Click += (_, _) => page.Dispatcher.Dispatch(show);
        disconnect.Click += (_, _) => page.Dispatcher.Dispatch(async () => await page.DisconnectFromTrayAsync());
        exit.Click += (_, _) => page.Dispatcher.Dispatch(async () => await close());
        menu.Opening += (_, _) => RefreshMenu();
        icon = new Forms.NotifyIcon
        {
            Icon = icons.Disconnected, Text = "AirFilter", ContextMenuStrip = menu, Visible = true,
        };
        icon.MouseDoubleClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) page.Dispatcher.Dispatch(show); };
        page.TrayStateChanged += RefreshRates;
        RefreshRates();
    }

    public void Dispose()
    {
        page.TrayStateChanged -= RefreshRates;
        window.Changed -= OnWindowChanged;
        taskbar.Dispose();
        icon.Visible = false;
        icon.Dispose();
        menu.Dispose();
        icons.Dispose();
    }

    private void RefreshMenu()
    {
        menu.RightToLeft = page.IsPersian ? Forms.RightToLeft.Yes : Forms.RightToLeft.No;
        open.Text = page.T("Open AirFilter", "باز کردن AirFilter");
        disconnect.Text = page.T("Disconnect", "قطع اتصال");
        disconnect.Enabled = page.TrayIsConnected && !page.TrayIsBusy;
        profiles.Text = page.T("Change profile", "تغییر کانفیگ");
        exit.Text = page.T("Exit", "خروج");
        for (var index = profiles.DropDownItems.Count - 1; index >= 0; index--)
        {
            var old = profiles.DropDownItems[index];
            profiles.DropDownItems.RemoveAt(index);
            old.Dispose();
        }
        foreach (var profile in page.TrayProfiles)
        {
            var item = new Forms.ToolStripMenuItem(profile.Name.Replace("&", "&&"))
            {
                Checked = profile.Id == page.TrayProfileId,
            };
            item.Click += (_, _) => page.Dispatcher.Dispatch(async () => await page.ChooseProfileAsync(profile.Id));
            profiles.DropDownItems.Add(item);
        }
        profiles.Enabled = profiles.DropDownItems.Count > 0 && !page.TrayIsBusy;
        RefreshRates();
    }

    private void OnWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidVisibilityChange && sender.IsVisible) taskbar.Set(page.TrayIsConnected);
    }

    private void RefreshRates()
    {
        rates.Text = page.TraySpeed;
        var tooltip = "AirFilter  " + page.TraySpeed;
        if (icon.Text != tooltip) icon.Text = tooltip;
        var connected = page.TrayIsConnected;
        disconnect.Enabled = connected && !page.TrayIsBusy;
        if (connectedIcon != connected)
        {
            icon.Icon = connected ? icons.Connected : icons.Disconnected;
            connectedIcon = connected;
            taskbar.Set(connected);
            try { window.SetIcon(connected ? icons.ConnectedPath : icons.DisconnectedPath); }
            catch (COMException) { }
        }
    }

}
#endif
