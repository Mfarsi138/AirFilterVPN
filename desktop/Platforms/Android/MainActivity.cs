using Android.App;
using Android.Content.PM;
using Android.Content;
using Android.OS;

namespace AirFilter;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault],
    DataMimeTypes = ["text/plain", "application/json", "application/x-wireguard-profile"])]
public class MainActivity : MauiAppCompatActivity
{
    private const int VpnRequest = 148;
    private TaskCompletionSource<bool>? vpnPermission;
    internal static event Action<string>? ConfigurationOpened;
    private static string? queuedConfiguration;

    internal static string? TakeConfiguration() => Interlocked.Exchange(ref queuedConfiguration, null);

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        if (savedInstanceState is null) AcceptFile(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        AcceptFile(intent);
    }

    private async void AcceptFile(Intent? message)
    {
        if (message?.Action != Android.Content.Intent.ActionView || message.Data is not { } address) return;
        try
        {
            using var stream = ContentResolver?.OpenInputStream(address);
            if (stream is null) return;
            using var reader = new StreamReader(stream);
            var buffer = new char[500_001];
            var count = await reader.ReadBlockAsync(buffer, 0, buffer.Length);
            var text = new string(buffer, 0, count);
            if (ConfigurationOpened is { } opened) opened(text);
            else Interlocked.Exchange(ref queuedConfiguration, text);
        }
        catch (Exception error) when (error is IOException or Java.Lang.SecurityException)
        {
            global::Android.Widget.Toast.MakeText(this, "AirFilter could not open this file.",
                global::Android.Widget.ToastLength.Long)?.Show();
        }
    }

    internal async Task<bool> RequestVpnAsync()
    {
        var permission = global::Android.Net.VpnService.Prepare(this);
        if (permission is null) return true;
        var request = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        vpnPermission = request;
        try
        {
            StartActivityForResult(permission, VpnRequest);
            return await request.Task;
        }
        finally { vpnPermission = null; }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, global::Android.Content.Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == VpnRequest) vpnPermission?.TrySetResult(resultCode == Result.Ok);
    }
}
