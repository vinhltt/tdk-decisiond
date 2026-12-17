#!/usr/bin/env bash
# Gives whoever reads memory the best case: the machine allows debugging without asking, as on the Mac of a developer.
# Otherwise a window asks for a password, nobody is there to answer, and a probe that waits forever proves nothing.
. "$(dirname "$0")/common.sh"
new_secret
try() {
  start_target plain --no-deny || return 1
  limited 15 "$TOOLS/memread-debugger" control "$target_pid" "$secret_file" >"$WORK/try.txt" 2>&1
  local status=$?
  stop_target
  result debugging "$1" "exit=$status $(first_lines "$WORK/try.txt")"
  return "$status"
}
try "as found" && exit 0
sudo DevToolsSecurity -enable
sudo dseditgroup -o edit -a "$(id -un)" -t user _developer
sudo dseditgroup -o edit -a "$TDKD_STANDARD_USER" -t user _developer
result debugging "developer mode" "$(DevToolsSecurity -status 2>&1)"
try "developer mode on, user in the group _developer" && exit 0
sudo security authorizationdb write system.privilege.taskport allow
sudo security authorizationdb write system.privilege.taskport.debug allow
try "debugging allowed for everybody"
