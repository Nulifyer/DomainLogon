#!/bin/bash
# native.sh [runner arguments]: runs the tests inside the Windows guest, so on Windows itself.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
output=$(mktemp -d)
trap 'rm -r -- "$output"' EXIT
dotnet publish "$here/../../tests/DomainLogon.Tests" -c Release -r win-x64 --self-contained -o "$output/domainlogon-tests" -v q
"$here/guest.sh" 'if (Test-Path C:\domainlogon-tests) { Remove-Item -Recurse C:\domainlogon-tests }'
tar -C "$output" -czf - domainlogon-tests | "$here/guest.sh" 'cmd /c "tar -xzf - -C C:\"'
# The ticket cache lasts 10 hours, so the guest gets the current one.
docker compose -f "$here/compose.yaml" exec -T tunnel tar -C / -cf - keytabs | "$here/guest.sh" 'cmd /c "tar -xf - -C C:\"'
"$here/guest.sh" "\$env:KERBEROS_LAB = '1'; \$env:KERBEROS_LAB_SERVER = 'windows'; \$env:DOMAINLOGON_DOMAIN = 'corp.test'
\$env:DOMAINLOGON_USERNAME = 'appuser'; \$env:DOMAINLOGON_PASSWORD = 'App!Passw0rd'
Set-Location C:\\domainlogon-tests; .\\DomainLogon.Tests.exe -noColor $*; exit \$LASTEXITCODE"
