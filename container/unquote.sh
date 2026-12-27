#!/bin/sh
for key in $(env | sed -n "s/^\([A-Z][A-Z0-9_]*\)=\([\"']\).*\2\$/\1/p"); do
    eval "quoted=\$$key"
    quoted=${quoted#?}
    export "$key=${quoted%?}"
done
