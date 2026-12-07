namespace AirFilter;

public partial class App : Application
{
    public App() => InitializeComponent();

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var page = new MainPage();
        var window = new Window(page) { Title = "AirFilter" };
#if WINDOWS
        window.Width = 468;
        window.Height = 720;
        window.MinimumWidth = 370;
        window.MinimumHeight = 510;
        WindowsTray? tray = null;
        var exiting = false;
        var readyToClose = false;
        window.HandlerChanged += (_, _) =>
        {
            if (tray is not null || window.Handler?.PlatformView is not Microsoft.UI.Xaml.Window native) return;
            void Show()
            {
                native.AppWindow.Show();
                if (native.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter
                    { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized } presenter)
                    presenter.Restore();
                native.Activate();
                page.SetWindowVisible(true);
            }
            async Task ExitAsync()
            {
                if (exiting) return;
                exiting = true;
                try { await page.StopBeforeCloseAsync(); }
                finally
                {
                    tray?.Dispose();
                    readyToClose = true;
                    native.Close();
                }
            }
            tray = new WindowsTray(page, native.AppWindow, Show, ExitAsync);
            WinUI.Program.RegisterWindow(() => native.DispatcherQueue.TryEnqueue(Show));
            native.AppWindow.Closing += (_, e) =>
            {
                if (readyToClose) return;
                e.Cancel = true;
                native.AppWindow.Hide();
                page.SetWindowVisible(false);
            };
        };
#endif
        return window;
    }
}
