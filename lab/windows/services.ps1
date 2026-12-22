# Step 2: the accounts, shares, DFS namespaces and SQL Server that the lab tests expect. Same names and passwords as lab/dc and lab/files.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Import-Module ActiveDirectory

# Accounts. The passwords are throwaway test values.
function Add-Account($name, $password, $extra = @{}) {
    New-ADUser $name -SamAccountName $name -UserPrincipalName "$name@corp.test" -AccountPassword (ConvertTo-SecureString $password -AsPlainText -Force) `
        -Enabled $true -KerberosEncryptionType AES128, AES256 @extra
}
Add-Account appuser 'App!Passw0rd' @{ PasswordNeverExpires = $true }
Add-Account sqlsvc 'Sql!Passw0rd' @{ PasswordNeverExpires = $true; ServicePrincipalNames = 'MSSQLSvc/sql1.corp.test:1433', 'MSSQLSvc/sql1.corp.test' }
Add-Account disabled 'App!Passw0rd'
Disable-ADAccount disabled
Add-Account mustchange 'App!Passw0rd' @{ ChangePasswordAtLogon = $true }
New-ADGroup appgroup -GroupScope Global
Add-ADGroupMember appgroup appuser

# The computer also answers to the names of the lab's other servers. This registers their SPNs.
netdom computername dc1.corp.test /add:files1.corp.test | Out-Null
Add-DnsServerResourceRecordA -ZoneName corp.test -Name sql1 -IPv4Address 10.0.2.15
if (-not (Resolve-DnsName files1.corp.test -Type A -ErrorAction SilentlyContinue)) {
    Add-DnsServerResourceRecordA -ZoneName corp.test -Name files1 -IPv4Address 10.0.2.15
}

# Shares
foreach ($share in 'data', 'secure', 'dfs', 'public') {
    New-Item -ItemType Directory -Force "C:\srv\$share" | Out-Null
    icacls "C:\srv\$share" /grant 'CORP\appuser:(OI)(CI)F' | Out-Null
    New-SmbShare -Name $share -Path "C:\srv\$share" -FullAccess 'Authenticated Users' -EncryptData ($share -eq 'secure') | Out-Null
}
[IO.File]::WriteAllText('C:\srv\data\hello.txt', "hello from samba`n")
Restart-Computer -Force
