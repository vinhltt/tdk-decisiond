# Runs a terminal test many times in parallel and shows every run in which typed text got lost.
param([int]$Minutes = 8, [int]$Workers = 4)
$dll = (Get-ChildItem tests/Tdkd.Broker.Tests/bin -Recurse -Filter Tdkd.Broker.Tests.dll | Select-Object -First 1).FullName
$until = (Get-Date).AddMinutes($Minutes)
$results = 1..$Workers | ForEach-Object -Parallel {
    while ((Get-Date) -lt $using:until) {
        $output = & dotnet $using:dll -method 'Tdkd.Broker.Tests.Commands.SetupCommandTests.It_works_in_a_terminal' 2>&1 | Out-String
        [pscustomobject]@{ Code = $LASTEXITCODE; Output = $output }
    }
} -ThrottleLimit $Workers
$red = @($results | Where-Object Code -ne 0)
Write-Host "RUNS $($results.Count), RED $($red.Count)"
$red | Select-Object -First 5 | ForEach-Object { Write-Host '--- red'; Write-Host $_.Output }
exit 0
