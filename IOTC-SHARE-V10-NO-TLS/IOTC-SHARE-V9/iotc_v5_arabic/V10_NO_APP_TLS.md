# V10 - Application TLS disabled (diagnostic build)

This build removes application-level TLS from the file-transfer TCP stream. Tailscale still encrypts traffic between enrolled devices using its WireGuard tunnel. Pairing/PIN authentication, Tailscale IP checks, transfer approval, and SHA-256 file verification remain in place.

IMPORTANT: Both sender and receiver must run this exact build. Do not mix this build with a TLS-enabled build; their wire protocols are incompatible.

This is a diagnostic change, not proof that TLS caused the EOF. EOF can also result from the peer closing the socket, protocol-version mismatch, cancellation, or a failure before the final acknowledgement.
