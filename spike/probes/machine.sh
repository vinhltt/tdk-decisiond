#!/usr/bin/env bash
# Records how this machine is set up, because the protections depend on it.
. "$(dirname "$0")/common.sh"
show() {
  local name="$1"
  shift
  result machine "$name" "$(limited 20 "$@" 2>&1)"
}
show system sw_vers
show kernel uname -rvm
show sip csrutil status
show developer-mode DevToolsSecurity -status
show gatekeeper spctl --status
show user id
show developer-group dseditgroup -o checkmember -m "$(id -un)" _developer
show debug-right security authorizationdb read system.privilege.taskport
show debug-right-developer security authorizationdb read system.privilege.taskport.debug
show boot-arguments sysctl -n kern.bootargs
show virtual-machine sysctl -n kern.hv_vmm_present
show core-dumps sysctl kern.coredump kern.corefile kern.sugid_coredump
show core-folder ls -ld /cores
result machine core-limit "soft=$(ulimit -Sc) hard=$(ulimit -Hc)"
show compiler clang --version
show program-folders ls -ld /usr/local /usr/local/bin /opt/homebrew/bin /Library/PrivilegedHelperTools
show runtime-folders ls -ld /var/run /tmp /private/tmp
result machine temporary-folder "TMPDIR=${TMPDIR:-unset} confstr=$(getconf DARWIN_USER_TEMP_DIR) mode=$(stat -f '%Sp %Su' "$(getconf DARWIN_USER_TEMP_DIR)")"
result machine rosetta "$(limited 20 arch -x86_64 /usr/bin/uname -m 2>&1)"
"$TOOLS/layout" | while IFS= read -r line; do result layout "${line%%=*}" "${line#*=}"; done
