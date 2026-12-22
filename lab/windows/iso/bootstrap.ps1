# Runs once after the installation. Nothing can connect to the guest from outside, so the guest connects out over SSH
# and offers its own ports at the other end. 10.0.2.2 is the host in QEMU's user network.
$ErrorActionPreference = 'Stop'
Start-Transcript C:\bootstrap.log
$folder = 'C:\ProgramData\tunnel'
New-Item -ItemType Directory -Force $folder | Out-Null
Copy-Item "$PSScriptRoot\tunnel_key" $folder
icacls "$folder\tunnel_key" /inheritance:r /grant '*S-1-5-18:R' | Out-Null

Copy-Item "$PSScriptRoot\admin_key.pub" C:\ProgramData\ssh\administrators_authorized_keys -Force -ErrorAction SilentlyContinue
Set-Service sshd -StartupType Automatic
Start-Service sshd
Copy-Item "$PSScriptRoot\admin_key.pub" C:\ProgramData\ssh\administrators_authorized_keys -Force
icacls C:\ProgramData\ssh\administrators_authorized_keys /inheritance:r /grant '*S-1-5-18:F' /grant '*S-1-5-32-544:F' | Out-Null
New-ItemProperty HKLM:\SOFTWARE\OpenSSH -Name DefaultShell -Value C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -Force | Out-Null

$port = Get-Content "$PSScriptRoot\port"
@"
:again
C:\Windows\System32\OpenSSH\ssh.exe -N -i $folder\tunnel_key -p $port -o StrictHostKeyChecking=no -o UserKnownHostsFile=NUL -o ServerAliveInterval=10 -o ExitOnForwardFailure=yes -R 0.0.0.0:2222:127.0.0.1:22 -R 0.0.0.0:88:127.0.0.1:88 -R 0.0.0.0:445:127.0.0.1:445 -R 0.0.0.0:1433:127.0.0.1:1433 root@10.0.2.2 2>> $folder\log.txt
timeout /t 3 /nobreak > NUL 2>&1 || ping -n 4 127.0.0.1 > NUL
goto again
"@ | Set-Content -Encoding ascii "$folder\tunnel.cmd"
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit 0 -RestartCount 99 -RestartInterval (New-TimeSpan -Minutes 1)
Register-ScheduledTask tunnel -User SYSTEM -RunLevel Highest -Settings $settings -Trigger (New-ScheduledTaskTrigger -AtStartup) `
  -Action (New-ScheduledTaskAction -Execute cmd.exe -Argument "/c $folder\tunnel.cmd") | Out-Null
Start-ScheduledTask tunnel
Stop-Transcript
