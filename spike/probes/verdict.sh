#!/usr/bin/env bash
# Fails only when the harness broke. A protection that does not hold is a result and not a failure.
#   verdict.sh <questions that must have an answer>...
set -u
cat "$RESULTS"
failed=0
for question in "$@"; do
  count="$(grep -c "^RESULT|$question|" "$RESULTS")"
  echo "$question: $count results"
  [ "$count" -gt 0 ] || failed=1
done
if grep HARNESS-ERROR "$RESULTS"; then failed=1; fi
exit "$failed"
