#!/usr/bin/env bash
set -u

SYSTEMD=/etc/systemd/system
UNIT=cinder-selkies.service
UNIT_FILE=$SYSTEMD/$UNIT
DEV_DIR=$SYSTEMD/$UNIT.d
DEV_FILE=$DEV_DIR/devices.conf
RUNNER=/usr/local/bin/cinder-selkies-run
SUDOERS=/etc/sudoers.d/cinder-selkies
DEFAULTS=/etc/default/cinder-selkies
BACKUPS=/srv/cinder/backup
DISPLAY_NUM=2
XAUTH=/run/cinder-x/auth2
PORT=8083
RUN_USER=ned
FILES=("$UNIT_FILE" "$DEV_FILE" "$RUNNER" "$SUDOERS")

mode=""
from=""
loose=0
smoke=0
fails=0

usage() {
    cat <<'EOF'
selkies-her-desktop.sh --check | --apply | --rollback [options]

  --check      read only: what is installed, whether her X server and the GPU are ready for a stream
  --apply      back up, write the small files, validate them, daemon-reload. Never starts the stream and never touches her desktop units
  --rollback   remove what --apply wrote (newest backup dir by default)

  --smoke      with --apply: also start the unit once with no client connected, check the port answers, then stop it
  --loose      skip DevicePolicy/DeviceAllow (use if the encoder reports permission denied)
  --from DIR   rollback from this backup dir
EOF
}

say() { printf '%s\n' "$*"; }
warn() { printf 'WARN: %s\n' "$*" >&2; }
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
ok() { printf '  ok    %s\n' "$*"; }
bad() { printf '  FAIL  %s\n' "$*"; fails=$((fails + 1)); }
note() { printf '  --    %s\n' "$*"; }

need_root() { [ "$(id -u)" -eq 0 ] || die "run with sudo"; }

xorg_nvidia() { pgrep -f "^/usr/lib/xorg/Xorg :$DISPLAY_NUM " >/dev/null 2>&1; }

x_query() {
    local out
    out=$(DISPLAY=:$DISPLAY_NUM XAUTHORITY=$XAUTH timeout 10 xdpyinfo 2>/dev/null) || return 1
    printf '%s\n' "$out"
}

write_unit() {
    cat <<EOF
[Unit]
Description=Selkies stream of her desktop :$DISPLAY_NUM, only while ned has control
After=cinder-desktop.service
Requisite=cinder-desktop.service
StartLimitIntervalSec=60
StartLimitBurst=5

[Service]
Type=simple
User=$RUN_USER
Group=$RUN_USER
RuntimeDirectory=cinder-selkies
RuntimeDirectoryMode=0700
Environment=HOME=/run/cinder-selkies
Environment=XDG_RUNTIME_DIR=/run/cinder-selkies
Environment=DISPLAY=:$DISPLAY_NUM
Environment=XAUTHORITY=$XAUTH
Environment=SELKIES_PORT=$PORT
EnvironmentFile=-$DEFAULTS
ExecStart=$RUNNER
Restart=on-failure
RestartSec=3
TimeoutStopSec=10
OOMScoreAdjust=300
MemoryMax=1800M
NoNewPrivileges=yes
ProtectSystem=full
ProtectHome=yes
CapabilityBoundingSet=
IPAddressDeny=any
IPAddressAllow=localhost
RestrictAddressFamilies=AF_UNIX AF_INET AF_INET6 AF_NETLINK
EOF
}

write_devices() {
    cat <<'EOF'
[Service]
DevicePolicy=closed
DeviceAllow=/dev/nvidia0 rw
DeviceAllow=/dev/nvidiactl rw
DeviceAllow=/dev/nvidia-uvm rw
DeviceAllow=/dev/nvidia-modeset rw
DeviceAllow=/dev/dri/renderD128 rw
EOF
}

write_runner() {
    cat <<'EOF'
#!/bin/bash
set -u
port=${SELKIES_PORT:-8083}
mode=software
if [ -e /dev/nvidia0 ] && pgrep -f '^/usr/lib/xorg/Xorg :2 ' >/dev/null 2>&1; then mode=gpu; fi
args=(
  --addr 127.0.0.1 --port "$port"
  --mode websockets --enable-dual-mode false
  --enable-basic-auth false
  --enable-resize false --manual-width 1920 --manual-height 1080
  --use-browser-cursors false
  --enable-clipboard true
  --audio-enabled false --microphone-enabled false --gamepad-enabled false --webcam-enabled false
  --enable-sharing false --file-transfers none --printing-enabled false --command-enabled false
  --ui-layout default
  --ui-sidebar-show-apps false --ui-sidebar-show-sharing false --ui-sidebar-show-files false
  --ui-sidebar-show-gamepads false --ui-sidebar-show-audio-settings false --ui-sidebar-show-webcam false
  --congestion-control true
)
if [ "$mode" = gpu ]; then
  args+=(--encoder h264enc --framerate 60,8-60 --video-bitrate 12000,1000-30000 --video-streaming-mode true)
else
  args+=(--encoder h264enc --use-cpu true --framerate 30,8-30 --video-bitrate 5000,1000-10000)
fi
logger -t cinder-selkies "starting on :2 ($mode)"
exec /usr/bin/selkies "${args[@]}" ${CINDER_SELKIES_EXTRA:-}
EOF
}

write_sudoers() {
    cat <<EOF
$RUN_USER ALL=(root) NOPASSWD: /usr/bin/systemctl start $UNIT, /usr/bin/systemctl stop $UNIT
EOF
}

status_check() {
    say "== selkies-her-desktop check ($(date -Is))"
    say "-- selkies"
    if [ -x /usr/bin/selkies ]; then ok "$(/usr/bin/selkies --version 2>&1 | head -1)"; else bad "no /usr/bin/selkies"; fi
    /usr/bin/selkies --help 2>&1 | grep -q -- "--ui-layout" && ok "build knows --ui-layout, --manual-width, --mode" || bad "this selkies build is older than the flags in $RUNNER"
    say "-- her display :$DISPLAY_NUM"
    local info
    if info=$(x_query); then
        ok "X server on :$DISPLAY_NUM answers with the cookie $XAUTH"
        printf '%s\n' "$info" | grep -q "dimensions: *1920x1080" && ok "screen is 1920x1080" || bad "screen is not 1920x1080 ($(printf '%s\n' "$info" | grep dimensions))"
        printf '%s\n' "$info" | grep -qx " *XTEST" && ok "XTEST is there (selkies needs it for input)" || bad "no XTEST extension, selkies could not type or click"
        printf '%s\n' "$info" | grep -q "NV-GLX\|NVIDIA" && ok "nvidia X server" || note "software X server (Xvfb)"
    else
        bad "can not read :$DISPLAY_NUM as $(id -un) with $XAUTH"
    fi
    if xorg_nvidia; then ok "stream mode will be gpu (NVENC, 60 fps cap)"; else note "stream mode will be software (x264, 30 fps cap)"; fi
    if [ -e /dev/nvidia0 ]; then
        [ -r /dev/nvidia0 ] && [ -w /dev/nvidia0 ] && ok "/dev/nvidia0 is usable by $(id -un)" || note "/dev/nvidia0 not rw for $(id -un), NVENC needs it"
    else note "no /dev/nvidia0"; fi
    if command -v getfacl >/dev/null && getfacl -p "$XAUTH" 2>/dev/null | grep -q "^user:$RUN_USER:r"; then ok "$RUN_USER can read the cookie (ACL)"; else bad "no ACL for $RUN_USER on $XAUTH"; fi
    say "-- isolation"
    if [ "$(id -u)" -eq 0 ] && command -v nft >/dev/null; then
        nft list table inet cinder 2>/dev/null | grep -q "tcp dport 0-32767 reject" && ok "nft rejects her uid on local tcp ports below 32768, so $PORT is out of her reach" || bad "nft table inet cinder has no local-port reject, her uid could reach 127.0.0.1:$PORT"
    else note "run --check with sudo to verify the nft rule"; fi
    ss -ltn 2>/dev/null | grep -q ":$PORT " && bad "something already listens on $PORT" || ok "port $PORT is free"
    say "-- installed files"
    local f
    for f in "${FILES[@]}"; do
        if [ -e "$f" ]; then
            case "$f" in
                "$UNIT_FILE") write_unit | cmp -s - "$f" && ok "$f (current)" || note "$f differs from what --apply writes" ;;
                "$DEV_FILE") write_devices | cmp -s - "$f" && ok "$f (current)" || note "$f differs (or --loose was used)" ;;
                "$RUNNER") write_runner | cmp -s - "$f" && ok "$f (current)" || note "$f differs from what --apply writes" ;;
                "$SUDOERS") write_sudoers | cmp -s - "$f" 2>/dev/null && ok "$f (current)" || note "$f differs or is unreadable" ;;
            esac
        else note "missing $f"; fi
    done
    say "-- state"
    local state
    state=$(systemctl is-active $UNIT 2>/dev/null || true)
    [ "$state" = active ] && warn "$UNIT is active: it should only run while control is on" || ok "$UNIT is $state"
    local avail
    avail=$(free -m | awk '/^Mem:/ {print $7}')
    [ "${avail:-0}" -lt 1500 ] && note "only ${avail} MB RAM available, a stream adds roughly 300-600 MB" || ok "${avail} MB RAM available"
    say "== $fails problem(s)"
    [ "$fails" -eq 0 ]
}

backup_dir=""

make_backup() {
    backup_dir=$BACKUPS/selkies-$(date +%Y%m%d-%H%M%S)
    mkdir -p "$backup_dir" || die "can not make $backup_dir"
    local f
    : > "$backup_dir/manifest"
    for f in "${FILES[@]}"; do
        if [ -e "$f" ]; then
            cp -a "$f" "$backup_dir/$(echo "$f" | tr / _)" || die "backup of $f failed"
            echo "had $f" >> "$backup_dir/manifest"
        else
            echo "none $f" >> "$backup_dir/manifest"
        fi
    done
    say "backup: $backup_dir"
}

apply() {
    need_root
    [ -x /usr/bin/selkies ] || die "no selkies"
    [ -f "$SYSTEMD/cinder-desktop.service" ] || die "no cinder-desktop.service"
    make_backup
    local tmp
    tmp=$(mktemp -d) || die "no temp dir"
    write_sudoers > "$tmp/sudoers"
    visudo -cf "$tmp/sudoers" >/dev/null || { rm -rf "$tmp"; die "sudoers file did not validate, nothing written"; }
    write_unit > "$tmp/unit"
    write_runner > "$tmp/runner"
    bash -n "$tmp/runner" || { rm -rf "$tmp"; die "runner has a syntax error, nothing written"; }
    install -m 0755 "$tmp/runner" "$RUNNER" || die "install runner"
    install -m 0644 "$tmp/unit" "$UNIT_FILE" || die "install unit"
    install -m 0440 "$tmp/sudoers" "$SUDOERS" || die "install sudoers"
    if [ "$loose" -eq 0 ]; then
        mkdir -p "$DEV_DIR"
        write_devices > "$tmp/dev"
        install -m 0644 "$tmp/dev" "$DEV_FILE" || die "install devices drop-in"
    else
        rm -f "$DEV_FILE"
        note "loose: no DevicePolicy"
    fi
    rm -rf "$tmp"
    systemd-analyze verify "$UNIT_FILE" 2>&1 | grep -v "^$" | head -5
    systemctl daemon-reload || die "daemon-reload failed"
    say "installed. $UNIT is not enabled and not started. Her desktop units were not touched."
    if [ "$smoke" -eq 1 ]; then smoke_test; fi
    say "next: bash $0 --check"
}

smoke_test() {
    say "-- smoke: start with no client, check the port, stop"
    systemctl start $UNIT || { bad "start failed: $(journalctl -u $UNIT -n 5 --no-pager 2>&1 | tail -3)"; return; }
    local i up=0
    for i in $(seq 20); do
        curl -s -m 2 -o /dev/null "http://127.0.0.1:$PORT/" && { up=1; break; }
        sleep 1
    done
    [ "$up" -eq 1 ] && ok "answers on 127.0.0.1:$PORT" || bad "no answer on $PORT"
    ss -ltn | grep ":$PORT " | grep -q "127.0.0.1" && ok "bound to loopback only" || bad "not bound to 127.0.0.1"
    journalctl -u $UNIT -n 40 --no-pager 2>/dev/null | grep -i "error\|denied\|panic" | head -5
    systemctl stop $UNIT
    systemctl is-active --quiet $UNIT && bad "still active after stop" || ok "stopped again"
    say "encoder is only chosen when a browser connects. After the first real session run: journalctl -u $UNIT | grep 'Mode:'  (want H264 (NVENC) on the nvidia desktop)"
}

rollback() {
    need_root
    local dir=${from:-$(ls -1d "$BACKUPS"/selkies-* 2>/dev/null | tail -1)}
    [ -n "$dir" ] && [ -f "$dir/manifest" ] || die "no backup dir with a manifest (use --from)"
    systemctl stop $UNIT 2>/dev/null
    local kind f
    while read -r kind f; do
        if [ "$kind" = had ]; then
            cp -a "$dir/$(echo "$f" | tr / _)" "$f" || warn "restore of $f failed"
        else
            rm -f "$f"
        fi
    done < "$dir/manifest"
    rmdir "$DEV_DIR" 2>/dev/null
    systemctl daemon-reload
    say "rolled back from $dir"
}

while [ $# -gt 0 ]; do
    case "$1" in
        --check|--apply|--rollback) mode=${1#--} ;;
        --smoke) smoke=1 ;;
        --loose) loose=1 ;;
        --from) shift; from=${1:-} ;;
        -h|--help) usage; exit 0 ;;
        *) usage; exit 2 ;;
    esac
    shift
done

case "$mode" in
    check) status_check ;;
    apply) apply ;;
    rollback) rollback ;;
    *) usage; exit 2 ;;
esac
