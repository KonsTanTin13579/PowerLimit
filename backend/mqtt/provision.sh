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

broker_ip=${POWERLIMIT_MQTT_IP:-127.0.0.1}
case "$broker_ip" in
    127.0.0.1) ;;
    *)
        # Only allow an explicit RFC 1918 IPv4 on the LAN.
        echo "$broker_ip" | awk -F. '
            NR != 1 || NF != 4 { exit 1 }
            { for (i=1; i<=4; i++) if ($i !~ /^(0|[1-9][0-9]?[0-9]?)$/ || $i > 255) exit 1 }
            !($1 == 10 || ($1 == 172 && $2 >= 16 && $2 <= 31) || ($1 == 192 && $2 == 168)) { exit 1 }
        ' || { echo "Expected a private Wi-Fi IPv4 address" >&2; exit 1; }
        ;;
esac

issue() {
    dir=$1
    name=$2
    usage=$3
    if [ -s "$dir/key.pem" ] && [ -s "$dir/cert.pem" ] &&
        openssl verify -CAfile /issuer/ca.crt "$dir/cert.pem" >/dev/null 2>&1 &&
        openssl x509 -in "$dir/cert.pem" -checkend 86400 -noout >/dev/null; then
        if [ "$usage" != serverAuth ] || openssl verify -CAfile /issuer/ca.crt -verify_ip "$broker_ip" "$dir/cert.pem" >/dev/null 2>&1; then
            return
        fi
    fi
    printf '%s\n' 'basicConstraints=critical,CA:FALSE' "extendedKeyUsage=$usage" > /tmp/extensions
    if [ "$usage" = serverAuth ]; then
        san='DNS:broker,DNS:localhost,DNS:powerlimit.local,IP:127.0.0.1'
        if [ "$broker_ip" != 127.0.0.1 ]; then
            san="$san,IP:$broker_ip"
        fi
        echo "subjectAltName=$san" >> /tmp/extensions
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
