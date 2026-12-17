# Installs the newest release from GitHub with its own install script on Windows and asks for its status, in PowerShell 7 and in
# Windows PowerShell 5.1. Runs after a release, from the repo root. It installs only into temporary folders.
$ErrorActionPreference = 'Stop'

$env:TDKD_TEST_PUBLISHED_RELEASE = '1'
dotnet test tests/Tdkd.E2E.Tests --filter 'FullyQualifiedName~PublishedReleaseTests' --logger 'console;verbosity=normal' `
    -- RunConfiguration.TreatNoTestsAsError=true
exit $LASTEXITCODE
