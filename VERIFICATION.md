# Verification

## Device checks on December 4, 2026

- The updated ARM64 debug APK built successfully, passed signature verification and installed over the existing build on a Redmi Note 14 Pro 5G.
- Both configured profiles returned an HTTPS latency result.
- The structured profile editor and raw JSON tab opened on the device. The device test exited without saving changes.
- Opening Instagram started the VPN after the AirFilter accessibility service was re-enabled and AirFilter was opened once. HyperOS had stopped the service during its clear-all operation.

## Local build on November 14, 2026

Passed locally:

- `:app:assembleOtherDebug`: BUILD SUCCESSFUL, 47 actionable tasks, final build 1m 32s.
- Native arm64 libbox built from sing-box 1.13.21 with the SimpleURLTest patch.
- Kotlin/Compose and Java compilation, AIDL, Room/KSP generation, resource processing and DEX packaging passed.
- 28 executable importer checks passed, including port-53 DNS interception, VLESS/TLS, IPv6, VMess/gRPC, WireGuard endpoint/DNS/keepalive and rejection of malformed or unsupported inputs.
- XML parsing, launcher wiring and git diff --check passed.
- ARM64 APK ZIP CRC/integrity passed.
- APK Signature Scheme v2 verified with Android Debug RSA-2048 certificate.
- `zipalign -c -P 16 4` passed. All four ARM64 native libraries have 16 KiB ELF LOAD alignment (0x4000).
- APK metadata: package dev.airfilter.vpn, versionCode 728, versionName 1.13.21, minSdk 26, targetSdk 37, launcher io.nekohasekai.sfa.simple.SimpleActivity, label AirFilter, native ABI arm64-v8a.

Delivered APK:

- Filename: AirFilter-arm64-debug.apk
- Size: 45,710,307 bytes
- SHA-256: 48a98c6fa30769c162652804d0f727429568607cfb7a4c3714f892a83ffbea5e

Build environment:

- WSL Ubuntu, JDK 17/21, Gradle 9.3.1, Android SDK platforms 26/36/37.1, Build Tools 36.0.0, NDK 28.0.13004108.
- Google Maven artifacts were fetched over verified upstream HTTPS using a loopback-only Windows network bridge to avoid Linux DNS failures. Required Kotlin compiler components were fetched from official Maven Central, checksum-verified and resolved from a local repository.
- DNS routing was corrected to match port 53 directly, without depending on packet sniffing to classify Android's virtual DNS address.
- Removed the development-branch Settings.dataStore.initialize call because the pinned stable branch uses a synchronous RoomPreferenceDataStore.

Not verified:

- Android lint and GitHub Actions execution.
- Installation and launch on a real device: final ADB device list is empty.
- Real VLESS/VMess/WireGuard connections, DNS/IPv6 network behavior and per-app routing on-device.
- Native animation, HTTPS latency tests, automatic selection and deletion UI on-device.

Only the ARM64 debug APK is a supported deliverable from this local phone-specific native build. Other ABI APKs produced by the upstream split configuration must not be used with this single-ABI core. The full source build script can build a multi-ABI core separately.
