#!/usr/bin/env bash
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
py="${CINDER_PY:-$here/../cinder-ui}"
scen="$here/parity/scenarios"
gold="$here/parity/goldens"
out="$here/parity/out"
export TZ=UTC LANG=C.UTF-8
export CINDER_UI="${CINDER_UI:-$py/ui}"
mkdir -p "$out" "$gold"

record() {
    local name="$1" tmp rec=record.py
    tmp="$(mktemp -d)"
    if head -1 "$scen/$name.jsonl" | grep -q '"voice":'; then rec=record_voice.py; fi
    (cd "$py" && PYTHONHASHSEED=0 .venv/bin/python -E -s "tests/parity/$rec" "$scen/$name.jsonl" "$tmp/a.json")
    (cd "$py" && PYTHONHASHSEED=1 .venv/bin/python -E -s "tests/parity/$rec" "$scen/$name.jsonl" "$tmp/b.json")
    if ! cmp -s "$tmp/a.json" "$tmp/b.json"; then
        echo "$name: python output depends on hash order, fix the scenario or the recorder"
        diff "$tmp/a.json" "$tmp/b.json" | head -20
        rm -rf "$tmp"
        return 1
    fi
    mv "$tmp/a.json" "$gold/$name.json"
    rm -rf "$tmp"
    echo "$name: golden written"
}

names() {
    if [ -n "${1:-}" ]; then
        for f in "$scen"/"$1"*.jsonl; do basename "$f" .jsonl; done
    else
        for f in "$scen"/*.jsonl; do basename "$f" .jsonl; done
    fi
}

dotnet build "$here/tools/Cinder.Parity/Cinder.Parity.csproj" -c Release -v q -nologo >/dev/null
runner="$here/tools/Cinder.Parity/bin/Release/net10.0/cinder-parity"

case "${1:-}" in
    record)
        for n in $(names "${2:-}"); do record "$n"; done
        ;;
    check)
        "$runner" all "$scen" "$gold" "$out" "${2:-}"
        ;;
    *)
        for n in $(names "${1:-}"); do record "$n"; done
        "$runner" all "$scen" "$gold" "$out" "${1:-}"
        ;;
esac
