#!/usr/bin/env bash
set -u

RPC_DIR=/srv/cinder/rpc
BIN=/srv/cinder/cs/cinder
UNIT=cinder-rpc.service
UNIT_FILE=/etc/systemd/system/$UNIT
RUNTIME=/run/user/1001
HOME_DIR=/srv/cinder/home/cinder
FLATPAK_DIR=$HOME_DIR/.local/share/flatpak
SOBER=org.vinegarhq.Sober
MODRINTH=com.modrinth.ModrinthApp
SOBER_CFG=$HOME_DIR/.var/app/$SOBER/config/sober/config.json
SOCKET_ARG=xdg-run/discord-ipc-0
BACKUPS=/srv/cinder/backup

mode=""
from=""
no_start=0

usage() {
    cat <<'EOT'
rpc-setup.sh --check | --apply | --rollback [options]

  --check      read only: shows what is set up and what is missing
  --apply      make /srv/cinder/rpc, install and start cinder-rpc.service, let Sober and Modrinth see the socket, turn on Sober's discord rpc
  --rollback   stop and remove the service, take the flatpak overrides back, put Sober's config back from the newest backup (the rpc dir stays)

  --from DIR      rollback from this backup dir
  --no-start      apply everything but do not start the service

Run as ned with sudo rights. Writes only small files.
EOT
}

say() { printf '%s\n' "$*"; }
warn() { printf 'WARN: %s\n' "$*" >&2; }
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }

while [ $# -gt 0 ]; do
    case "$1" in
        --check|--apply|--rollback) mode=${1#--} ;;
        --from) from=${2:-}; shift ;;
        --no-start) no_start=1 ;;
        -h|--help) usage; exit 0 ;;
        *) usage; exit 2 ;;
    esac
    shift
done
[ -n "$mode" ] || { usage; exit 2; }

as_cinder() { sudo -n -u cinder env FLATPAK_USER_DIR="$FLATPAK_DIR" HOME="$HOME_DIR" "$@"; }

unit_text() {
    cat <<EOT
[Unit]
Description=Cinder discord-ipc bridge for her desktop apps
After=cinder-session.service
PartOf=cinder-session.service
ConditionPathExists=$RUNTIME

[Service]
Type=simple
Slice=cinder.slice
User=cinder
Group=cinder
Environment=XDG_RUNTIME_DIR=$RUNTIME
Environment=RPC_STATE=$RPC_DIR/activity.json
Environment=DOTNET_EnableDiagnostics=0
Environment=DOTNET_gcConcurrent=0
Environment=DOTNET_GCHeapHardLimit=0x8000000
Environment=DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
ExecStart=$BIN rpc-serve
Restart=on-failure
RestartSec=5
MemoryMax=250M
TasksMax=64
NoNewPrivileges=yes
ProtectSystem=strict
ProtectHome=read-only
PrivateTmp=yes
PrivateDevices=yes
ProtectKernelTunables=yes
ProtectKernelModules=yes
ProtectControlGroups=yes
RestrictAddressFamilies=AF_UNIX
RestrictNamespaces=yes
IPAddressDeny=any
CapabilityBoundingSet=
SystemCallArchitectures=native
LockPersonality=yes
ReadWritePaths=$RPC_DIR $RUNTIME

[Install]
WantedBy=cinder-session.service
EOT
}

latest_backup() { ls -1d "$BACKUPS"/rpc-* 2>/dev/null | sort | tail -1; }

check() {
    local bad=0
    if [ -d "$RPC_DIR" ]; then
        say "ok   $RPC_DIR exists ($(stat -c '%U:%G %a' "$RPC_DIR"))"
        [ "$(stat -c '%a' "$RPC_DIR")" = 2775 ] || { warn "$RPC_DIR should be mode 2775"; bad=1; }
    else
        warn "$RPC_DIR is missing"; bad=1
    fi
    [ -x "$BIN" ] && say "ok   $BIN is there" || { warn "$BIN missing"; bad=1; }
    if [ -f "$UNIT_FILE" ]; then
        say "ok   $UNIT installed, $(systemctl is-active $UNIT 2>/dev/null), $(systemctl is-enabled $UNIT 2>/dev/null)"
        diff -q <(unit_text) "$UNIT_FILE" >/dev/null || { warn "installed unit differs from this script"; bad=1; }
    else
        warn "$UNIT not installed"; bad=1
    fi
    [ -S "$RUNTIME/discord-ipc-0" ] && say "ok   socket $RUNTIME/discord-ipc-0" || { warn "no socket at $RUNTIME/discord-ipc-0 (needs the service running and her session up)"; bad=1; }
    local app
    for app in $SOBER $MODRINTH; do
        if as_cinder flatpak override --user --show "$app" 2>/dev/null | grep -q "discord-ipc-0"; then say "ok   $app sees the socket"; else warn "$app has no discord-ipc override"; bad=1; fi
    done
    if sudo -n -u cinder grep -q '"discord_rpc_enabled": true' "$SOBER_CFG" 2>/dev/null; then say "ok   Sober discord_rpc_enabled is true"; else warn "Sober discord_rpc_enabled is not true"; bad=1; fi
    sudo -n -u cinder grep -E '"discord_rpc_show_join_button"|"server_location_indicator_enabled"' "$SOBER_CFG" 2>/dev/null | sed 's/^/     /'
    [ -f "$RPC_DIR/activity.json" ] && say "ok   state file $(stat -c '%U:%G %a, %s bytes, %y' "$RPC_DIR/activity.json")" || { warn "no state file yet"; }
    [ $bad -eq 0 ] && say "everything is in place" || say "some pieces are missing"
    return $bad
}

apply() {
    [ -x "$BIN" ] || die "$BIN is missing, deploy the bot build with rpc-serve first"
    sudo -n true 2>/dev/null || die "needs passwordless sudo"
    id cinder >/dev/null 2>&1 || die "no user cinder"
    local stamp dir
    stamp=$(date +%Y%m%d-%H%M%S)
    dir=$BACKUPS/rpc-$stamp
    sudo -n mkdir -p "$dir" || die "can't make $dir"
    say "backup dir $dir"
    if sudo -n -u cinder test -f "$SOBER_CFG"; then
        sudo -n cp -p "$SOBER_CFG" "$dir/sober-config.json" || die "couldn't back up Sober's config"
    else
        warn "no Sober config yet at $SOBER_CFG, it is created when Sober first starts; run apply again after that"
    fi
    local app
    for app in $SOBER $MODRINTH; do
        if sudo -n -u cinder test -f "$FLATPAK_DIR/overrides/$app"; then sudo -n cp -p "$FLATPAK_DIR/overrides/$app" "$dir/override-$app" || die "couldn't back up the $app override"; fi
    done
    [ -f "$UNIT_FILE" ] && sudo -n cp -p "$UNIT_FILE" "$dir/$UNIT"

    sudo -n install -d -o cinder -g ned -m 2775 "$RPC_DIR" || die "couldn't make $RPC_DIR"
    sudo -n chmod 2775 "$RPC_DIR"
    say "made $RPC_DIR (cinder:ned, 2775)"

    unit_text | sudo -n tee "$UNIT_FILE" >/dev/null || die "couldn't write $UNIT_FILE"
    sudo -n systemctl daemon-reload || die "daemon-reload failed"
    say "wrote $UNIT_FILE"

    for app in $SOBER $MODRINTH; do
        if as_cinder flatpak override --user --filesystem=$SOCKET_ARG "$app"; then say "$app may see $SOCKET_ARG"; else warn "override for $app failed"; fi
    done

    if sudo -n -u cinder test -f "$SOBER_CFG"; then
        if sudo -n -u cinder grep -q '"discord_rpc_enabled": false' "$SOBER_CFG"; then
            sudo -n -u cinder sed -i 's/"discord_rpc_enabled": false/"discord_rpc_enabled": true/' "$SOBER_CFG" || die "couldn't edit Sober's config"
        fi
        sudo -n -u cinder grep -q '"discord_rpc_enabled": true' "$SOBER_CFG" && say "Sober discord_rpc_enabled is true" || warn "Sober config has no discord_rpc_enabled line I could set"
    fi

    if [ $no_start -eq 1 ]; then
        say "not starting it (--no-start). Start with: sudo systemctl enable --now $UNIT"
        return 0
    fi
    sudo -n systemctl enable --now $UNIT || die "couldn't start $UNIT, see: journalctl -u $UNIT"
    local i
    for i in 1 2 3 4 5 6 7 8 9 10; do
        [ -S "$RUNTIME/discord-ipc-0" ] 2>/dev/null && break
        sudo -n test -S "$RUNTIME/discord-ipc-0" && break
        sleep 1
    done
    sudo -n test -S "$RUNTIME/discord-ipc-0" && say "socket is up" || warn "no socket yet, check: journalctl -u $UNIT"
    say "Sober and Modrinth only see the socket when they START after the service is up; restart them if they were open"
    say "rollback with: $0 --rollback"
}

rollback() {
    local dir=${from:-$(latest_backup)}
    [ -n "$dir" ] && [ -d "$dir" ] || warn "no backup dir, only removing the service and overrides"
    sudo -n systemctl disable --now $UNIT 2>/dev/null
    sudo -n rm -f "$UNIT_FILE"
    sudo -n systemctl daemon-reload
    say "service removed"
    local app
    for app in $SOBER $MODRINTH; do
        if [ -n "$dir" ] && [ -f "$dir/override-$app" ]; then
            sudo -n -u cinder cp -p "$dir/override-$app" "$FLATPAK_DIR/overrides/$app" && say "restored the $app override"
        else
            as_cinder flatpak override --user --nofilesystem=$SOCKET_ARG "$app" && say "took $SOCKET_ARG away from $app"
        fi
    done
    if [ -n "$dir" ] && [ -f "$dir/sober-config.json" ]; then
        sudo -n cp -p "$dir/sober-config.json" "$SOBER_CFG" && sudo -n chown cinder:cinder "$SOBER_CFG" && say "restored Sober's config"
    fi
    say "left $RPC_DIR as it is"
}

case "$mode" in
    check) check ;;
    apply) apply ;;
    rollback) rollback ;;
esac
