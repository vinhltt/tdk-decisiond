#!/usr/bin/env bash
# Starts the program inside a debugger instead of attaching to it later.
. "$(dirname "$0")/common.sh"
for cell in plain+open plain runtime+open runtime; do
  variant="${cell%+open}"
  options=()
  [ "$cell" != "$variant" ] && options=(--no-deny)
  limited 60 xcrun lldb --batch --no-lldbinit -o "breakpoint set --name write" -o run -o "process status" -o kill -- \
    "$TARGETS/$variant/macspike" env-report ${options[@]+"${options[@]}"} </dev/null >"$WORK/debugger.txt" 2>&1
  result debugger-start "signature=$cell" "exit=$? $(grep -v '^ *$' "$WORK/debugger.txt" | grep -v '^(lldb) \(breakpoint\|target\|settings\)' | head -n 8)"
done
