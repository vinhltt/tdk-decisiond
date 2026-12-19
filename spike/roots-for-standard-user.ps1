# Does a web request of a user without rights make Windows fetch an authority for the whole computer?
$ErrorActionPreference = 'Stop'
$policy = 'HKLM:\SOFTWARE\Policies\Microsoft\SystemCertificates\AuthRoot'
"DisableRootAutoUpdate at first: $((Get-ItemProperty $policy -ErrorAction SilentlyContinue).DisableRootAutoUpdate)"
if (Test-Path $policy) { Remove-ItemProperty $policy DisableRootAutoUpdate -ErrorAction SilentlyContinue }

function Get-Used { Get-ChildItem Cert:\LocalMachine\Root, Cert:\LocalMachine\AuthRoot | Where-Object Subject -match 'GTS Root|GlobalSign' }
function Show-Used([string]$When) {
    $found = @(Get-Used | ForEach-Object { "$($_.PSParentPath.Split('\')[-1]): $($_.Subject.Split(',')[0])" } | Sort-Object -Unique)
    "$When -> $($found.Count) [$($found -join '; ')]"
}

$script = Join-Path $env:ProgramData 'fetch.ps1'
Set-Content $script @'
param([string]$Out, [string]$Url)
try {
    $answer = Invoke-WebRequest $Url -UseBasicParsing
    "$([Environment]::UserName), elevated $(([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrators')), PowerShell $($PSVersionTable.PSVersion): status $($answer.StatusCode)" > $Out
} catch { "failed: $($_.Exception.Message)" > $Out }
'@

foreach ($shell in 'powershell', 'pwsh') {
    "===== $shell"
    $backup = @(Get-Used)
    Show-Used 'before'
    foreach ($certificate in $backup) { Remove-Item $certificate.PSPath -ErrorAction SilentlyContinue }
    Show-Used 'after they were removed'
    $out = Join-Path $env:PUBLIC "fetch-$shell.txt"
    $process = Start-Process $shell -PassThru -WindowStyle Hidden -WorkingDirectory $env:PUBLIC -LoadUserProfile `
        -Credential (Import-Clixml $env:TDKD_STANDARD_USER_CREDENTIAL) `
        -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $script, $out, 'https://www.google.com'
    $null = $process.Handle
    if (-not $process.WaitForExit(120000)) { $process.Kill(); 'the request did not end' }
    Get-Content $out -ErrorAction SilentlyContinue
    Show-Used 'after the request of the other user'
}
