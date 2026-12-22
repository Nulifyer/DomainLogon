#!/bin/bash
# guest.sh <PowerShell command>: runs it in the Windows guest as its administrator. Standard input is passed on.
set -euo pipefail
exec ssh -q -i "${KEYS:?folder with admin_key}/admin_key" -p "${ADMIN_PORT:-29706}" -o StrictHostKeyChecking=no \
  -o UserKnownHostsFile=/dev/null -o ConnectTimeout=5 Administrator@127.0.0.1 "$@"
