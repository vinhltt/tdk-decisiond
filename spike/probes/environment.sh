#!/usr/bin/env bash
# Looks for the value of the key variable in what the kernel tells about a process.
. "$(dirname "$0")/common.sh"
new_secret
export MACSPIKE_KEY
MACSPIKE_KEY="$(cat "$secret_file")"

look() {
  local name="$1" output="$WORK/environment.txt"
  ps eww -p "$target_pid" >"$output" 2>&1
  result environment "$name ps-eww" "$(holds_secret "$output" && echo SECRET-READ || echo no-secret) variables=$(grep -c 'HOME=' "$output") $(tail -n 1 "$output" | cut -c1-160 | sed "s/SAMPLE-sentinel-[0-9a-f]*/<secret>/g")"
  result environment "$name KERN_PROCARGS2" "$("$TOOLS/memread" arguments "$target_pid" "$secret_file")"
  sudo ps eww -p "$target_pid" >"$output" 2>&1
  result environment "$name ps-eww-as-root" "$(holds_secret "$output" && echo SECRET-READ || echo no-secret)"
  sudo -u "$TDKD_STANDARD_USER" ps eww -p "$target_pid" >"$output" 2>&1
  result environment "$name ps-eww-as-another-user" "$(holds_secret "$output" && echo SECRET-READ || echo no-secret)"
}

for variant in plain runtime restrict; do
  for options in "--no-scrub --no-sanitize" "--no-scrub" ""; do
    start_target "$variant" --key-env=MACSPIKE_KEY $options || continue
    look "signature=$variant ${options:-scrubbed}"
    stop_target
  done
done
for launch in fork spawn; do
  start_target runtime --key-env=MACSPIKE_KEY --launch=$launch || continue
  result environment "target --launch=$launch" "$(cat "$WORK/target.log")"
  look "signature=runtime --launch=$launch scrubbed"
  stop_target
done

# A child of the target must not inherit the key either; the report lists the variables that are left.
result environment "variables that are left" "$("$TARGETS/runtime/macspike" env-report --key-env=MACSPIKE_KEY | tr ' ' '\n' | grep -E '^(key|variables)=')"

# How long the secret is visible after exec.
for variant in plain runtime restrict; do
  for options in "--no-scrub" "" "--launch=spawn"; do
    for round in 1 2 3; do
      result window "signature=$variant ${options:-scrubbed} round=$round" "$("$TOOLS/window" MACSPIKE_KEY "$secret_file" "$TARGETS/$variant/macspike" hold --key-env=MACSPIKE_KEY $options 2>&1 | grep reads=)"
      pkill -9 -f 'macspike hold' 2>/dev/null
    done
  done
done
