# Installs the published programs with install/install.ps1 from a local server, with a key that exists only in the test, and
# checks that every damaged release is refused, in PowerShell 7 and in Windows PowerShell 5.1. Runs from the repo root.
# TDKD_BIN_DIR names the folder with the published programs.
#
# The tests install into temporary folders, add one of them to the stored PATH of the user and put it back. One asks GitHub for a
# release that does not exist. On a CI runner, one also installs into Program Files and changes the PATH of the computer.
$ErrorActionPreference = 'Stop'

if (-not $env:TDKD_BIN_DIR) {
    throw 'TDKD_BIN_DIR must name the folder with the published programs'
}

$env:TDKD_TEST_NETWORK = '1'
if ($env:GITHUB_ACTIONS -eq 'true') {
    $env:TDKD_TEST_SYSTEM_INSTALL = '1'
}

dotnet test tests/Tdkd.E2E.Tests --filter 'FullyQualifiedName~.Install.' --logger 'console;verbosity=normal' `
    -- RunConfiguration.TreatNoTestsAsError=true
exit $LASTEXITCODE
