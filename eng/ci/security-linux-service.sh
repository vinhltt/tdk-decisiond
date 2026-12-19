#!/usr/bin/env bash
# Security tests of the Linux system service. Runs in CI from the repo root. TDKD_BIN_DIR names the folder with the published
# programs. TDKD_STANDARD_USER names a user without administrator rights.
#
# The tests install the service for real and change it with sudo. The standard user plays the agent.
set -euo pipefail

# It adds an account, a service and programs, which is acceptable only on a machine that is thrown away afterwards.
if [ "${GITHUB_ACTIONS:-}" != "true" ]; then
  echo "security-linux-service.sh: runs only on a CI runner" >&2
  exit 64
fi

sudo apt-get update --quiet
sudo apt-get install --yes --quiet gdb

# Some runner images let everyone write to these folders. The service refuses a program that others can replace.
sudo chmod go-w / /usr /usr/local /usr/local/bin

# What protects the identity depends on the machine, so the log says what this one has.
systemctl --version | head -n 1
echo "Security chip: $(systemd-creds has-tpm2 2>&1 | head -n 1 || true)"
if echo sample | sudo systemd-creds encrypt --name=sample - - 2>/dev/null | sudo systemd-creds decrypt --name=sample - - >/dev/null 2>&1; then
  echo "systemd-creds: encrypts on this machine"
else
  echo "systemd-creds: cannot encrypt on this machine, so the identity is kept in a file"
fi

dotnet build tests/Tdkd.E2E.Tests -warnaserror

log="$(mktemp)"
TDKD_SERVICE_TESTS=1 TDKD_REQUIRE_SECURITY_TOOLS=1 dotnet test tests/Tdkd.E2E.Tests --no-build \
  --filter "FullyQualifiedName~.Service.&OnlyOn!=macOS" --logger 'console;verbosity=normal' \
  --blame-hang-timeout 5m --blame-hang-dump-type none -- RunConfiguration.TreatNoTestsAsError=true | tee "$log"

# A test that did not run proves nothing, and the run counts as successful all the same.
if grep --extended-regexp '^ *Skipped ' "$log"; then
  echo "security-linux-service.sh: these tests did not run" >&2
  exit 1
fi
