#!/usr/bin/env bash
set -uo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
script="$here/cinder-auto-update.sh"
root=$(mktemp -d "${TMPDIR:-/tmp}/cinder-au-test.XXXXXX")
trap 'rm -rf "$root"' EXIT
fake="$root/fake"
bin="$root/bin"
target="$root/srv/app"
mkdir -p "$fake/rel" "$fake/http" "$bin" "$target/data" "$root/home"
pass=0
fail=0

cat > "$bin/gh" <<'SH'
#!/usr/bin/env bash
echo "gh $*" >> "$FAKE/calls"
expr=""
args=("$@")
for ((i = 0; i < ${#args[@]}; i++)); do
    [ "${args[i]}" = --jq ] && expr="${args[i + 1]}"
done
case "$1 $2" in
    "api repos/"*"/releases?"*) jq -r "$expr" < "$FAKE/releases.json" ;;
    "api repos/"*"/releases/latest") jq -r "$expr" <<< "{\"tag_name\": \"$(cat "$FAKE/tag")\"}" ;;
    "api repos/"*"/compare/"*) jq -r "$expr" <<< "{\"status\": \"$(cat "$FAKE/where" 2>/dev/null || echo identical)\"}" ;;
    "api repos/"*"/check-runs"*) jq -r "$expr" < "$FAKE/checks.json" ;;
    "api repos/"*"/commits/"*) jq -r "$expr" <<< "{\"sha\": \"$(cat "$FAKE/sha")\"}" ;;
    "release download")
        dir=.
        for ((i = 0; i < ${#args[@]}; i++)); do
            [ "${args[i]}" = -D ] && dir="${args[i + 1]}"
        done
        cp "$FAKE"/rel/* "$dir/"
        ;;
    *) exit 1 ;;
esac
SH

cat > "$bin/ssh" <<'SH'
#!/usr/bin/env bash
echo "ssh $*" >> "$FAKE/calls"
while [ $# -gt 0 ]; do
    case "$1" in
        -o|-l|-p|-i) shift 2 ;;
        -*) shift ;;
        *) break ;;
    esac
done
shift
exec bash -c "$*"
SH

cat > "$bin/sudo" <<'SH'
#!/usr/bin/env bash
[ "$1" = -n ] && shift
exec "$@"
SH

cat > "$bin/systemctl" <<'SH'
#!/usr/bin/env bash
case "$1" in
    restart)
        echo "restart" >> "$FAKE/calls"
        if grep -q broken "$TARGET/cinder"; then rm -f "$FAKE/active"; else touch "$FAKE/active"; fi
        ;;
    is-active) [ -f "$FAKE/active" ] ;;
    *) exit 1 ;;
esac
SH

cat > "$bin/curl" <<'SH'
#!/usr/bin/env bash
cat > /dev/null
url="${*: -1}"
f="$FAKE/http/$(echo "${url#*://*/}" | tr '/' '_')"
[ -f "$f" ] && cat "$f"
SH

cat > "$bin/notify" <<'SH'
#!/usr/bin/env bash
echo "$*" >> "$FAKE/notes"
SH
chmod +x "$bin"/*

release() {
    local tag="$1" body="$2"
    rm -rf "$fake/rel" "$root/pub"
    mkdir -p "$fake/rel" "$root/pub"
    printf '#!/bin/sh\necho %s\n' "$body" > "$root/pub/cinder"
    chmod +x "$root/pub/cinder"
    echo "$body" > "$root/pub/version.txt"
    tar -C "$root/pub" -czf "$fake/rel/cinder-linux-x64.tar.gz" .
    (cd "$fake/rel" && sha256sum cinder-linux-x64.tar.gz > cinder-linux-x64.tar.gz.sha256)
    echo "$tag" > "$fake/tag"
    echo "${tag#*-}0000000000000000000000000000000" | cut -c1-40 > "$fake/sha"
}

checks() {
    printf '{"check_runs": [{"name": "build-and-test", "conclusion": "%s", "completed_at": "1"}, {"name": "format-and-scan", "conclusion": "success", "completed_at": "1"}, {"name": "large-files", "conclusion": "success", "completed_at": "1"}]}' "$1" > "$fake/checks.json"
}

idle() {
    echo '{"jobs": [{"status": "done"}]}' > "$fake/http/api_jobs"
    echo '{"running": false}' > "$fake/http/api_training"
    echo ok > "$fake/http/api_status"
}

cat > "$root/env" <<EOT
AUTO_UPDATE_ENABLED=1
TARGET_SSH=tester@fakehost
TARGET_DIR=$target
SERVICE=cinder
HEALTH_URL=http://127.0.0.1:8080/api/status
HEALTH_TIMEOUT=4
BUSY_CHECK_1='http://127.0.0.1:8080/api/jobs|if has("jobs") then ([.jobs[] | select(.status != "done")] | length > 0) else "unknown" end'
BUSY_CHECK_2='http://127.0.0.1:8080/api/training|if has("running") then .running == true else "unknown" end'
NOTIFY_CMD=$bin/notify
STATE_DIR=$root/state
EOT

au() {
    PATH="$bin:$PATH" HOME="$root/home" FAKE="$fake" TARGET="$target" CINDER_AUTO_UPDATE_ENV="$root/env" bash "$script" "$@"
}

check() {
    local what="$1"
    shift
    if "$@"; then
        pass=$((pass + 1))
        echo "ok   $what"
    else
        fail=$((fail + 1))
        echo "FAIL $what"
    fi
}

printf '#!/bin/sh\necho v1\n' > "$target/cinder"
echo v1 > "$target/version.txt"
echo keep > "$target/data/brain.db"
echo keep > "$target/persona.md"
touch "$fake/active"
idle
checks success
release main-aaaaaaa v2

sed -i 's/^AUTO_UPDATE_ENABLED=1/AUTO_UPDATE_ENABLED=0/' "$root/env"
au > /dev/null
check "disabled run does nothing" test ! -e "$fake/calls" -a ! -e "$root/state"
sed -i 's/^AUTO_UPDATE_ENABLED=0/AUTO_UPDATE_ENABLED=1/' "$root/env"

out=$(au --dry-run)
check "dry run says what it would deploy" grep -q "would deploy main-aaaaaaa" <<< "$out"
check "dry run never uses ssh" bash -c "! grep -q '^ssh' '$fake/calls'"
check "dry run changes nothing" grep -qx v1 "$target/version.txt"

sed -i 's/^TARGET_SSH=.*/TARGET_SSH=ned@cinder-host.example.com/' "$root/env"
check "placeholder target is refused" bash -c "! PATH='$bin:$PATH' HOME='$root/home' FAKE='$fake' CINDER_AUTO_UPDATE_ENV='$root/env' bash '$script' > /dev/null"
sed -i 's/^TARGET_SSH=.*/TARGET_SSH=tester@fakehost/' "$root/env"

checks failure
au > /dev/null
check "red CI is not deployed" grep -qx v1 "$target/version.txt"
checks success

echo diverged > "$fake/where"
au > /dev/null
check "a build that is not on main is not deployed" grep -qx v1 "$target/version.txt"
echo behind > "$fake/where"

echo '{"jobs": [{"status": "running"}]}' > "$fake/http/api_jobs"
au > /dev/null
check "busy queue waits" grep -qx v1 "$target/version.txt"
idle
rm -f "$fake/http/api_training"
au > /dev/null
check "unreachable busy check counts as busy" grep -qx v1 "$target/version.txt"
echo '{"state": "idle"}' > "$fake/http/api_training"
au > /dev/null
check "a missing key counts as busy" grep -qx v1 "$target/version.txt"
echo '<html>login</html>' > "$fake/http/api_training"
au > /dev/null
check "a login page counts as busy" grep -qx v1 "$target/version.txt"
idle

au > /dev/null
check "deploys the new build" grep -qx v2 "$target/version.txt"
check "keeps data and excluded files" grep -qx keep "$target/data/brain.db"
check "keeps persona.md" grep -qx keep "$target/persona.md"
check "backs up the old build" grep -qx v1 "$target.prev/version.txt"
check "records the tag" grep -qx main-aaaaaaa "$root/state/last"
check "notifies" grep -q "deployed main-aaaaaaa" "$fake/notes"

: > "$fake/calls"
au > /dev/null
check "same tag again does nothing" bash -c "! grep -q 'release download' '$fake/calls'"

release main-bbbbbbb broken
au > /dev/null
check "broken build is rolled back" grep -qx v2 "$target/version.txt"
check "rolled back service is up" test -f "$fake/active"
check "broken tag is remembered" grep -qx main-bbbbbbb "$root/state/failed"
check "rollback is notified" grep -q "rolled back" "$fake/notes"
: > "$fake/calls"
au > /dev/null
check "broken tag is not retried" bash -c "! grep -q '^ssh' '$fake/calls'"

release main-ccccccc v3
echo "0000000000000000000000000000000000000000000000000000000000000000  cinder-linux-x64.tar.gz" > "$fake/rel/cinder-linux-x64.tar.gz.sha256"
au > /dev/null
check "bad sha256 is not deployed" grep -qx v2 "$target/version.txt"

release main-ddddddd v4
exec 8> "$root/state/lock"
flock -n 8
au > /dev/null
check "a second run waits for the lock" grep -qx v2 "$target/version.txt"
exec 8>&-
au > /dev/null
check "deploys after the lock is free" grep -qx v4 "$target/version.txt"

check "log file was written" grep -q "deployed main-ddddddd" "$root/state/update.log"
out=$(au --status)
check "status shows the last tag" grep -q "last deployed: main-ddddddd" <<< "$out"

cat > "$fake/releases.json" <<'EOT'
[
  {"tag_name": "dev-3333333", "prerelease": true, "draft": false, "created_at": "2026-12-04T00:00:00Z"},
  {"tag_name": "beta-9999999", "prerelease": true, "draft": true, "created_at": "2026-12-05T00:00:00Z"},
  {"tag_name": "beta-2222222", "prerelease": true, "draft": false, "created_at": "2026-12-03T00:00:00Z"},
  {"tag_name": "main-eeeeeee", "prerelease": false, "draft": false, "created_at": "2026-12-06T00:00:00Z"},
  {"tag_name": "beta-1111111", "prerelease": true, "draft": false, "created_at": "2026-12-01T00:00:00Z"}
]
EOT

release main-ddddddd v4
: > "$fake/calls"
au > /dev/null
check "stable never reads the prerelease list" bash -c "! grep -q 'releases?' '$fake/calls'"

echo "CHANNEL=nightly" >> "$root/env"
out=$(au --dry-run 2>&1)
check "an unknown channel is refused" grep -q "CHANNEL must be stable, beta or dev" <<< "$out"
check "an unknown channel changes nothing" grep -qx v4 "$target/version.txt"

sed -i 's/^CHANNEL=.*/CHANNEL=beta/' "$root/env"
release beta-2222222 v5
: > "$fake/calls"
out=$(au --dry-run)
check "beta dry run picks the newest beta release" grep -q "would deploy beta-2222222" <<< "$out"
au > /dev/null
check "beta deploys the beta build" grep -qx v5 "$target/version.txt"
check "beta checks the commit is on beta" grep -q "compare/beta\.\.\." "$fake/calls"
check "beta records its tag" grep -qx beta-2222222 "$root/state/last"
out=$(au --status)
check "status shows the channel" grep -q "channel:       beta" <<< "$out"

echo diverged > "$fake/where"
sed -i 's/^CHANNEL=.*/CHANNEL=dev/' "$root/env"
release dev-3333333 v6
au > /dev/null
check "a dev build that is not on dev is not deployed" grep -qx v5 "$target/version.txt"
echo behind > "$fake/where"
: > "$fake/calls"
au > /dev/null
check "dev deploys the newest dev release" grep -qx v6 "$target/version.txt"
check "dev checks the commit is on dev" grep -q "compare/dev\.\.\." "$fake/calls"

echo '[{"tag_name": "main-eeeeeee", "prerelease": false, "draft": false, "created_at": "2026-12-06T00:00:00Z"}]' > "$fake/releases.json"
: > "$fake/calls"
au > /dev/null
check "no dev release yet does nothing" bash -c "! grep -q 'release download' '$fake/calls'"

sed -i 's/^CHANNEL=.*/CHANNEL=stable/' "$root/env"
release main-fffffff v7
au > /dev/null
check "back on stable follows the latest main release" grep -qx v7 "$target/version.txt"

echo "$pass passed, $fail failed"
[ "$fail" = 0 ]
