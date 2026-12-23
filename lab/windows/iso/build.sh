#!/bin/bash
# Makes an ISO that installs Server Core by itself. Mounts: /source.iso, /keys and /out. The variables are PORT and TIMEZONE.
set -euo pipefail
work=/out/work
mkdir -p "$work"
7z x -y -o"$work" /source.iso >/dev/null
# Only the first edition, Standard Core, in parts that fit the file size limit of ISO 9660.
wimexport "$work/sources/install.wim" 1 /out/core.wim
rm "$work/sources/install.wim"
wimsplit /out/core.wim "$work/sources/install.swm" 3800
sed "s/@TIMEZONE@/$TIMEZONE/" /files/autounattend.xml > "$work/autounattend.xml"
mkdir "$work/domainlogon"
cp /files/bootstrap.ps1 /keys/tunnel_key /keys/admin_key.pub "$work/domainlogon/"
echo "$PORT" > "$work/domainlogon/port"
xorriso -as mkisofs -quiet -iso-level 3 -J -joliet-long -R -V DOMAINLOGON -o /out/domainlogon-windows.iso \
  -b boot/etfsboot.com -no-emul-boot -boot-load-size 8 \
  -eltorito-alt-boot -e efi/microsoft/boot/efisys_noprompt.bin -no-emul-boot "$work"
rm -r "$work" /out/core.wim
