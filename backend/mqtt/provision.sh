#!/bin/sh
set -eu
umask 077

# The signing key is only available to this one-shot container.
if [ ! -s /issuer/ca.key ]; then
    openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:prime256v1 -out /issuer/ca.key
fi
if [ ! -s /issuer/ca.crt ]; then
    openssl req -new -x509 -key /issuer/ca.key -days 3650 -subj '/CN=PowerLimit local CA' \
        -addext 'basicConstraints=critical,CA:TRUE' -addext 'keyUsage=critical,keyCertSign,cRLSign' -out /issuer/ca.crt
fi

issue() {
    dir=$1
    name=$2
    usage=$3
    if [ -s "$dir/key.pem" ] && [ -s "$dir/cert.pem" ] &&
        openssl verify -CAfile /issuer/ca.crt "$dir/cert.pem" >/dev/null 2>&1 &&
        openssl x509 -in "$dir/cert.pem" -checkend 86400 -noout >/dev/null; then
        return
    fi
    printf '%s\n' 'basicConstraints=critical,CA:FALSE' "extendedKeyUsage=$usage" > /tmp/extensions
    if [ "$usage" = serverAuth ]; then
        echo 'subjectAltName=DNS:broker,DNS:localhost,DNS:powerlimit.local,IP:127.0.0.1' >> /tmp/extensions
    fi
    openssl req -new -newkey ec -pkeyopt ec_paramgen_curve:prime256v1 -nodes \
        -keyout /tmp/leaf.key -subj "/CN=$name" -out /tmp/leaf.csr
    openssl x509 -req -in /tmp/leaf.csr -CA /issuer/ca.crt -CAkey /issuer/ca.key \
        -days 365 -extfile /tmp/extensions -out /tmp/leaf.crt
    cp /tmp/leaf.key "$dir/key.pem"
    cp /tmp/leaf.crt "$dir/cert.pem"
}

for dir in /broker /api /simulator /device; do
    cp /issuer/ca.crt "$dir/ca.crt"
done
issue /broker broker serverAuth
mkdir -p /broker/probe
issue /broker/probe probe clientAuth
issue /api backend clientAuth
issue /simulator powerlimit-demo clientAuth
issue /device powerlimit-001 clientAuth
if [ ! -s /api/settings-token ]; then
    openssl rand -hex 32 > /api/settings-token
fi
chown -R 1883:1883 /broker /simulator /device
chown -R 1654:1654 /api
chmod 700 /broker /simulator /device /api /issuer
