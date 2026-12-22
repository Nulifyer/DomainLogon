FROM docker.io/library/debian:trixie-slim
RUN apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends samba smbclient winbind libnss-winbind krb5-user samba-vfs-modules samba-common-bin && rm -rf /var/lib/apt/lists/*
COPY smb.conf /etc/samba/smb.conf
COPY krb5.conf /etc/krb5.conf
COPY entry.sh /entry.sh
CMD ["bash","/entry.sh"]
