#!/usr/bin/env bash
# Writes the licenses of the software that is linked into the release binaries to a file. Run it from the repo root after
# eng/ci/publish.sh linux-x64, which fills the package cache and the dev image it reads.
#
#   eng/ci/third-party-licenses.sh artifacts/THIRD-PARTY-LICENSES.txt
#
# One file serves all platforms: only the Linux binaries contain OpenSSL and musl, and the .NET texts are the same
# everywhere. A linked NuGet package without a license text is an error, so a new dependency cannot be forgotten here. The
# same holds for the word list of the EFF, which is no package.
set -euo pipefail

output="${1:?usage: eng/ci/third-party-licenses.sh <output file>}"
packages="${TDKD_DEV_NUGET_CACHE:-${XDG_CACHE_HOME:-$HOME/.cache}/tdkd-dev/nuget}"

fail() {
  echo "third-party-licenses.sh: $*" >&2
  exit 1
}

# Prints the installed version of an Alpine package, such as 3.5.10-r0.
alpine_version() {
  local line
  line="$(bash eng/dev.sh apk list --installed "$1" 2>/dev/null)"
  line="${line%% *}"
  [ "$line" != "${line#"$1"-}" ] || fail "the dev image has no package $1"
  echo "${line#"$1"-}"
}

section() {
  printf '\n%s\n%s\n%s\n\n' "${bar}" "$1" "${bar}"
  # The .NET packages mix line endings.
  shift
  cat -- "$@" | tr -d '\r'
}
bar="$(printf '=%.0s' {1..80})"

locked="$(jq -r '.dependencies[] | to_entries[] | select(.value.type != "Project") | "\(.key) \(.value.resolved)"' \
  src/*/packages.lock.json | sort -u)"
runtime="$(sed -n 's/^Microsoft\.DotNet\.ILCompiler //p' <<<"$locked")"
[[ "$runtime" =~ ^[0-9.]+$ ]] || fail "the lock files do not agree on one compiler version"
# The compiler and the linker run at build time; what they link is the runtime pack below.
linked="$(grep -viE '(^|\.)Microsoft\.(DotNet\.ILCompiler|NET\.ILLink\.Tasks) ' <<<"$locked")"

# The license of the word list asks for the attribution, and the attribution says that the list is unchanged.
wordlist="src/Tdkd.Vault/Passphrases/eff-large-wordlist.txt"
wordlist_notice="eng/licenses/eff-large-wordlist.txt"
[ -s "$wordlist_notice" ] || fail "the attribution for the word list is missing: $wordlist_notice"
wordlist_sum="$(sha256sum "$wordlist" | cut -d ' ' -f 1)"
grep -qF "SHA-256:  $wordlist_sum" "$wordlist_notice" || fail "$wordlist is not the list that $wordlist_notice describes"

openssl="$(alpine_version openssl-libs-static)"
musl="$(alpine_version musl-dev)"
libgcc="$(alpine_version libgcc-static)"
runtime_pack="$packages/microsoft.netcore.app.runtime.nativeaot.linux-musl-x64/$runtime"
aspnet_pack="$packages/microsoft.aspnetcore.app.runtime.linux-musl-x64/$runtime"

{
  echo "Third-party software in the tdkd and tdkd-broker release binaries"
  echo
  echo "All platforms:"
  echo "  .NET runtime $runtime (MIT)"
  echo "  ASP.NET Core $runtime (MIT), only in tdkd-broker"
  while read -r id version; do
    echo "  $id $version"
  done <<<"$linked"
  echo "  Long word list of the Electronic Frontier Foundation (CC BY 4.0), only in tdkd-broker"
  echo
  echo "Only linux-x64 and linux-arm64:"
  # eng/ci/check-openssl-release.sh reads the OpenSSL line.
  echo "  OpenSSL $openssl (Apache-2.0)"
  echo "  musl $musl (MIT)"
  echo "  libgcc $libgcc (GPL-3.0-or-later with the GCC Runtime Library Exception, https://www.gnu.org/licenses/gcc-exception-3.1.html)"

  section ".NET runtime: license" "$runtime_pack/LICENSE.TXT"
  section ".NET runtime: third-party notices" "$runtime_pack/THIRD-PARTY-NOTICES.TXT"
  section "ASP.NET Core: license" "$aspnet_pack/LICENSE.txt"
  section "ASP.NET Core: third-party notices" "$aspnet_pack/THIRD-PARTY-NOTICES.TXT"

  while read -r id version; do
    key="$(tr '[:upper:]' '[:lower:]' <<<"$id")"
    folder="$packages/$key/$version"
    [ -d "$folder" ] || fail "$id $version is not in $packages"
    license="$(find "$folder" -maxdepth 1 -type f -iname 'license*' | sort | head -n 1)"
    if [ -z "$license" ]; then
      license="eng/licenses/$key.txt"
      [ -f "$license" ] || fail "$id has no license file; add $license"
    fi
    section "$id: license" "$license"
    notices="$(find "$folder" -maxdepth 1 -type f -iname 'third-party-notices*' | sort | head -n 1)"
    if [ -n "$notices" ]; then
      section "$id: third-party notices" "$notices"
    fi
  done <<<"$linked"

  section "EFF long word list: attribution and license" "$wordlist_notice"
  section "OpenSSL: license" eng/licenses/openssl.txt
  section "musl: license" eng/licenses/musl.txt
} >"$output.tmp"
mv "$output.tmp" "$output"
echo "Wrote $output"
