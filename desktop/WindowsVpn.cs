using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;

namespace AirFilter;

sealed record WindowsVpn(string Name, string Server, string Protocol, bool AllUsers)
{
    public static bool IsNative(Profile profile) => profile.Protocol is "l2tp" or "pptp";

    public static WindowsVpn FromProfile(Profile profile) =>
        JsonSerializer.Deserialize<WindowsVpn>(profile.ServerJson)
            ?? throw new FormatException("Windows VPN profile information is missing.");

    public static async Task<WindowsVpn[]> ListAsync()
    {
        const string script = """
            $ErrorActionPreference = 'Stop'
            [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
            $entries = @(Get-VpnConnection) + @(Get-VpnConnection -AllUserConnection)
            $result = @($entries | Where-Object { $_.TunnelType -in @('L2tp', 'Pptp') } | ForEach-Object {
                @{ Name = $_.Name; Server = $_.ServerAddress; Protocol = $_.TunnelType.ToString().ToLowerInvariant(); AllUsers = $_.AllUserConnection }
            })
            ConvertTo-Json -Compress -InputObject $result
            """;
        var executable = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var json = await RunAsync(executable, new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded }, Encoding.UTF8);
        return JsonSerializer.Deserialize<WindowsVpn[]>(json) ?? [];
    }

    public NetworkInterface? Adapter() => NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(adapter =>
        adapter.NetworkInterfaceType == NetworkInterfaceType.Ppp && adapter.OperationalStatus == OperationalStatus.Up &&
        string.Equals(adapter.Name, Name, StringComparison.OrdinalIgnoreCase));

    public Task DialAsync(bool disconnect)
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.StartsWith('/') || Name.StartsWith('-'))
            throw new FormatException("This Windows VPN connection name is unsupported.");
        var folder = Environment.GetFolderPath(AllUsers ? Environment.SpecialFolder.CommonApplicationData
            : Environment.SpecialFolder.ApplicationData);
        var phonebook = Path.Combine(folder, "Microsoft", "Network", "Connections", "Pbk", "rasphone.pbk");
        string[] args = disconnect ? [Name, "/DISCONNECT"] : [Name, "/PHONEBOOK:" + phonebook];
        return RunAsync(Path.Combine(Environment.SystemDirectory, "rasdial.exe"), args);
    }

    private static async Task<string> RunAsync(string executable, IReadOnlyList<string> args, Encoding? encoding = null)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = encoding
        };
        foreach (var argument in args) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Windows could not start the VPN command.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            throw new IOException("The Windows VPN command timed out.");
        }
        if (process.ExitCode != 0)
            throw new IOException(string.Join(Environment.NewLine, (await output).Trim(), (await errors).Trim()).Trim());
        return (await output).Trim();
    }
}
