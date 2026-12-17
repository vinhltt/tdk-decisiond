#!/usr/bin/env bash
# Runs the Intel program on Apple silicon.
. "$(dirname "$0")/common.sh"
for launch in none fork spawn; do
  options=()
  [ "$launch" != "none" ] && options=(--launch=$launch)
  limited 120 "$TARGETS/runtime/macspike" check --socket="$WORK/run/broker.sock" ${options[@]+"${options[@]}"} >"$WORK/check.txt" 2>&1
  result rosetta "check $(file -b "$TARGETS/runtime/macspike" | cut -c1-40) launch=$launch" "exit=$? $(tail -n 3 "$WORK/check.txt")"
done
for variant in plain runtime; do
  rm -f "$WORK/marker"
  (export INJECT_MARKER="$WORK/marker" DYLD_INSERT_LIBRARIES="$TOOLS/inject.dylib"; exec "$TARGETS/$variant/macspike" env-report) >"$WORK/rosetta.txt" 2>&1 </dev/null
  result rosetta "DYLD_INSERT_LIBRARIES signature=$variant" "exit=$? $(cat "$WORK/marker" 2>/dev/null || echo not-loaded)"
done
