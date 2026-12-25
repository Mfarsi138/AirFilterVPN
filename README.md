# AirFilter

AirFilter is an ad-free VPN client for Windows x64 and Android ARM64. It uses .NET MAUI and [sing-box](https://github.com/SagerNet/sing-box). Bring your own VPN profile, import it, and tap the turbine to connect.

[Download AirFilter 1.0.8 for Windows and Android](https://github.com/Mfarsi138/AirFilterVPN/releases/tag/maui-v1.0.8) · [Website](https://mfarsi138.github.io/AirFilterVPN/) · [Build instructions](desktop/README.md)

## Share a VPN over a hotspot or USB

Install AirFilter 1.0.8 on both devices. Turn on Wi-Fi hotspot or USB tethering in the host's system settings and join that network from the receiver.

1. On the host, disconnect the VPN, go to **Advanced settings → VPN sharing**, choose **Enable automatic sharing**, then connect the VPN. Keep AirFilter open.
2. On the receiver, disconnect any active VPN and choose **Connect to nearby AirFilter** in the same section.
3. Compare the pairing codes and approve the request on the host. The receiver can reconnect automatically when the paired host is available. You can turn this off or forget the pairing.

For other clients, open **Manual proxy details** and configure an authenticated HTTP or SOCKS5 proxy on the receiving device. Only apps using that proxy share the connection in manual mode.

## Routing and profiles

- **Whitelist** sends selected domains, IP addresses, IPv4/IPv6 ranges and country prefixes outside the VPN after reconnection. A URL selects its hostname and subdomains. Country rules use an offline snapshot of [IP allocations](https://github.com/ipverse/country-ip-blocks).
- Import VLESS, VMess, single-peer full-tunnel WireGuard, and compatible sing-box profiles from a link, file, clipboard or QR code. On Windows, AirFilter can also use L2TP and PPTP connections configured in Windows VPN settings.
- Test latency, share profiles, configure per-app routing and automatic connection, and choose English or Persian.

GPL-3.0-or-later. See [LICENSE](LICENSE) and [COPYING](COPYING).
