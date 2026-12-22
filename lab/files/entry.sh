set -eu
sed -i 's/^passwd:.*/passwd: files winbind/; s/^group:.*/group: files winbind/' /etc/nsswitch.conf
mkdir -p /srv/data /srv/secure; chmod 777 /srv/data /srv/secure; echo "hello from samba" > /srv/data/hello.txt; chmod 666 /srv/data/hello.txt
[ -f /var/lib/samba/private/.joined ] || { net ads join -U Administrator%'Lab!Passw0rd' --no-dns-updates; touch /var/lib/samba/private/.joined; }
winbindd -D
exec smbd -F --no-process-group --debug-stdout
