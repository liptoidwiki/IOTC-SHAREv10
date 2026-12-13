# IOTC Share V10 — Windows Forms source project

C# / .NET 8 / Windows Forms. Open `IOTC_Share.sln` or `IOTC_Share.csproj` in Visual Studio 2022.

## Main features
- Main send page with drag & drop, multi-file selection, folder selection, and multi-select destination devices.
- Devices page with Tailscale CLI discovery, machine names, trusted/untrusted status, block/unblock controls, and per-device receive folders.
- PIN pairing for devices that are not already trusted.
- Incoming requests require accept/deny unless trusted-device auto-accept is enabled.
- A denied sender receives an explicit transfer-denied response. A manually blocked sender receives a blocked-by-this-device response.
- Block list persists SHA-256 hashes of normalized Tailscale IPv4 addresses.
- Transfer history supports CSV, Excel-compatible XLSX, and PDF export.
- ZIP compression before sending; selecting a folder automatically packages its files while preserving relative subfolder paths. App-created `IOTC-transfer-*.zip` archives are safely extracted after successful SHA-256 verification.
- TLS 1.2/1.3 encryption for the application transfer stream. The receiver uses a persistent self-signed certificate; senders trust the first certificate over the private Tailscale network (TOFU) and pin its SHA-256 fingerprint for later connections.
- Transfer integrity verification with SHA-256, partial-file resume after reconnecting, cooperative pause/resume, cancel, progress, speed, and ETA.
- Windows tray notifications for transfer requests, acceptance, rejection, completion, and failures; Tailscale IP copy, diagnostics, notification preference, and selected default restore.
- Already-compressed formats (ZIP/RAR/7Z/GZIP, common image/audio/video formats) are not recompressed when possible.
- Dark/light theme setting and Arabic/English switching for the primary navigation and main UI labels.
- About page: Programmer `liptoid`; Usage `C#`.

## Important security notes
- The block-list SHA-256 value is a hash of the Tailscale IP address. It is not a cryptographic device identity and can stop matching if the address changes. A determined person who knows the IP range can also guess hashes; use this as a local block-list key, not as authentication.
- TLS protects the application stream. First-contact certificate trust is TOFU over Tailscale, then the certificate fingerprint is pinned locally. Verify the other device through your tailnet before first use. Keep the service inside a private Tailscale network and do not expose its listening port to the public internet.
- Tailscale also protects traffic between tailnet devices with WireGuard; application TLS adds a separate encrypted stream and certificate pinning layer.
- ZIP extraction validates paths and enforces an expanded-size ceiling. Review received files before opening them.
- This archive is a source update. It has not been built or tested in this environment because the .NET SDK / Windows Desktop build tools are unavailable here.

## Setup
1. Install Visual Studio 2022 with **.NET desktop development** or install the .NET 8 SDK on Windows.
2. Open `IOTC_Share.sln` or `IOTC_Share.csproj`.
3. Build for Windows (`net8.0-windows`).
4. Install and sign in to Tailscale on both computers.
5. Run IOTC Share on both devices. Configure the same PIN on the receiving device and the sending device when pairing is requested.
6. Allow the configured TCP port in Windows Firewall for the private Tailscale interface/network only.

## Compatibility
V9 retains the IOTC8 wire-protocol identifier from V8. Run this updated build on both computers; older V7 clients are not compatible.
