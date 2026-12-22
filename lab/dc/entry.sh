#!/bin/bash
# Provisions the CORP.TEST domain on first start, then runs the domain controller.
set -euo pipefail

admin=(-U "Administrator%Lab!Passw0rd")

if [ ! -f /etc/samba/smb.conf ]; then
  # user.NTACL: a rootless container cannot write the security.* xattrs Samba uses by default.
  samba-tool domain provision --realm=CORP.TEST --domain=CORP --server-role=dc \
    --dns-backend=SAMBA_INTERNAL --adminpass='Lab!Passw0rd' --host-name=dc1 --host-ip=10.89.77.10 \
    --option="acl_xattr:security_acl_name = user.NTACL" --option="dns forwarder = none"
  cp /var/lib/samba/private/krb5.conf /etc/krb5.conf

  # A DFS namespace. Samba stores a link as a symbolic link with the target servers in order of preference.
  mkdir -p /srv/dfs/folder
  chmod 777 /srv/dfs /srv/dfs/folder
  printf '[dfs]\n  path = /srv/dfs\n  read only = no\n  msdfs root = yes\n' >> /etc/samba/smb.conf
  ln -s 'msdfs:files1.corp.test\data' /srv/dfs/data
  ln -s 'msdfs:files1\secure' /srv/dfs/folder/secure
  ln -s 'msdfs:gone.corp.test\data,files1.corp.test\data' /srv/dfs/replicated
  ln -s 'msdfs:gone.corp.test\data' /srv/dfs/broken
  ln -s 'msdfs:dc1.corp.test\dfs\loop' /srv/dfs/loop

  samba-tool user create appuser 'App!Passw0rd'
  samba-tool user create sqlsvc 'Sql!Passw0rd'
  samba-tool user create disabled 'App!Passw0rd'
  samba-tool user disable disabled
  samba-tool user create mustchange 'App!Passw0rd' --must-change-at-next-login
  samba-tool group add appgroup
  samba-tool group addmembers appgroup appuser
  for user in appuser sqlsvc; do
    samba-tool user setexpiry "$user" --noexpiry
    # 24 = AES128 + AES256 only, no RC4.
    printf 'dn: CN=%s,CN=Users,DC=corp,DC=test\nchangetype: modify\nreplace: msDS-SupportedEncryptionTypes\nmsDS-SupportedEncryptionTypes: 24\n' "$user" \
      | ldbmodify -H /var/lib/samba/private/sam.ldb
  done

  samba-tool spn add MSSQLSvc/sql1.corp.test:1433 sqlsvc
  samba-tool spn add MSSQLSvc/sql1.corp.test sqlsvc
  staging=$(mktemp -d)
  for principal in MSSQLSvc/sql1.corp.test:1433 MSSQLSvc/sql1.corp.test sqlsvc; do
    samba-tool domain exportkeytab "$staging/mssql.keytab" --principal="$principal"
  done
  samba-tool domain exportkeytab "$staging/appuser.keytab" --principal=appuser
  chmod 644 "$staging"/*.keytab
  mv -f "$staging"/*.keytab /keytabs/
fi

if [ ! -f /var/lib/samba/.dns-ready ]; then
  (
    until samba-tool dns zonecreate 127.0.0.1 77.89.10.in-addr.arpa "${admin[@]}"; do sleep 1; done
    # SQL Server needs PTR records that return full names.
    for host in "10 dc1" "20 files1" "30 sql1"; do
      samba-tool dns add 127.0.0.1 77.89.10.in-addr.arpa "${host% *}" PTR "${host#* }.corp.test" "${admin[@]}"
    done
    samba-tool dns add 127.0.0.1 corp.test files1 A 10.89.77.20 "${admin[@]}"
    samba-tool dns add 127.0.0.1 corp.test sql1 A 10.89.77.30 "${admin[@]}"
    # SQL Server also resolves the bare NetBIOS domain name, CORP, as a host.
    samba-tool dns add 127.0.0.1 corp.test corp A 10.89.77.10 "${admin[@]}"
    # A ticket cache written by MIT Kerberos, as a sidecar or a scheduled kinit would keep one.
    printf '[realms]\n CORP.TEST = {\n  kdc = 127.0.0.1\n }\n' > /tmp/kinit.conf
    KRB5_CONFIG=/tmp/kinit.conf kinit -c FILE:/keytabs/appuser.ccache -k -t /keytabs/appuser.keytab appuser@CORP.TEST
    chmod 644 /keytabs/appuser.ccache
    touch /var/lib/samba/.dns-ready
  ) &
fi

exec samba -i --debug-stdout
