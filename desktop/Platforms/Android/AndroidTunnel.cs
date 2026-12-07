#if ANDROID
using Android.Content;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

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

    public async Task StartAsync(Profile profile, IReadOnlyList<string> bypass, IReadOnlyList<string> directIps)
    {
        if (Platform.CurrentActivity is not MainActivity activity || !await activity.RequestVpnAsync())
            throw new InvalidOperationException("Android VPN permission was not granted.");
        using var intent = NewIntent();
        intent.PutExtra("config", Profiles.Config(profile, bypass, directIps: directIps, android: true).ToJsonString());
        File.Delete(StateFile);
        Context.StartForegroundService(intent);
        try
        {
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
        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        const string username = "airfilter";
        var password = RandomNumberGenerator.GetHexString(24);
        var config = Profiles.Config(profile, [], proxyPort: port, android: true);
        config["route"]!["auto_detect_interface"] = false;
        config["inbounds"]![0]!["users"] = new JsonArray(new JsonObject { ["username"] = username, ["password"] = password });
        using var intent = new Intent().SetClassName(Context.PackageName!, ProbeService);
        intent.PutExtra("config", config.ToJsonString());
        reservation.Stop();
        try
        {
            Context.StartService(intent);
            await WaitForProbePortAsync(port);

            var proxy = new WebProxy($"socks5://127.0.0.1:{port}") { Credentials = new NetworkCredential(username, password) };
            using var handler = new SocketsHttpHandler { Proxy = proxy, AllowAutoRedirect = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
            foreach (var address in new[] { "https://www.gstatic.com/generate_204", "https://cp.cloudflare.com/generate_204" })
            {
                var elapsed = Stopwatch.StartNew();
                try
                {
                    using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead);
                    if (response.StatusCode == HttpStatusCode.NoContent) return Math.Max(1, (int)elapsed.ElapsedMilliseconds);
                }
                catch (HttpRequestException error)
                {
                    global::Android.Util.Log.Warn("AirFilterCore", $"HTTPS probe: {error.HttpRequestError}, HTTP {(int?)error.StatusCode}.");
                }
                catch (TaskCanceledException) { }
            }
            if (!WorkerRunning("latency")) throw new IOException("The VPN engine stopped before the latency test completed.");
            throw new ProbeUnreachableException("The selected VPN profile did not reach either HTTPS test endpoint.");
        }
        finally
        {
            Context.StopService(intent);
            LogNativeFailure("latency");
        }
    }

    private static async Task WaitForProbePortAsync(int port)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            while (true)
            {
                using var socket = new TcpClient();
                try
                {
                    await socket.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
                    return;
                }
                catch (SocketException) { await Task.Delay(180, timeout.Token); }
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new IOException("The VPN engine did not start the latency test.");
        }
    }

    public TunnelTraffic? GetTraffic() => null;
    internal static void RecordUnexpectedStop() => LogNativeFailure("tunnel");

    private static bool WorkerRunning(string worker) =>
        (Context.GetSystemService(Context.ActivityService) as global::Android.App.ActivityManager)?
        .RunningAppProcesses?.Any(process => process.ProcessName == $"{Context.PackageName}:{worker}") == true;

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
