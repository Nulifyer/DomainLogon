FROM docker.io/library/debian:trixie-slim
RUN apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends samba samba-ad-dc samba-ad-provision smbclient winbind ldb-tools krb5-user dnsutils && rm -rf /var/lib/apt/lists/* /etc/samba/smb.conf
# Samba maps AD groups to IDs from 3000000 up; a rootless container only has about 65536.
RUN sed -i "s/3000000/30000/;s/4000000/60000/" /usr/share/samba/setup/idmap_init.ldif
COPY entry.sh /entry.sh
CMD ["bash","/entry.sh"]
