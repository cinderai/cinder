#!/usr/bin/env bash
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
py="${CINDER_PY:-$here/../cinder-ui}"
case "${1:-}" in
    vectors)
        "$py/.venv/bin/python" -E -s "$here/parity/gen/gen_vectors.py" "$py" "$here/parity/vectors/py.json"
        (cd "$py" && RE_HARVEST_OUT="$here/parity/vectors/re.json" PYTHONPATH=tests/parity .venv/bin/python -s -m pytest -q -p re_harvest)
        ;;
    python)
        (cd "$py" && .venv/bin/python -I -m pytest -q)
        exit
        ;;
esac
dotnet test "$here/tests/Cinder.Tests/Cinder.Tests.csproj" "${@:2}"
