#!/usr/bin/env bash
# Installs the published programs with the install script of this system from a local server, with a key that exists only in
# the test, and checks that every damaged release is refused. Runs on a development machine and in CI, from the repo root.
#
#   TDKD_BIN_DIR=artifacts/linux-x64 eng/ci/install-smoke.sh
#
# The tests install only into temporary folders and containers. Some of them need the network: they ask GitHub for a release
# that does not exist, and on Linux they install curl and openssl in containers of other distributions.
set -euo pipefail

: "${TDKD_BIN_DIR:?must name the folder with the published programs}"
export TDKD_BIN_DIR
export TDKD_TEST_NETWORK=1

if [ "$(uname -s)" = "Linux" ]; then
  export TDKD_TEST_CONTAINERS=1
  if command -v shellcheck >/dev/null; then
    shellcheck install/install.sh
  fi
fi

dotnet test tests/Tdkd.E2E.Tests --filter 'FullyQualifiedName~.Install.' --logger 'console;verbosity=normal' \
  -- RunConfiguration.TreatNoTestsAsError=true
