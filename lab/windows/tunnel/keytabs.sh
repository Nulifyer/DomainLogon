#!/bin/sh
# Makes the keytab and the ticket cache that the tests read. Needs the domain to be up.
set -eu
printf '[libdefaults]\n default_realm = CORP.TEST\n udp_preference_limit = 1\n[realms]\n CORP.TEST = {\n  kdc = 127.0.0.1\n }\n' > /etc/krb5.conf
rm -f /keytabs/appuser.keytab
# ktutil reads a password only from a terminal.
script -qec ktutil /dev/null <<'INPUT'
addent -password -p appuser@CORP.TEST -k 1 -e aes256-cts-hmac-sha1-96
App!Passw0rd
wkt /keytabs/appuser.keytab
quit
INPUT
kinit -c FILE:/keytabs/appuser.ccache -k -t /keytabs/appuser.keytab appuser@CORP.TEST
chmod 644 /keytabs/*
