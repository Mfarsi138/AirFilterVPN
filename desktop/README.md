# AirFilter for Windows

AirFilter for Windows is a .NET MAUI client. Download the Windows x64 MSI from [GitHub Releases](https://github.com/Mfarsi138/AirFilterVPN/releases/tag/windows-v0.3.10) to install it offline.

- Import VLESS, VMess, single-peer full-tunnel WireGuard, and compatible sing-box configurations. The Windows camera scanner reads supported configuration QR codes automatically.
- Open **App routing** to choose programs that connect directly. Set up automatic connection, IP exceptions, or the English/Persian interface in **Advanced settings**, where the app also displays its version and GitHub link. IP exceptions apply to VLESS, VMess, and WireGuard on the next connection.
- Create L2TP/PPTP connections in Windows VPN settings, then add them from **+ → Windows VPN (L2TP / PPTP)**. Windows manages the credentials and routing for these connections.

## Build for Windows x64

Use a Windows machine with the .NET 11 SDK and the `maui-windows` workload. Place the verified contents of the Windows x64 [sing-box v1.13.21 release](https://github.com/SagerNet/sing-box/releases/tag/v1.13.21) under `desktop/engine/` and include its GPL notice and license. Run this from `desktop/`.

```powershell
dotnet publish AirFilter.csproj -f net11.0-windows10.0.19041.0 -c Release -p:RuntimeIdentifierOverride=win-x64 -p:WindowsAppSDKSelfContained=true -p:PublishReadyToRun=false --self-contained true
```

The MSI definition is in `installer/AirFilter.wxs`. Build it with WiX 5 and its UI and Util extensions. Pass the publish directory using `-d PublishDir=<path>`.
