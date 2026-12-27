#!/bin/sh
. /usr/local/bin/unquote.sh
if [ -z "$WEB_KEY" ]; then
    pgrep -x cinder >/dev/null
    exit
fi
printf 'X-Cinder-Key: %s\n' "$WEB_KEY" |
    curl -fsS -m 5 -o /dev/null -H @- "http://127.0.0.1:8088${BASE_PATH:-/cinder}/health"
