#!/usr/bin/env bash
# Runs the end-to-end tests against the programs in artifacts/<platform>. Run it from the repo root.
#
#   eng/ci/e2e-test.sh linux-x64
set -euo pipefail

platform="${1:?usage: eng/ci/e2e-test.sh <platform>}"
export TDKD_BIN_DIR="artifacts/$platform"

# Without a folder the tests skip themselves, and an empty run would pass, so both are errors here.
[ -d "$TDKD_BIN_DIR" ] || { echo "e2e-test.sh: $TDKD_BIN_DIR does not exist" >&2; exit 1; }
dotnet test tests/Tdkd.E2E.Tests --logger 'console;verbosity=normal' -- RunConfiguration.TreatNoTestsAsError=true
