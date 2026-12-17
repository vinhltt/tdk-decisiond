#!/usr/bin/env bash
# Signs a file the way releases are signed and checks the result: ECDSA P-256 over SHA-256, as DER, in <file>.sig.
#
#   eng/ci/sign-checksums.sh <private key> <public key> <file>
set -euo pipefail

[ "$#" -eq 3 ] || { echo "usage: eng/ci/sign-checksums.sh <private key> <public key> <file>" >&2; exit 64; }

openssl dgst -sha256 -sign "$1" -out "$3.sig" "$3"
openssl dgst -sha256 -verify "$2" -signature "$3.sig" "$3"
