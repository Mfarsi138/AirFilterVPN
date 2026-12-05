# AirFilter

For Windows, see [AirFilter for Windows](desktop/README.md).

An ad-free, single-screen Android VPN client based on SFA and sing-box, with English and Persian interfaces and a turbine connect button.

- Import VLESS, VMess, single-peer full-tunnel WireGuard and compatible sing-box JSON from the clipboard or a file. Open supported files directly in AirFilter from Android.
- Per-app VPN/direct switches on the main screen.
- HTTPS latency tests through each profile, automatic best-server selection and optional deletion of failed profiles.
- Edit profile names, connection settings and raw JSON.
- Start the VPN with a default profile when a selected app opens, using Android Accessibility.
- Matching turbine launcher icon, notification icon and state-driven native animation.

[راهنمای فارسی و ساخت APK](README.fa.md) · [Verification status](VERIFICATION.md) · [Design preview with sample data](design/preview.html)

The ARM64 debug APK was installed on a Redmi Note 14 Pro 5G. HTTPS latency tests and VPN auto-connect when opening Instagram were verified on that phone.

Build workflow: `.github/workflows/build-airfilter.yml`. The patched core must be built with `scripts/build-android.sh`; an unmodified prebuilt libbox is insufficient.

Original projects: [SFA](https://github.com/SagerNet/sing-box-for-android) and [sing-box](https://github.com/SagerNet/sing-box). This fork is independently named and is not an official release. GPL-3.0-or-later; see `LICENSE` and `COPYING`.
