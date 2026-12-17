#!/usr/bin/env bash
# Exchanges vault files with the age command line tool on Linux. Runs in CI from the repo root. TDKD_BIN_DIR names the folder
# with the published programs.
set -euo pipefail

sudo apt-get update --quiet
sudo apt-get install --yes --quiet age
age --version

# The vault code on its own, and then a vault that the published broker wrote.
export TDKD_REQUIRE_AGE=1
for project in Tdkd.Vault.Tests Tdkd.E2E.Tests; do
  dotnet test "tests/$project" --filter Category=AgeInterop --logger 'console;verbosity=normal' \
    --blame-hang-timeout 5m --blame-hang-dump-type none -- RunConfiguration.TreatNoTestsAsError=true
done
