#!/usr/bin/env bash
set -u

SYSTEMD=/etc/systemd/system
XCONF=/etc/X11/xorg-cinder2.conf
XDIR=/etc/X11/cinder2.conf.d
DESKTOP_D=$SYSTEMD/cinder-desktop.service.d
SESSION_D=$SYSTEMD/cinder-session.service.d
BACKUPS=/srv/cinder/backup
DISPLAY_NUM=2
XAUTH=/run/cinder-x/auth2
NV_XORG=/usr/lib/x86_64-linux-gnu/nvidia/xorg
GAME_BLOCK="-/dev/nvidia-uvm-tools -/dev/dri/card0"
FULL_BLOCK="-/dev/nvidia0 -/dev/nvidiactl -/dev/nvidia-uvm -/dev/nvidia-uvm-tools -/dev/nvidia-modeset -/dev/dri"
FILES=("$XCONF" "$DESKTOP_D/gpu.conf" "$SESSION_D/gpu.conf")
DIRS=("$XDIR" "$DESKTOP_D" "$SESSION_D")

mode=""
from=""
loose=0
busy_ok=0
auto_rollback=1

usage() {
    cat <<'EOF'
desktop-gpu.sh --check | --apply | --rollback [options]

  --check      read only: what is installed, what is running, and the GPU tests if the nvidia X server is already up
  --apply      back up, write the small config files, swap Xvfb :2 for a headless nvidia Xorg on :2, verify, roll back by itself if :2 does not come up
  --rollback   put the Xvfb setup back exactly (needs a backup dir, newest one by default)

  --from DIR        rollback from this backup dir
  --loose           skip DevicePolicy/DeviceAllow on the X unit (use if the strict list stops Xorg from starting)
  --even-if-busy    apply although training, a game or a picture job is on the GPU (do not)
  --no-auto-rollback  leave a failed apply as it is for inspection
EOF
}

say() { printf '%s\n' "$*"; }
warn() { printf 'WARN: %s\n' "$*" >&2; }
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
ok() { printf '  ok    %s\n' "$*"; }
bad() { printf '  FAIL  %s\n' "$*"; fails=$((fails + 1)); }
note() { printf '  --    %s\n' "$*"; }

fails=0

sudo_cmd() {
    if [ "$(id -u)" -eq 0 ]; then "$@"; else sudo -n "$@"; fi
}

need_root() {
    [ "$(id -u)" -eq 0 ] || die "run with sudo"
}

xorg_running() {
    pgrep -f "^/usr/lib/xorg/Xorg :$DISPLAY_NUM " >/dev/null 2>&1
}

xvfb_running() {
    pgrep -f "^/usr/bin/Xvfb :$DISPLAY_NUM " >/dev/null 2>&1
}

x_answers() {
    DISPLAY=:$DISPLAY_NUM XAUTHORITY=$XAUTH timeout 10 xdpyinfo >/dev/null 2>&1
}

wait_x() {
    local i
    for i in $(seq "${1:-60}"); do
        x_answers && return 0
        sleep 1
    done
    return 1
}

clean_x() {
    rm -f "/tmp/.X${DISPLAY_NUM}-lock" "/tmp/.X11-unix/X${DISPLAY_NUM}"
}

drm_nodes() {
    local card render
    card=$(readlink -f /dev/dri/by-path/pci-0000:01:00.0-card 2>/dev/null || true)
    render=$(readlink -f /dev/dri/by-path/pci-0000:01:00.0-render 2>/dev/null || true)
    printf '%s\n%s\n' "${card:-/dev/dri/card1}" "${render:-/dev/dri/renderD128}"
}

write_xorg_conf() {
    cat <<EOF
Section "ServerFlags"
  Option "AutoAddGPU" "false"
  Option "AutoBindGPU" "false"
  Option "AutoAddDevices" "false"
  Option "DontVTSwitch" "true"
EndSection
Section "Files"
  ModulePath "$NV_XORG,/usr/lib/xorg/modules"
EndSection
Section "Device"
  Identifier "cgpu"
  Driver "nvidia"
  BusID "PCI:1:0:0"
  Option "AllowEmptyInitialConfiguration" "True"
  Option "UseDisplayDevice" "None"
EndSection
Section "Screen"
  Identifier "cscr"
  Device "cgpu"
  DefaultDepth 24
  SubSection "Display"
    Depth 24
    Virtual 1920 1080
  EndSubSection
EndSection
Section "ServerLayout"
  Identifier "clayout"
  Screen 0 "cscr"
EndSection
EOF
}

write_desktop_dropin() {
    local card render
    card=$(drm_nodes | sed -n 1p)
    render=$(drm_nodes | sed -n 2p)
    cat <<EOF
[Unit]
After=gpu-xorg.service
StartLimitIntervalSec=0

[Service]
User=root
Group=root
Environment=
Environment=HOME=/root
ExecStartPre=-/usr/bin/nvidia-modprobe -c0 -u -m
ExecStart=
ExecStart=/usr/lib/xorg/Xorg :$DISPLAY_NUM -config $XCONF -configdir $XDIR -auth $XAUTH -noreset -nolisten tcp -nolisten local -novtswitch -sharevts +extension GLX +extension MIT-SHM vt8
Restart=on-failure
RestartSec=5
NoNewPrivileges=yes
ProtectHome=yes
ProtectSystem=full
IPAddressDeny=any
RestrictAddressFamilies=AF_UNIX AF_NETLINK
EOF
    if [ "$loose" -eq 0 ]; then
        cat <<EOF
DevicePolicy=closed
DeviceAllow=/dev/nvidia0 rw
DeviceAllow=/dev/nvidiactl rw
DeviceAllow=/dev/nvidia-uvm rw
DeviceAllow=/dev/nvidia-modeset rw
DeviceAllow=/dev/dri/card0 rw
DeviceAllow=$card rw
DeviceAllow=$render rw
DeviceAllow=/dev/tty rw
DeviceAllow=/dev/tty0 rw
DeviceAllow=/dev/tty8 rw
EOF
    fi
}

write_session_dropin() {
    cat <<EOF
[Service]
Environment=__GLX_VENDOR_LIBRARY_NAME=mesa
Environment=__EGL_VENDOR_LIBRARY_FILENAMES=/usr/share/glvnd/egl_vendor.d/50_mesa.json
Environment=VK_ICD_FILENAMES=/usr/share/vulkan/icd.d/lvp_icd.json
ExecStartPre=
ExecStartPre=/bin/sh -c 'for i in \$(seq 150); do xdpyinfo >/dev/null 2>&1 && exit 0; sleep 0.2; done; exit 1'
ExecStartPre=-/usr/bin/xset s off -dpms
EOF
}

pre_checks() {
    local problems=0
    [ -x /usr/lib/xorg/Xorg ] || { warn "no /usr/lib/xorg/Xorg"; problems=1; }
    [ -f "$NV_XORG/nvidia_drv.so" ] || { warn "no nvidia_drv.so (xserver-xorg-video-nvidia-580)"; problems=1; }
    [ -f "$NV_XORG/libglxserver_nvidia.so" ] || { warn "no libglxserver_nvidia.so"; problems=1; }
    [ -f "$SYSTEMD/cinder-desktop.service" ] || { warn "no cinder-desktop.service"; problems=1; }
    [ -f "$SYSTEMD/cinder-session.service" ] || { warn "no cinder-session.service"; problems=1; }
    command -v nvidia-smi >/dev/null || { warn "no nvidia-smi"; problems=1; }
    [ -e /usr/local/bin/cinder-x-auth ] || { warn "no cinder-x-auth"; problems=1; }
    [ "$problems" -eq 0 ]
}

busy_reasons() {
    local apps
    apps=$(nvidia-smi --query-compute-apps=pid,process_name --format=csv,noheader 2>/dev/null || true)
    printf '%s\n' "$apps" | grep -qi "venv-train\|train" && echo "a training run is using the GPU"
    [ -e /srv/cinder/maintenance ] && echo "the maintenance flag /srv/cinder/maintenance exists (training or retrain window)"
    pgrep -f "SteamLaunch|org.vinegarhq.Sober|net.minecraft.client" >/dev/null 2>&1 && echo "a game is running on her desktop"
    curl -s -m 3 http://127.0.0.1:11434/api/ps 2>/dev/null | grep -q '"name"' || echo "Ollama has no model loaded (the 2026-12-05 :3 test starved its GPU discovery; start the X server only while her chat model is resident)"
    return 0
}

status_check() {
    say "== desktop-gpu check ($(date -Is))"
    say "-- packages and files"
    for p in xserver-xorg-core xserver-xorg-video-nvidia-580 libnvidia-gl-580 libnvidia-gl-580:i386 mesa-utils vulkan-tools x11-utils xdotool ffmpeg; do
        if dpkg -s "$p" >/dev/null 2>&1; then ok "$p"; else bad "$p not installed"; fi
    done
    [ -f "$NV_XORG/nvidia_drv.so" ] && ok "nvidia_drv.so" || bad "nvidia_drv.so missing"
    [ -f /usr/share/vulkan/icd.d/nvidia_icd.json ] && ok "nvidia_icd.json (covers 32-bit too, library_path has no directory)" || bad "nvidia_icd.json missing"
    [ -f /usr/share/vulkan/icd.d/lvp_icd.json ] && ok "lvp_icd.json (software vulkan for blocked units)" || bad "lvp_icd.json missing"
    for f in "${FILES[@]}"; do [ -f "$f" ] && ok "present $f" || note "absent  $f"; done
    say "-- gpu"
    nvidia-smi --query-gpu=name,driver_version,memory.used,memory.total --format=csv,noheader 2>&1 | sed 's/^/  /'
    nvidia-smi --query-compute-apps=pid,process_name,used_memory --format=csv,noheader 2>&1 | sed 's/^/  proc /'
    say "-- units"
    for u in cinder-desktop cinder-session cinder-cs gpu-xorg ollama; do printf '  %-16s %s\n' "$u" "$(systemctl is-active "$u" 2>&1)"; done
    if xorg_running; then ok ":$DISPLAY_NUM is Xorg"; elif xvfb_running; then note ":$DISPLAY_NUM is still Xvfb"; else bad ":$DISPLAY_NUM has no X server"; fi
    systemctl show cinder-desktop -p User -p DevicePolicy -p DeviceAllow 2>/dev/null | sed 's/^/  /'
    systemctl show cinder-session -p InaccessiblePaths 2>/dev/null | sed 's/^/  /'
    say "-- would block an apply now"
    local reasons
    reasons=$(busy_reasons)
    if [ -n "$reasons" ]; then printf '%s\n' "$reasons" | sed 's/^/  BUSY  /'; else ok "nothing busy"; fi
    if xorg_running; then gpu_tests; fi
    say "== done, $fails problem(s)"
    [ "$fails" -eq 0 ]
}

as_cinder() {
    local gpu=$1
    shift
    local -a props=(-p User=cinder -p Group=cinder -p Slice=cinder.slice -p NoNewPrivileges=yes -p ProtectProc=invisible -p BindReadOnlyPaths=/tmp/.X11-unix
        -E DISPLAY=:$DISPLAY_NUM -E XAUTHORITY=$XAUTH -E HOME=/srv/cinder/home/cinder -E LANG=C.UTF-8)
    if [ "$gpu" = 1 ]; then
        props+=(-p "InaccessiblePaths=$GAME_BLOCK" -E __GLX_VENDOR_LIBRARY_NAME=nvidia -E VK_ICD_FILENAMES=/usr/share/vulkan/icd.d/nvidia_icd.json)
    else
        props+=(-p "InaccessiblePaths=$FULL_BLOCK" -E __GLX_VENDOR_LIBRARY_NAME=mesa -E VK_ICD_FILENAMES=/usr/share/vulkan/icd.d/lvp_icd.json)
    fi
    sudo_cmd systemd-run --quiet --wait --pipe --collect "${props[@]}" -- "$@" 2>&1
}

gpu_tests() {
    say "-- gpu tests on :$DISPLAY_NUM"
    local out
    out=$(DISPLAY=:$DISPLAY_NUM XAUTHORITY=$XAUTH xdpyinfo 2>&1)
    printf '%s\n' "$out" | grep -q "NV-GLX" && ok "X server has NV-GLX" || bad "no NV-GLX, this is not the nvidia server"
    printf '%s\n' "$out" | grep -q "dimensions: *1920x1080" && ok "screen is 1920x1080" || bad "screen is not 1920x1080"
    printf '%s\n' "$out" | grep -q "^ *MIT-SHM\$" && ok "extension MIT-SHM" || note "MIT-SHM missing, ffmpeg and xwd fall back to plain GetImage (slower copies, same pictures)"
    for ext in Composite DAMAGE XFIXES XTEST RANDR; do
        printf '%s\n' "$out" | grep -q "^ *$ext\$" && ok "extension $ext" || bad "extension $ext missing"
    done
    if ! printf '%s\n' "$out" | grep -q "^ *XTEST\$"; then
        printf '%s\n' "$out" | sed -n '/number of extensions/,/default screen/p' | tr -s ' \n' ' ' | sed 's/^/        listed: /'
        echo
        DISPLAY=:$DISPLAY_NUM XAUTHORITY=$XAUTH xinput list 2>&1 | sed 's/^/        xinput: /'
        DISPLAY=:$DISPLAY_NUM XAUTHORITY=$XAUTH xdpyinfo -ext XTEST 2>&1 | head -3 | sed 's/^/        ext: /'
    fi
    out=$(as_cinder 1 glxinfo -B)
    printf '%s\n' "$out" | grep -q "OpenGL renderer string: .*Quadro" && ok "game unit: glxinfo renders on the Quadro" || { bad "game unit: glxinfo is not NVIDIA"; printf '%s\n' "$out" | head -5 | sed 's/^/        /'; }
    printf '%s\n' "$out" | grep -q "direct rendering: Yes" && ok "game unit: direct rendering" || bad "game unit: no direct rendering"
    out=$(as_cinder 1 vulkaninfo --summary)
    printf '%s\n' "$out" | grep -q "driverName *= NVIDIA" && ok "game unit: vulkan sees the NVIDIA device" || bad "game unit: vulkaninfo has no NVIDIA device"
    out=$(as_cinder 1 sh -c 'timeout 7 glxgears 2>&1 | tail -2')
    printf '%s\n' "$out" | grep -q "FPS" && ok "game unit: glxgears $(printf '%s\n' "$out" | tail -1)" || bad "game unit: glxgears printed nothing"
    out=$(as_cinder 1 nvidia-smi --query-compute-apps=pid,process_name --format=csv,noheader)
    note "game unit sees the GPU process list: $(printf '%s\n' "$out" | wc -l) line(s)"
    out=$(as_cinder 0 glxinfo -B)
    printf '%s\n' "$out" | grep -qi "llvmpipe" && ok "blocked unit: glxinfo falls back to llvmpipe" || { bad "blocked unit: glxinfo is not llvmpipe"; printf '%s\n' "$out" | head -5 | sed 's/^/        /'; }
    out=$(as_cinder 0 sh -c 'head -c0 /dev/nvidia0 2>&1; echo rc=$?')
    printf '%s\n' "$out" | grep -q "rc=0" && bad "blocked unit can open /dev/nvidia0" || ok "blocked unit cannot open /dev/nvidia0"
    out=$(as_cinder 0 vulkaninfo --summary)
    printf '%s\n' "$out" | grep "driverName" | grep -qi "NVIDIA" && bad "blocked unit sees an NVIDIA vulkan device" || ok "blocked unit has no NVIDIA vulkan device (the NVIDIA layers in the layer list are only names)"
    out=$(as_cinder 0 env -u VK_ICD_FILENAMES vulkaninfo --summary)
    printf '%s\n' "$out" | grep "driverName" | grep -qi "NVIDIA" && bad "blocked unit enumerates the NVIDIA device through the default ICD search" || ok "blocked unit finds no NVIDIA device even with the default ICD search"
    out=$(as_cinder 0 nvidia-smi -L)
    printf '%s\n' "$out" | grep -q "GPU 0" && bad "blocked unit can run nvidia-smi" || ok "blocked unit cannot talk to the driver (nvidia-smi fails)"
    local shot=/tmp/desktop-gpu-shot.png
    rm -f "$shot"
    as_cinder 0 ffmpeg -y -loglevel error -f x11grab -i :$DISPLAY_NUM -frames:v 1 "$shot" >/dev/null 2>&1
    if [ -s "$shot" ]; then ok "ffmpeg x11grab as her (blocked unit): $(stat -c %s "$shot") bytes"; else bad "ffmpeg x11grab produced no file"; fi
    rm -f "$shot"
    out=$(as_cinder 0 sh -c 'xdotool mousemove 100 100 && xdotool getmouselocation')
    printf '%s\n' "$out" | grep -q "x:100 y:100" && ok "xdotool (XTEST) moves the pointer" || bad "xdotool failed: $out"
    out=$(as_cinder 0 sh -c 'xwd -root -silent | wc -c')
    [ "${out:-0}" -gt 100000 ] 2>/dev/null && ok "xwd -root as her: $out bytes" || bad "xwd -root gave $out"
    out=$(sudo_cmd runuser -u ned -- env DISPLAY=:$DISPLAY_NUM XAUTHORITY=/home/ned/.Xauthority xdpyinfo 2>&1 | grep -c "dimensions")
    [ "$out" = 1 ] && ok "ned's cookie (ACL) still opens :$DISPLAY_NUM, so the bot's capture path works" || bad "ned cannot open :$DISPLAY_NUM with his own cookie"
}

backup() {
    local stamp dir f d
    stamp=$(date +%Y%m%d-%H%M%S)
    dir=$BACKUPS/desktop-gpu-$stamp
    mkdir -p "$dir/files"
    : >"$dir/manifest.txt"
    for d in "${DIRS[@]}"; do [ -e "$d" ] && echo "olddir $d" >>"$dir/manifest.txt" || echo "newdir $d" >>"$dir/manifest.txt"; done
    for f in "${FILES[@]}"; do
        if [ -f "$f" ]; then
            install -D -m 644 "$f" "$dir/files$f"
            echo "old $f" >>"$dir/manifest.txt"
        else
            echo "new $f" >>"$dir/manifest.txt"
        fi
    done
    for f in "$SYSTEMD/cinder-desktop.service" "$SYSTEMD/cinder-session.service" "$SYSTEMD/cinder.slice" /etc/cinder-net.nft /usr/local/bin/cinder-x-auth; do
        [ -f "$f" ] && install -D -m 644 "$f" "$dir/units$f"
    done
    {
        date -Is
        systemctl is-active cinder-desktop cinder-session cinder-cs
        pgrep -af "Xvfb :$DISPLAY_NUM" || true
        nvidia-smi --query-gpu=memory.used,memory.total --format=csv,noheader
    } >"$dir/pre-state.txt" 2>&1
    ln -sfn "$dir" "$BACKUPS/desktop-gpu-latest"
    echo "$dir"
}

stop_desktop() {
    systemctl stop cinder-session cinder-desktop 2>/dev/null
    clean_x
}

start_desktop() {
    systemctl reset-failed cinder-desktop cinder-session 2>/dev/null
    systemctl start cinder-desktop
    wait_x 60 || return 1
    systemctl start cinder-session
    return 0
}

do_rollback() {
    need_root
    local dir=${from:-$BACKUPS/desktop-gpu-latest} line kind path
    dir=$(readlink -f "$dir" 2>/dev/null || echo "$dir")
    [ -f "$dir/manifest.txt" ] || die "no manifest in $dir"
    say "rolling back from $dir"
    stop_desktop
    while read -r kind path; do
        case $kind in
            new) rm -f "$path" ;;
            old) install -D -m 644 "$dir/files$path" "$path" ;;
        esac
    done <"$dir/manifest.txt"
    while read -r kind path; do
        [ "$kind" = newdir ] && rmdir "$path" 2>/dev/null
    done <"$dir/manifest.txt"
    for line in cinder-desktop.service cinder-session.service; do
        if [ -f "$dir/units$SYSTEMD/$line" ] && ! cmp -s "$dir/units$SYSTEMD/$line" "$SYSTEMD/$line"; then
            install -m 644 "$dir/units$SYSTEMD/$line" "$SYSTEMD/$line"
            say "restored $line from the backup"
        fi
    done
    systemctl daemon-reload
    if start_desktop; then
        xvfb_running && say "Xvfb :$DISPLAY_NUM is back" || warn "X answers but it is not Xvfb"
    else
        warn "Xvfb did not come back, journalctl -u cinder-desktop -n 40"
        return 1
    fi
    return 0
}

do_apply() {
    need_root
    pre_checks || die "pre-checks failed"
    local reasons
    reasons=$(busy_reasons)
    if [ -n "$reasons" ] && [ "$busy_ok" -eq 0 ]; then
        printf '%s\n' "$reasons" | sed 's/^/BUSY: /' >&2
        die "not applying while that is true (--even-if-busy to override)"
    fi
    local dir work changed=0
    work=$(mktemp -d)
    write_xorg_conf >"$work/xorg"
    write_desktop_dropin >"$work/desktop"
    write_session_dropin >"$work/session"
    cmp -s "$work/xorg" "$XCONF" || changed=1
    cmp -s "$work/desktop" "$DESKTOP_D/gpu.conf" || changed=1
    cmp -s "$work/session" "$SESSION_D/gpu.conf" || changed=1
    if [ "$changed" -eq 0 ] && xorg_running && x_answers; then
        rm -rf "$work"
        say "already applied, nothing changed, nothing restarted"
        return 0
    fi
    dir=$(backup)
    say "backup in $dir"
    mkdir -p "$XDIR" "$DESKTOP_D" "$SESSION_D"
    install -m 644 "$work/xorg" "$XCONF"
    install -m 644 "$work/desktop" "$DESKTOP_D/gpu.conf"
    install -m 644 "$work/session" "$SESSION_D/gpu.conf"
    rm -rf "$work"
    if [ -n "$(command -v systemd-analyze)" ]; then
        systemd-analyze verify "$SYSTEMD/cinder-desktop.service" 2>&1 | grep -v "^$" | sed 's/^/verify: /' || true
    fi
    systemctl daemon-reload
    say "stopping her desktop (:$DISPLAY_NUM), starting the nvidia Xorg"
    stop_desktop
    if ! start_desktop || ! xorg_running; then
        warn "the nvidia X server did not come up on :$DISPLAY_NUM"
        tail -25 /var/log/Xorg.$DISPLAY_NUM.log 2>/dev/null | sed 's/^/Xorg.log: /'
        journalctl -u cinder-desktop -n 15 --no-pager 2>/dev/null | sed 's/^/journal: /'
        if [ "$auto_rollback" -eq 1 ]; then
            from=$dir
            do_rollback
            die "apply failed and was rolled back"
        fi
        die "apply failed, left as is"
    fi
    sleep 5
    systemctl is-active --quiet cinder-session || warn "cinder-session is not active yet"
    fails=0
    gpu_tests
    if [ "$fails" -gt 0 ] && [ "$auto_rollback" -eq 1 ]; then
        warn "$fails check(s) failed, rolling back"
        from=$dir
        do_rollback
        die "apply failed its checks and was rolled back"
    fi
    say "applied. rollback: sudo $0 --rollback"
    return 0
}

while [ $# -gt 0 ]; do
    case $1 in
        --check|--apply|--rollback) mode=$1 ;;
        --from) from=${2:-}; shift ;;
        --loose) loose=1 ;;
        --even-if-busy) busy_ok=1 ;;
        --no-auto-rollback) auto_rollback=0 ;;
        -h|--help) usage; exit 0 ;;
        *) usage; exit 2 ;;
    esac
    shift
done

case $mode in
    --check) status_check ;;
    --apply) do_apply ;;
    --rollback) do_rollback ;;
    *) usage; exit 2 ;;
esac
