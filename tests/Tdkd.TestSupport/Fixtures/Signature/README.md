# Release signature fixture

Every verifier of a release signature (the broker, `install.sh` and `install.ps1`) is tested against these files.

| File | Content |
|---|---|
| `SHA256SUMS` | A sample checksum list in `sha256sum` format |
| `SHA256SUMS.sig` | Valid signature; both DER integers have a leading zero byte |
| `SHA256SUMS.short-integer.sig` | Valid signature; one DER integer is shorter than 32 bytes |
| `SHA256SUMS.other-key.sig` | Signature made with a different key; must be rejected |
| `public-key.pem` | The public key for the two valid signatures |

The private keys were deleted right after signing. To replace the fixture, generate two new P-256 keys with
`openssl ecparam -name prime256v1 -genkey -noout`, sign with `openssl dgst -sha256 -sign`, repeat until both shapes above
appear, and delete the private keys. Never commit a private key, not even a test one.
