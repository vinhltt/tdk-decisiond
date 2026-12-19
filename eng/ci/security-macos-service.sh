#!/usr/bin/env bash
# Security tests of the macOS system service. Runs in CI from the repo root. TDKD_BIN_DIR names the folder with the published
# programs. TDKD_STANDARD_USER names a user without administrator rights.
#
# The tests install the service for real and change it with sudo. The standard user plays the agent.
set -euo pipefail

# It adds an account, a service and programs, which is acceptable only on a machine that is thrown away afterwards.
if [ "${GITHUB_ACTIONS:-}" != "true" ]; then
  echo "security-macos-service.sh: runs only on a CI runner" >&2
  exit 64
fi

# The best case for whoever reads memory: every user may debug without the window that asks for the password of an
# administrator. Then only the account of the service stands between the agent and the key.
sudo DevToolsSecurity -enable
sudo security authorizationdb write system.privilege.taskport allow
sudo security authorizationdb write system.privilege.taskport.debug allow

# Where the service and its programs go. The service refuses a folder that others can change.
ls -lde / /opt /Library "/Library/Application Support" /Library/LaunchDaemons

dotnet build tests/Tdkd.E2E.Tests -warnaserror

log="$(mktemp)"
TDKD_SERVICE_TESTS=1 TDKD_REQUIRE_SECURITY_TOOLS=1 dotnet test tests/Tdkd.E2E.Tests --no-build \
  --filter "FullyQualifiedName~.Service.&OnlyOn!=Linux" --logger 'console;verbosity=normal' \
  --blame-hang-timeout 5m --blame-hang-dump-type none -- RunConfiguration.TreatNoTestsAsError=true | tee "$log"

# A test that did not run proves nothing, and the run counts as successful all the same.
if grep -E '^ *Skipped ' "$log"; then
  echo "security-macos-service.sh: these tests did not run" >&2
  exit 1
fi
