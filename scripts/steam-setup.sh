#!/usr/bin/env bash
set -euo pipefail

CINDER_HOME=/srv/cinder/home/cinder
LIB=/srv/cinder/steam-lib
DL=$CINDER_HOME/.cache/steam-dl
STEAM_ROOT=$CINDER_HOME/.steam/debian-installation
CMD_DIR=$CINDER_HOME/steamcmd
COMPAT=$STEAM_ROOT/compatibilitytools.d
LOG=$CINDER_HOME/steam-setup.log
CMD_URL=https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz
GE_API=https://api.github.com/repos/GloriousEggroll/proton-ge-custom/releases
FLATPAK_USER_DIR=$CINDER_HOME/.local/share/flatpak

DRY=0
STEPS=""
for a in "$@"; do
  case "$a" in
    --dry) DRY=1 ;;
    --only=*) STEPS="${a#--only=}" ;;
    *) echo "usage: $0 [--dry] [--only=check,library,steamcmd,proton,flatpak]"; exit 64 ;;
  esac
done

want() { [ -z "$STEPS" ] || [[ ",$STEPS," == *",$1,"* ]]; }

export HOME=$CINDER_HOME
export TMPDIR=$DL
export XDG_CACHE_HOME=$CINDER_HOME/.cache
export XDG_DATA_HOME=$CINDER_HOME/.local/share
export XDG_CONFIG_HOME=$CINDER_HOME/.config
export PIP_CACHE_DIR=$DL/pip
export FLATPAK_USER_DIR

log() { printf '%s %s\n' "$(date '+%F %T')" "$*" | tee -a "$LOG" >&2; }
run() { if [ "$DRY" = 1 ]; then log "dry: $*"; else "$@"; fi; }

under_srv() {
  local p
  p=$(readlink -m -- "$1")
  case "$p" in
    /srv/cinder/*) return 0 ;;
    *) log "refusing, $1 resolves to $p which is not under /srv/cinder"; exit 70 ;;
  esac
}

if [ "$(id -un)" != cinder ]; then
  echo "run this as user cinder: sudo -u cinder env HOME=$CINDER_HOME $0" >&2
  exit 65
fi

for d in "$CINDER_HOME" "$LIB" "$DL" "$STEAM_ROOT" "$CMD_DIR" "$FLATPAK_USER_DIR"; do under_srv "$d"; done
[ "$DRY" = 1 ] || mkdir -p "$DL" "$XDG_CACHE_HOME" "$XDG_DATA_HOME" "$XDG_CONFIG_HOME" "$PIP_CACHE_DIR"
[ "$DRY" = 1 ] || touch "$LOG"
log "steam-setup start dry=$DRY steps=${STEPS:-all}"

SUDO_NEEDED=()

check() {
  log "check: disk"
  df -h / /srv/cinder | tee -a "$LOG" >&2
  local free_gb
  free_gb=$(df -BG --output=avail /srv/cinder | tail -1 | tr -dc 0-9)
  [ "${free_gb:-0}" -ge 60 ] || { log "less than 60 GB free on /srv/cinder, stopping"; exit 71; }
  log "check: 32-bit libs and drivers"
  local missing=()
  for pkg in libc6:i386 libgl1:i386 libnvidia-gl-580:i386 libvulkan1:i386 mesa-vulkan-drivers:i386 steam-libs-i386:i386 flatpak bubblewrap xdotool wmctrl xvfb tesseract-ocr ffmpeg curl; do
    dpkg -s "$pkg" >/dev/null 2>&1 || missing+=("$pkg")
  done
  if [ ${#missing[@]} -gt 0 ]; then
    SUDO_NEEDED+=("sudo apt install -y ${missing[*]}")
    log "missing packages: ${missing[*]}"
  else
    log "all needed packages are installed, no apt required"
  fi
  command -v steam >/dev/null || SUDO_NEEDED+=("sudo apt install -y steam-installer")
  local ns
  ns=$(sysctl -n kernel.apparmor_restrict_unprivileged_userns 2>/dev/null || echo 0)
  if [ "$ns" = 1 ]; then
    log "apparmor restricts unprivileged user namespaces. Ubuntu ships profiles for steam and flatpak that allow them. If Proton or Flatpak fail with bwrap errors under her NoNewPrivileges units, set LAUNCHER_ALLOW_NEW_PRIVS=1 in cinder-cs.env"
  fi
  [ -w "$STEAM_ROOT" ] || log "steam client not bootstrapped yet, start it once with: steam -silent"
}

library() {
  log "library: $LIB"
  if [ ! -d "$LIB" ] || [ ! -w "$LIB" ]; then
    SUDO_NEEDED+=("sudo install -d -o cinder -g cinder -m 755 $LIB")
    log "library folder is missing or not writable, needs the sudo command printed at the end"
    return 0
  fi
  run mkdir -p "$LIB/steamapps/common" "$LIB/steamapps/compatdata" "$LIB/steamapps/shadercache" "$LIB/steamapps/downloading"
  [ -d "$STEAM_ROOT" ] || { log "steam root missing, run steam once first"; return 0; }
  local link=$STEAM_ROOT/steamapps
  if [ -L "$link" ]; then
    [ "$(readlink -f "$link")" = "$LIB/steamapps" ] && { log "steamapps already points at the library"; return 0; }
    run rm -- "$link"
  elif [ -d "$link" ]; then
    run cp -a "$link/." "$LIB/steamapps/"
    run rm -rf -- "$link"
  fi
  run ln -s "$LIB/steamapps" "$link"
  log "steamapps now lives in $LIB/steamapps"
}

steamcmd() {
  log "steamcmd: $CMD_DIR"
  if [ -x "$CMD_DIR/steamcmd.sh" ]; then log "steamcmd already unpacked"; return 0; fi
  run mkdir -p "$CMD_DIR"
  run curl -fsSL --max-time 300 -o "$DL/steamcmd_linux.tar.gz" "$CMD_URL"
  if [ "$DRY" != 1 ]; then
    tar -tzf "$DL/steamcmd_linux.tar.gz" | grep -qx 'steamcmd.sh' || { log "steamcmd archive looks wrong"; exit 72; }
    tar -xzf "$DL/steamcmd_linux.tar.gz" -C "$CMD_DIR"
    rm -f "$DL/steamcmd_linux.tar.gz"
  fi
  log "steamcmd unpacked, its first run downloads its own updates: $CMD_DIR/steamcmd.sh +quit"
}

proton() {
  log "proton: GE into $COMPAT"
  if ls -d "$COMPAT"/GE-Proton* >/dev/null 2>&1; then log "a GE-Proton is already installed"; return 0; fi
  run mkdir -p "$COMPAT"
  local json tag url sums
  if [ "$DRY" = 1 ]; then log "dry: would query $GE_API/latest and download the tar.gz plus its .sha512sum"; return 0; fi
  json=$(curl -fsSL --max-time 60 "$GE_API/latest")
  tag=$(printf '%s' "$json" | python3 -I -c 'import json,sys; print(json.load(sys.stdin)["tag_name"])')
  [[ "$tag" =~ ^GE-Proton[0-9A-Za-z._-]+$ ]] || { log "odd release tag: $tag"; exit 73; }
  url=https://github.com/GloriousEggroll/proton-ge-custom/releases/download/$tag/$tag.tar.gz
  sums=https://github.com/GloriousEggroll/proton-ge-custom/releases/download/$tag/$tag.sha512sum
  curl -fSL --max-time 1800 -o "$DL/$tag.tar.gz" "$url"
  curl -fsSL --max-time 60 -o "$DL/$tag.sha512sum" "$sums"
  (cd "$DL" && sha512sum -c "$tag.sha512sum") || { log "checksum failed, deleting"; rm -f "$DL/$tag.tar.gz"; exit 74; }
  tar -xzf "$DL/$tag.tar.gz" -C "$COMPAT"
  rm -f "$DL/$tag.tar.gz" "$DL/$tag.sha512sum"
  log "installed $tag"
  default_compat "$tag"
}

default_compat() {
  local cfg=$STEAM_ROOT/config/config.vdf
  [ -f "$cfg" ] || { log "no config.vdf yet, set Steam Play for all titles in Steam > Settings > Compatibility after the first login"; return 0; }
  if pgrep -u cinder -f 'ubuntu12_32/steam' >/dev/null; then
    log "steam is running, not touching config.vdf. close it (steam -shutdown) and rerun --only=proton, or pick $1 in Settings > Compatibility"
    return 0
  fi
  cp -a "$cfg" "$cfg.bak-$(date +%s)"
  python3 -I - "$cfg" "$1" <<'PY'
import re, sys
path, tool = sys.argv[1], sys.argv[2]
text = open(path, encoding="utf-8").read()
if '"CompatToolMapping"' in text:
    sys.exit(0)
block = '\t\t\t\t"CompatToolMapping"\n\t\t\t\t{\n\t\t\t\t\t"0"\n\t\t\t\t\t{\n\t\t\t\t\t\t"name"\t\t"%s"\n\t\t\t\t\t\t"config"\t\t""\n\t\t\t\t\t\t"priority"\t\t"75"\n\t\t\t\t\t}\n\t\t\t\t}\n' % tool
m = re.search(r'"Steam"\s*\{\s*\n', text)
if not m:
    sys.exit("no Steam block in config.vdf")
open(path, "w", encoding="utf-8").write(text[:m.end()] + block + text[m.end():])
PY
  log "set $1 as the default compatibility tool"
}

flatpaks() {
  log "flatpak: Sober and Modrinth, user dir $FLATPAK_USER_DIR"
  run mkdir -p "$FLATPAK_USER_DIR"
  for app in org.vinegarhq.Sober com.modrinth.ModrinthApp; do
    if flatpak info "$app" >/dev/null 2>&1; then
      log "$app is installed (system)"
    else
      SUDO_NEEDED+=("sudo flatpak install -y flathub $app")
      log "$app is not installed"
    fi
  done
  local drv
  drv=$(nvidia-smi --query-gpu=driver_version --format=csv,noheader 2>/dev/null | head -1 | tr . -)
  log "nvidia driver ${drv:-unknown}; her session has no gpu, so flatpak uses the mesa runtime and software rendering"
}

want check && check
want library && library
want steamcmd && steamcmd
want proton && proton
want flatpak && flatpaks

if [ ${#SUDO_NEEDED[@]} -gt 0 ]; then
  log "sudo commands ned has to approve and run:"
  for c in "${SUDO_NEEDED[@]}"; do log "  $c"; done
  exit 2
fi
log "steam-setup finished"
