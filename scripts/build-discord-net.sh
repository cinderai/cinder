#!/usr/bin/env bash
set -euo pipefail

here="$(cd "$(dirname "$0")/.." && pwd)"
commit=4e2e8782d39eb8504d0a2e10aac458bfb8df2c25
out="${1:-$here/libs}"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

git init -q "$work"
cd "$work"
git fetch -q --depth 1 https://github.com/discord-net/Discord.Net "$commit"
git checkout -q FETCH_HEAD

for part in WebSocket Commands Interactions Webhook; do
    dotnet build "src/Discord.Net.$part" -c Release -f net8.0 -v q --nologo
done

mkdir -p "$out"
for part in Core Rest WebSocket Commands Interactions Webhook; do
    cp "src/Discord.Net.$part/bin/Release/net8.0/Discord.Net.$part.dll" "$out/"
done
cp tools/Discord.Net.Dave/bin/Release/net8.0/Discord.Net.Dave.dll "$out/"
echo "built the Discord.Net DLLs in $out"
