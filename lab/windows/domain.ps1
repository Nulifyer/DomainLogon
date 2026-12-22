# Step 1: makes the computer the domain controller of corp.test. It restarts at the end.
$ErrorActionPreference = 'Stop'
w32tm /config /manualpeerlist:time.windows.com /syncfromflags:manual /reliable:yes /update | Out-Null
Restart-Service w32time
w32tm /resync /force | Out-Null
Install-WindowsFeature AD-Domain-Services, FS-DFS-Namespace, RSAT-AD-PowerShell -IncludeManagementTools | Out-Null
$recovery = ConvertTo-SecureString 'Lab!Passw0rd' -AsPlainText -Force
Install-ADDSForest -DomainName corp.test -DomainNetbiosName CORP -SafeModeAdministratorPassword $recovery -InstallDns -Force -WarningAction SilentlyContinue
