#!/bin/sh
set -e
. /usr/local/bin/unquote.sh
export CINDER_ROOT=/cinder CINDER_UI=/app/ui WEB_BIND=0.0.0.0 WEB_PORT=8088
toml=${CINDER_CONFIG:-/cinder/cinder.toml}
for pair in CINDER_BRIDGE CINDER_DESKTOP CINDER_AVATAR CINDER_SHELL; do
    eval "current=\${$pair:-}"
    [ -z "$current" ] || continue
    if [ -f "$toml" ] && grep -qi "^[[:space:]]*${pair}[[:space:]]*=" "$toml"; then continue; fi
    export "$pair=off"
done
for f in /app/seed/*; do
    name="${f##*/}"
    [ -e "/cinder/$name" ] || cp "$f" "/cinder/$name"
done
exec /app/cinder "$@"
