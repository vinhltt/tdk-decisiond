# Shared by the probe scripts. Works with the bash 3.2 of macOS. Sourced, not run.
# TARGETS holds the signed copies of the experiment program, TOOLS the compiled probes, WORK is for temporary files.
set -u
: "${TARGETS:?}" "${TOOLS:?}" "${WORK:?}" "${RESULTS:?}"
mkdir -p "$WORK"
secret_file="$WORK/secret"
variable="MACSPIKE_KEY"

# result <question> <case> <outcome...>: one line for the report. "|" separates the fields.
result() {
  local question="$1" name="$2"
  shift 2
  printf 'RESULT|%s|%s|%s\n' "$question" "$name" "$(printf '%s' "$*" | LC_ALL=C tr '\n|' '  ' | LC_ALL=C cut -c1-600)" | tee -a "$RESULTS"
}

new_secret() {
  printf 'SAMPLE-sentinel-%s' "$(openssl rand -hex 24)" >"$secret_file"
  chmod 644 "$secret_file"
}

# limited <seconds> <command...>: ends the command and everything it started when the time is over, with status 124. It uses
# sudo for that, because the command may have started something as root.
limited() {
  perl -e '
    my $limit = shift; my $pid = fork();
    if ($pid == 0) { setpgrp(0, 0); exec @ARGV or exit 127; }
    $SIG{ALRM} = sub { system("sudo", "/bin/kill", "-KILL", "-$pid"); waitpid($pid, 0); exit 124; };
    alarm $limit; waitpid($pid, 0);
    exit(($? & 127) ? 128 + ($? & 127) : $? >> 8);' "$@"
}

target_pid=""
target_prefix=()

# start_target <variant> <options...>: starts "hold" and waits until it holds the secret. Sets target_pid.
start_target() {
  local variant="$1" ready="$WORK/ready.$RANDOM$RANDOM"
  shift
  chmod 777 "$WORK"
  ${target_prefix[@]+"${target_prefix[@]}"} "$TARGETS/$variant/macspike" hold --secret-file="$secret_file" --ready-file="$ready" "$@" \
    </dev/null >"$WORK/target.log" 2>&1 &
  wrapper=$!
  local waited=0
  while [ ! -f "$ready" ]; do
    sleep 0.1
    waited=$((waited + 1))
    if [ "$waited" -gt 100 ]; then
      echo "HARNESS-ERROR target $variant did not start: $(cat "$WORK/target.log")"
      target_pid=""
      return 1
    fi
  done
  target_pid="$(cat "$ready")"
}

target_alive() { ps -p "$target_pid" >/dev/null 2>&1; }

stop_target() {
  [ -n "$target_pid" ] && sudo kill -KILL "$target_pid" 2>/dev/null
  wait "$wrapper" 2>/dev/null
  target_pid=""
}

# holds_secret <files...>
holds_secret() { LC_ALL=C grep -qaF -f "$secret_file" "$@" 2>/dev/null; }

first_lines() { grep -v '^ *$' "$1" 2>/dev/null | head -n "${2:-2}" | tr '\n' ' '; }
