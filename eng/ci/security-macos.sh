#!/usr/bin/env bash
# Security tests on macOS. Runs in CI from the repo root. TDKD_BIN_DIR names the folder with the published programs.
# TDKD_STANDARD_USER names a user without administrator rights.
#
# Nearly every test runs as that user, because an agent has no more rights than that. Some need an administrator next to it.
set -euo pipefail

# It changes what programs on the machine may do, which is acceptable only on a machine that is thrown away afterwards.
if [ "${GITHUB_ACTIONS:-}" != "true" ]; then
  echo "security-macos.sh: runs only on a CI runner" >&2
  exit 64
fi

case "$(uname -m)" in
  x86_64) platform="osx-x64" ;;
  arm64) platform="osx-arm64" ;;
  *) echo "security-macos.sh: unsupported architecture" >&2; exit 64 ;;
esac

# The best case for whoever reads memory: every user may debug without the window that asks for the password of an
# administrator. Otherwise a probe waits for that window forever, and it would be the machine that refuses, not the broker.
sudo DevToolsSecurity -enable
sudo security authorizationdb write system.privilege.taskport allow
sudo security authorizationdb write system.privilege.taskport.debug allow

# The same for a new certificate authority that the whole machine trusts, which is the best case for whoever reads its traffic.
sudo security authorizationdb write com.apple.trust-settings.admin allow
csrutil status

# Every user may leave a core dump.
sudo chmod 1777 /cores

dotnet build tests/Tdkd.E2E.Tests -warnaserror

# The negative control: the same broker without its protections, and with the signature that the linker gives every program. It
# is built here, stays on this machine, and is never part of a release.
control="artifacts/security-control"
dotnet publish src/Tdkd.Broker -c SecurityControl -r "$platform" -p:RestoreLockedMode=true -o "$control"

# The other user cannot enter the home directory that holds the checkout. The solution file marks the root of the copy.
copy="$(sudo mktemp -d /opt/tdkd-security-XXXXXX)"
sudo chown "$(id -u)" "$copy"
mkdir "$copy/programs" "$copy/control"
mkdir -m 1777 "$copy/results"
cp tdk-decisiond.slnx "$copy/"
cp -R tests/Tdkd.E2E.Tests/bin/Debug/net10.0 "$copy/tests"
cp "$TDKD_BIN_DIR/tdkd" "$TDKD_BIN_DIR/tdkd-broker" "$copy/programs/"
cp "$control/tdkd-broker" "$copy/control/"

# The same for the runtime, which setup-dotnet installs below that home directory.
cp -R "${DOTNET_ROOT:?}" "$copy/dotnet"
chmod -R a+rX "$copy"
cd "$copy"

settings=(
  "PATH=$copy/dotnet:/usr/bin:/bin:/usr/sbin:/sbin"
  "DOTNET_ROOT=$copy/dotnet"
  "DOTNET_CLI_TELEMETRY_OPTOUT=1"
  "DOTNET_NOLOGO=1"
  "TDKD_BIN_DIR=$copy/programs"
  "TDKD_CONTROL_BIN_DIR=$copy/control"
  "TDKD_REQUIRE_SECURITY_TOOLS=1"
  "TDKD_STANDARD_USER=$TDKD_STANDARD_USER"
)

# run_tests NAME FILTER [COMMAND...] runs the tests through the command, for example as another user. A test that makes no
# progress for ten minutes is stopped and named. It takes minutes to write and search a core dump, which has several gigabytes.
run_tests() {
  local log="$copy/$1.log" filter="$2"
  shift 2
  "$@" "${settings[@]}" "$copy/dotnet/dotnet" test "$copy/tests/Tdkd.E2E.Tests.dll" --filter "$filter" \
    --logger 'console;verbosity=normal' --results-directory "$copy/results" \
    --blame-hang-timeout 10m --blame-hang-dump-type none -- RunConfiguration.TreatNoTestsAsError=true | tee "$log"

  # A probe that did not run proves nothing, and the run counts as successful all the same.
  if grep -E '^ *Skipped ' "$log"; then
    echo "security-macos.sh: these tests did not run" >&2
    return 1
  fi
}

# Tests of other systems, of the installer, of real providers and of age run elsewhere. A test that is marked with OnlyOn says
# in its code why it means nothing here.
elsewhere="FullyQualifiedName!~.Windows.&FullyQualifiedName!~.WindowsService.&FullyQualifiedName!~.Service.&OnlyOn!=Linux"
elsewhere="$elsewhere&FullyQualifiedName!~.Install.&FullyQualifiedName!~.Live.&Category!=AgeInterop"
# It runs the scripts of the repository, which the copy of the tests does not hold. The step that runs every test covers it.
elsewhere="$elsewhere&FullyQualifiedName!~.ReleaseCommitCheckTests"

# "sudo --user" would start the tests with a core limit of 0 that nobody but root can raise, and then no program leaves a dump.
as_standard_user=(
  sudo --non-interactive /bin/sh -c 'ulimit -c unlimited && exec "$@"' sh
  su "$TDKD_STANDARD_USER" -c 'exec "$0" "$@"' env -i
  "HOME=/Users/$TDKD_STANDARD_USER" "USER=$TDKD_STANDARD_USER" "LOGNAME=$TDKD_STANDARD_USER" "LANG=en_US.UTF-8"
)
if [ "$("${as_standard_user[@]}" /usr/bin/id -un)" != "$TDKD_STANDARD_USER" ]; then
  echo "security-macos.sh: the tests would not run as $TDKD_STANDARD_USER" >&2
  exit 1
fi

# The compiler and the debugger start through xcrun, which looks them up once for every user. For this new user that takes up to
# half a minute, or minutes while other tests keep the machine busy, and no test waits that long. Afterwards a call takes a
# fraction of a second.
echo 'int main(void) { return 0; }' | "${as_standard_user[@]}" "${settings[@]}" /usr/bin/cc -x c -fsyntax-only -
"${as_standard_user[@]}" "${settings[@]}" /usr/bin/xcrun lldb --version

run_tests standard-user "$elsewhere&Category!=NeedsAdministrator" "${as_standard_user[@]}"
run_tests administrator "$elsewhere&Category=NeedsAdministrator" env
