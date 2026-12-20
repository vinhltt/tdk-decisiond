# Security tests of the Windows service. Runs in CI from the repo root as an administrator. TDKD_BIN_DIR names the folder with
# the published programs. TDKD_STANDARD_USER_CREDENTIAL names the credential of a user without administrator rights; see
# create-standard-user.ps1.
#
# The tests install the service for real. The standard user plays the agent, and an administrator whose programs run without
# administrator rights, as they do for anybody who has not confirmed that, plays the agent of a user with such an account.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# It adds an account, a service and programs, which is acceptable only on a machine that is thrown away afterwards.
if ($env:GITHUB_ACTIONS -ne 'true') {
    throw 'security-windows-service.ps1 runs only on a CI runner'
}

$programs = (Resolve-Path $env:TDKD_BIN_DIR).Path
$name = 'tdkd-admin'
$password = ConvertTo-SecureString -AsPlainText -Force (
    'aA1!' + [System.Security.Cryptography.RandomNumberGenerator]::GetHexString(40))
New-LocalUser -Name $name -Password $password -PasswordNeverExpires | Out-Null
try {
    # By well-known identifiers, because group names are localized.
    Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $name
    Add-LocalGroupMember -SID 'S-1-5-32-544' -Member $name
    $credentialFile = Join-Path $env:RUNNER_TEMP 'administrator-credential.xml'
    [System.Management.Automation.PSCredential]::new("$env:COMPUTERNAME\$name", $password) | Export-Clixml $credentialFile

    # The other users cannot enter the folder with the checkout, and the tests run some helpers as them.
    dotnet build tests/Tdkd.E2E.Tests -warnaserror
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build ended with $LASTEXITCODE"
    }

    $copy = Join-Path $env:ProgramData "tdkd-service-$([guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory $copy | Out-Null
    Copy-Item tdk-decisiond.slnx $copy
    Copy-Item -Recurse tests/Tdkd.E2E.Tests/bin/Debug/net10.0 "$copy/tests"

    $env:TDKD_BIN_DIR = $programs
    $env:TDKD_SERVICE_TESTS = '1'
    $env:TDKD_REQUIRE_SECURITY_TOOLS = '1'
    $env:TDKD_ADMINISTRATOR_CREDENTIAL = $credentialFile
    $log = Join-Path $copy 'tests.log'
    $failed = @()
    foreach ($run in @(
            @("$copy/tests/Tdkd.E2E.Tests.dll", 'FullyQualifiedName~.WindowsService.'),
            @('tests/Tdkd.Broker.Tests', 'FullyQualifiedName~.WindowsServiceUpdateTests.'))) {
        # A test that makes no progress for five minutes is stopped and named.
        dotnet test $run[0] --filter $run[1] --logger 'console;verbosity=normal' `
            --blame-hang-timeout 5m --blame-hang-dump-type none -- RunConfiguration.TreatNoTestsAsError=true |
            Tee-Object -Append $log
        if ($LASTEXITCODE -ne 0) {
            $failed += $run[1]
        }
    }

    if ($failed) {
        throw "Some tests failed: $failed"
    }

    # A test that did not run proves nothing, and the run counts as successful all the same.
    if (Select-String -Path $log -Pattern '^\s*Skipped ' -Quiet) {
        throw 'Some of these tests did not run'
    }
}
finally {
    Remove-LocalUser -Name $name
    Remove-Item -ErrorAction SilentlyContinue (Join-Path $env:RUNNER_TEMP 'administrator-credential.xml')
}
