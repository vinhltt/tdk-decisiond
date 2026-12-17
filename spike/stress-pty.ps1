# Runs the terminal tests many times and shows every run in which something failed.
param([int]$Minutes = 12, [int]$Workers = 2)
$dll = (Get-ChildItem tests/Tdkd.Broker.Tests/bin -Recurse -Filter Tdkd.Broker.Tests.dll | Select-Object -First 1).FullName
$until = (Get-Date).AddMinutes($Minutes)
$classes = 'Commands.SetupCommandTests', 'Commands.KeyCommandTests', 'Commands.PassphraseCommandTests', 'Commands.LimitCommandTests', 'Commands.EndpointCommandTests', 'Commands.ProfileCommandTests', 'Terminal.UserTerminalTests', 'TestSupport.WindowsPtyTests', 'Hardening.Windows.WindowsLauncherTests'
$arguments = $classes | ForEach-Object { '-class'; "Tdkd.Broker.Tests.$_" }
$results = 1..$Workers | ForEach-Object -Parallel {
    while ((Get-Date) -lt $using:until) {
        $list = $using:arguments
        $output = & dotnet $using:dll @list 2>&1 | Out-String
        [pscustomobject]@{ Code = $LASTEXITCODE; Output = $output }
    }
} -ThrottleLimit $Workers
$red = @($results | Where-Object Code -ne 0)
Write-Host "RUNS $($results.Count), RED $($red.Count)"
Write-Host (($results[0].Output -split "`n" | Where-Object { $_ -match 'Total' }) -join ' ')
$red | Select-Object -First 5 | ForEach-Object { Write-Host '--- red'; Write-Host (($_.Output -split "`n" | Where-Object { $_ -notmatch 'SKIP|Skipped|^\s*$' }) -join "`n") }
exit 0
