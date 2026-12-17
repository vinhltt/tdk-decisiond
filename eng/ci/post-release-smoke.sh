#!/usr/bin/env bash
# Installs the newest release from GitHub with its own install script on Linux or macOS, updates it, and asks for its status.
# Runs after a release, on a development machine and in CI, from the repo root. It installs only into temporary folders.
set -euo pipefail

export TDKD_TEST_PUBLISHED_RELEASE=1
dotnet test tests/Tdkd.E2E.Tests --filter 'FullyQualifiedName~PublishedReleaseTests' --logger 'console;verbosity=normal' \
  -- RunConfiguration.TreatNoTestsAsError=true
