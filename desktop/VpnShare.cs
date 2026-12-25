using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace AirFilter;

sealed record VpnShare(string Address, int Port, string Password)
{
    public const string Username = "airfilter";
    public const int DefaultPort = 10808;

    public static VpnShare Create(string address, int port)
    {
        var share = new VpnShare(address.Trim(), port, Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant());
        share.Validate();
        return share;
    }

    public void Validate()
    {
        if (!IPAddress.TryParse(Address, out var address) || !IsPrivateAddress(address) || Address != address.ToString())
            throw new FormatException("Choose a local IPv4 hotspot or USB network address.");
        if (Port is < 1024 or > 65535 or PeerLink.Port)
            throw new FormatException("Choose a proxy port from 1024 to 65535, except 37007 (reserved for pairing).");
        if (Password is null || Password.Length != 16 || !Password.All(Uri.IsHexDigit))
            throw new FormatException("Invalid sharing password. Turn VPN sharing off and enable it again.");
    }

    public static bool IsPrivateAddress(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || address.ToString() == "172.29.244.1") return false;
        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 || bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31 ||
            bytes[0] == 192 && bytes[1] == 168 || bytes[0] == 169 && bytes[1] == 254;
    }

    public static (string Name, string Address)[] LocalAddresses()
    {
        var addresses = new List<(string Name, string Address)>();
        NetworkInterface[] adapters;
        try { adapters = NetworkInterface.GetAllNetworkInterfaces(); }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException) { return []; }
        foreach (var adapter in adapters)
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType is NetworkInterfaceType.Tunnel or NetworkInterfaceType.Loopback ||
                adapter.Name.Equals("AirFilter", StringComparison.OrdinalIgnoreCase) ||
                adapter.Name.StartsWith("tun", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                foreach (var entry in adapter.GetIPProperties().UnicastAddresses)
                    if (IsPrivateAddress(entry.Address)) addresses.Add((adapter.Name, entry.Address.ToString()));
            }
            catch (NetworkInformationException) { }
        }
        return addresses.Distinct().OrderBy(entry => entry.Name).ToArray();
    }
}