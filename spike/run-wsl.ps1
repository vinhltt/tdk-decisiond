# Shows on a CI runner what Windows interop gives a user without rights inside WSL, and which facts a program inside can see.
# WSL_ROOTFS is an Alpine root file system that the caller has checked.
$ErrorActionPreference = 'Continue'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'run-wsl.ps1 runs only on a CI runner' }
$env:WSL_UTF8 = '1'
$name = 'sample'

function Invoke-Wsl([string]$Title, [string[]]$Arguments, [int]$Seconds = 150) {
    Write-Host ''
    Write-Host "### $Title"
    $out = New-TemporaryFile; $err = New-TemporaryFile; $in = New-TemporaryFile
    $process = Start-Process wsl.exe -ArgumentList $Arguments -PassThru -NoNewWindow -RedirectStandardOutput $out -RedirectStandardError $err -RedirectStandardInput $in
    $null = $process.Handle
    $code = if ($process.WaitForExit($Seconds * 1000)) { $process.ExitCode } else { $process.Kill($true); "STILL RUNNING after $Seconds s" }
    Get-Content $out, $err | Where-Object { $_ } | ForEach-Object { Write-Host "  $_" }
    Write-Host "  exit = $code"
}

Invoke-Wsl 'version' @('--version')
Invoke-Wsl 'status' @('--status')
Invoke-Wsl 'distributions' @('--list', '--verbose')
New-Item -ItemType Directory -Force C:\wsl | Out-Null
foreach ($version in 2, 1) {
    Invoke-Wsl "import as WSL $version" @('--import', $name, "C:\wsl\$name", $env:WSL_ROOTFS, '--version', $version) 180
    Invoke-Wsl "start as WSL $version" @('-d', $name, '-u', 'root', '--', 'uname', '-a') 120
    if (((wsl.exe -d $name -u root -- id -u) -join '') -match '^0') { Write-Host "  WSL $version works"; break }
    Invoke-Wsl "remove WSL $version" @('--unregister', $name)
}

Invoke-Wsl 'create a user without rights, and a file of root' @('-d', $name, '-u', 'root', '--', 'sh', '-c', '"adduser -D sample; echo sk-sample-of-root > /root/secret; chmod 600 /root/secret; ls -l /root/secret"')
$tools = wsl.exe -d $name -u root -- wslpath -a ((Resolve-Path spike).Path.Replace('\', '/'))
Invoke-Wsl 'facts and attack with interop as it is by default' @('-d', $name, '-u', 'sample', '--', 'sh', "$tools/wsl-inside.sh", $name)
if ($env:TDKD_LINUX_CLIENT) {
    $client = wsl.exe -d $name -u root -- wslpath -a ((Resolve-Path $env:TDKD_LINUX_CLIENT).Path.Replace('\', '/'))
    Invoke-Wsl 'prepare tdkd' @('-d', $name, '-u', 'root', '--', 'sh', '-c', """cp '$client' /usr/local/bin/tdkd; chmod 755 /usr/local/bin/tdkd""")
    Invoke-Wsl 'tdkd status with interop' @('-d', $name, '-u', 'sample', '--', '/usr/local/bin/tdkd', 'status')
}

Invoke-Wsl 'turn interop off' @('-d', $name, '-u', 'root', '--', 'sh', '-c', '"printf ''[interop]\nenabled = false\n'' > /etc/wsl.conf; cat /etc/wsl.conf"')
Invoke-Wsl 'stop' @('--terminate', $name)
Start-Sleep -Seconds 9
Invoke-Wsl 'facts and attack with interop turned off' @('-d', $name, '-u', 'sample', '--', 'sh', "$tools/wsl-inside.sh", $name)
if ($env:TDKD_LINUX_CLIENT) {
    Invoke-Wsl 'tdkd status without interop' @('-d', $name, '-u', 'sample', '--', '/usr/local/bin/tdkd', 'status')
}
Invoke-Wsl 'stop the virtual machine, not only the distribution' @('--shutdown')
Start-Sleep -Seconds 9
Invoke-Wsl 'facts and attack with interop turned off, after the shutdown' @('-d', $name, '-u', 'sample', '--', 'sh', "$tools/wsl-inside.sh", $name)
if ($env:TDKD_LINUX_CLIENT) {
    Invoke-Wsl 'tdkd status without interop, after the shutdown' @('-d', $name, '-u', 'sample', '--', '/usr/local/bin/tdkd', 'status')
}
Invoke-Wsl 'remove' @('--unregister', $name)
exit 0
