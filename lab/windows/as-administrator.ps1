# Runs a script with the password of CORP\Administrator. An SSH session signed in with a key cannot reach other servers,
# and making a DFS namespace of the domain counts as that.
param([Parameter(Mandatory)] $Script)
$action = New-ScheduledTaskAction -Execute powershell.exe -Argument "-ExecutionPolicy Bypass -Command `"& $Script *> C:\task.log`""
Register-ScheduledTask lab-step -Action $action -User CORP\Administrator -Password 'Lab!Passw0rd' -RunLevel Highest -Force | Out-Null
Start-ScheduledTask lab-step
do { Start-Sleep 1 } while ((Get-ScheduledTask lab-step).State -eq 'Running')
Get-Content C:\task.log
$result = (Get-ScheduledTaskInfo lab-step).LastTaskResult
Unregister-ScheduledTask lab-step -Confirm:$false
if ($result -ne 0) { throw "$Script failed with $result." }
