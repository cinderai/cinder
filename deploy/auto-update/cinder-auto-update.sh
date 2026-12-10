#!/usr/bin/env bash
set -uo pipefail

ENV_FILE="${CINDER_AUTO_UPDATE_ENV:-$HOME/.config/cinder-auto-update/env}"
if [ -f "$ENV_FILE" ]; then
    set -a
    . "$ENV_FILE"
    set +a
fi

AUTO_UPDATE_ENABLED="${AUTO_UPDATE_ENABLED:-0}"
REPO="${REPO:-cinderai/cinder}"
CHANNEL="${CHANNEL:-stable}"
ASSET="${ASSET:-cinder-linux-x64.tar.gz}"
REQUIRED_CHECKS="${REQUIRED_CHECKS:-build-and-test format-and-scan large-files}"
STATE_DIR="${STATE_DIR:-$HOME/.local/state/cinder-auto-update}"
LOG_FILE="${LOG_FILE:-$STATE_DIR/update.log}"
LOG_MAX_BYTES="${LOG_MAX_BYTES:-1048576}"
LOG_KEEP="${LOG_KEEP:-3}"
TARGET_SSH="${TARGET_SSH:-}"
SSH_OPTS="${SSH_OPTS:--o BatchMode=yes -o ConnectTimeout=10}"
TARGET_DIR="${TARGET_DIR:-}"
SERVICE="${SERVICE:-}"
HEALTH_URL="${HEALTH_URL:-}"
HEALTH_TIMEOUT="${HEALTH_TIMEOUT:-60}"
HTTP_VIA_SSH="${HTTP_VIA_SSH:-1}"
HTTP_HEADER="${HTTP_HEADER:-}"
EXCLUDES="${EXCLUDES:-data/ ui/ logs/ *.env .env cinder.env* persona.md appearance.md look.txt desktop_apps.json}"
NOTIFY_CMD="${NOTIFY_CMD:-}"

mode=run
case "${1:-}" in
    "") ;;
    --dry-run) mode=dry ;;
    --status) mode=status ;;
    -h|--help) echo "usage: $(basename "$0") [--dry-run|--status]"; exit 0 ;;
    *) echo "unknown option $1" >&2; exit 2 ;;
esac

if [ "$mode" = run ] && [ "$AUTO_UPDATE_ENABLED" != 1 ]; then
    exit 0
fi

last_file="$STATE_DIR/last"
failed_file="$STATE_DIR/failed"

rotate() {
    [ -f "$LOG_FILE" ] || return 0
    [ "$(stat -c %s "$LOG_FILE")" -gt "$LOG_MAX_BYTES" ] || return 0
    local i
    for ((i = LOG_KEEP - 1; i >= 1; i--)); do
        [ -f "$LOG_FILE.$i" ] && mv -f "$LOG_FILE.$i" "$LOG_FILE.$((i + 1))"
    done
    mv -f "$LOG_FILE" "$LOG_FILE.1"
    rm -f "$LOG_FILE.$((LOG_KEEP + 1))"
}

log() {
    local line
    line="$(date '+%F %T') $*"
    echo "$line"
    if [ "$mode" = run ]; then
        rotate
        echo "$line" >> "$LOG_FILE"
    fi
}

notify() {
    log "$1"
    if [ "$mode" = run ] && [ -n "$NOTIFY_CMD" ]; then
        "$NOTIFY_CMD" "cinder auto-update: $1" || log "notify command failed"
    fi
}

die() {
    log "error: $*"
    exit 1
}

read -ra ssh_opts <<< "$SSH_OPTS"

remote() {
    ssh "${ssh_opts[@]}" "$TARGET_SSH" "$@"
}

fetch() {
    local url="$1" conf=""
    [ -n "$HTTP_HEADER" ] && conf="header = \"$HTTP_HEADER\""
    if [ "$HTTP_VIA_SSH" = 1 ]; then
        printf '%s\n' "$conf" | remote "curl -fsS --max-time 10 -K - $(printf %q "$url")"
    else
        printf '%s\n' "$conf" | curl -fsS --max-time 10 -K - "$url"
    fi
}

case "$CHANNEL" in
    stable) branch=main ;;
    beta|dev) branch=$CHANNEL ;;
    *) echo "CHANNEL must be stable, beta or dev, not '$CHANNEL'" >&2; exit 2 ;;
esac

latest_tag() {
    if [ "$CHANNEL" = stable ]; then
        gh api "repos/$REPO/releases/latest" --jq .tag_name
    else
        gh api "repos/$REPO/releases?per_page=50" \
            --jq "[.[] | select(.prerelease and (.draft | not) and (.tag_name | test(\"^$branch-[0-9a-f]{7,40}\$\")))] | sort_by(.created_at) | last | .tag_name // \"\""
    fi
}

ci_ok() {
    local sha="$1" name state
    for name in $REQUIRED_CHECKS; do
        state=$(gh api "repos/$REPO/commits/$sha/check-runs?per_page=100" \
            --jq "[.check_runs[] | select(.name == \"$name\")] | sort_by(.completed_at) | last | .conclusion // \"missing\"") || return 1
        if [ "$state" != success ]; then
            echo "$name: $state"
            return 1
        fi
    done
}

busy() {
    local i var spec url expr out found=0
    for i in 1 2 3 4 5 6 7 8 9; do
        var="BUSY_CHECK_$i"
        spec="${!var:-}"
        [ -n "$spec" ] || continue
        found=1
        url="${spec%%|*}"
        expr="${spec#*|}"
        if ! out=$(fetch "$url"); then
            echo "busy check $i: $url did not answer"
            return 0
        fi
        out=$(printf '%s' "$out" | jq -c "$expr" 2>/dev/null) || out=""
        if [ "$out" != false ]; then
            echo "busy check $i: $url says busy (${out:-no answer})"
            return 0
        fi
    done
    if [ "$found" = 0 ]; then
        echo "no BUSY_CHECK_n configured"
        return 0
    fi
    return 1
}

healthy() {
    local until=$((SECONDS + HEALTH_TIMEOUT))
    while [ "$SECONDS" -lt "$until" ]; do
        if remote "systemctl is-active --quiet $(printf %q "$SERVICE")" && fetch "$HEALTH_URL" > /dev/null; then
            return 0
        fi
        sleep 3
    done
    return 1
}

sync_dirs() {
    local from="$1" to="$2" args=() pattern
    for pattern in $EXCLUDES; do
        args+=(--exclude "$pattern")
    done
    rsync -a --checksum --delete -e "ssh ${ssh_opts[*]}" "${args[@]}" "$from" "$to"
}

remote_sync() {
    local from="$1" to="$2" pattern ex=""
    for pattern in $EXCLUDES; do
        ex+=" --exclude $(printf %q "$pattern")"
    done
    remote "rsync -a --checksum --delete$ex $(printf %q "$from") $(printf %q "$to")"
}

restart() {
    remote "sudo -n systemctl restart $(printf %q "$SERVICE")"
}

if [ "$mode" = status ]; then
    echo "enabled:       $AUTO_UPDATE_ENABLED (env file: $ENV_FILE$([ -f "$ENV_FILE" ] || echo ', missing'))"
    echo "repo:          $REPO"
    echo "channel:       $CHANNEL (follows $branch)"
    echo "last deployed: $(cat "$last_file" 2>/dev/null || echo none)"
    echo "failed tag:    $(cat "$failed_file" 2>/dev/null || echo none)"
    tag=$(latest_tag 2>/dev/null) || tag="unknown"
    echo "latest:        ${tag:-no $CHANNEL release yet}"
    if [[ "$tag" =~ ^$branch-[0-9a-f]{7,40}$ ]]; then
        sha=$(gh api "repos/$REPO/commits/$tag" --jq .sha 2>/dev/null)
        if why=$(ci_ok "$sha"); then echo "ci:            green ($sha)"; else echo "ci:            not green ($why)"; fi
    fi
    if command -v systemctl > /dev/null; then
        enabled=$(systemctl --user is-enabled cinder-auto-update.timer 2>/dev/null)
        active=$(systemctl --user is-active cinder-auto-update.timer 2>/dev/null)
        echo "timer:         ${enabled:-not installed} / ${active:-inactive}"
    fi
    if [ -f "$LOG_FILE" ]; then
        echo "log ($LOG_FILE):"
        tail -n 10 "$LOG_FILE" | sed 's/^/  /'
    fi
    exit 0
fi

if [ "$mode" = run ]; then
    mkdir -p "$STATE_DIR"
    exec 9> "$STATE_DIR/lock"
    if ! flock -n 9; then
        echo "another run is in progress"
        exit 0
    fi
    for var in TARGET_SSH TARGET_DIR SERVICE HEALTH_URL; do
        [ -n "${!var}" ] || die "$var is not set in $ENV_FILE"
        case "${!var}" in
            *example.*|*ned@*|*changeme*) die "$var still has the placeholder value from env.example" ;;
        esac
    done
    [ "${TARGET_DIR%/}" != "" ] && [ "${TARGET_DIR%/}" != "/" ] || die "TARGET_DIR is not a safe path"
fi

tag=$(latest_tag) || die "could not read the latest $CHANNEL release of $REPO"
if [ -z "$tag" ]; then
    [ "$mode" = dry ] && echo "$REPO has no $CHANNEL release yet, nothing to do"
    exit 0
fi
[[ "$tag" =~ ^$branch-[0-9a-f]{7,40}$ ]] || die "latest $CHANNEL release tag '$tag' does not look like $branch-<sha>"
last=$(cat "$last_file" 2>/dev/null || true)
if [ "$tag" = "$last" ]; then
    [ "$mode" = dry ] && echo "$tag is already deployed, nothing to do"
    exit 0
fi
if [ "$tag" = "$(cat "$failed_file" 2>/dev/null || true)" ]; then
    [ "$mode" = dry ] && echo "$tag failed before and was rolled back, waiting for a newer release (delete $failed_file to retry)"
    exit 0
fi

sha=$(gh api "repos/$REPO/commits/$tag" --jq .sha) || die "could not resolve $tag"
where=$(gh api "repos/$REPO/compare/$branch...$sha" --jq .status) || die "could not compare $sha with $branch"
case "$where" in
    identical|behind) ;;
    *) log "$tag: $sha is not on $branch ($where), skipping"; exit 0 ;;
esac
if ! why=$(ci_ok "$sha"); then
    log "$tag: CI is not green on $sha ($why), skipping"
    exit 0
fi

work=$(mktemp -d "${TMPDIR:-/tmp}/cinder-au.XXXXXX")
trap 'rm -rf "$work"' EXIT
gh release download "$tag" -R "$REPO" -p "$ASSET" -p "$ASSET.sha256" -D "$work" > /dev/null || die "download of $tag failed"
(cd "$work" && sha256sum -c --status "$ASSET.sha256") || die "$tag: sha256 does not match, not deploying"
mkdir "$work/publish"
tar -xzf "$work/$ASSET" -C "$work/publish" || die "$tag: could not unpack $ASSET"
[ -x "$work/publish/cinder" ] || die "$tag: the archive has no cinder executable"

if [ "$mode" = dry ]; then
    echo "auto-update enabled: $AUTO_UPDATE_ENABLED"
    echo "channel: $CHANNEL ($branch)"
    echo "would deploy $tag ($sha), last deployed: ${last:-none}"
    echo "ci green, $ASSET downloaded and sha256 verified ($(du -sh "$work/publish" | cut -f1) unpacked)"
    echo "then, on ${TARGET_SSH:-<TARGET_SSH unset>}:"
    checks=0
    for i in 1 2 3 4 5 6 7 8 9; do
        var="BUSY_CHECK_$i"
        [ -n "${!var:-}" ] && checks=$((checks + 1))
    done
    echo "  check busy: $checks BUSY_CHECK_n set; any busy or unreachable = wait for the next tick"
    echo "  rsync ${TARGET_DIR:-<TARGET_DIR>}/ -> ${TARGET_DIR:-<TARGET_DIR>}.prev/ (excluding: $EXCLUDES)"
    echo "  rsync new publish -> ${TARGET_DIR:-<TARGET_DIR>}/ (same excludes)"
    echo "  sudo -n systemctl restart ${SERVICE:-<SERVICE>}"
    echo "  wait up to ${HEALTH_TIMEOUT}s for systemctl is-active and ${HEALTH_URL:-<HEALTH_URL>}"
    echo "  on failure: rsync .prev back, restart again, mark $tag as failed"
    echo "nothing was changed"
    exit 0
fi

if why=$(busy); then
    log "$tag waiting: $why"
    exit 0
fi

log "deploying $tag ($sha), was ${last:-none}"
dir="${TARGET_DIR%/}"
remote_sync "$dir/" "$dir.prev/" || die "backup of $dir to $dir.prev failed, nothing changed"
if ! sync_dirs "$work/publish/" "$TARGET_SSH:$dir/"; then
    remote_sync "$dir.prev/" "$dir/"
    restart
    echo "$tag" > "$failed_file"
    notify "$tag: copying failed, restored the previous build"
    exit 1
fi

if restart && healthy; then
    echo "$tag" > "$last_file"
    rm -f "$failed_file"
    notify "deployed $tag (was ${last:-none})"
    exit 0
fi

log "$tag did not come up healthy in ${HEALTH_TIMEOUT}s, rolling back"
echo "$tag" > "$failed_file"
remote_sync "$dir.prev/" "$dir/" || { notify "$tag failed and the rollback copy failed too, check the server"; exit 1; }
if restart && healthy; then
    notify "$tag failed its health check, rolled back to ${last:-the previous build}"
else
    notify "$tag failed and the rolled back build is not healthy either, check the server"
fi
exit 1
