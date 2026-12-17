#!/usr/bin/env bash
# Checks the assembled files of a release on the platform of this machine: every checksum, and the version that both
# programs print. SHA256SUMS names no version, so only running the programs shows which version it describes.
#
#   eng/ci/verify-release.sh <folder> <platform> <version>
set -euo pipefail

[ "$#" -eq 3 ] || { echo "usage: eng/ci/verify-release.sh <folder> <platform> <version>" >&2; exit 64; }
cd "$1"
platform="$2"
expected="$3"

exe=""
if [ "$platform" = "win-x64" ]; then
  exe=".exe"
fi

if command -v sha256sum >/dev/null; then
  sha256sum -c SHA256SUMS
else
  shasum -a 256 -c SHA256SUMS
fi

for program in tdkd tdkd-broker; do
  file="$program-$platform$exe"
  chmod +x "$file"
  actual="$("./$file" --version | tr -d '\r')"
  if [ "$actual" != "$expected" ]; then
    echo "verify-release.sh: $file prints version '$actual' instead of '$expected'" >&2
    exit 1
  fi
  echo "$file: $actual"
done
