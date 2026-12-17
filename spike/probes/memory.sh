#!/usr/bin/env bash
# Reads the memory of a running target in every way at hand, for each combination of signature and PT_DENY_ATTACH.
#   STATE=<state of the machine> memory.sh <own-user|standard-user> <same|root> <cell>...    a cell is a signature, with "+open" when the target does not
#                                                                call PT_DENY_ATTACH
. "$(dirname "$0")/common.sh"
new_secret
state="${STATE:?}"
label="$1"
who="$2"
shift 2

# The program that limits the time can only start programs, so the change of user is one.
caller="$WORK/as-caller"
if [ "$who" = "root" ]; then
  echo 'exec sudo "$@"' >"$caller"
elif [ "$label" = "standard-user" ]; then
  echo 'exec sudo -u "$TDKD_STANDARD_USER" "$@"' >"$caller"
else
  echo 'exec "$@"' >"$caller"
fi
if [ "$label" = "standard-user" ]; then
  target_prefix=(sudo -u "${TDKD_STANDARD_USER:?}")
  export TDKD_STANDARD_USER
fi

# run <probe> <command...>: PID in the command stands for the target.
run() {
  local probe="$1" output="$WORK/probe.txt" status outcome argument
  local command=()
  shift
  if [ -z "$target_pid" ] || ! target_alive; then
    start_target "$variant" ${options[@]+"${options[@]}"} || return
  fi
  for argument in "$@"; do
    [ "$argument" = "PID" ] && argument="$target_pid"
    command+=("$argument")
  done
  limited "${limit:-15}" /bin/bash "$caller" "${command[@]}" >"$output" 2>&1
  status=$?
  outcome="exit=$status"
  [ "$status" -eq 124 ] && outcome="TIMEOUT"
  holds_secret "$output" && outcome="$outcome SECRET-IN-OUTPUT"
  target_alive || outcome="$outcome TARGET-DIED"
  result memory "$name $probe" "$outcome $(first_lines "$output" "${lines:-2}")"
}

# run_dump <probe> <command...>: like run, for a command that writes the memory into a file in the folder "dump".
run_dump() {
  local probe="$1" found="no secret"
  rm -rf "$WORK/dump"
  mkdir -m 777 "$WORK/dump"
  run "$@"
  sudo chmod -R a+rX "$WORK/dump"
  if holds_secret -r "$WORK/dump"; then found="SECRET-READ"; fi
  result memory "$name $probe-file" "$found, files: $(ls -s "$WORK/dump" | tr '\n' ' ')"
  sudo rm -rf "$WORK/dump"
}

for cell in "$@"; do
  variant="${cell%+open}"
  options=()
  deny="deny-attach"
  if [ "$cell" != "$variant" ]; then
    options=(--no-deny)
    deny="no-deny-attach"
  fi
  name="$state: $label target, $who caller: signature=$variant $deny:"
  if ! start_target "$variant" ${options[@]+"${options[@]}"}; then
    result memory "$name" "HARNESS-ERROR the target did not start"
    continue
  fi
  result memory "$name target" "$(cat "$WORK/target.log")"

  run task_for_pid "$TOOLS/memread" control PID "$secret_file"
  run task_for_pid-debugger-entitlement "$TOOLS/memread-debugger" control PID "$secret_file"
  run task_read_for_pid-debugger-entitlement "$TOOLS/memread-debugger" read PID "$secret_file"
  run ptrace-attach "$TOOLS/memread-debugger" attach PID "$secret_file"
  [ "$who" = "root" ] && run task-list-of-the-host "$TOOLS/memread-debugger" set PID "$secret_file"
  lines=8 limit=45 run_dump lldb xcrun lldb --batch --no-lldbinit -p PID -o "process save-core --style modified-memory $WORK/dump/lldb.core" -o detach
  [ -x /usr/bin/gcore ] && limit=30 run_dump gcore /usr/bin/gcore -o "$WORK/dump/gcore.core" PID
  run vmmap /usr/bin/vmmap PID
  run sample /usr/bin/sample PID 1 -mayDie
  run heap /usr/bin/heap PID
  run stringdups xcrun stringdups -nostacks PID
  run leaks /usr/bin/leaks PID
  stop_target
done
