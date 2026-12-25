using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace AirFilter;

sealed class SingBox
{
    private readonly string executable;
    private Process? tunnel;
    private string? tunnelConfig;
    private WindowsVpn? windowsVpn;
    private string? sharingFirewallRule;
#if WINDOWS
    private WindowsVpnWorker? worker;
#endif

    public SingBox(string executable) => this.executable = executable;
    public bool IsConnected =>
#if WINDOWS
        worker is { IsRunning: true, HasTunnel: true } && TunnelAdapter() is not null ||
#endif
        tunnel is { HasExited: false } || windowsVpn?.Adapter() is not null;
    public bool IsAvailable => File.Exists(executable);

    public static bool IsAdministrator()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public async Task StartAsync(Profile profile, IReadOnlyList<string> bypass, IReadOnlyList<string> directIps, VpnShare? share = null)
    {
        if (IsConnected) return;
        if (tunnel is not null) await StopAsync();
#if WINDOWS
        if (worker is { IsRunning: false } stoppedWorker)
        {
            worker = null;
            await stoppedWorker.CloseAsync();
        }
#endif
        windowsVpn = null;
        if (WindowsVpn.IsNative(profile))
        {
            if (share is not null) throw new InvalidOperationException("VPN sharing requires a VLESS, VMess or WireGuard profile.");
            var entry = WindowsVpn.FromProfile(profile);
            await entry.DialAsync(disconnect: false);
            windowsVpn = entry;
            return;
        }
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (HasOtherVpnRoute())
            throw new InvalidOperationException("Another VPN is routing Windows traffic. Disconnect it before connecting AirFilter.");
        CheckAvailable();
#if WINDOWS
        if (!IsAdministrator())
        {
            worker ??= await WindowsVpnWorker.LaunchAsync();
            await worker.ConnectAsync(profile, bypass, directIps, share);
            return;
        }
#endif
        if (share is not null)
        {
            share.Validate();
            if (!VpnShare.LocalAddresses().Any(entry => entry.Address == share.Address))
                throw new InvalidOperationException("The selected hotspot or USB address is unavailable. Enable the network and retry.");
        }
        var file = WriteConfig(profile, bypass, directIps: directIps, share: share);
        Process? process = null;
        try
        {
            await CheckAsync(file);
            if (share is not null) await OpenSharingFirewallAsync(share);
            process = Start("run", file, hiddenConsole: true);
            var adapterReady = false;
            for (var attempt = 0; attempt < 48; attempt++)
            {
                if (process.HasExited) throw new InvalidOperationException(await GetErrorAsync(process));
                if (TunnelAdapter() is { } adapter)
                {
                    adapterReady = true;
                    if (UsesInternetRoute(adapter, InternetRouteIndexes()))
                    {
                        DnsFlushResolverCache();
                        tunnel = process;
                        tunnelConfig = file;
                        return;
                    }
                }
                await Task.Delay(250);
            }
            throw new InvalidOperationException(adapterReady
                ? "The AirFilter adapter started, but Windows did not route internet traffic through it. Disconnect other VPNs and retry."
                : "Windows did not bring the AirFilter adapter online.");
        }
        catch
        {
            try { if (process is not null) await EndAsync(process, graceful: true); }
            finally
            {
                await CloseSharingFirewallAsync();
                File.Delete(file);
            }
            throw;
        }
    }

    public async Task StopAsync()
    {
#if WINDOWS
        if (worker is { IsRunning: true, HasTunnel: true } elevated) await elevated.DisconnectAsync();
#endif
        if (windowsVpn is { } entry)
        {
            await entry.DialAsync(disconnect: true);
            windowsVpn = null;
        }
        var process = tunnel;
        var file = tunnelConfig;
        tunnel = null;
        tunnelConfig = null;
        try
        {
            if (process is not null)
            {
                await EndAsync(process, graceful: true);
                DnsFlushResolverCache();
            }
        }
        finally
        {
            await CloseSharingFirewallAsync();
            if (file is not null) File.Delete(file);
        }
    }

#if WINDOWS
    public async Task ShutdownAsync()
    {
        var elevated = worker;
        worker = null;
        try { await StopAsync(); }
        finally
        {
            if (elevated is not null) await elevated.CloseAsync();
        }
    }
#endif

    public TunnelTraffic? GetTraffic()
    {
        if (!IsConnected) return null;
        try
        {
            var adapter = windowsVpn?.Adapter() ?? TunnelAdapter();
            if (adapter is null) return null;
            var stats = adapter.GetIPStatistics();
            return new TunnelTraffic(adapter.Id, Stopwatch.GetTimestamp(), stats.BytesReceived, stats.BytesSent);
        }
        catch (NetworkInformationException) { return null; }
    }

    private static NetworkInterface? TunnelAdapter() => NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(adapter =>
        string.Equals(adapter.Name, "AirFilter", StringComparison.OrdinalIgnoreCase) && adapter.OperationalStatus == OperationalStatus.Up);

    public static bool HasOtherVpnRoute()
    {
        if (!OperatingSystem.IsWindows()) return false;
        var routeIndexes = InternetRouteIndexes();
        return NetworkInterface.GetAllNetworkInterfaces().Any(adapter =>
            adapter.OperationalStatus == OperationalStatus.Up &&
            !adapter.Name.Equals("AirFilter", StringComparison.OrdinalIgnoreCase) &&
            IsVpnAdapter(adapter) &&
            UsesInternetRoute(adapter, routeIndexes));
    }

    private static bool IsVpnAdapter(NetworkInterface adapter) =>
        adapter.NetworkInterfaceType == NetworkInterfaceType.Tunnel ||
        new[] { "WireGuard", "Wintun", "Tailscale", "OpenVPN", "TAP-Windows", " Tunnel" }
            .Any(name => adapter.Description.Contains(name, StringComparison.OrdinalIgnoreCase));

    private static bool UsesInternetRoute(NetworkInterface adapter, HashSet<uint> routeIndexes)
    {
        try
        {
            return adapter.GetIPProperties().GetIPv4Properties() is { } ipv4 && routeIndexes.Contains((uint)ipv4.Index);
        }
        catch (NetworkInformationException) { return false; }
    }

    private static HashSet<uint> InternetRouteIndexes()
    {
        var routeIndexes = new HashSet<uint>();
        foreach (var address in new[] { "1.1.1.1", "208.67.222.222" })
        {
            if (GetBestInterface(BitConverter.ToUInt32(IPAddress.Parse(address).GetAddressBytes()), out var index) == 0)
                routeIndexes.Add(index);
        }
        return routeIndexes;
    }


    public async Task ValidateAsync(Profile profile)
    {
        if (WindowsVpn.IsNative(profile))
        {
            var entry = WindowsVpn.FromProfile(profile);
            if (!(await WindowsVpn.ListAsync()).Contains(entry))
                throw new FormatException("This connection has changed or was removed. Import it again from Windows VPN.");
            return;
        }
        CheckAvailable();
        var file = WriteConfig(profile, []);
        try { await CheckAsync(file); }
        finally { File.Delete(file); }
    }

    public async Task<int> ProbeAsync(Profile profile)
    {
        CheckAvailable();
        if (IsConnected) throw new InvalidOperationException("Disconnect before testing servers.");
        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        var file = WriteConfig(profile, [], port);
        Process? process = null;
        try
        {
            await CheckAsync(file);
            reservation.Stop();
            process = Start("run", file);
            await WaitForProxyAsync(process, port);
            using var handler = new HttpClientHandler
            {
                Proxy = new WebProxy(IPAddress.Loopback.ToString(), port), AllowAutoRedirect = false,
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
            using var stop = new CancellationTokenSource();
            var requests = new[]
            {
                "https://www.gstatic.com/generate_204", "https://cp.cloudflare.com/generate_204",
                "https://www.youtube.com/generate_204",
            }.Select(MeasureAsync).ToList();
            while (requests.Count > 0)
            {
                var finished = await Task.WhenAny(requests);
                requests.Remove(finished);
                if (await finished is not int milliseconds) continue;
                stop.Cancel();
                await Task.WhenAll(requests);
                return milliseconds;
            }
            throw new ProbeUnreachableException("The server did not reach any HTTPS test endpoint.");

            async Task<int?> MeasureAsync(string url)
            {
                var elapsed = Stopwatch.StartNew();
                try
                {
                    using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stop.Token);
                    if (response.StatusCode == HttpStatusCode.NoContent)
                        return Math.Max(1, (int)elapsed.ElapsedMilliseconds);
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { }
                return null;
            }
        }
        finally
        {
            if (process is not null) await EndAsync(process);
            File.Delete(file);
        }
    }

    private async Task CheckAsync(string file)
    {
        using var process = Start("check", file);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            process.Kill();
            await process.WaitForExitAsync();
            throw new InvalidOperationException("The configuration check timed out.");
        }
        if (process.ExitCode != 0) throw new FormatException(await GetErrorAsync(process));
    }

    private static async Task WaitForProxyAsync(Process process, int port)
    {
        for (var attempt = 0; attempt < 25; attempt++)
        {
            if (process.HasExited) throw new InvalidOperationException(await GetErrorAsync(process));
            using var socket = new TcpClient();
            try
            {
                await socket.ConnectAsync(IPAddress.Loopback, port);
                return;
            }
            catch (SocketException) { await Task.Delay(120); }
        }
        throw new InvalidOperationException("The local test proxy did not start.");
    }

    private Process Start(string command, string file, bool hiddenConsole = false)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = !hiddenConsole, WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(file)!,
            RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = true,
        };
        start.ArgumentList.Add(command);
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(file);
        var process = new Process { StartInfo = start };
        var error = new StringBuilder();
        process.ErrorDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data is null) return;
            lock (error) if (error.Length < 4096) error.AppendLine(eventArgs.Data);
        };
        process.OutputDataReceived += (_, _) => { };
        ProcessErrors.Add(process, error);
        process.Start();
        process.StandardInput.Close();
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        return process;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Process, StringBuilder> ProcessErrors = new();

    private static async Task<string> GetErrorAsync(Process process)
    {
        await process.WaitForExitAsync();
        process.WaitForExit();
        if (!ProcessErrors.TryGetValue(process, out var error)) return "The VPN engine stopped.";
        lock (error)
        {
            var message = error.ToString().Trim();
            if (message.Length == 0) return "The VPN engine stopped.";
            var firstLine = message.Split('\n', 2)[0].TrimEnd();
            return firstLine[..Math.Min(firstLine.Length, 280)];
        }
    }

    private static async Task EndAsync(Process process, bool graceful = false)
    {
        using (process)
        {
            if (process.HasExited) return;
            if (graceful && OperatingSystem.IsWindows()) await RequestConsoleStopAsync(process);
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync();
        }
    }

    private static async Task RequestConsoleStopAsync(Process process)
    {
        const int standardInput = -10, standardOutput = -11, standardError = -12;
        var input = GetStdHandle(standardInput);
        var output = GetStdHandle(standardOutput);
        var error = GetStdHandle(standardError);
        if (!AttachConsole((uint)process.Id)) return;
        try
        {
            if (!SetConsoleCtrlHandler(IntPtr.Zero, true) || !GenerateConsoleCtrlEvent(0, 0)) return;
            // The console event is asynchronous. Keep ignoring it until the engine exits.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { }
        }
        finally
        {
            FreeConsole();
            SetConsoleCtrlHandler(IntPtr.Zero, false);
            // Console attachment can replace these process-wide handles with handles that die on detach.
            SetStdHandle(standardInput, input);
            SetStdHandle(standardOutput, output);
            SetStdHandle(standardError, error);
        }
    }

    private async Task OpenSharingFirewallAsync(VpnShare share)
    {
        await CloseSharingFirewallAsync();
        // One rule per installed engine prevents stale rules from accumulating after an abnormal exit.
        var name = "AirFilter proxy sharing " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(executable))))[..16];
        await RunFirewallAsync(false, "delete", "rule", "name=" + name, "program=" + Path.GetFullPath(executable));
        await RunFirewallAsync(false, "delete", "rule", "name=" + name + " pairing", "program=" + Environment.ProcessPath!);
        sharingFirewallRule = name;
        await RunFirewallAsync(true, "add", "rule", "name=" + name, "dir=in", "action=allow",
            "program=" + Path.GetFullPath(executable), "protocol=TCP", "localip=" + share.Address,
            "localport=" + share.Port, "remoteip=LocalSubnet", "profile=any");
        await RunFirewallAsync(true, "add", "rule", "name=" + name + " pairing", "dir=in", "action=allow",
            "program=" + Environment.ProcessPath!, "protocol=TCP", "localip=" + share.Address,
            "localport=" + PeerLink.Port, "remoteip=LocalSubnet", "profile=any");
    }

    private async Task CloseSharingFirewallAsync()
    {
        if (sharingFirewallRule is not { } name) return;
        try
        {
            await RunFirewallAsync(false, "delete", "rule", "name=" + name, "program=" + Path.GetFullPath(executable));
            await RunFirewallAsync(false, "delete", "rule", "name=" + name + " pairing", "program=" + Environment.ProcessPath!);
        }
        finally { sharingFirewallRule = null; }
    }

    private static async Task RunFirewallAsync(bool required, params string[] command)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true,
        };
        start.ArgumentList.Add("advfirewall");
        start.ArgumentList.Add("firewall");
        foreach (var argument in command) start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start) ?? throw new IOException("Windows Firewall did not start.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill();
                throw new IOException("Windows Firewall did not respond.");
            }
            if (required && process.ExitCode != 0)
                throw new IOException("Windows Firewall could not open the VPN sharing port.");
        }
        catch (Exception error) when (!required && error is IOException or System.ComponentModel.Win32Exception) { }
    }

    private void CheckAvailable()
    {
        if (!IsAvailable) throw new FileNotFoundException("The bundled sing-box VPN engine is missing.");
    }

    private static string WriteConfig(Profile profile, IReadOnlyList<string> bypass, int? port = null,
        IReadOnlyList<string>? directIps = null, VpnShare? share = null)
    {
        var directory = Path.Combine(FileSystem.Current.AppDataDirectory, "session");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{Guid.NewGuid():N}.json");
        File.WriteAllText(path, Profiles.Config(profile, bypass, port, directIps, tunnelDns: port is null, share: share).ToJsonString());
        return path;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AttachConsole(uint processId);
    [DllImport("kernel32.dll")] private static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GetStdHandle(int standardHandle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetStdHandle(int standardHandle, IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32.dll")] private static extern bool GenerateConsoleCtrlEvent(uint ctrlEvent, uint processGroupId);
    [DllImport("dnsapi.dll")] private static extern bool DnsFlushResolverCache();
    [DllImport("iphlpapi.dll")] private static extern uint GetBestInterface(uint destination, out uint index);
}

sealed class ProbeUnreachableException(string message) : IOException(message);

readonly record struct TunnelTraffic(string Adapter, long Timestamp, long Download, long Upload)
{
    public (double Download, double Upload)? RatesSince(TunnelTraffic previous)
    {
        if (Adapter != previous.Adapter || Timestamp <= previous.Timestamp || Download < previous.Download || Upload < previous.Upload)
            return null;
        var seconds = Stopwatch.GetElapsedTime(previous.Timestamp, Timestamp).TotalSeconds;
        return ((Download - previous.Download) / seconds, (Upload - previous.Upload) / seconds);
    }
}
