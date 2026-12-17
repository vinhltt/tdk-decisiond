#!/usr/bin/env bash
# Does everything still work in a program with the strictest signature, and does its runtime open a diagnostics socket?
. "$(dirname "$0")/common.sh"
new_secret
for variant in runtime-library segment-runtime-library; do
  codesign --display --verbose "$TARGETS/$variant/macspike" 2>&1 | grep flags
  for options in "" "--launch=spawn"; do
    limited 90 "$TARGETS/$variant/macspike" check --socket="$WORK/run/broker.sock" $options >"$WORK/check.txt" 2>&1
    result signature "check signature=$variant $options" "exit=$? $(tail -n 3 "$WORK/check.txt")"
  done
done
start_target runtime-library --launch=spawn && {
  result signature "diagnostics sockets of the daemon" "named after it: $(ls -d "$TMPDIR"/dotnet-diagnostic-"$target_pid"-* /tmp/dotnet-diagnostic-"$target_pid"-* 2>/dev/null | wc -l | tr -d ' '), open: $(lsof -nP -U -a -p "$target_pid" 2>/dev/null | tail -n +2 | wc -l | tr -d ' ')"
  stop_target
}
