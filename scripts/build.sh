#!/usr/bin/env bash
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
py="${CINDER_PY:-$here/../cinder-ui}"
out="$here/publish"
dotnet publish "$here/src/Cinder.Host/Cinder.Host.csproj" -c Release -r linux-x64 --self-contained true -o "$out" -p:DebugType=none
cp "$here/cinder.env.example" "$out/cinder.env.example"
for f in persona.md appearance.md look.txt desktop_apps.json; do
    [ -f "$py/$f" ] && cp "$py/$f" "$out/$f"
done
rm -rf "$out/ui"
cp -r "$py/ui" "$out/ui"
cp -r "$here/ui/site" "$out/ui/site"
echo "built $out/cinder"
