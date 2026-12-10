#!/bin/bash
set -u
HOME_DIR=/srv/cinder/home/cinder
DESK=$HOME_DIR/Desktop
ICON=${ICON_SIZE:-64}
DRY=0
[ "${1:-}" = "--dry" ] && DRY=1

as_her() { if [ "$(id -un)" = cinder ]; then "$@"; else sudo -n -u cinder "$@"; fi; }

have() {
  case "$1" in
    flatpak:*) as_her flatpak info "${1#flatpak:}" >/dev/null 2>&1 ;;
    *) command -v "$1" >/dev/null 2>&1 || [ -x "$1" ] ;;
  esac
}

put() {
  local file=$1 name=$2 exec=$3 icon=$4 probe=$5
  if ! have "$probe"; then echo "skip $name (not installed)"; return; fi
  local body
  body=$(printf '[Desktop Entry]\nType=Application\nName=%s\nExec=%s\nIcon=%s\nTerminal=false\nStartupNotify=true\n' "$name" "$exec" "$icon")
  if [ "$DRY" = 1 ]; then echo "would write $file"; return; fi
  printf '%s\n' "$body" | as_her tee "$DESK/$file" >/dev/null
  as_her chmod 755 "$DESK/$file"
  echo "ok $name"
}

as_her mkdir -p "$DESK"

put steam.desktop Steam "sudo -n /usr/local/bin/cinder-app-gpu steam" steam /usr/games/steam
put roblox.desktop Roblox "sudo -n /usr/local/bin/cinder-app-gpu sober" org.vinegarhq.Sober flatpak:org.vinegarhq.Sober
put minecraft.desktop Minecraft "sudo -n /usr/local/bin/cinder-app-gpu modrinth" com.modrinth.ModrinthApp flatpak:com.modrinth.ModrinthApp

kept() { as_her test -e "$DESK/$1.desktop"; }
kept brave && put brave.desktop Brave "brave-browser --password-store=basic %U" brave-browser brave-browser
kept files && put files.desktop Files thunar org.xfce.thunar thunar
kept terminal && put terminal.desktop Terminal "xterm -fa Monospace -fs 13" utilities-terminal xterm
kept editor && put editor.desktop "Text Editor" mousepad org.xfce.mousepad mousepad

RC=$HOME_DIR/.config/xfce4/desktop/icons.screen.latest.rc
[ "$DRY" = 1 ] && exit 0
TARGET=$(as_her readlink -f "$RC")
if [ -z "$TARGET" ] || ! as_her test -f "$TARGET"; then echo "no icon rc yet, positions skipped"; exit 0; fi

pos() { printf '[%s]\nrow=%s\ncol=%s\n\n' "$1" "$2" "$3"; }
RCTEXT=$({
  printf '[xfdesktop-version-4.10.3+-rcfile_format]\n4.10.3+=true\n\n'
  r=0; for f in steam roblox minecraft; do as_her test -e "$DESK/$f.desktop" && { pos "$DESK/$f.desktop" $r 0; r=$((r+1)); }; done
  r=0; for f in brave; do as_her test -e "$DESK/$f.desktop" && { pos "$DESK/$f.desktop" $r 1; r=$((r+1)); }; done
  r=0; for f in files terminal editor; do as_her test -e "$DESK/$f.desktop" && { pos "$DESK/$f.desktop" $r 2; r=$((r+1)); }; done
  pos "$HOME_DIR" 0 3
  pos Trash 1 3
} )
PID=$(pgrep -u cinder -x xfce4-session | head -1)
[ -z "$PID" ] && { echo "xfce4-session not running, settings skipped"; exit 0; }
ENVV=()
while IFS= read -r -d '' kv; do ENVV+=("$kv"); done < <(sudo -n cat /proc/$PID/environ)
xf() { sudo -n nsenter -t "$PID" -m runuser -u cinder -- env "${ENVV[@]}" "$@"; }
set_prop() { xf xfconf-query -c xfce4-desktop -p "$1" -n -t "$2" -s "$3" 2>/dev/null || xf xfconf-query -c xfce4-desktop -p "$1" -t "$2" -s "$3"; }
set_prop /desktop-icons/style int 2
set_prop /desktop-icons/icon-size uint "$ICON"
set_prop /desktop-icons/use-custom-font-size bool true
set_prop /desktop-icons/font-size double 11
set_prop /desktop-icons/show-tooltips bool false
set_prop /desktop-icons/file-icons/show-filesystem bool false
set_prop /desktop-icons/file-icons/show-removable bool false
set_prop /desktop-icons/file-icons/show-home bool true
set_prop /desktop-icons/file-icons/show-trash bool true
xf xfdesktop --quit
for i in $(seq 30); do pgrep -u cinder -x xfdesktop >/dev/null || break; sleep 0.5; done
as_her cp "$TARGET" "$TARGET.bak-layout"
printf '%s\n' "$RCTEXT" | as_her tee "$TARGET" >/dev/null
sudo -n nsenter -t "$PID" -m runuser -u cinder -- env -i "${ENVV[@]}" setsid -f xfdesktop >/dev/null 2>&1
sleep 1
NEW=$(pgrep -u cinder -x xfdesktop | head -1)
CG=$(sudo -n cat /proc/$PID/cgroup | sed 's/^0:://')
[ -n "$NEW" ] && echo "$NEW" | sudo -n tee "/sys/fs/cgroup$CG/cgroup.procs" >/dev/null
echo "layout applied, xfdesktop $NEW in $CG"
