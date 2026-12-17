#!/usr/bin/env bash
# Warns when Alpine has a newer OpenSSL than the one inside the latest release. OpenSSL is linked into the Linux binaries, so
# a system update does not patch it; only a new release does. It never fails a build. Run it from the repo root.
#
#   eng/ci/check-openssl-release.sh [URL of THIRD-PARTY-LICENSES.txt]
set -euo pipefail

url="${1:-https://github.com/vinhltt/tdk-decisiond/releases/latest/download/THIRD-PARTY-LICENSES.txt}"

warn() {
  echo "::warning title=OpenSSL::$*"
  exit 0
}

# The dev image installs its packages when it is built, so on a CI runner this is the newest version of the Alpine branch.
bash eng/ci/dev-image.sh
current="$(bash eng/dev.sh apk list --installed openssl-libs-static 2>/dev/null)"
current="${current%% *}"
current="${current#openssl-libs-static-}"
[ -n "$current" ] || warn "The dev image has no openssl-libs-static, so its version cannot be compared."

licenses="$(mktemp)"
trap 'rm -f "$licenses"' EXIT
status="$(curl -sSL --max-time 60 --retry 2 -o "$licenses" -w '%{http_code}' "$url")" || status="000"
case "$status" in
  200) ;;
  404)
    echo "There is no release with a license file yet; a release now would contain OpenSSL $current."
    exit 0
    ;;
  *) warn "The license file of the latest release could not be read (HTTP $status), so its OpenSSL is unknown." ;;
esac

released="$(sed -n 's/^  OpenSSL \([0-9][^ ]*\) .*/\1/p' "$licenses")"
[ -n "$released" ] || warn "The license file of the latest release names no OpenSSL version."

case "$(bash eng/dev.sh apk version -t "$released" "$current")" in
  "<") warn "The latest release contains OpenSSL $released, but Alpine has $current. Check its changes and make a new release." ;;
  "=" | ">") echo "The latest release contains OpenSSL $released; Alpine has $current." ;;
  *) warn "OpenSSL $released of the latest release cannot be compared with $current." ;;
esac
