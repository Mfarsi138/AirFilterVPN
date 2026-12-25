#if WINDOWS
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace AirFilter;

sealed class WindowsVpnWorker(Process process, NamedPipeServerStream pipe)
{
    private sealed record Request(Profile? Profile, string[]? Apps = null, string[]? Ips = null, VpnShare? Share = null);
    private sealed record Reply(string? Error = null);
    private readonly StreamWriter writer = new(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
    private readonly StreamReader reader = new(pipe, leaveOpen: true);
    private bool closed;

    public bool IsRunning => !closed && !process.HasExited;
    public bool HasTunnel { get; private set; }

    public static async Task<WindowsVpnWorker> LaunchAsync()
    {
        var name = Guid.NewGuid().ToString("N");
        using var identity = WindowsIdentity.GetCurrent();
        var permissions = new PipeSecurity();
        permissions.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        permissions.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        permissions.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, permissions);
        Process? process = null;
        try
        {
            var command = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            command.ArgumentList.Add("--vpn-worker");
            command.ArgumentList.Add(name);
            command.ArgumentList.Add(Environment.ProcessId.ToString());
            process = Process.Start(command) ?? throw new IOException("Windows did not start the VPN worker.");

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await pipe.WaitForConnectionAsync(timeout.Token);
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var peer) || peer != process.Id)
                throw new IOException("Unexpected VPN worker connection.");
            return new WindowsVpnWorker(process, pipe);
        }
        catch (OperationCanceledException)
        {
            pipe.Dispose();
            process?.Dispose();
            throw new IOException("The background VPN engine did not finish starting.");
        }
        catch
        {
            pipe.Dispose();
            process?.Dispose();
            throw;
        }
    }

    public async Task ConnectAsync(Profile profile, IReadOnlyList<string> apps, IReadOnlyList<string> ips, VpnShare? share)
    {
        await SendAsync(new Request(profile, [.. apps], [.. ips], share));
        HasTunnel = true;
    }

    public async Task DisconnectAsync()
    {
        await SendAsync(new Request(null));
        HasTunnel = false;
    }

    private async Task SendAsync(Request request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await writer.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), timeout.Token);
            var line = await reader.ReadLineAsync(timeout.Token);
            if (line is null) throw new IOException("The background VPN engine exited.");
            var reply = JsonSerializer.Deserialize<Reply>(line) ?? throw new IOException("The VPN engine returned an empty reply.");
            if (reply.Error is { } error) throw new InvalidOperationException(error);
        }
        catch (OperationCanceledException)
        {
            await CloseAsync();
            throw new IOException("The background VPN engine did not respond.");
        }
        catch (IOException)
        {
            await CloseAsync();
            throw;
        }
    }

    public async Task CloseAsync()
    {
        if (closed) return;
        closed = true;
        HasTunnel = false;
        pipe.Dispose();
        using (process)
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { }
        }
    }

    internal static async Task<int> RunAsync(string name, int ownerId)
    {
        if (!Guid.TryParseExact(name, "N", out _) || !SingBox.IsAdministrator()) return 1;
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification);
        var engine = new SingBox(Path.Combine(AppContext.BaseDirectory, "engine", "sing-box.exe"));
        try
        {
            await pipe.ConnectAsync(5000);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var peer) || peer != ownerId) return 1;
            using var owner = Process.GetProcessById(ownerId);
            if (!string.Equals(owner.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return 1;
            using var reader = new StreamReader(pipe, leaveOpen: true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            while (await reader.ReadLineAsync() is { } line)
            {
                var request = JsonSerializer.Deserialize<Request>(line);
                if (request is null) return 1;
                var reply = new Reply();
                try
                {
                    if (request.Profile is { } selected)
                    {
                        var profile = Profiles.Import(selected.ServerJson).Single();
                        await engine.StartAsync(profile, request.Apps ?? [], request.Ips ?? [], request.Share);
                    }
                    else await engine.StopAsync();
                }
                catch (Exception error) { reply = new Reply(error.Message.Split('\r', '\n')[0]); }
                await writer.WriteLineAsync(JsonSerializer.Serialize(reply));
            }
            return 0;
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or ArgumentException) { return 1; }
        finally { await engine.StopAsync(); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
}
#endif
