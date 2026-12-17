# Creates a user without administrator rights on a Windows CI runner. Security tests act as this user to show what an agent
# that has not raised its rights can reach. The runner's own user cannot stand in for it, because it is an administrator.
#
# Later steps find the name in TDKD_STANDARD_USER and the credential in the file that TDKD_STANDARD_USER_CREDENTIAL names:
#   Start-Process -Credential (Import-Clixml $env:TDKD_STANDARD_USER_CREDENTIAL) ...
# Windows encrypts that file for the runner's user, so the password is in no log, variable or command line.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# It changes the accounts of the machine, which is acceptable only on a machine that is thrown away afterwards.
if ($env:GITHUB_ACTIONS -ne 'true') {
    throw 'create-standard-user.ps1 runs only on a CI runner'
}

$name = 'tdkd-agent'
# The fixed prefix satisfies the rule that a password mixes several kinds of characters.
$password = ConvertTo-SecureString -AsPlainText -Force (
    'aA1!' + [System.Security.Cryptography.RandomNumberGenerator]::GetHexString(40))

New-LocalUser -Name $name -Password $password -PasswordNeverExpires | Out-Null
# By well-known identifier, because group names are localized.
Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $name
if (Get-LocalGroupMember -SID 'S-1-5-32-544' | Where-Object Name -Like "*\$name") {
    throw "$name is an administrator"
}

$credentialFile = Join-Path $env:RUNNER_TEMP 'standard-user-credential.xml'
[System.Management.Automation.PSCredential]::new("$env:COMPUTERNAME\$name", $password) | Export-Clixml $credentialFile

"TDKD_STANDARD_USER=$name" >> $env:GITHUB_ENV
"TDKD_STANDARD_USER_CREDENTIAL=$credentialFile" >> $env:GITHUB_ENV
"Created $name"
