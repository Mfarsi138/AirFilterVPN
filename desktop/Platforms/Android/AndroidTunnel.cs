#if ANDROID
using Android.Content;

namespace AirFilter;

sealed class AndroidTunnel
{
    private const string ServiceName = "dev.airfilter.maui.AirFilterVpnService";
    private const string StopAction = "dev.airfilter.maui.STOP";
    private const string ProbeService = "dev.airfilter.maui.AirFilterProbeService";
    private static Context Context => global::Android.App.Application.Context;
    private static string Cache => Context.CacheDir!.AbsolutePath;
    private static string StateFile => Path.Combine(Cache, "vpn-state");

    public bool IsConnected => Status() == "connected" &&
        (Context.GetSystemService(Context.ActivityService) as global::Android.App.ActivityManager)?
        .RunningAppProcesses?.Any(process => process.ProcessName == $"{Context.PackageName}:tunnel") == true;

    public async Task StartAsync(Profile profile, IReadOnlyList<string> bypass, IReadOnlyList<string> directIps, VpnShare? share = null)
    {
        if (Platform.CurrentActivity is not MainActivity activity || !await activity.RequestVpnAsync())
            throw new InvalidOperationException("Android VPN permission was not granted.");
        using var intent = NewIntent();
        var configId = Guid.NewGuid().ToString("N");
        var configFile = Path.Combine(Cache, "connect-" + configId + ".json");
        try
        {
            await File.WriteAllTextAsync(configFile, Profiles.Config(profile, bypass, directIps: directIps, android: true, share: share).ToJsonString());
            intent.PutExtra("config-id", configId);
            File.Delete(StateFile);
            Context.StartForegroundService(intent);
            for (var attempt = 0; attempt < 200; attempt++)
            {
                var state = Status();
                if (state == "connected") return;
                if (state.StartsWith("error:", StringComparison.Ordinal)) throw new InvalidOperationException(state[6..]);
                await Task.Delay(150);
            }
            throw new IOException("The Android VPN took too long to start.");
        }
        catch
        {
            Context.StopService(intent);
            LogNativeFailure("tunnel");
            throw;
        }
        finally { File.Delete(configFile); }
    }

    public async Task StopAsync()
    {
        if (!IsConnected) return;
        using var intent = NewIntent();
        intent.SetAction(StopAction);
        Context.StartService(intent);
        for (var attempt = 0; attempt < 60 && IsConnected; attempt++) await Task.Delay(100);
        if (IsConnected) throw new IOException("The Android VPN took too long to disconnect.");
    }

    public async Task ValidateAsync(Profile profile)
    {
        var id = Guid.NewGuid().ToString("N");
        var resultFile = Path.Combine(Cache, "validation-" + id);
        using var intent = new Intent().SetClassName(Context.PackageName!, ProbeService);
        intent.PutExtra("validation", id);
        intent.PutExtra("config", Profiles.Config(profile, [], android: true).ToJsonString());
        Context.StartService(intent);
        try
        {
            for (var attempt = 0; attempt < 120; attempt++)
            {
                if (File.Exists(resultFile))
                {
                    if (await File.ReadAllTextAsync(resultFile) == "ok") return;
                    throw new FormatException("The VPN engine rejected this configuration.");
                }
                await Task.Delay(170);
            }
            throw new IOException("The VPN engine did not finish validating this configuration.");
        }
        finally { File.Delete(resultFile); }
    }

    public async Task<int> ProbeAsync(Profile profile)
    {
        if (IsConnected) throw new InvalidOperationException("Disconnect before testing servers.");
        var id = Guid.NewGuid().ToString("N");
        var resultFile = Path.Combine(Cache, "latency-" + id);
        using var intent = new Intent().SetClassName(Context.PackageName!, ProbeService);
        intent.PutExtra("latency", id);
        intent.PutExtra("config", Profiles.Config(profile, [], android: true).ToJsonString());
        Context.StartService(intent);
        try
        {
            for (var attempt = 0; attempt < 150; attempt++)
            {
                if (File.Exists(resultFile))
                {
                    var result = await File.ReadAllTextAsync(resultFile);
                    if (int.TryParse(result, out var milliseconds) && milliseconds > 0) return milliseconds;
                    if (result == "probe_unreachable")
                        throw new ProbeUnreachableException("The selected VPN profile did not reach either HTTPS test endpoint.");
                    throw new IOException("The VPN engine could not test the selected profile.");
                }
                await Task.Delay(200);
            }
            Context.StopService(intent);
            LogNativeFailure("latency");
            throw new IOException("The VPN engine did not finish the latency test.");
        }
        finally { File.Delete(resultFile); }
    }

    public TunnelTraffic? GetTraffic() => null;
    internal static void RecordUnexpectedStop() => LogNativeFailure("tunnel");

    public static void UpdateAutomaticConnection(Settings settings)
    {
        var profile = settings.Profiles.Find(item => item.Id == settings.DefaultProfile);
        var enabled = settings.AndroidAutoConnect && profile is not null && settings.TriggerApps.Count != 0;
        var config = enabled
            ? Profiles.Config(profile!, settings.DirectApps, directIps: settings.DirectIps, android: true).ToJsonString()
            : "";
        using var preferences = Context.GetSharedPreferences("auto-connect", FileCreationMode.Private);
        using var editor = preferences?.Edit();
        editor?.PutBoolean("enabled", enabled)?.PutString("config", config)
            ?.PutString("packages", string.Join('\n', settings.TriggerApps))?.Apply();
    }

    private static Intent NewIntent() => new Intent().SetClassName(Context.PackageName!, ServiceName);

    private static string Status()
    {
        try { return File.ReadAllText(StateFile); }
        catch (IOException) { return "idle"; }
    }

    private static void LogNativeFailure(string service)
    {
        try
        {
            var file = Path.Combine(Cache, service + "-runtime.log");
            foreach (var candidate in new[] { file, file + ".old" }.Where(File.Exists))
            {
                var lines = File.ReadLines(candidate).Take(45).ToArray();
                foreach (var line in lines.Where(line =>
                             line.StartsWith("fatal error:", StringComparison.Ordinal) ||
                             line.StartsWith("panic: runtime error:", StringComparison.Ordinal) ||
                             line.StartsWith("SIG", StringComparison.Ordinal) ||
                             line.StartsWith("signal arrived", StringComparison.Ordinal)))
                    global::Android.Util.Log.Warn("AirFilterCore", line);
                foreach (var line in lines.Where(line =>
                             line.StartsWith("runtime.", StringComparison.Ordinal) ||
                             line.StartsWith("github.com/sagernet/", StringComparison.Ordinal)).Take(12))
                    global::Android.Util.Log.Warn("AirFilterCore", line.Split('(')[0]);
            }
        }
        catch (IOException) { }
    }
}
#endif
