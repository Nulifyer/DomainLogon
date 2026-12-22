# Step 4: SQL Server Express as the default instance, run by a domain account.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
New-Item -ItemType Directory -Force C:\sql | Out-Null
Invoke-WebRequest https://aka.ms/sql2025express -OutFile C:\sql\get.exe -UseBasicParsing
Start-Process C:\sql\get.exe '/Action=Download /MediaPath=C:\sql /MediaType=Core /Quiet /Language=en-US' -Wait
$package = Get-ChildItem C:\sql\SQLEXPR*.exe | Select-Object -First 1
Start-Process $package.FullName '/q /x:C:\sql\media' -Wait
& C:\sql\media\setup.exe /Q /IACCEPTSQLSERVERLICENSETERMS /ACTION=Install /FEATURES=SQLEngine /INSTANCENAME=MSSQLSERVER `
    /SQLSVCACCOUNT='CORP\sqlsvc' /SQLSVCPASSWORD='Sql!Passw0rd' /SQLSYSADMINACCOUNTS='CORP\Administrator' /TCPENABLED=1 /UPDATEENABLED=0
if ($LASTEXITCODE -notin 0, 3010) { throw "SQL Server setup failed: $LASTEXITCODE" }

# Express on a domain controller is not started by itself.
Set-Service MSSQLSERVER -StartupType Automatic
Start-Service MSSQLSERVER
$connection = New-Object Data.SqlClient.SqlConnection 'Server=.;Integrated Security=true'
$connection.Open()
foreach ($batch in ((Get-Content C:\lab\init.sql -Raw) -split '(?m)^GO\s*$')) {
    $command = $connection.CreateCommand()
    $command.CommandText = $batch
    $command.ExecuteNonQuery() | Out-Null
}
