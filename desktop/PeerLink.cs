using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

namespace AirFilter;

sealed record PairedAirFilter(string Address, string Fingerprint, string Token);

sealed record DiscoveredAirFilter(string Address, string Fingerprint)
{
    public string Code => Fingerprint[..12];
}

sealed record PeerConnection(VpnShare Share, PairedAirFilter Trust);

sealed class PeerLink : IDisposable
{
    public const int Port = 37007;
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stopped = new();
    private readonly X509Certificate2 certificate;
    private readonly VpnShare share;
    private readonly string token;
    private readonly Func<string, Task<bool>> approve;

    public string Code { get; }

    public PeerLink(VpnShare share, string token, X509Certificate2 certificate, Func<string, Task<bool>> approve)
    {
        this.share = share;
        this.token = token;
        this.certificate = certificate;
        Code = Fingerprint(certificate)[..12];
        this.approve = approve;
        listener = new TcpListener(IPAddress.Parse(share.Address), Port);
        try { listener.Start(8); }
        catch { certificate.Dispose(); stopped.Dispose(); throw; }
        _ = RunAsync();
    }

    public static X509Certificate2 Identity(string file)
    {
        if (!File.Exists(file))
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=AirFilter Local Sharing", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporary = file + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, created.Export(X509ContentType.Pkcs12, ""));
                File.Move(temporary, file, overwrite: false);
            }
            finally { File.Delete(temporary); }
        }
        return X509CertificateLoader.LoadPkcs12FromFile(file, "", OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.DefaultKeySet);
    }

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private static string Fingerprint(X509Certificate certificate) => certificate.GetCertHashString(HashAlgorithmName.SHA256);

    private async Task RunAsync()
    {
        try
        {
            while (!stopped.IsCancellationRequested)
            {
                using var client = await listener.AcceptTcpClientAsync(stopped.Token);
                try { await ServeAsync(client); }
                catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException) { }
            }
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException) { }
        finally { certificate.Dispose(); stopped.Dispose(); }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopped.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var stream = new SslStream(client.GetStream());
        await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = certificate,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
        }, timeout.Token);
        var request = await ReadAsync(stream, timeout.Token);
        var action = request["action"]?.GetValue<string>();
        if (action == "discover")
        {
            await WriteAsync(stream, new JsonObject { ["status"] = "available" }, timeout.Token);
            return;
        }

        // A new receiver must be approved on the sharing device; old receivers prove possession of their token.
        var authorized = action == "connect" && EqualToken(request["token"]?.GetValue<string>(), token);
        if (action == "pair")
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "local device";
            authorized = await approve(remote).WaitAsync(timeout.Token);
        }
        if (!authorized)
        {
            await WriteAsync(stream, new JsonObject { ["status"] = "denied" }, timeout.Token);
            return;
        }

        await WriteAsync(stream, new JsonObject
        {
            ["status"] = "ok", ["port"] = share.Port, ["password"] = share.Password, ["token"] = token,
        }, timeout.Token);
    }

    private static bool EqualToken(string? candidate, string expected) =>
        candidate is { Length: 64 } && expected.Length == 64 &&
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(candidate), Encoding.ASCII.GetBytes(expected));

    public static async Task<DiscoveredAirFilter[]> DiscoverAsync(IEnumerable<string> candidates, string? trustedFingerprint = null)
    {
        var addresses = candidates.Distinct().Where(address => IPAddress.TryParse(address, out var ip) && VpnShare.IsPrivateAddress(ip)).Take(20);
        var found = await Task.WhenAll(addresses.Select(async address =>
        {
            try
            {
                var response = await ExchangeAsync(address, trustedFingerprint, new JsonObject { ["action"] = "discover" }, TimeSpan.FromSeconds(2));
                return response.Message["status"]?.GetValue<string>() == "available" ? new DiscoveredAirFilter(address, response.Fingerprint) : null;
            }
            catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException) { return null; }
        }));
        return found.OfType<DiscoveredAirFilter>().ToArray();
    }

    public static async Task<PeerConnection> ConnectAsync(DiscoveredAirFilter host, PairedAirFilter? trust)
    {
        var response = await ExchangeAsync(host.Address, host.Fingerprint, new JsonObject
        {
            ["action"] = trust is null ? "pair" : "connect",
            ["token"] = trust?.Token,
        }, trust is null ? TimeSpan.FromSeconds(65) : TimeSpan.FromSeconds(5));
        if (response.Message["status"]?.GetValue<string>() != "ok")
            throw new InvalidOperationException("The sharing device declined the connection. Forget the pairing and try again.");
        var share = new VpnShare(host.Address, response.Message["port"]!.GetValue<int>(), response.Message["password"]!.GetValue<string>());
        share.Validate();
        var token = response.Message["token"]!.GetValue<string>();
        if (token.Length != 64 || !token.All(Uri.IsHexDigit)) throw new FormatException("Invalid pairing response.");
        return new PeerConnection(share, new PairedAirFilter(host.Address, host.Fingerprint, token));
    }

    private static async Task<(JsonObject Message, string Fingerprint)> ExchangeAsync(string address, string? expected,
        JsonObject request, TimeSpan duration)
    {
        using var timeout = new CancellationTokenSource(duration);
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Parse(address), Port, timeout.Token);
        string? actual = null;
        using var stream = new SslStream(client.GetStream(), false, (_, cert, _, _) =>
        {
            if (cert is null) return false;
            actual = Fingerprint(cert);
            return expected is null || string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        });
        await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "AirFilter Local Sharing",
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
        }, timeout.Token);
        await WriteAsync(stream, request, timeout.Token);
        return (await ReadAsync(stream, timeout.Token), actual ?? throw new AuthenticationException("Missing device certificate."));
    }

    private static async Task WriteAsync(Stream stream, JsonObject message, CancellationToken cancellation)
    {
        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, bytes.Length);
        await stream.WriteAsync(header, cancellation);
        await stream.WriteAsync(bytes, cancellation);
        await stream.FlushAsync(cancellation);
    }

    private static async Task<JsonObject> ReadAsync(Stream stream, CancellationToken cancellation)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, cancellation);
        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length is < 2 or > 4096) throw new IOException("Invalid pairing message.");
        var bytes = new byte[length];
        await stream.ReadExactlyAsync(bytes, cancellation);
        return JsonNode.Parse(bytes)?.AsObject() ?? throw new IOException("Invalid pairing message.");
    }

    public static string[] GatewayCandidates(string? previous)
    {
        var candidates = new List<string>();
        if (previous is not null) candidates.Add(previous);
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Tunnel ||
                    adapter.Name.Equals("AirFilter", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    foreach (var gateway in adapter.GetIPProperties().GatewayAddresses)
                        if (VpnShare.IsPrivateAddress(gateway.Address)) candidates.Add(gateway.Address.ToString());
                }
                catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException) { }
            }
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException) { }
#if ANDROID
        var context = global::Android.App.Application.Context;
        if (context.GetSystemService(global::Android.Content.Context.ConnectivityService) is global::Android.Net.ConnectivityManager manager)
        {
            foreach (var network in manager.GetAllNetworks())
            {
                var properties = manager.GetLinkProperties(network);
                var routes = properties?.Routes;
                if (routes is null) continue;
                foreach (var route in routes)
                    if (IPAddress.TryParse(route.Gateway?.HostAddress, out var gateway) && VpnShare.IsPrivateAddress(gateway))
                        candidates.Add(gateway.ToString());
            }
        }
#endif
        // Some hotspot interfaces omit a default gateway from the OS API.
        foreach (var entry in VpnShare.LocalAddresses())
        {
            var bytes = IPAddress.Parse(entry.Address).GetAddressBytes();
            bytes[3] = 1;
            var guess = new IPAddress(bytes).ToString();
            if (guess != entry.Address) candidates.Add(guess);
        }
        return candidates.Distinct().ToArray();
    }

    public void Dispose()
    {
        try { stopped.Cancel(); } catch (ObjectDisposedException) { }
        listener.Stop();
    }
}