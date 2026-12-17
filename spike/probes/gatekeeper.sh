#!/usr/bin/env bash
# Downloads the program as curl does and as a browser does. There is no browser here: its mark on the file is set by hand.
#   gatekeeper.sh <folder with the published product>
. "$(dirname "$0")/common.sh"
product="$(cd "$1" && pwd)"
download="$WORK/download"
mkdir -p "$download"

attempt() {
  local name="$1" file="$2" status
  limited 30 "$file" --version >"$WORK/gatekeeper.txt" 2>&1 </dev/null
  status=$?
  result gatekeeper "$name" "exit=$status $(first_lines "$WORK/gatekeeper.txt" 2) attributes=[$(xattr "$file" | tr '\n' ' ')]"
}

series() {
  local state="$1"
  (cd "$product" && exec python3 -m http.server 8765 --bind 127.0.0.1) >/dev/null 2>&1 &
  local server=$!
  sleep 2
  rm -f "$download"/*
  curl -sSf --retry 5 --retry-connrefused -o "$download/by-curl" http://127.0.0.1:8765/tdkd
  kill "$server"
  wait "$server" 2>/dev/null
  chmod +x "$download/by-curl"
  attempt "$state: downloaded with curl" "$download/by-curl"
  cp "$download/by-curl" "$download/by-browser"
  xattr -w com.apple.quarantine "0081;$(printf %x "$(date +%s)");Safari;$(uuidgen)" "$download/by-browser"
  result gatekeeper "$state: assessment of the marked file" "$(spctl --assess --type execute -vv "$download/by-browser" 2>&1)"
  result gatekeeper "$state: assessment of the file from curl" "$(spctl --assess --type execute -vv "$download/by-curl" 2>&1)"
  attempt "$state: marked as a browser does" "$download/by-browser"
  xattr -d com.apple.quarantine "$download/by-browser" 2>/dev/null
  attempt "$state: mark removed again" "$download/by-browser"
}

series "as found"
limited 30 sudo spctl --global-enable >"$WORK/enable.txt" 2>&1
result gatekeeper "switch on" "exit=$? $(first_lines "$WORK/enable.txt") now: $(spctl --status 2>&1)"
series "after switching on"
log show --last 3m --style compact --predicate 'process == "syspolicyd"' 2>/dev/null | grep -i 'by-browser' | head -n 5
