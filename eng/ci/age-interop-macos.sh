#!/usr/bin/env bash
# Exchanges vault files with the age command line tool on macOS. Runs in CI from the repo root. TDKD_BIN_DIR names the folder
# with the published programs.
set -euo pipefail

# The file is compared with a fixed checksum, so a changed release is noticed and not run.
version="1.3.2"
case "$(uname -m)" in
  x86_64) architecture="amd64" checksum="1d1e4bc66e1427edad7739ae7616157de0e79db8b6d2a1497d7d9925fb06a539" ;;
  arm64) architecture="arm64" checksum="e2020b073c44f692685a24d6abc378817eb81ffaaf49fd0531ef8565f767f2f5" ;;
  *) echo "age-interop-macos.sh: unsupported architecture" >&2; exit 64 ;;
esac

folder="$(mktemp -d)"
trap 'rm -rf "$folder"' EXIT
curl --fail --silent --show-error --location --output "$folder/age.tar.gz" \
  "https://github.com/FiloSottile/age/releases/download/v$version/age-v$version-darwin-$architecture.tar.gz"
echo "$checksum  $folder/age.tar.gz" | shasum -a 256 --check
tar -xzf "$folder/age.tar.gz" -C "$folder"
export PATH="$folder/age:$PATH"
age --version

# The vault code on its own, and then a vault that the published broker wrote.
export TDKD_REQUIRE_AGE=1
for project in Tdkd.Vault.Tests Tdkd.E2E.Tests; do
  dotnet test "tests/$project" --filter Category=AgeInterop --logger 'console;verbosity=normal' \
    --blame-hang-timeout 5m --blame-hang-dump-type none -- RunConfiguration.TreatNoTestsAsError=true
done
