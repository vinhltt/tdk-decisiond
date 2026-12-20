#!/usr/bin/env bash
# Security tests on Linux. Runs in CI from the repo root. TDKD_BIN_DIR names the folder with the published programs.
# TDKD_STANDARD_USER names a user without administrator rights.
#
# Nearly every test runs as that user, because an agent has no more rights than that. Two need an administrator next to it.
set -euo pipefail

# It changes kernel settings and packages, which is acceptable only on a machine that is thrown away afterwards.
if [ "${GITHUB_ACTIONS:-}" != "true" ]; then
  echo "security-linux.sh: runs only on a CI runner" >&2
  exit 64
fi

case "$(uname -m)" in
  x86_64) architecture="x64" ;;
  aarch64) architecture="arm64" ;;
  *) echo "security-linux.sh: unsupported architecture" >&2; exit 64 ;;
esac

# The crash handler stores dumps like the one on many desktops. Its socket starts at boot, which is over on this machine.
sudo apt-get update --quiet
sudo apt-get install --yes --quiet gdb systemd-coredump
sudo systemctl start systemd-coredump.socket
sudo sysctl --load /usr/lib/sysctl.d/50-coredump.conf

# Every program may now trace every other one of the same user, so only the broker itself can refuse.
sudo sysctl --write kernel.yama.ptrace_scope=0

dotnet build tests/Tdkd.E2E.Tests -warnaserror

# The negative control: the same broker without its protections. It is built here, stays on this machine, and is never part
# of a release.
control="artifacts/security-control"
bash eng/ci/dev-image.sh
bash eng/dev.sh dotnet publish src/Tdkd.Broker -c SecurityControl -r "linux-musl-$architecture" \
  -p:RestoreLockedMode=true -o "$control"

# The other user cannot enter the home directory that holds the checkout. The solution file marks the root of the copy.
copy="$(sudo mktemp --directory /opt/tdkd-security-XXXXXX)"
sudo chown "$(id -u)" "$copy"
mkdir "$copy/programs" "$copy/control"
mkdir --mode=1777 "$copy/results"
cp tdk-decisiond.slnx "$copy/"
cp -R tests/Tdkd.E2E.Tests/bin/Debug/net10.0 "$copy/tests"
cp "$TDKD_BIN_DIR/tdkd" "$TDKD_BIN_DIR/tdkd-broker" "$copy/programs/"
cp "$control/tdkd-broker" "$copy/control/"
chmod -R a+rX "$copy"
cd "$copy"

dotnet="$(readlink -f "$(command -v dotnet)")"
settings=(
  "DOTNET_ROOT=$(dirname "$dotnet")"
  "DOTNET_CLI_TELEMETRY_OPTOUT=1"
  "DOTNET_NOLOGO=1"
  "TDKD_BIN_DIR=$copy/programs"
  "TDKD_CONTROL_BIN_DIR=$copy/control"
  "TDKD_REQUIRE_SECURITY_TOOLS=1"
  "TDKD_STANDARD_USER=$TDKD_STANDARD_USER"
)

# run_tests NAME FILTER [COMMAND...] runs the tests through the command, for example as another user. A test that makes no
# progress for five minutes is stopped and named.
run_tests() {
  local log="$copy/$1.log" filter="$2"
  shift 2
  "$@" env "${settings[@]}" "$dotnet" test "$copy/tests/Tdkd.E2E.Tests.dll" --filter "$filter" \
    --logger 'console;verbosity=normal' --results-directory "$copy/results" \
    --blame-hang-timeout 5m --blame-hang-dump-type none -- RunConfiguration.TreatNoTestsAsError=true | tee "$log"

  # A probe that did not run proves nothing, and the run counts as successful all the same.
  if grep --extended-regexp '^ *Skipped ' "$log"; then
    echo "security-linux.sh: these tests did not run" >&2
    return 1
  fi
}

# Tests of other systems, of the system service, of the installer, of real providers and of age run in jobs of their own.
elsewhere="FullyQualifiedName!~.Windows.&FullyQualifiedName!~.WindowsService.&FullyQualifiedName!~.MacOS."
elsewhere="$elsewhere&FullyQualifiedName!~.Service."
elsewhere="$elsewhere&FullyQualifiedName!~.Install.&FullyQualifiedName!~.Live.&Category!=AgeInterop"
# It runs the scripts of the repository, which the copy of the tests does not hold. The job that runs every test covers it.
elsewhere="$elsewhere&FullyQualifiedName!~.ReleaseCommitCheckTests"

# "sudo --user" would start the tests with a core limit of 0, and then no program at all leaves a dump.
run_tests standard-user "$elsewhere&Category!=NeedsAdministrator" \
  sudo --non-interactive prlimit --core=unlimited \
  setpriv --reuid "$TDKD_STANDARD_USER" --regid "$TDKD_STANDARD_USER" --init-groups --reset-env
run_tests administrator "$elsewhere&Category=NeedsAdministrator"
