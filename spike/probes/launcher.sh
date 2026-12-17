#!/usr/bin/env bash
# Compares the ways to split off the daemon: what still works in it, and whether its protection is complete.
#   launcher.sh <rounds>
. "$(dirname "$0")/common.sh"
rounds="$1"
new_secret
for launch in none fork spawn; do
  options=()
  [ "$launch" != "none" ] && options=(--launch=$launch)
  for variant in plain runtime; do
    limited 90 "$TARGETS/$variant/macspike" check --socket="$WORK/run/broker.sock" ${options[@]+"${options[@]}"} >"$WORK/check.txt" 2>&1
    result launcher "check signature=$variant launch=$launch" "exit=$? $(tail -n 3 "$WORK/check.txt")"
  done
  good=0
  : >"$WORK/failures.txt"
  started="$(date +%s)"
  for ((round = 1; round <= rounds; round++)); do
    if limited 60 "$TARGETS/runtime/macspike" check --socket="$WORK/run/broker.sock" ${options[@]+"${options[@]}"} >"$WORK/check.txt" 2>&1; then
      good=$((good + 1))
    else
      echo "status=$? $(tail -n 2 "$WORK/check.txt" | cut -c1-300)" >>"$WORK/failures.txt"
    fi
  done
  result launcher "repeated launch=$launch" "ok=$good of $rounds in $(($(date +%s) - started))s; $(sort "$WORK/failures.txt" | uniq -c | head -n 3)"
done

# The exit code of the daemon has to reach the shell, also when a signal ends it.
"$TARGETS/runtime/macspike" unknown-command --launch=spawn
result launcher "exit code launch=spawn" "$? (64 expected)"
"$TARGETS/runtime/macspike" unknown-command --launch=fork
result launcher "exit code launch=fork" "$? (64 expected)"

# PT_DENY_ATTACH after a fork, on a signature that does not protect by itself.
for options in "--launch=fork --deny-parent-only" "--launch=fork" "--launch=spawn"; do
  start_target plain $options || continue
  result launcher "attach to the daemon, $options" "$("$TOOLS/memread-debugger" attach "$target_pid" "$secret_file") $(cat "$WORK/target.log")"
  stop_target
done

result launcher "descriptors of the daemon launch=spawn" "$(start_target runtime --launch=spawn 7</etc/hosts && lsof -nP -p "$target_pid" 2>/dev/null | awk 'NR > 1 && $4 ~ /^[0-9]/ {print $4 "=" $5 ":" $9}')"
start_target runtime --launch=fork 7</etc/hosts && {
  result launcher "descriptors of the daemon launch=fork" "$(lsof -nP -p "$target_pid" 2>/dev/null | awk 'NR > 1 && $4 ~ /^[0-9]/ {print $4 "=" $5 ":" $9}')"
  stop_target
}
pkill -9 -f 'macspike hold' 2>/dev/null
cp "$TOOLS/helper-exec" "$WORK/helper"
result helper "run a checked file" "$("$TOOLS/helper-exec" "$WORK/helper" 2>&1)"
result launcher "random numbers after fork" "$("$TOOLS/random-fork")"
result launcher "diagnostics sockets" "$(ls -d "${TMPDIR:-/tmp}"/dotnet-diagnostic-* /tmp/dotnet-diagnostic-* 2>/dev/null | wc -l | tr -d ' ')"
