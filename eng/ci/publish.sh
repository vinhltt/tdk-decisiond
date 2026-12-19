#!/usr/bin/env bash
# Publishes both programs for one release platform into artifacts/<platform>. Run it from the repo root of a machine with
# that system and architecture.
#
#   eng/ci/publish.sh linux-x64
#   eng/ci/publish.sh win-x64 --version 1.2.3 --public-key artifacts/dry-run-key/public.pem
#
# --version     version that both programs print; the default is the development version
# --public-key  public key that the update command trusts, instead of the committed release key; only for dry runs
set -euo pipefail

usage() {
  echo "usage: eng/ci/publish.sh <linux-x64|linux-arm64|osx-x64|osx-arm64|win-x64> [--version X] [--public-key FILE]" >&2
  exit 64
}

[ "$#" -ge 1 ] || usage
platform="$1"
shift

version=""
public_key=""
while [ "$#" -ge 2 ]; do
  case "$1" in
    --version) version="$2" ;;
    --public-key) public_key="$2" ;;
    *) usage ;;
  esac
  shift 2
done
[ "$#" -eq 0 ] || usage

# repo is the checkout as the compiler sees it; the build needs the public key as an absolute path.
exe=""
case "$platform" in
  linux-x64 | linux-arm64)
    # Static programs need the musl toolchain of the dev image.
    rid="linux-musl-${platform#linux-}"
    repo="/src"
    bash eng/ci/dev-image.sh
    publish() { bash eng/dev.sh dotnet publish "$@"; }
    ;;
  osx-x64 | osx-arm64)
    rid="$platform"
    repo="$PWD"
    publish() { dotnet publish "$@"; }
    ;;
  win-x64)
    rid="$platform"
    repo="$(cygpath -m "$PWD")"
    exe=".exe"
    publish() { dotnet publish "$@"; }
    ;;
  *) usage ;;
esac

# The locked mode is explicit because the dev image does not see the CI variable that turns it on elsewhere.
properties=(-p:RestoreLockedMode=true)
if [ -n "$version" ]; then
  properties+=("-p:Version=$version")
fi
if [ -n "$public_key" ]; then
  properties+=("-p:TdkdReleasePublicKeyFile=$repo/$public_key")
fi

output="artifacts/$platform"
rm -rf "$output"
for project in Tdkd.Client Tdkd.Broker; do
  publish "src/$project" -c Release -r "$rid" "${properties[@]}" -o "$output"
done

for program in tdkd tdkd-broker; do
  file="$output/$program$exe"
  [ -f "$file" ] || { echo "publish.sh: $file was not built" >&2; exit 1; }
  if [ "${platform%-*}" = "osx" ]; then
    # Ad-hoc, because there is no Developer ID. "library" lets the program load only libraries of the system. The hardened
    # runtime alone leaves that to the system integrity protection, and where that is off, DYLD_INSERT_LIBRARIES puts any
    # library into the program. The broker checks both options when it starts.
    codesign --force --sign - --options runtime,library "$file"
    codesign --verify --strict "$file"
    codesign --display --verbose "$file"
  fi
done
ls -l "$output"
