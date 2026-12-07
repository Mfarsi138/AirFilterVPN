using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;
using System.Runtime.InteropServices;

namespace AirFilter.WinUI;

internal static class Program
{
    private static readonly object activationLock = new();
    private static Action? showWindow;
    private static bool activationPending;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--vpn-worker", var name, var owner] && int.TryParse(owner, out var ownerId))
            return WindowsVpnWorker.RunAsync(name, ownerId).GetAwaiter().GetResult();

        WinRT.ComWrappersSupport.InitializeComWrappers();
        var current = AppInstance.GetCurrent();
        current.Activated += (_, _) => RequestWindow();
        var instance = AppInstance.FindOrRegisterForKey("AirFilter.MainWindow");
        if (!instance.IsCurrent)
        {
            AllowSetForegroundWindow(instance.ProcessId);
            var activation = current.GetActivatedEventArgs();
            try
            {
                Task.Run(async () => await instance.RedirectActivationToAsync(activation))
                    .WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            }
            catch (Exception error) when (error is TimeoutException or System.Runtime.InteropServices.COMException)
            {
                return 1;
            }
            return 0;
        }

        Microsoft.UI.Xaml.Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App();
        });
        return 0;
    }

    internal static void RegisterWindow(Action show)
    {
        lock (activationLock)
        {
            showWindow = show;
            if (activationPending) show();
            activationPending = false;
        }
    }

    private static void RequestWindow()
    {
        lock (activationLock)
        {
            if (showWindow is { } show) show();
            else activationPending = true;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
