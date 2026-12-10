#!/usr/bin/env bash
set -uo pipefail

proj="${TEST_PROJECT:-tests/Cinder.Tests/Cinder.Tests.csproj}"
config="${TEST_CONFIG:-Release}"
out="${TEST_RESULTS:-TestResults}"
tries="${TEST_RETRIES:-2}"
most="${TEST_MAX_RETRY:-25}"
skip="${TEST_SKIP_FILE:-}"
run=(dotnet test "$proj" --no-build -c "$config" --blame-hang-timeout 5m --results-directory "$out")

trx() {
    python3 - "$@" <<'PY'
import sys
import xml.etree.ElementTree as ET

ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
mode, path = sys.argv[1], sys.argv[2]
try:
    root = ET.parse(path).getroot()
except (OSError, ET.ParseError):
    sys.exit(3)
if mode == "counts":
    c = root.find("t:ResultSummary/t:Counters", ns)
    if c is None:
        sys.exit(3)
    print(c.get("total", "0"), c.get("passed", "0"), c.get("failed", "0"))
    sys.exit(0)
names = {}
for test in root.iterfind("t:TestDefinitions/t:UnitTest", ns):
    m = test.find("t:TestMethod", ns)
    if m is not None:
        names[test.get("id")] = m.get("className") + "." + m.get("name")
failed = set()
for r in root.iterfind("t:Results/t:UnitTestResult", ns):
    if r.get("outcome") == "Failed":
        failed.add(names.get(r.get("testId"), "?"))
for name in sorted(failed):
    print(name)
PY
}

filter=()
if [ -n "$skip" ] && [ -f "$skip" ]; then
    mapfile -t skipped < <(grep -v '^$' "$skip")
    if [ "${#skipped[@]}" -gt 0 ]; then
        echo "::warning::skipping ${#skipped[@]} tests listed in $skip"
        filter=(--filter "$(printf 'FullyQualifiedName!=%s&' "${skipped[@]}" | sed 's/&$//')")
    fi
fi

rm -rf "$out"
"${run[@]}" "${filter[@]}" --logger "trx;LogFileName=full.trx"
code=$?
[ "$code" = 0 ] && exit 0

mapfile -t failed < <(trx failed "$out/full.trx")
if [ "${#failed[@]}" = 0 ] || printf '%s\n' "${failed[@]}" | grep -qx '?'; then
    echo "::error::test run failed (exit $code) but no failed tests could be read from the trx, not retrying"
    exit 1
fi
if [ "${#failed[@]}" -gt "$most" ]; then
    echo "::error::${#failed[@]} tests failed, more than $most, treating as real failures"
    exit 1
fi

echo "${#failed[@]} failed in the full run, re-running each one alone"
for attempt in $(seq 1 "$tries"); do
    left=()
    for name in "${failed[@]}"; do
        log="retry-$attempt-$(echo "$name" | tr -c 'A-Za-z0-9_.' '_' | cut -c1-150).trx"
        "${run[@]}" --filter "FullyQualifiedName=$name" --logger "trx;LogFileName=$log" > /dev/null
        rc=$?
        read -r total passed bad < <(trx counts "$out/$log" || echo "0 0 1")
        if [ "$rc" = 0 ] && [ "${total:-0}" -gt 0 ] && [ "${passed:-0}" = "$total" ] && [ "${bad:-1}" = 0 ]; then
            echo "passed alone (try $attempt): $name"
        else
            echo "still failing (try $attempt): $name"
            left+=("$name")
        fi
    done
    if [ "${#left[@]}" = 0 ]; then
        echo "::warning::${#failed[@]} tests only passed when run alone: ${failed[*]}"
        exit 0
    fi
    failed=("${left[@]}")
done

for name in "${failed[@]}"; do
    echo "::error::$name fails even when run alone"
done
exit 1
