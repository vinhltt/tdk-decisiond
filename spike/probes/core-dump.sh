#!/usr/bin/env bash
# Ends targets with SIGSEGV and looks for the secret in core dumps and crash reports.
. "$(dirname "$0")/common.sh"
new_secret
sudo chmod 1777 /cores
df -h / | tail -n 1

# die <variant> <options...>
die() {
  local variant="$1" name="signature=$1 $*" pid core waited=0
  shift
  sudo rm -f /cores/core.*
  rm -f "$HOME"/Library/Logs/DiagnosticReports/macspike* 2>/dev/null
  ulimit -Sc unlimited
  # The heap limit keeps the dump small. It has an effect only where the environment is kept.
  DOTNET_GCHeapHardLimit=0x4000000 start_target "$variant" "$@" || return
  pid="$target_pid"
  # The runtime takes the first signal for an error of its own and gives up only at a later one.
  while target_alive && [ "$waited" -lt 600 ]; do
    [ $((waited % 10)) -eq 0 ] && [ "$waited" -lt 50 ] && kill -SEGV "$pid" 2>/dev/null
    sleep 0.1
    waited=$((waited + 1))
  done
  wait "$wrapper" 2>/dev/null
  core="/cores/core.$pid"
  if [ -f "$core" ]; then
    sudo chmod a+r "$core"
    result core "$name" "core written, size=$(stat -f %z "$core"), $(holds_secret "$core" && echo SECRET-READ || echo no-secret)"
  else
    result core "$name" "no core after $((waited / 10))s, files in /cores: $(ls /cores | tr '\n' ' ')"
  fi
  sudo rm -f /cores/core.*
  sleep 3
  local report
  report="$(ls -t "$HOME"/Library/Logs/DiagnosticReports/macspike* 2>/dev/null | head -n 1)"
  if [ -n "$report" ]; then
    result core "$name crash-report" "$(basename "$report") $(holds_secret "$report" && echo SECRET-READ || echo no-secret)"
  else
    result core "$name crash-report" "none"
  fi
  target_pid=""
}

die get-task-allow --no-rlimit --no-deny --no-sanitize
die get-task-allow --no-deny --no-sanitize
die plain --no-rlimit --no-deny --no-sanitize
die runtime --no-rlimit --no-deny --no-sanitize
die runtime
