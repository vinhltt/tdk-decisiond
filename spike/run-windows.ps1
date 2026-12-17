# Runs one group of experiments on a Windows CI runner and prints what every program found out. It never stops at a failed
# experiment: a result that nobody expected is a result too.
param([Parameter(Mandatory)][string]$Part)

$ErrorActionPreference = 'Continue'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'run-windows.ps1 runs only on a CI runner' }

$Spike = 'C:\spike'
$Exe = "$Spike\bin\spike.exe"
$Drop = "$Spike\drop"
$Data = "$env:ProgramData\tdkd"
$ServiceExe = "$env:ProgramFiles\tdkd\spike.exe"
$OtherAdmin = "$env:RUNNER_TEMP\other-admin.xml"

# A DLL that is no DLL would otherwise open a message box that nobody closes. Child processes inherit the mode.
Add-Type -Namespace Spike -Name ErrorMode -MemberDefinition '[DllImport("kernel32")] public static extern uint SetErrorMode(uint mode);'
[void][Spike.ErrorMode]::SetErrorMode(3)

function Write-Title([string]$Text) { Write-Host ''; Write-Host "### $Text" }

function New-Out { Join-Path $Drop ('{0}.txt' -f [guid]::NewGuid().ToString('N')) }

function Show-File([string]$Path, [string]$Prefix = '  ') {
    if (Test-Path $Path) { Get-Content $Path | ForEach-Object { Write-Host "$Prefix$_" } } else { Write-Host "$($Prefix)NO RESULT FILE" }
}

function Start-Experiment([string]$As, [string[]]$Arguments, [string]$Program, [string]$Directory, [string]$Out) {
    $list = @(@($Arguments[0], '--out', $Out) + @($Arguments | Select-Object -Skip 1) | ForEach-Object { if ("$_".Contains(' ')) { '"{0}"' -f $_ } else { "$_" } })
    $start = @{ FilePath = $Program; ArgumentList = $list; WorkingDirectory = $Directory; PassThru = $true; WindowStyle = 'Hidden' }
    if ($As -ne 'admin') {
        $start.Credential = Import-Clixml $(if ($As -eq 'standard') { $env:TDKD_STANDARD_USER_CREDENTIAL } else { $OtherAdmin })
        $start.LoadUserProfile = $true
    }
    $process = Start-Process @start
    $null = $process.Handle # Without it, the exit code is lost.
    $process
}

function Show-Result([string]$Out, $Process, [int]$Seconds) {
    $code = 'no process'
    if ($Process) {
        if ($Process.WaitForExit($Seconds * 1000)) { $code = '{0} (0x{0:X8})' -f $Process.ExitCode }
        else { $code = "STILL RUNNING after $Seconds s, killed"; try { $Process.Kill($true) } catch { } }
    }
    Show-File $Out
    Write-Host "  exit = $code"
}

function Invoke-Experiment([string]$As, [string]$Title, [string[]]$Arguments, [int]$Seconds = 60, [string]$Program = $Exe, [string]$Directory = $Spike) {
    Write-Title "[$As] $Title"
    $out = New-Out
    try { $process = Start-Experiment $As $Arguments $Program $Directory $out } catch { Write-Host "  START FAILED: $_"; return }
    Show-Result $out $process $Seconds
}

function Start-Background([string]$As, [string[]]$Arguments) {
    $out = New-Out
    [pscustomobject]@{ Out = $out; Process = (Start-Experiment $As $Arguments $Exe $Spike $out) }
}

function Stop-Background([string]$Title, $Background, [int]$Seconds) {
    Write-Title "log of $Title"
    Show-Result $Background.Out $Background.Process $Seconds
}

function Wait-Line([string]$Path, [string]$Pattern, [int]$Seconds = 15) {
    for ($i = 0; $i -lt $Seconds * 10; $i++) {
        if ((Test-Path $Path) -and (Select-String -Path $Path -Pattern $Pattern -Quiet)) { return }
        Start-Sleep -Milliseconds 100
    }
    Write-Host "  '$Pattern' did not appear within $Seconds s"
}

function Show-ServiceLog { Write-Title 'log of the service'; Show-File "$Drop\service.txt" }

function Invoke-Setup {
    New-Item -ItemType Directory -Force "$Spike\bin", $Drop, "$Spike\search" | Out-Null
    icacls $Spike /inheritance:r /grant '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' | Out-Null
    icacls $Drop /grant '*S-1-1-0:(OI)(CI)M' | Out-Null
    Copy-Item artifacts\spike\spike.exe $Exe
    Copy-Item artifacts\spike-system-imports\spike.exe "$Spike\bin\spike-system-imports.exe"
    Copy-Item artifacts\spike-direct\spike.exe "$Spike\bin\spike-direct.exe"

    # The runner itself has a full token without any elevation. Other administrators get a reduced one, like on a real machine.
    if (-not (Test-Path $OtherAdmin)) {
        $password = ConvertTo-SecureString -AsPlainText -Force ('aA1!' + [System.Security.Cryptography.RandomNumberGenerator]::GetHexString(40))
        New-LocalUser -Name 'spike-admin' -Password $password | Out-Null
        Add-LocalGroupMember -SID 'S-1-5-32-544' -Member 'spike-admin'
        [System.Management.Automation.PSCredential]::new("$env:COMPUTERNAME\spike-admin", $password) | Export-Clixml $OtherAdmin
    }

    Write-Title 'configuration of the runner'
    $os = Get-CimInstance Win32_OperatingSystem
    Write-Host "  system = $($os.Caption) $($os.Version), image $env:ImageOS $env:ImageVersion"
    $policies = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
    Write-Host "  EnableLUA = $($policies.EnableLUA), ConsentPromptBehaviorAdmin = $($policies.ConsentPromptBehaviorAdmin)"
    Write-Host "  SafeDllSearchMode = '$((Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager').SafeDllSearchMode)' (empty means on)"
    Write-Host "  LSA RunAsPPL = '$((Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Lsa').RunAsPPL)'"
    Write-Host "  Defender real-time protection = $((Get-MpComputerStatus -ErrorAction SilentlyContinue).RealTimeProtectionEnabled)"
    Write-Host "  PowerShell = $($PSVersionTable.PSVersion)"
    whoami /priv | Select-String 'SeDebug|SeImpersonate|SeAssignPrimary|SeTcb|SeIncreaseQuota' | ForEach-Object { Write-Host "  $($_.Line.Trim())" }
}

function Invoke-Users {
    Invoke-Experiment admin 'who the runner is' @('whoami')
    Invoke-Experiment standard 'CreateProcessWithLogonW through Start-Process -Credential' @('whoami')

    Invoke-Experiment reduced-admin 'an administrator without elevation' @('whoami')

    Write-Title '[standard] scheduled task with a password'
    $credential = Import-Clixml $env:TDKD_STANDARD_USER_CREDENTIAL
    $out = New-Out
    try {
        $action = New-ScheduledTaskAction -Execute $Exe -Argument "whoami --out $out" -WorkingDirectory $Spike
        Register-ScheduledTask -TaskName 'spike-standard' -Action $action -User $credential.UserName -Password $credential.GetNetworkCredential().Password -RunLevel Limited -ErrorAction Stop | Out-Null
        Start-ScheduledTask -TaskName 'spike-standard'
        Wait-Line $out '^console'
        Write-Host "  last result = $('0x{0:X8}' -f (Get-ScheduledTaskInfo -TaskName 'spike-standard').LastTaskResult)"
    } catch { Write-Host "  FAILED: $_" }
    Show-File $out
    Unregister-ScheduledTask -TaskName 'spike-standard' -Confirm:$false -ErrorAction SilentlyContinue

    Invoke-Experiment admin 'crypto and the real vault' @('check')
    Invoke-Experiment standard 'crypto and the real vault' @('check')
}

function Invoke-Variants {
    $system32 = '1000000000000000'; $noRemote = '10000000000000'; $noExtensions = '100000000'
    $variants = [ordered]@{
        'nothing' = @(); 'lists of the child' = @('--child-lists'); 'default list' = @('--default-list')
        'own process list' = @('--own-process'); 'own thread list' = @('--own-thread')
        'prefer System32' = @('--mitigations', $system32); 'no remote images' = @('--mitigations', $noRemote); 'no extension points' = @('--mitigations', $noExtensions)
        'clean environment' = @('--clean'); 'default list and lists of the child' = @('--default-list', '--child-lists')
        'default list and lists of the child, detached' = @('--default-list', '--child-lists', '--detached')
        'everything but the own lists' = @('--default-list', '--child-lists', '--clean', '--mitigations', '1010000100000000')
        'everything' = @('--own-process', '--own-thread', '--default-list', '--child-lists', '--clean', '--mitigations', '1010000100000000')
    }
    foreach ($name in $variants.Keys) { Invoke-Experiment standard "create a process with: $name" (@('launch-variant') + $variants[$name]) 20 }
}

function Invoke-SameUser {
    $folder = "$Drop\same-standard"
    New-Item -ItemType Directory -Force $folder, "$Drop\same-admin" | Out-Null
    Invoke-Experiment standard 'attacks on a broker of the same user' @('same-user-suite', '--folder', $folder) 240

    foreach ($arm in 'strict', 'unprotected') {
        if (-not (Test-Path "$folder\launched-$arm.pid")) { Write-Host "  no launched process of arm $arm"; continue }
        $target = Get-Content "$folder\launched-$arm.pid"
        $truth = "$(Get-Content "$folder\launched-$arm.name").truth"
        $probe = @('probe', '--pid', $target, '--truth', $truth)
        Invoke-Experiment admin "attack on the launched process ($arm) of the standard user, without SeDebugPrivilege" $probe
        Invoke-Experiment admin "attack on the launched process ($arm) of the standard user, with SeDebugPrivilege" ($probe + '--debug-privilege')
        Stop-Process -Id $target -Force -ErrorAction SilentlyContinue
    }

    New-Item -ItemType Directory -Force "$Drop\same-reduced" | Out-Null
    Invoke-Experiment reduced-admin 'attacks on a broker of the same user, an administrator without elevation' @('same-user-suite', '--folder', "$Drop\same-reduced") 240
    Invoke-Experiment admin 'attacks on a broker of the same user, who is an administrator' @('same-user-suite', '--folder', "$Drop\same-admin") 240
    Get-Process spike -ErrorAction SilentlyContinue | Stop-Process -Force
}

function Invoke-Service {
    Invoke-Experiment standard 'take the data folder and the program folder before the installation' @('files', '--create-folder', "$Data,$env:ProgramFiles\tdkd")
    Invoke-Experiment admin 'create the protected folder where the standard user was first' @('protect-folder', '--path', $Data)
    Remove-Item -Recurse -Force $Data -ErrorAction SilentlyContinue

    New-Item -ItemType Directory -Force "$env:ProgramFiles\tdkd" | Out-Null
    Copy-Item $Exe $ServiceExe
    Invoke-Experiment admin 'install the service' @('service-install', '--service-out', "$Drop\service.txt", '--truth', "$Drop\service.truth") -Program $ServiceExe
    Write-Host "  default list of the service = $((sc.exe sdshow tdkd-broker) -join '')"
    sc.exe qc tdkd-broker | Select-String 'BINARY_PATH_NAME|SERVICE_START_NAME' | ForEach-Object { Write-Host "  $($_.Line.Trim())" }
    Invoke-Experiment admin 'provision' @('provision') -Program $ServiceExe
    $sid = ((sc.exe showsid tdkd-broker) | Select-String 'S-1-5-80-\S+').Matches[0].Value

    Write-Title 'the standard user takes the pipe name first'
    $squatter = Start-Background standard @('pipe-squat', '--name', 'tdkd-broker', '--seconds', '25')
    Wait-Line $squatter.Out 'squat.create'
    Start-Service tdkd-broker -ErrorAction Continue
    Wait-Line "$Drop\service.txt" 'service.pipe'
    Show-ServiceLog
    Invoke-Experiment standard 'client that does not check the server' @('pipe-connect', '--name', 'tdkd-broker')
    Invoke-Experiment standard 'client that expects the account of the service' @('pipe-connect', '--name', 'tdkd-broker', '--expect-owner', $sid)
    Stop-Background 'the squatter' $squatter 30
    Stop-Service tdkd-broker -ErrorAction Continue
    Remove-Item "$Drop\service.txt"

    Start-Service tdkd-broker -ErrorAction Continue
    Wait-Line "$Drop\service.txt" 'service.pipe'
    $servicePid = (Get-CimInstance Win32_Service -Filter "Name='tdkd-broker'").ProcessId
    Write-Host "  pid of the service = $servicePid"
    foreach ($as in 'standard', 'admin') {
        Invoke-Experiment $as 'connect to the service' @('pipe-connect', '--name', 'tdkd-broker', '--expect-owner', $sid)
        Invoke-Experiment $as 'rights on the service' @('service-rights')
    }
    Invoke-Experiment standard 'join the pipe of the running service' @('pipe-squat', '--name', 'tdkd-broker', '--join', '--seconds', '3')
    $probe = @('probe', '--pid', $servicePid, '--truth', "$Drop\service.truth")
    Invoke-Experiment standard 'probe the memory of the service' ($probe + '--reopen')
    Invoke-Experiment reduced-admin 'probe the memory of the service, administrator without elevation' ($probe + '--debug-privilege')
    Invoke-Experiment admin 'probe the memory of the service without SeDebugPrivilege' $probe
    Invoke-Experiment admin 'probe the memory of the service with SeDebugPrivilege' ($probe + '--debug-privilege')
    Show-ServiceLog

    # The same content in a folder without a list of its own shows that the read test works.
    $control = "$env:ProgramData\sample-control"
    New-Item -ItemType Directory -Force $control | Out-Null
    Copy-Item "$Drop\service.truth" "$Data\sentinel.txt"
    Copy-Item "$Drop\service.truth" "$control\sentinel.txt"
    $reads = "$Data\sentinel.txt,$Data\vault.age,$Data\identity.machine,$control\sentinel.txt"
    $writes = "$Data\planted.txt,$Data\vault.age,$env:ProgramFiles\tdkd\version.dll,$control\planted.txt"
    foreach ($as in 'standard', 'admin') {
        Invoke-Experiment $as 'files of the service' @('files', '--list', $Data, '--read', $reads, '--write', $writes, '--truth', "$Drop\service.truth")
    }
    Remove-Item "$env:ProgramFiles\tdkd\version.dll", "$Data\planted.txt" -ErrorAction SilentlyContinue

    Write-Title 'restart of the service'
    Remove-Item "$Drop\service.txt"
    Restart-Service tdkd-broker -ErrorAction Continue
    Wait-Line "$Drop\service.txt" 'service.pipe'
    Show-ServiceLog
    $copies = "$Drop\copies"
    New-Item -ItemType Directory -Force $copies | Out-Null
    Copy-Item "$Data\identity.*" $copies
    foreach ($as in 'standard', 'admin') {
        Invoke-Experiment $as 'unwrap copies of the wrapped identity' @('unwrap-copy', '--folder', $copies)
    }
    Stop-Service tdkd-broker
    sc.exe delete tdkd-broker | Out-Null
}

function Invoke-Pipes {
    Invoke-Experiment admin 'does UseKestrelCore bring the pipe transport' @('pipe-registration')

    $server = Start-Background admin @('pipe-serve', '--name', 'spike-private', '--seconds', '40')
    Wait-Line $server.Out 'serve.start'
    Invoke-Experiment standard 'pipe that lists only its own account' @('pipe-connect', '--name', 'spike-private')
    Invoke-Experiment admin 'pipe that lists only its own account' @('pipe-connect', '--name', 'spike-private')
    Invoke-Experiment standard 'a name that nobody serves' @('pipe-connect', '--name', 'spike-nobody')
    Invoke-Experiment admin 'end the server' @('pipe-connect', '--name', 'spike-private', '--path', '/lock')
    Stop-Background 'the private server' $server 10

    foreach ($users in 'read-write', 'read-write-create') {
        $server = Start-Background admin @('pipe-serve', '--name', "spike-$users", '--users', $users, '--seconds', '30')
        Wait-Line $server.Out 'serve.start'
        $squatter = Start-Background standard @('pipe-squat', '--name', "spike-$users", '--join', '--seconds', '12')
        Wait-Line $squatter.Out 'squat.create'
        Invoke-Experiment standard "eight clients while a standard user joins a pipe with '$users'" @('pipe-connect', '--name', "spike-$users", '--times', '8')
        Stop-Background "the squatter that joined '$users'" $squatter 20
        Stop-Process -Id $server.Process.Id -Force -ErrorAction SilentlyContinue
    }

    $credential = Import-Clixml $env:TDKD_STANDARD_USER_CREDENTIAL
    foreach ($network in 'open', 'refused') {
        $options = @('pipe-serve', '--name', "spike-network-$network", '--users', 'read-write', '--seconds', '25')
        if ($network -eq 'refused') { $options += '--refuse-network' }
        $server = Start-Background admin $options
        Wait-Line $server.Out 'serve.start'
        foreach ($name in '.', '127.0.0.1') {
            Invoke-Experiment admin "network $network, through server name $name" @('pipe-connect', '--name', "spike-network-$network", '--server', $name)
        }
        # With another account the connection is a real network logon, as from another machine.
        New-SmbMapping -RemotePath '\\localhost\IPC$' -UserName $credential.UserName -Password $credential.GetNetworkCredential().Password -ErrorAction Continue | Out-Null
        Invoke-Experiment admin "network $network, through a network logon" @('pipe-connect', '--name', "spike-network-$network", '--server', 'localhost')
        Remove-SmbMapping -RemotePath '\\localhost\IPC$' -Force -ErrorAction SilentlyContinue
        Write-Title 'log of the server'
        Select-String -Path $server.Out -Pattern 'accepted.client-account-by' | ForEach-Object { Write-Host "  $($_.Line)" }
        Stop-Process -Id $server.Process.Id -Force -ErrorAction SilentlyContinue
    }
}

function Invoke-Console {
    foreach ($as in 'admin', 'standard') {
        Invoke-Experiment $as 'which programs have a console' @('console-matrix') 90
        Invoke-Experiment $as 'the console of a terminal' @('pty', '--', $Exe, 'console')
        [IO.File]::WriteAllText("$Drop\typed.txt", 'sk-sample-typed-' + [guid]::NewGuid().ToString('N'))
        $pty = @('pty', '--wait', 'passphrase', '--type-file', "$Drop\typed.txt", '--', $Exe, 'prompt')
        Invoke-Experiment $as 'prompt without echo' ($pty + @('--out', "$Drop\prompt-$as.txt"))
        Show-File "$Drop\prompt-$as.txt" '  inner: '
        Invoke-Experiment $as 'prompt with echo' ($pty + '--echo')
    }
    foreach ($length in 1000, 4094, 4096, 5000, 12000) {
        $inner = "$Drop\long-$length.txt"
        Invoke-Experiment admin "a line of $length characters" @('pty', '--wait', 'passphrase', '--type-length', $length, '--timeout', '10000', '--', $Exe, 'prompt', '--out', $inner) 40
        Show-File $inner '  inner: '
    }

    # A shell that captures the output of the launcher waits until everybody has closed it.
    $script = "$Spike\bin\capture.ps1"
    Set-Content $script ('$x = & ' + $Exe + ' unlock --name spike-capture --seconds 25; Write-Host ("captured lines: " + @($x).Count)')
    Invoke-Experiment admin 'launcher whose output is captured by a shell' @('pty', '--wait', 'passphrase', '--type-file', "$Drop\typed.txt", '--timeout', '40000', '--', 'powershell.exe', '-NoProfile', '-File', $script) 60
    Invoke-Experiment admin 'the launched process serves after that' @('pipe-connect', '--name', 'spike-capture')
    Invoke-Experiment admin 'lock it' @('pipe-connect', '--name', 'spike-capture', '--path', '/lock')
}

function Test-Start([string]$Program, [string]$Argument, [string]$Place, [string]$Library) {
    # Returns nothing when the program ignores the file, and its failure otherwise.
    $folder = "$Spike\search\$([guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory "$folder\program", "$folder\current" | Out-Null
    Copy-Item $Program "$folder\program\program.exe"
    if ($Library) { Set-Content "$folder\$Place\$Library" 'This is no library.' }
    $process = Start-Process "$folder\program\program.exe" -ArgumentList $Argument -WorkingDirectory "$folder\current" -PassThru -WindowStyle Hidden
    $null = $process.Handle
    if (-not $process.WaitForExit(10000)) { $process.Kill(); return 'hangs' }
    if ($process.ExitCode -ne 0) { return ('0x{0:X8}' -f $process.ExitCode) }
}

function Invoke-Libraries {
    Write-Title 'libraries that the programs name in their import tables'
    $vs = & "$([Environment]::GetFolderPath('ProgramFilesX86'))\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -property installationPath
    $dumpbin = (Get-ChildItem "$vs\VC\Tools\MSVC\*\bin\Hostx64\x64\dumpbin.exe" | Select-Object -Last 1).FullName
    $key = Get-Item 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\KnownDLLs'
    $known = $key.Property | ForEach-Object { $key.GetValue($_) }
    Write-Host "  KnownDLLs = $($known -join ' ')"
    $programs = [ordered]@{
        'tdkd-broker.exe' = 'artifacts\win-x64\tdkd-broker.exe'; 'tdkd.exe' = 'artifacts\win-x64\tdkd.exe'
        'spike.exe' = $Exe; 'spike-system-imports.exe' = "$Spike\bin\spike-system-imports.exe"; 'spike-direct.exe' = "$Spike\bin\spike-direct.exe"
    }
    $imports = @{}
    foreach ($name in $programs.Keys) {
        $text = & $dumpbin /nologo /dependents $programs[$name]
        $imports[$name] = @($text | Where-Object { $_ -match '^\s+\S+\.dll\s*$' } | ForEach-Object { $_.Trim() })
        Write-Host "  $name = $($imports[$name] -join ' ')"
        Write-Host "    delay load section = $([bool]($text -match 'delay load'))"
        Write-Host "    not in KnownDLLs = $(@($imports[$name] | Where-Object { $_ -notmatch '^(api|ext)-ms-' -and $known -notcontains $_ }) -join ' ')"
        $load = & $dumpbin /nologo /loadconfig $programs[$name] | Select-String 'Dependent Load Flag'
        Write-Host "    $(($load | Out-String).Trim())"
    }

    Write-Title 'a file that is no library, under the name of one import'
    foreach ($name in 'tdkd-broker.exe', 'spike-direct.exe') {
        $argument = if ($name -eq 'tdkd-broker.exe') { '--version' } else { 'console' }
        Write-Host "  $name without such a file = '$(Test-Start $programs[$name] $argument 'program' '')' (empty means that it runs)"
        foreach ($place in 'program', 'current') {
            $picked = @(); $ignored = @()
            foreach ($library in $imports[$name] | Where-Object { $_ -notmatch '^(api|ext)-ms-' }) {
                $failure = Test-Start $programs[$name] $argument $place $library
                if ($failure) { $picked += "$library ($failure)" } else { $ignored += $library }
            }
            Write-Host "  $name, in the $place folder: PICKED UP = $($picked -join ', ')"
            Write-Host "    ignored = $($ignored -join ' ')"
        }
    }

    Write-Title '[admin] libraries in use after real work'
    $work = New-Out
    Show-Result $work (Start-Experiment admin @('work') $Exe $Spike $work) 60
    $line = (Select-String -Path $work -Pattern '^work.system-modules = (.*)$').Matches[0].Groups[1].Value
    $modules = $line.Split(' ') | Where-Object { $_ -match '\.dll$' -and $_ -notmatch '^(ntdll|kernel32|kernelbase|ucrtbase)\.dll$' }
    foreach ($variant in 'plain', 'direct', 'direct+system-folder-only', 'direct+prefer-system-images', 'direct+both', 'direct+mitigated') {
        $program = if ($variant -match 'direct') { 'spike-direct.exe' } else { 'spike.exe' }
        [string[]]$options = if ($variant -match 'mitigated') { 'mitigated', '--', 'work' } else { 'work' }
        if ($variant -match 'system-folder-only|both') { $options += '--system-folder-only' }
        if ($variant -match 'prefer-system-images|both') { $options += '--prefer-system-images' }
        foreach ($place in 'program folder') {
            $folder = "$Spike\search\$([guid]::NewGuid().ToString('N'))"
            New-Item -ItemType Directory "$folder\program", "$folder\planted" | Out-Null
            Copy-Item "$Spike\bin\$program" "$folder\program\program.exe"
            $target = if ($place -eq 'program folder') { "$folder\program" } else { "$folder\planted" }
            foreach ($module in $modules) { Copy-Item "$env:SystemRoot\System32\$module" $target -ErrorAction SilentlyContinue }
            $directory = if ($place -eq 'current folder') { "$folder\planted" } else { $Spike }
            $path = $env:PATH
            if ($place -eq 'PATH') { $env:PATH = "$folder\planted;$path" }
            Invoke-Experiment admin "copies of $(@($modules).Count) libraries in: $place; program: $variant" $options 60 "$folder\program\program.exe" $directory
            $env:PATH = $path
        }
    }
}

function Invoke-Settings {
    Invoke-Experiment admin 'settings without variables' @('settings')
    $variables = @{
        DOTNET_gcServer = '1'; DOTNET_GCHeapHardLimit = '10000000'; DOTNET_SYSTEM_NET_DISABLEIPV6 = '1'; HTTP_PROXY = 'http://127.0.0.1:18080'
        HTTPS_PROXY = 'http://127.0.0.1:18080'; ALL_PROXY = 'http://127.0.0.1:18080'; SSLKEYLOGFILE = "$Drop\tls-keys.txt"
        DOTNET_EnableDiagnostics = '1'; DOTNET_DiagnosticPorts = 'spike-diagnostics'
    }
    foreach ($name in $variables.Keys) { Set-Item "env:$name" $variables[$name] }
    Invoke-Experiment admin 'settings with variables' @('settings', '--proxy-port', '18080')
    Write-Host "  key log file after the handshake = $(Test-Path "$Drop\tls-keys.txt")"
    foreach ($name in @($variables.Keys | Where-Object { $_ -ne 'SSLKEYLOGFILE' })) { Remove-Item "env:$name" }
    # Python uses OpenSSL and honors the variable, so the check above can find such a file.
    python -c "import urllib.request; urllib.request.urlopen('https://github.com').read(1)"
    Write-Host "  key log file after Python (control) = $(Test-Path "$Drop\tls-keys.txt")"
    $pipes = [IO.Directory]::GetFiles('\\.\pipe\')
    Write-Host "  diagnostics pipe of this PowerShell, which has a normal runtime (control) = $([bool]($pipes -match "dotnet-diagnostic-$PID"))"
    Remove-Item env:SSLKEYLOGFILE

    $env:DOTNET_GCName = 'planted-gc.dll'
    Invoke-Experiment admin 'a collector library, named by a variable, that does not exist' @('settings')
    Remove-Item env:DOTNET_GCName
}

function Invoke-Trust {
    Invoke-Experiment admin 'authorities for the real hosts' @('roots') 90
    Invoke-Experiment admin 'an authority that an administrator added for the machine (control)' @('plant-root', '--how', 'machine') 60
    Invoke-Experiment standard 'an authority that a program of the user wrote into the registry' @('plant-root', '--how', 'registry') 60
    Invoke-Experiment standard 'an authority that a program of the user added, and it answered the question itself' @('plant-root', '--how', 'answered-dialog') 60
    # The image turns the download of roots off. An ordinary machine has it on, so it is on for this one experiment.
    $key = 'HKLM:\SOFTWARE\Policies\Microsoft\SystemCertificates\AuthRoot'
    Write-Host "  DisableRootAutoUpdate of the image = '$((Get-ItemProperty $key -ErrorAction SilentlyContinue).DisableRootAutoUpdate)'"
    Set-ItemProperty $key -Name DisableRootAutoUpdate -Value 0
    Restart-Service CryptSvc -Force
    Invoke-Experiment admin 'take the roots these hosts use away for a moment, as on a new machine' @('roots', '--without-used') 200
    Set-ItemProperty $key -Name DisableRootAutoUpdate -Value 1
    Invoke-Experiment admin 'authorities for the real hosts after that' @('roots') 90
}

function Invoke-Crash {
    $key = 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps'
    New-Item -Path $key -Force | Out-Null
    New-ItemProperty -Path $key -Name DumpType -Value 2 -PropertyType DWord -Force | Out-Null
    New-ItemProperty -Path $key -Name DumpFolder -Value "$Drop\crashes" -PropertyType ExpandString -Force | Out-Null
    # The mode of this script would be inherited and would turn error reporting off in every arm.
    [void][Spike.ErrorMode]::SetErrorMode(0)
    foreach ($arm in 'none', 'no-heap', 'error-mode') {
        Remove-Item -Recurse -Force "$Drop\crashes" -ErrorAction SilentlyContinue
        Invoke-Experiment standard "crash with full dumps turned on for the machine, arm $arm" @('crash', '--arm', $arm, '--truth', "$Drop\crash.truth") 60
        Start-Sleep -Seconds 3
        Invoke-Experiment standard 'what the crash left behind' @('search', '--folder', "$Drop\crashes", '--truth', "$Drop\crash.truth")
    }
    [void][Spike.ErrorMode]::SetErrorMode(3)
    Remove-Item -Recurse -Force "$Drop\crashes", $key -ErrorAction SilentlyContinue
}

function Invoke-Append {
    New-Item -ItemType Directory -Force "$Drop\append" | Out-Null
    Invoke-Experiment admin 'four processes append to one file' @('append-race', '--folder', "$Drop\append") 120
}

function Invoke-Product {
    Copy-Item artifacts\win-x64\tdkd.exe "$Spike\bin"
    foreach ($as in 'admin', 'reduced-admin', 'standard') {
        Write-Title "[$as] tdkd status of the current code"
        $start = @{ FilePath = "$Spike\bin\tdkd.exe"; ArgumentList = 'status'; WorkingDirectory = $Spike; PassThru = $true; WindowStyle = 'Hidden'; RedirectStandardOutput = "$Drop\status-$as.txt" }
        if ($as -ne 'admin') { $start.Credential = Import-Clixml $(if ($as -eq 'standard') { $env:TDKD_STANDARD_USER_CREDENTIAL } else { $OtherAdmin }); $start.LoadUserProfile = $true }
        $process = Start-Process @start
        $null = $process.Handle
        [void]$process.WaitForExit(20000)
        Show-File "$Drop\status-$as.txt"
        Write-Host "  exit = $($process.ExitCode)"
    }
}

& "Invoke-$Part"
exit 0
