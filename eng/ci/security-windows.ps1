# Security tests on Windows. Runs in CI from the repo root. TDKD_BIN_DIR names the folder with the published programs.
# TDKD_STANDARD_USER names a user without administrator rights; see create-standard-user.ps1 for its credential.
#
# Every test of the broker of a user runs as that user, because an agent has no more rights than that, and an administrator may
# open any process. The tests of the service come last; see security-windows-service.ps1.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($env:GITHUB_ACTIONS -ne 'true') {
    throw 'security-windows.ps1 runs only on a CI runner'
}

function Invoke-DotNet {
    dotnet @args
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($args[0]) ended with $LASTEXITCODE"
    }
}

Invoke-DotNet build tests/Tdkd.E2E.Tests -warnaserror

# The negative control: the same programs without their protections. They are built here, stay on this machine, and are never
# part of a release.
$control = 'artifacts/security-control'
foreach ($project in 'Tdkd.Client', 'Tdkd.Broker') {
    Invoke-DotNet publish "src/$project" -c SecurityControl -r win-x64 '-p:RestoreLockedMode=true' -o $control
}

# The other user cannot enter the folder with the checkout. The solution file marks the root of the copy.
$copy = Join-Path $env:ProgramData "tdkd-security-$([guid]::NewGuid().ToString('N'))"
$results = Join-Path $copy 'results'
New-Item -ItemType Directory $copy, $results, "$copy/programs", "$copy/control", "$copy/install" | Out-Null
Copy-Item tdk-decisions.slnx $copy
Copy-Item install/install.ps1 "$copy/install"
Copy-Item -Recurse tests/Tdkd.E2E.Tests/bin/Debug/net10.0 "$copy/tests"
Copy-Item "$env:TDKD_BIN_DIR/tdkd.exe", "$env:TDKD_BIN_DIR/tdkd-broker.exe" "$copy/programs"
Copy-Item "$control/tdkd.exe", "$control/tdkd-broker.exe" "$copy/control"
icacls $results /grant "$($env:TDKD_STANDARD_USER):(OI)(CI)M" | Out-Null
if ($LASTEXITCODE -ne 0) {
    throw 'The other user could not be allowed to write results'
}

# What the other user runs. A program that is started with a credential keeps the variables of whoever starts it, and Windows
# derives the folders of the user from them, so they are replaced first. A test that makes no progress for five minutes is
# stopped and named.
$script = Join-Path $copy 'run-tests.ps1'
Set-Content $script @'
param([string]$Copy, [string]$Filter, [string]$Log)
$account = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$folder = (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$account").ProfileImagePath
$env:USERPROFILE = $folder
$env:USERNAME = [Environment]::UserName
$env:APPDATA = Join-Path $folder 'AppData\Roaming'
$env:LOCALAPPDATA = Join-Path $folder 'AppData\Local'
$env:TEMP = $env:TMP = Join-Path $env:LOCALAPPDATA 'Temp'
New-Item -ItemType Directory -Force $env:TEMP | Out-Null
$env:DOTNET_CLI_HOME = $folder
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:TDKD_BIN_DIR = "$Copy/programs"
$env:TDKD_CONTROL_BIN_DIR = "$Copy/control"
$env:TDKD_REQUIRE_SECURITY_TOOLS = '1'
dotnet test "$Copy/tests/Tdkd.E2E.Tests.dll" --filter $Filter --logger 'console;verbosity=normal' `
    --results-directory "$Copy/results" --blame-hang-timeout 5m --blame-hang-dump-type none `
    -- RunConfiguration.TreatNoTestsAsError=true *> $Log
exit $LASTEXITCODE
'@

$log = Join-Path $results 'standard-user.log'
$filter = '(FullyQualifiedName~.Windows.|FullyQualifiedName~.NoTerminalTests.)&Category!=NeedsAdministrator'
$process = Start-Process pwsh -PassThru -WindowStyle Hidden -WorkingDirectory $copy -LoadUserProfile `
    -Credential (Import-Clixml $env:TDKD_STANDARD_USER_CREDENTIAL) `
    -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $script, $copy, "`"$filter`"", $log
$null = $process.Handle # Without it, the exit code is lost.
$hasEnded = $process.WaitForExit([int][TimeSpan]::FromMinutes(25).TotalMilliseconds)
if (-not $hasEnded) {
    $process.Kill($true)
}

Get-Content $log
if (-not $hasEnded) {
    throw 'The tests did not end'
}

if ($process.ExitCode -ne 0) {
    throw "The tests ended with $($process.ExitCode)"
}

# What only an administrator can set up, such as an authority that the whole machine trusts.
$env:TDKD_REQUIRE_SECURITY_TOOLS = '1'
$administratorLog = Join-Path $results 'administrator.log'
dotnet test tests/Tdkd.E2E.Tests --no-build --filter 'FullyQualifiedName~.Windows.&Category=NeedsAdministrator' `
    --logger 'console;verbosity=normal' --blame-hang-timeout 5m --blame-hang-dump-type none `
    -- RunConfiguration.TreatNoTestsAsError=true | Tee-Object $administratorLog
if ($LASTEXITCODE -ne 0) {
    throw "The tests of the administrator ended with $LASTEXITCODE"
}

# A probe that did not run proves nothing, and the run counts as successful all the same.
if (Select-String -Path $log, $administratorLog -Pattern '^\s*Skipped ' -Quiet) {
    throw 'Some of these tests did not run'
}

& "$PSScriptRoot/security-windows-service.ps1"
