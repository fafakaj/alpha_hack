#!/bin/sh
set -efu
case "$GATEWAY" in public|bank|integration) ;; *) exit 2 ;; esac
if [ "$GATEWAY" = bank ]; then
    : > /tmp/bank-office-access.conf
    if [ "${BANK_PUBLIC_DEMO:-false}" = true ]; then
        printf 'allow all;\n' > /tmp/bank-office-access.conf
    fi
    : > /tmp/bank-allow.conf
    for cidr in $(printf '%s' "${BANK_ALLOW_CIDRS:-}" | tr ',' ' '); do
        case "$cidr" in *[!0-9a-fA-F:./]*) echo "Некорректная сеть в BANK_ALLOW_CIDRS" >&2; exit 2 ;; esac
        printf 'allow %s;\n' "$cidr" >> /tmp/bank-allow.conf
    done
fi
envsubst '$BANK_LOCAL_CIDR' < "/etc/gateway/$GATEWAY.conf" > /tmp/gateway.conf
if [ -n "${TLS_REDIRECT_ORIGIN:-}" ]; then
    envsubst '$TLS_REDIRECT_ORIGIN' < /etc/gateway/redirect.conf >> /tmp/gateway.conf
fi
exec nginx -g 'daemon off;'
