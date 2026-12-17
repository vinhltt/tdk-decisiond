#!/usr/bin/env bash
# Asks the kernel who is at the other end of a Unix socket, from both sides and for both users.
. "$(dirname "$0")/common.sh"
folder="$(getconf DARWIN_USER_TEMP_DIR)"
open_folder="/private/tmp/macspike-peer-$$"

# session <name> <socket> <client options> <server options> [runner of the client]
session() {
  local name="$1" socket="$2" client_options="$3" server_options="$4" ready="$WORK/server.ready"
  shift 4
  rm -f "$ready"
  "$TARGETS/runtime/macspike" serve --socket="$socket" --count=1 --ready-file="$ready" $server_options >"$WORK/server.txt" 2>&1 &
  local server=$!
  for _ in $(seq 1 100); do [ -f "$ready" ] && break; sleep 0.1; done
  (cd /usr/share && limited 20 "$@" "$TARGETS/runtime/macspike" connect --socket="$socket" $client_options) >"$WORK/client.txt" 2>&1
  sleep 1
  kill -9 "$server" 2>/dev/null
  wait "$server" 2>/dev/null
  result peer "$name" "$(cat "$WORK/server.txt") / $(cat "$WORK/client.txt")"
}
result peer "user ids" "runner=$(id -u) other=$(id -u "$TDKD_STANDARD_USER")"
session "same user" "$folder/macspike/broker.sock" "" "" /usr/bin/env
session "client ended before the server asks" "$folder/macspike/broker.sock" "--leave" "--wait-ms=800" /usr/bin/env
mkdir -p "$open_folder"
session "client of another user" "$open_folder/run/broker.sock" "" "--open-to-everyone" sudo -u "$TDKD_STANDARD_USER"
session "client of root" "$open_folder/run/broker.sock" "" "--open-to-everyone" sudo
session "other user, socket of the owner only" "$folder/macspike/broker.sock" "" "" sudo -u "$TDKD_STANDARD_USER"
rm -rf "$open_folder"

# Path lengths.
base="/private/tmp/macspike-length-$$"
mkdir -p "$base"
for length in 100 103 104 110; do
  directory="$base/$(printf 'd%.0s' $(seq 1 $((length - ${#base} - 3))))"
  result path "socket path of $length bytes" "$("$TARGETS/runtime/macspike" bind --socket="$directory/s" 2>&1)"
done
rm -rf "$base"
result path "socket in the folder of the product" "$("$TARGETS/runtime/macspike" bind --socket="$HOME/Library/Application Support/tdkd/run/broker.sock" 2>&1)"
result path "folder mode" "$(stat -f '%Sp %Su %N' "$HOME/Library" "$HOME/Library/Application Support" "$HOME/Library/Application Support/tdkd/run")"
rm -rf "$HOME/Library/Application Support/tdkd"
