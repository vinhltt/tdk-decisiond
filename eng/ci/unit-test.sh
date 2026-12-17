#!/usr/bin/env bash
# Builds the solution from the lock files and runs every test that needs no published program. Run it from the repo root.
set -euo pipefail

filter="FullyQualifiedName!~E2E"

# Tests that are known to fail on one system are left out here, each with its reason and a warning in the run.
leave_out() {
  filter="$filter&FullyQualifiedName!~$1"
  echo "::warning title=Test left out on $(uname -s)::$1: $2"
}

if [ "$(uname -s)" = "Darwin" ]; then
  # The macOS terminal keeps 1024 bytes of a line and drops the rest, the line end included. The line never ends, so the
  # prompt of the broker waits instead of refusing the secret.
  leave_out "UserTerminalTests.A_line_the_kernel_would_cut_off_is_refused" \
    "the prompt waits forever when a typed secret is longer than 1024 bytes"
fi

dotnet restore tdk-decisiond.slnx --locked-mode
dotnet build tdk-decisiond.slnx --no-restore -warnaserror
# One project at a time: the log names every skipped test with its reason, which is unreadable when the output of parallel
# projects is mixed. A test that makes no progress for five minutes is stopped and named, instead of using up the time of the
# whole job, which leaves no log.
dotnet test tdk-decisiond.slnx -m:1 --no-build --filter "$filter" --logger 'console;verbosity=normal' \
  --blame-hang-timeout 5m --blame-hang-dump-type none
