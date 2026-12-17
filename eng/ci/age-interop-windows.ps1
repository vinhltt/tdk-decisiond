# Exchanges vault files with the age command line tool on Windows. Runs in CI from the repo root. TDKD_BIN_DIR names the folder
# with the published programs.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# The file is compared with a fixed checksum, so a changed release is noticed and not run.
$version = '1.3.2'
$checksum = 'f48d8f8f9ebe903ab5027ed067652f2cc1db94bc206976430133b905dcd8e8c7'
$folder = Join-Path ([IO.Path]::GetTempPath()) "tdkd-age-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $folder | Out-Null
try {
    $archive = Join-Path $folder 'age.zip'
    Invoke-WebRequest "https://github.com/FiloSottile/age/releases/download/v$version/age-v$version-windows-amd64.zip" -OutFile $archive
    if ((Get-FileHash -Algorithm SHA256 $archive).Hash -ne $checksum) {
        throw "age $version has another checksum than expected"
    }

    Expand-Archive $archive $folder
    $env:PATH = "$(Join-Path $folder 'age');$env:PATH"
    age --version

    # The vault code on its own, and then a vault that the published broker wrote.
    $env:TDKD_REQUIRE_AGE = '1'
    foreach ($project in 'Tdkd.Vault.Tests', 'Tdkd.E2E.Tests') {
        dotnet test "tests/$project" --filter Category=AgeInterop --logger 'console;verbosity=normal' `
            --blame-hang-timeout 5m --blame-hang-dump-type none -- RunConfiguration.TreatNoTestsAsError=true
        if ($LASTEXITCODE -ne 0) {
            exit $LASTEXITCODE
        }
    }
}
finally {
    Remove-Item -Recurse -Force $folder
}
