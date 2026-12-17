# Alternates between the two checkouts, so that both see the same machine at about the same time.
$ErrorActionPreference = 'Continue'
$method = 'Tdkd.Vault.Tests.Storage.VaultFilesTests.Processes_that_save_at_the_same_time_lose_nothing'

Write-Host '### does the name of a file disappear for a moment while another process replaces it'
$folder = New-Item -ItemType Directory (Join-Path $env:RUNNER_TEMP ([guid]::NewGuid().ToString('N')))
$file = Join-Path $folder 'vault.age'
Set-Content $file 'sample'
$writer = Start-Process pwsh -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-Command', "
  for (`$i = 0; `$i -lt 4000; `$i++) {
    [IO.File]::WriteAllText('$file.tmp', 'sample')
    try { [IO.File]::Replace('$file.tmp', '$file', [NullString]::Value) } catch { }
  }"
$null = $writer.Handle
$asked = 0; $missing = 0; $openMissing = 0
while (-not $writer.HasExited) {
    for ($i = 0; $i -lt 500; $i++) {
        $asked++
        if (-not [IO.File]::Exists($file)) { $missing++ }
        try { [IO.File]::OpenRead($file).Dispose() } catch [IO.FileNotFoundException] { $openMissing++ } catch { }
    }
}
Write-Host "  asked $asked times, File.Exists said no $missing times, opening found no file $openMissing times"
Write-Host "  control, nobody replaces the file: missing = $(@(1..20000 | Where-Object { -not [IO.File]::Exists($file) }).Count) of 20000"

function Invoke-Rounds([string]$Title, [int]$Rounds) {
    Write-Host "### $Title"
    $red = @{ before = 0; after = 0 }; $messages = @()
    for ($round = 1; $round -le $Rounds; $round++) {
        foreach ($side in 'before', 'after') {
            $dll = (Get-ChildItem "$side/tests/Tdkd.Vault.Tests/bin" -Recurse -Filter Tdkd.Vault.Tests.dll | Select-Object -First 1).FullName
            $output = & dotnet $dll -method $method 2>&1 | Out-String
            $code = $LASTEXITCODE
            if ($round -eq 1) { Write-Host "  first output of $side, exit $($code): $(($output -split "`n" | Where-Object { $_ -match 'Total' }) -join ' ')" }
            if ($code -ne 0) {
                $red[$side]++
                $messages += "--- $side, round $round"
                $messages += ($output -split "`n" | Where-Object { $_ -match 'Exception|VaultError|at Tdkd|no vault|Assert|Expected|Actual' } | Select-Object -First 14)
            }
        }
    }

    Write-Host "  RED before = $($red.before) of $Rounds, after = $($red.after) of $Rounds"
    $messages | Select-Object -First 60 | ForEach-Object { Write-Host "    $($_.Trim())" }
}

Invoke-Rounds 'alone' 40
$load = 1..([Environment]::ProcessorCount) | ForEach-Object { Start-Process pwsh -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-Command', 'while ($true) { $null = 1 }' }
Invoke-Rounds 'with every processor busy' 30
$load | Stop-Process -Force
exit 0
