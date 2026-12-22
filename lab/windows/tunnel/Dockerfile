# The Windows guest connects to this container and offers its ports here. To the tests, this container is the server.
FROM docker.io/library/alpine:3.23
RUN apk add --no-cache openssh-server dnsmasq krb5 util-linux-misc
COPY sshd_config /etc/ssh/sshd_config
COPY dnsmasq.conf /etc/dnsmasq.conf
COPY keytabs.sh /keytabs.sh
CMD ["sh", "-c", "ssh-keygen -A >/dev/null; mkdir -p /root/.ssh; cp /keys/tunnel_key.pub /root/.ssh/authorized_keys; chmod 700 /root/.ssh; chmod 600 /root/.ssh/authorized_keys; dnsmasq; exec /usr/sbin/sshd -D -e"]
