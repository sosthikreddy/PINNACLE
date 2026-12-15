#!/bin/sh
set -eu
mkdir -p /etc/nginx/certs
if [ ! -f /etc/nginx/certs/server.crt ]; then
    SAN="${PINNACLE_TLS_SAN:-DNS:localhost,IP:127.0.0.1}"
    openssl req -x509 -nodes -days 365 -newkey rsa:2048 \
        -keyout /etc/nginx/certs/server.key \
        -out /etc/nginx/certs/server.crt \
        -subj "/CN=PINNACLE-Edge-Gateway/O=PINNACLE Software Technologies Pvt. Ltd." \
        -addext "subjectAltName=${SAN}"
fi
