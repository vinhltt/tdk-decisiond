<#
.SYNOPSIS
Installs tdkd and tdkd-broker on Windows, for the current user or for the whole computer.

.DESCRIPTION
In PowerShell 7 or Windows PowerShell 5.1:

  irm https://github.com/vinhltt/tdk-decisions/releases/latest/download/install.ps1 | iex

To install another version than the newest release:

  & ([scriptblock]::Create((irm https://github.com/vinhltt/tdk-decisions/releases/latest/download/install.ps1))) -Version 1.0.0

To install into Program Files for the broker service, in a PowerShell that was started with "Run as administrator":

  & ([scriptblock]::Create((irm https://github.com/vinhltt/tdk-decisions/releases/latest/download/install.ps1))) -System

Nothing is installed before the signature of the checksum list, the checksums and the version of both programs were checked.
The list names no version, so an old release could be served again under a new number; the programs themselves show which
version they are.

TDKD_INSTALL_BASE_URL names a mirror of the releases page. It answers "latest" with a redirect to "tag/v<version>" and has the
files under "download/v<version>/". A mirror can only offer what was signed with the key in this script.

.PARAMETER Version
The version to install, for example 1.0.0. Without it, the newest release is installed.

.PARAMETER System
Installs into Program Files, where only administrators can change the programs, and adds that folder to the PATH of the
computer. The script never asks for more rights itself: start PowerShell as administrator first.
#>
param([string]$Version, [switch]$System)

# Everything happens in this function, and the last line calls it, so a download that breaks off runs nothing. Errors are
# thrown instead of ending the process, because "irm | iex" runs inside the window of the user.
function Install-Tdkd {
    param([string]$Version, [switch]$System)

    Set-StrictMode -Version 2
    $ErrorActionPreference = 'Stop'

    # No option and no variable changes this key.
    $publicKey = @'
-----BEGIN PUBLIC KEY-----
MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE8Hg/Has4mifYizK6DsqKDUBuFBWy
6MHk8ZOi2EBToj5PdCussI7jOqcq4cjgR7NuTFEVvYrtNQmnLa6t32syaQ==
-----END PUBLIC KEY-----
'@
    $releasesPage = 'https://github.com/vinhltt/tdk-decisions/releases'
    $versionPattern = '[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z]+)?'
    $programs = 'tdkd', 'tdkd-broker'

    # Everything for the system and for administrators. Other users may read and run. Without the last entry, whoever creates
    # a file here could change who has access to it, because the owner of a file may always do that.
    $systemOnly = 'O:BAG:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)(A;OICI;0x1200a9;;;OW)'

    function New-Client([bool]$followRedirects, [int]$largestBytes) {
        $handler = New-Object Net.Http.HttpClientHandler
        $handler.AllowAutoRedirect = $followRedirects
        $client = New-Object Net.Http.HttpClient $handler
        $client.Timeout = [TimeSpan]::FromMinutes(10)
        $client.MaxResponseContentBufferSize = $largestBytes
        return $client
    }

    # The newest release is found from the redirect of its page, so the programs can be compared with that number afterwards.
    function Find-Latest {
        $client = New-Client $false 1MB
        try {
            $response = $client.GetAsync("$baseUrl/latest").GetAwaiter().GetResult()
        }
        catch {
            throw "tdkd: could not ask $baseUrl for the newest release: $($_.Exception.GetBaseException().Message)"
        }
        finally {
            $client.Dispose()
        }

        $page = $response.Headers.Location
        if ($null -eq $page -or $page.OriginalString -notmatch "/tag/v($versionPattern)\z") {
            throw "tdkd: $baseUrl names no newest release"
        }

        return $Matches[1]
    }

    function Get-ReleaseFile([string]$name, [int]$largestBytes) {
        $client = New-Client $true $largestBytes
        try {
            $content = $client.GetByteArrayAsync("$baseUrl/download/v$Version/$name").GetAwaiter().GetResult()
        }
        catch {
            throw "tdkd: could not download $name of version ${Version}: $($_.Exception.GetBaseException().Message)"
        }
        finally {
            $client.Dispose()
        }

        # The comma keeps PowerShell from taking the array apart.
        return , $content
    }

    # Windows PowerShell 5.1 can read neither a PEM key nor a DER signature, so both are taken apart here.
    function Get-PublicKey {
        $der = [Convert]::FromBase64String((($publicKey -split '\r?\n') -notmatch '^-----') -join '')

        # The last 65 bytes of the 91 bytes of a P-256 key are 4, which marks an uncompressed point, and its coordinates.
        if ($der.Length -ne 91 -or $der[26] -ne 4) {
            throw 'tdkd: the key in this script is damaged'
        }

        $point = New-Object Security.Cryptography.ECPoint
        $point.X = [byte[]]$der[27..58]
        $point.Y = [byte[]]$der[59..90]
        $parameters = New-Object Security.Cryptography.ECParameters
        $parameters.Curve = [Security.Cryptography.ECCurve]::CreateFromFriendlyName('nistP256')
        $parameters.Q = $point
        return [Security.Cryptography.ECDsa]::Create($parameters)
    }

    # Turns SEQUENCE { INTEGER r, INTEGER s } into r and s with 32 bytes each. Returns nothing for anything else.
    function ConvertFrom-DerSignature([byte[]]$der) {
        if ($der.Length -lt 8 -or $der[0] -ne 0x30 -or $der[1] -ne $der.Length - 2) {
            return
        }

        $fixed = New-Object byte[] 64
        $next = 2
        foreach ($end in 32, 64) {
            if ($next + 2 -gt $der.Length -or $der[$next] -ne 2) {
                return
            }

            $start = $next + 2
            $length = [int]$der[$next + 1]
            $next = $start + $length
            if ($next -gt $der.Length) {
                return
            }

            while ($length -gt 0 -and $der[$start] -eq 0) {
                $start++
                $length--
            }

            if ($length -gt 32) {
                return
            }

            [Array]::Copy($der, $start, $fixed, $end - $length, $length)
        }

        if ($next -eq $der.Length) {
            return , $fixed
        }
    }

    function Assert-Signature([byte[]]$content, [byte[]]$signature) {
        $fixed = ConvertFrom-DerSignature $signature
        $key = Get-PublicKey
        try {
            $isValid = $null -ne $fixed -and
                $key.VerifyData($content, [byte[]]$fixed, [Security.Cryptography.HashAlgorithmName]::SHA256)
        }
        finally {
            $key.Dispose()
        }

        if (-not $isValid) {
            throw 'tdkd: the signature of SHA256SUMS is not valid, so this is not a release of tdkd. Nothing was installed.'
        }
    }

    function Assert-Checksum([string]$name, [byte[]]$content, [string[]]$lines) {
        $algorithm = [Security.Cryptography.SHA256]::Create()
        $hash = [BitConverter]::ToString($algorithm.ComputeHash($content)).Replace('-', '').ToLowerInvariant()
        $algorithm.Dispose()
        if ($lines -cnotcontains "$hash  $name") {
            throw "tdkd: the checksum of $name is not the one in SHA256SUMS. Nothing was installed."
        }
    }

    function Assert-Version([string]$file) {
        $printed = $null
        try {
            $printed = & $file --version
        }
        catch {
            Write-Verbose $_.Exception.Message
        }

        $name = [IO.Path]::GetFileName($file)
        if ($null -eq $printed) {
            throw "tdkd: $name does not run on this machine. Nothing was installed."
        }

        if ("$printed" -cne $Version) {
            throw "tdkd: $name is version $printed and not $Version, so an old release was served under a new number. Nothing was installed."
        }
    }

    # Succeeds when version $first comes after version $second. A suffix, as in 0.0.0-dev, comes before the release with the
    # same numbers.
    function Test-VersionAfter([string]$first, [string]$second) {
        $one = $first -split '-', 2
        $two = $second -split '-', 2
        if ([Version]$one[0] -ne [Version]$two[0]) {
            return ([Version]$one[0] -gt [Version]$two[0])
        }

        $suffixOne = ''
        if ($one.Count -gt 1) { $suffixOne = $one[1] }
        $suffixTwo = ''
        if ($two.Count -gt 1) { $suffixTwo = $two[1] }
        if ($suffixOne -ceq $suffixTwo) { return $false }
        if ($suffixOne -eq '') { return $true }
        if ($suffixTwo -eq '') { return $false }
        return ([string]::CompareOrdinal($suffixOne, $suffixTwo) -gt 0)
    }

    # Returns the version an installed program prints, or nothing when it is missing or prints none.
    function Get-InstalledVersion([string]$program) {
        $file = Join-Path $installFolder "$program.exe"
        if (-not [IO.File]::Exists($file)) {
            return
        }

        # A program that someone else may change is not started: the administrator who runs -System would start it.
        # It is replaced below all the same, which is the way back after the folder was open to others, so it does not stop the installation.
        try {
            if ($System) {
                Assert-OnlyAdministratorsWrite $file
            }
            else {
                Assert-OnlyThisUserWrites $file
            }
        }
        catch {
            [Console]::Error.WriteLine("tdkd: $file is not started and is replaced, because another account could have changed it, or it could not be examined.")
            return
        }

        try {
            $printed = & $file --version
        }
        catch {
            return
        }

        if ($LASTEXITCODE -eq 0 -and "$printed" -cmatch "\A$versionPattern\z") {
            return "$printed"
        }
    }

    # Without -Version the newest release is installed, and it can be older than what is installed when the page of the releases
    # answers with an old one. Going back is done only when it is asked for.
    function Assert-NotOlder {
        foreach ($program in $programs) {
            $installed = Get-InstalledVersion $program
            if ($installed -and (Test-VersionAfter $installed $Version)) {
                if ($versionAsked) {
                    Write-Host "Going back from $installed to $Version."
                    return
                }

                throw "tdkd: version $installed is installed, and the newest release is $Version, which is older. Nothing was installed. To go back to it anyway, run this script again with -Version $Version."
            }
        }
    }

    function Test-Administrator {
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        try {
            $principal = New-Object Security.Principal.WindowsPrincipal $identity
            return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        }
        finally {
            $identity.Dispose()
        }
    }

    # The accounts that may change the programs for the whole computer: the system, administrators and the installer of Windows,
    # which owns Program Files.
    $administrators = 'S-1-5-18', 'S-1-5-32-544', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464'

    # The broker service trusts what is in this place, so nobody but an administrator may change it.
    function Assert-OnlyAdministratorsWrite([string]$path) {
        Assert-OnlyTrustedWrite $path $administrators 'the administrators'
    }

    # For the programs of one user: the user and the administrators may change them, nobody else.
    function Assert-OnlyThisUserWrites([string]$path) {
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        try {
            $self = $identity.User.Value
        }
        finally {
            $identity.Dispose()
        }

        Assert-OnlyTrustedWrite $path (@($self) + $administrators) 'you and the administrators'
    }

    function Assert-OnlyTrustedWrite([string]$path, [string[]]$trusted, [string]$who) {
        $item = Get-Item -LiteralPath $path -Force
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "tdkd: $path only points to another place. Nothing was installed."
        }

        $sections = [Security.AccessControl.AccessControlSections]'Access, Owner'
        if ($PSVersionTable.PSVersion.Major -lt 6) {
            $security = $item.GetAccessControl($sections)
        }
        else {
            $security = [IO.FileSystemAclExtensions]::GetAccessControl($item, $sections)
        }

        $sid = [Security.Principal.SecurityIdentifier]
        if ($trusted -notcontains $security.GetOwner($sid).Value) {
            throw "tdkd: $path does not belong to $who, so its owner could replace the programs. Nothing was installed."
        }

        # Write and append, delete the place or something in it, change the list or the owner, and the two general rights.
        $changes = 0x2 -bor 0x4 -bor 0x40 -bor 0x10000 -bor 0x40000 -bor 0x80000 -bor 0x10000000 -bor 0x40000000
        foreach ($rule in $security.GetAccessRules($true, $true, $sid)) {
            $isForContentOnly = $rule.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly
            if ($rule.AccessControlType -eq 'Allow' -and -not $isForContentOnly -and
                ([int]$rule.FileSystemRights -band $changes) -and $trusted -notcontains $rule.IdentityReference.Value) {
                throw "tdkd: $path can be changed by users other than $who, who could replace the programs. Nothing was installed. Remove their write access and run the script again."
            }
        }
    }

    # The folder has its protection from the first moment. One that exists already stays as it is.
    function New-SystemFolder([string]$path) {
        $security = New-Object Security.AccessControl.DirectorySecurity
        $security.SetSecurityDescriptorSddlForm($systemOnly)
        if ($PSVersionTable.PSVersion.Major -lt 6) {
            [IO.Directory]::CreateDirectory($path, $security) | Out-Null
        }
        else {
            [IO.FileSystemAclExtensions]::CreateDirectory($security, $path) | Out-Null
        }
    }

    # The file takes its access list from the folder, and its owner from the user who runs this script.
    function Set-AdministratorsAsOwner([string]$file) {
        $owner = New-Object Security.Principal.SecurityIdentifier 'S-1-5-32-544'
        $security = New-Object Security.AccessControl.FileSecurity
        $security.SetOwner($owner)
        if ($PSVersionTable.PSVersion.Major -lt 6) {
            [IO.File]::SetAccessControl($file, $security)
        }
        else {
            [IO.FileSystemAclExtensions]::SetAccessControl((New-Object IO.FileInfo $file), $security)
        }
    }

    # Deletes what earlier installations left beside a program. A file whose program still runs stays for the next time.
    function Remove-LeftOver([string]$target) {
        foreach ($old in [IO.Directory]::GetFiles($installFolder, ([IO.Path]::GetFileName($target) + '.old*'))) {
            try {
                [IO.File]::Delete($old)
            }
            catch {
                Write-Verbose "$old is still in use"
            }
        }
    }

    # Windows does not overwrite a program that runs, but lets it be renamed. Each run names the old file in its own way,
    # because an earlier one may still run and then its file cannot be deleted.
    function Install-Program([string]$stagingFolder) {
        $moved = @()
        $aside = @{}
        try {
            foreach ($program in $programs) {
                $target = Join-Path $installFolder "$program.exe"
                Remove-LeftOver $target
                if ([IO.File]::Exists($target)) {
                    $aside[$target] = "$target.old-" + [guid]::NewGuid().ToString('N')
                    [IO.File]::Move($target, $aside[$target])
                }

                $moved = @($target) + $moved
                [IO.File]::Move((Join-Path $stagingFolder "$program.exe"), $target)
            }
        }
        catch {
            $problem = $_.Exception.GetBaseException().Message
            foreach ($target in $moved) {
                [IO.File]::Delete($target)
                if ($aside.ContainsKey($target)) {
                    [IO.File]::Move($aside[$target], $target)
                }
            }

            throw "tdkd: the programs in $installFolder could not be replaced: $problem Nothing was installed."
        }

        foreach ($target in $moved) {
            Remove-LeftOver $target
        }
    }

    # Returns whether the folder had to be added.
    function Add-ToPath {
        $environment = if ($System) {
            [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Control\Session Manager\Environment', $true)
        }
        else {
            [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
        }

        try {
            # Read and written as it is stored: expanding the variables in other entries would freeze their current values.
            $path = [string]$environment.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            $entries = @($path -split ';' | Where-Object { $_ -ne '' })
            if ($entries -contains $installFolder) {
                return $false
            }

            $environment.SetValue('Path', (@($entries) + $installFolder) -join ';', [Microsoft.Win32.RegistryValueKind]::ExpandString)
        }
        finally {
            $environment.Dispose()
        }

        # Removing a variable that does not exist changes nothing, but tells running programs to read the variables again.
        [Environment]::SetEnvironmentVariable('TDKD_INSTALL_NOTIFY', $null, $(if ($System) { 'Machine' } else { 'User' }))
        return $true
    }

    if ($env:OS -ne 'Windows_NT') {
        throw 'tdkd: this script is for Windows. Use install.sh on Linux and macOS.'
    }

    # A 32-bit PowerShell sees the architecture of the machine in the second variable.
    $architecture = $env:PROCESSOR_ARCHITECTURE
    if ($env:PROCESSOR_ARCHITEW6432) {
        $architecture = $env:PROCESSOR_ARCHITEW6432
    }

    if ($architecture -ne 'AMD64') {
        throw "tdkd: there is no release for Windows on $architecture"
    }

    if ($Version -and $Version -notmatch "\A$versionPattern\z") {
        throw 'tdkd: the version must look like 1.0.0'
    }

    if ($System) {
        if (-not (Test-Administrator)) {
            throw 'tdkd: -System installs into Program Files and needs an administrator. Open PowerShell with "Run as administrator" and run the same command there.'
        }

        # A 32-bit PowerShell sees another folder under this name.
        if (-not [Environment]::Is64BitProcess) {
            throw 'tdkd: -System needs a 64-bit PowerShell'
        }

        # Asked from Windows, because a variable is only what the caller says.
        $programFiles = [Environment]::GetFolderPath('ProgramFiles')
        $installFolder = Join-Path $programFiles 'tdkd'
    }
    else {
        $installFolder = Join-Path $env:LOCALAPPDATA 'tdkd\bin'
    }

    Add-Type -AssemblyName System.Net.Http
    if ($PSVersionTable.PSVersion.Major -lt 6) {
        [Net.ServicePointManager]::SecurityProtocol =
            [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    }

    $baseUrl = $releasesPage
    if ($env:TDKD_INSTALL_BASE_URL) {
        $baseUrl = $env:TDKD_INSTALL_BASE_URL.TrimEnd('/')
    }

    $versionAsked = [bool]$Version
    if (-not $Version) {
        $Version = Find-Latest
    }

    # The folder is judged before a program of it is started.
    if ($System) {
        Assert-OnlyAdministratorsWrite $programFiles
        New-SystemFolder $installFolder
        Assert-OnlyAdministratorsWrite $installFolder
    }
    else {
        New-Item -ItemType Directory -Force $installFolder | Out-Null
        Assert-OnlyThisUserWrites $installFolder
    }

    Write-Host "Installing tdkd $Version for win-x64"
    Assert-NotOlder
    $list = Get-ReleaseFile 'SHA256SUMS' 64KB
    Assert-Signature $list (Get-ReleaseFile 'SHA256SUMS.sig' 1KB)
    $lines = [Text.Encoding]::ASCII.GetString($list) -split "`n"
    $contents = @{}
    foreach ($program in $programs) {
        $asset = "$program-win-x64.exe"
        $contents[$program] = Get-ReleaseFile $asset 128MB
        Assert-Checksum $asset $contents[$program] $lines
    }

    $stagingFolder = Join-Path $installFolder ('.tdkd-install-' + [Guid]::NewGuid().ToString('N'))
    if ($System) {
        New-SystemFolder $stagingFolder
    }
    else {
        New-Item -ItemType Directory -Force $stagingFolder | Out-Null
    }

    $replacesBroker = Test-Path -LiteralPath (Join-Path $installFolder 'tdkd-broker.exe')
    try {
        foreach ($program in $programs) {
            $file = Join-Path $stagingFolder "$program.exe"
            [IO.File]::WriteAllBytes($file, $contents[$program])
            if ($System) {
                Set-AdministratorsAsOwner $file
                Assert-OnlyAdministratorsWrite $file
            }

            Assert-Version $file
        }

        Install-Program $stagingFolder
    }
    finally {
        Remove-Item -Recurse -Force $stagingFolder -ErrorAction SilentlyContinue
    }

    Write-Host "Installed tdkd and tdkd-broker $Version in $installFolder."
    if (Add-ToPath) {
        Write-Host "Added $installFolder to $(if ($System) { 'the PATH of this computer' } else { 'your PATH' }). Open a new terminal to use it."
    }

    if ($System) {
        # The whole path: the name alone is looked up in the folders of the user first.
        Write-Host "Next, unless the broker service is installed already, run this yourself in a terminal that you started as administrator: & '$installFolder\tdkd-broker.exe' service install"
        Write-Host 'A service that is installed already still runs the old version until you restart it: Restart-Service tdkd-broker'
    }
    else {
        Write-Host 'Next, unless you have a vault already, run this yourself in a terminal: tdkd-broker setup'
        if ($replacesBroker) {
            Write-Host 'A broker that is unlocked still runs the old version until you run: tdkd-broker unlock'
        }
    }
}

& { Install-Tdkd -Version $Version -System:$System }
