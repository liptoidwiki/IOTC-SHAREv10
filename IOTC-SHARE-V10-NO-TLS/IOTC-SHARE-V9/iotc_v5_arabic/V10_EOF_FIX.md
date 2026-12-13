# IOTC Share V10 - EOF transfer fix

## What was corrected

1. The sender now hashes and transmits from the same open file handle. This prevents a source file being changed between the SHA-256 calculation and the actual transfer.
2. The sender transmits exactly the file length declared in the protocol header instead of reading until local EOF.
3. The receiver now sends an explicit negative acknowledgement when SHA-256 verification or archive extraction fails. The sender reports a transfer rejection/integrity error instead of waiting for a final ACK and surfacing a misleading TLS EOF.
4. Both sides flush the final acknowledgement and perform a graceful TLS shutdown after a successful transfer.
5. The duplicate client certificate-validation callback was removed. The single TLS policy in `TlsIdentity.CreateClientOptions` is used for Tailscale validation and saved SHA-256 certificate pinning.

## Important

This package was source-patched but could not be compiled in the preparation environment because the .NET SDK / Visual Studio Build Tools were unavailable. Build it in Visual Studio 2022 on Windows before deployment.

Install this same build on both sender and receiver. Do not mix the patched build with an older protocol build during testing.

## Test procedure

1. Close IOTC Share on both computers.
2. Back up `%APPDATA%\\IOTC_Share` on both computers.
3. Open the solution and build in Visual Studio 2022.
4. Run the patched build on both computers and confirm both are connected to Tailscale.
5. Send a small ordinary file first (for example, a text file), then a larger file.
6. Confirm the receiver reports successful SHA-256 verification and the sender reports success.
7. If it fails, copy the complete new error from both devices and the matching entries from Requests/History. Do not delete `.partial` files until diagnosis is complete.
