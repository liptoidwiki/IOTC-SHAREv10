# IOTC Share V10 changes

- Added TLS 1.2/1.3 around the app's transfer protocol.
- Added receiver certificate SHA-256 fingerprint pinning after the first successful transfer (TOFU on the private Tailscale network).
- Folder selection and folder drag/drop automatically create an archive; nested relative paths are retained.
- Safe extraction is performed after the received archive passes SHA-256 verification.
- Pause/resume controls are cooperative between transfer chunks; cancel remains available. A retry can continue from the existing partial file.
- Compression is skipped for selections made entirely of known compressed formats; already-compressed archive entries are stored without recompression.
- Added Windows notifications for incoming requests, blocked attempts, accepted/rejected requests, and transfer success/failure.
- Added notification setting, local Tailscale IP copy, diagnostics, and limited restore-defaults action.

## Not implemented in this package

- Remote device-to-device chat or broadcast messages.
- A dedicated Messages page with synchronized conversation history.
- Full dashboard counters/charts for every requested metric.
- These need an additional authenticated message protocol and UI pass.

## Validation

The environment used to prepare this source did not contain the .NET SDK or Visual Studio Build Tools. The project has not been compiled or tested between two Windows devices. Build it in Visual Studio 2022 and test the TLS/pairing workflow on both devices before relying on it.
