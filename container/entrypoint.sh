#!/bin/sh
set -e
. /usr/local/bin/unquote.sh
export CINDER_ROOT=/cinder CINDER_UI=/app/ui WEB_BIND=0.0.0.0 WEB_PORT=8088
export CINDER_BRIDGE="${CINDER_BRIDGE:-off}" CINDER_DESKTOP="${CINDER_DESKTOP:-off}" CINDER_AVATAR="${CINDER_AVATAR:-off}"
for f in /app/seed/*; do
    name="${f##*/}"
    [ -e "/cinder/$name" ] || cp "$f" "/cinder/$name"
done
exec /app/cinder "$@"
