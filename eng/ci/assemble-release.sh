#!/usr/bin/env bash
# Collects the files of a release and writes their checksums.
#
#   eng/ci/assemble-release.sh <folder with binaries-<platform>/> <license file> <trusted public key> <output folder>
#
# The trusted public key is the one whose signatures the update command of these binaries must accept.
set -euo pipefail

[ "$#" -eq 4 ] || { echo "usage: eng/ci/assemble-release.sh <binaries> <licenses> <public key> <output>" >&2; exit 64; }
binaries="$1"
licenses="$2"
public_key="$3"
output="$4"

key_lines="$(grep -v -e '-----' "$public_key")"

rm -rf "$output"
mkdir -p "$output"

for platform in linux-x64 linux-arm64 osx-x64 osx-arm64 win-x64; do
  exe=""
  if [ "$platform" = "win-x64" ]; then
    exe=".exe"
  fi
  for program in tdkd tdkd-broker; do
    install -m 755 "$binaries/binaries-$platform/$program$exe" "$output/$program-$platform$exe"
  done

  # A release with a dry-run key inside could never be updated, and a dry run with the release key would prove nothing.
  while read -r line; do
    grep -qaF -- "$line" "$output/tdkd-broker-$platform$exe" ||
      { echo "assemble-release.sh: tdkd-broker-$platform$exe does not contain the key $public_key" >&2; exit 1; }
  done <<<"$key_lines"
done

install -m 644 install/install.sh install/install.ps1 "$output/"
install -m 644 "$licenses" "$output/THIRD-PARTY-LICENSES.txt"

(cd "$output" && LC_ALL=C sha256sum -- * >SHA256SUMS.tmp && mv SHA256SUMS.tmp SHA256SUMS && cat SHA256SUMS)
