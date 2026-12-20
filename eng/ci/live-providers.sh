#!/usr/bin/env bash
# Calls the real providers with the published programs, and a declared endpoint that needs no key. Run it from the repo root.
#
#   eng/ci/live-providers.sh prepare linux-x64   publishes the programs and builds the tests, while no key is there yet
#   eng/ci/live-providers.sh store-keys          writes each key from its environment variable to a file of its own
#   eng/ci/live-providers.sh test linux-x64      asks every provider that has a key file; the others are skipped
#   eng/ci/live-providers.sh scan                fails when a key is in anything the job wrote
#   eng/ci/live-providers.sh delete-keys
#
# RUNNER_TEMP names the folder for everything this script writes. On a development machine, leave out store-keys: put a link
# to the file with the key at $RUNNER_TEMP/tdkd-live-keys/<provider>.key. Every run costs a few real requests.
set -euo pipefail

: "${RUNNER_TEMP:?must name a folder for temporary files}"

keys="$RUNNER_TEMP/tdkd-live-keys"
work="$RUNNER_TEMP/tdkd-live"
providers="openrouter typesafe openai gemini vercel-ai-gateway cloudflare"
declared_endpoint="sample-gw"

fail() {
  echo "live-providers.sh: $*" >&2
  exit 1
}

# store_key VARIABLE FILE. The value moves from the variable to the file inside this shell, so no command line holds it.
store_key() {
  local value="${!1:-}"
  if [ -z "$value" ]; then
    echo "$2: there is no secret yet"
    return
  fi

  # A second line would be typed at the next prompt, and an empty one would match every file of the scan.
  case "$value" in
    *[[:space:]]*) fail "$1 is not a single line without spaces" ;;
  esac
  printf '%s' "$value" >"$keys/$2"
  echo "$2: stored"
}

store_keys() {
  set +x
  umask 077
  mkdir -p "$keys"
  local provider name
  for provider in $providers; do
    name="TDKD_TEST_$(echo "$provider" | tr 'a-z-' 'A-Z_')"
    store_key "$name" "$provider.key"
  done
  store_key TDKD_TEST_CLOUDFLARE_ACCOUNT_ID cloudflare.account-id
}

has_key() {
  [ -f "$keys/$1.key" ] && { [ "$1" != "cloudflare" ] || [ -f "$keys/cloudflare.account-id" ]; }
}

# scan_for_keys FOLDER... looks for every stored key in all files below the folders and prints only exit codes: 1 means that
# the key is not there. Any other code is a failure, because a scan that could not read everything proves nothing. On macOS
# the tests write to /private/tmp, where the path of a socket stays short enough, so what a stopped test left there counts too.
scan_for_keys() {
  local key name folder code result=0
  for key in "$keys"/*; do
    [ -f "$key" ] || continue
    name="$(basename "$key")"
    if ! command grep -aqF -f "$key" "$key"; then
      echo "$name: cannot be searched for, the file is empty or unreadable"
      result=1
      continue
    fi
    for folder in "$@" /private/tmp/tdkd-test-*; do
      [ "$folder" != '/private/tmp/tdkd-test-*' ] || continue # no such folder
      code=0
      command grep -raqF -f "$key" --exclude-dir="$(basename "$keys")" "$folder" || code=$?
      echo "$name in $folder: exit code $code"
      [ "$code" -eq 1 ] || result=1
    done
  done
  return "$result"
}

# One row for each answer, and one for each provider that did not give all of them.
report() {
  local provider
  echo "### Real calls on $1"
  echo
  echo "| Provider | Command | Time | Answer |"
  echo "|---|---|---|---|"
  for provider in $declared_endpoint $providers; do
    if [ -f "$work/results/$provider.md" ]; then
      cat "$work/results/$provider.md"
    elif [ "$provider" = "$declared_endpoint" ] || has_key "$provider"; then
      echo "| $provider | | | **failed**, see the log |"
    else
      echo "| $provider | | | not called, waiting for a key |"
    fi
  done
}

run_tests() {
  local platform="$1" log="$work/test.log" code=0 provider
  [ -d "artifacts/$platform" ] || fail "artifacts/$platform does not exist"
  rm -rf "$work"
  mkdir -p "$work/results" "$work/tmp"

  # The folder for temporary files is below the one that is scanned, so the scan sees what a stopped test leaves behind.
  # Windows calls it TEMP and TMP, and has its own way to write a path.
  local temporary="$work/tmp"
  if [ "$platform" = "win-x64" ]; then
    temporary="$(cygpath -w "$temporary")"
    export TEMP="$temporary" TMP="$temporary"
  fi
  TDKD_BIN_DIR="artifacts/$platform" TDKD_LIVE_KEYS="$keys" TDKD_LIVE_RESULTS="$work/results" TMPDIR="$temporary" \
    dotnet test tests/Tdkd.E2E.Tests --no-build --filter 'FullyQualifiedName~.Live.' \
    --logger 'console;verbosity=detailed' --results-directory "$work/test-results" \
    --blame-hang-timeout 5m --blame-hang-dump-type none -- RunConfiguration.TreatNoTestsAsError=true >"$log" 2>&1 || code=$?

  # Anyone can read the log of the job, so nothing of the tests goes there before the scan.
  scan_for_keys "$work" || fail "the test log is not shown, because it may hold a key (the tests ended with $code)"
  cat "$log"
  report "$platform" >>"${GITHUB_STEP_SUMMARY:-/dev/stdout}"

  # A test that skips itself counts as a success, so what had to run has to show its answers.
  for provider in $declared_endpoint $providers; do
    if [ "$provider" = "$declared_endpoint" ] || has_key "$provider"; then
      [ -f "$work/results/$provider.md" ] || { echo "live-providers.sh: $provider did not answer" >&2; code=1; }
    fi
  done
  return "$code"
}

case "${1:-}" in
  prepare)
    eng/ci/publish.sh "${2:?prepare needs a platform}"
    dotnet build tests/Tdkd.E2E.Tests -warnaserror
    ;;
  store-keys) store_keys ;;
  test) mkdir -p "$keys" && run_tests "${2:?test needs a platform}" ;;
  scan) scan_for_keys "$PWD" "$RUNNER_TEMP" || fail "a key was found, or the search was not complete" ;;
  delete-keys) rm -rf "$keys" ;;
  *)
    echo "usage: eng/ci/live-providers.sh <prepare|store-keys|test|scan|delete-keys> [platform]" >&2
    exit 64
    ;;
esac
