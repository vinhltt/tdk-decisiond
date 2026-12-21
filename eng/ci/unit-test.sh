#!/usr/bin/env bash
# Builds the solution from the lock files and runs every test that needs no published program. Run it from the repo root.
set -euo pipefail

dotnet restore tdk-decisions.slnx --locked-mode
dotnet build tdk-decisions.slnx --no-restore -warnaserror
# One project at a time: the log names every skipped test with its reason, which is unreadable when the output of parallel
# projects is mixed. A test that makes no progress for five minutes is stopped and named, instead of using up the time of the
# whole job, which leaves no log.
dotnet test tdk-decisions.slnx -m:1 --no-build --filter 'FullyQualifiedName!~E2E' --logger 'console;verbosity=normal' \
  --blame-hang-timeout 5m --blame-hang-dump-type none
