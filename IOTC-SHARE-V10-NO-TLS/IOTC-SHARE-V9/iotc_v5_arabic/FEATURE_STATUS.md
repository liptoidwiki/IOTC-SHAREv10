# IOTC Share V9 — implementation notes

## Retained from V8
- PIN / passphrase challenge-response using PBKDF2-HMAC-SHA256 and HMAC-SHA256.
- Trusted-device approval flow and separate incoming/outgoing trusted lists.
- Tailscale IPv4 validation and discovery through `tailscale status --json`.
- SHA-256 file verification, resumable partial transfers, ZIP compression, progress, speed, and ETA.
- CSV, XLSX, and PDF history export.

## Added in this V9 source update
- Dedicated device-management list with multi-selection.
- Persistent block/unblock controls keyed by SHA-256 of the normalized Tailscale IPv4 address.
- Blocked connection attempts are logged; the connecting client receives a blocked response.
- Explicit denied-transfer response shown to the sender.
- Per-device receive-folder selection in the Devices page.
- About page identifying Programmer `liptoid` and Usage `C#`.
- Arabic/English switching for primary navigation and common main-page labels.
- Automatic safe extraction for app-generated `IOTC-transfer-*.zip` files after the received archive passes SHA-256 verification.

## V10 additions in this update
- TLS 1.2/1.3 wraps the application transfer stream. A persistent self-signed receiver certificate is pinned by SHA-256 after the first successful transfer (TOFU over Tailscale).
- Selecting a folder automatically packages its contents and preserves relative subfolder paths; extraction occurs only after SHA-256 verification and includes ZIP path traversal and expanded-size checks.
- Cooperative Pause / Resume controls and Cancel; reconnecting and retrying the same transfer uses the existing partial-file resume mechanism.
- Windows tray notifications for incoming requests, accepted, rejected, completed, blocked, and failed transfer events.
- Skip compression when all selected items are already-compressed formats; ZIP entries of already-compressed formats use no additional compression.
- Notification preference, copy local Tailscale IP, diagnostics, and a limited Restore Defaults action.

## Known limitations / required validation
- The English translation currently covers primary navigation and common main-page labels; some detailed dialogs and status messages remain Arabic.
- IP hashing is not a substitute for stable device identity. If a Tailscale IP changes, the block entry will not match the new address.
- Device-to-device text chat / broadcast messaging is not implemented in this update. The tray notifications are local Windows notifications, not a remote chat system.
- The first TLS connection uses TOFU; verify the peer in your Tailscale network before first pairing. Subsequent connections pin the certificate fingerprint.
- Automatic ZIP extraction is intended for archives created by this app and identified by the `IOTC-transfer-` filename prefix.
- Build and two-device integration tests have not been run in this environment (no .NET SDK / Windows build tools available).

## Manual test plan on Windows
1. Build in Visual Studio 2022 using .NET 8 Windows Forms.
2. Run the app on two devices in the same tailnet and confirm Tailscale discovery.
3. Set the PIN on the receiver; verify correct PIN succeeds and wrong PIN is rejected.
4. Verify untrusted requests require receiver approval; test accept once, accept-and-trust, and deny.
5. Block a device, attempt a connection from it, confirm the sender sees the blocked message and the receiver logs the attempt; unblock and verify it can connect again.
6. Send multiple files to multiple selected devices; test folder selection and drag & drop.
7. Enable compression; verify the receiver extracts the archive only after SHA-256 succeeds.
8. Interrupt a large transfer and verify resume behavior.
9. Export history as CSV, XLSX, and PDF.
10. Switch Arabic/English and dark/light modes; inspect all dialogs for untranslated labels.
11. Verify TLS certificate pinning on both devices.
12. Pause, resume, cancel, and retry a partially received file.
13. Send a nested folder and verify the directory structure after extraction.
