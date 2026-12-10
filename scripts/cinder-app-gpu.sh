#!/bin/bash
set -eu
H=/srv/cinder/home/cinder
case "${1:-}" in
  sober|roblox) NAME=sober; CMD='exec flatpak run --no-documents-portal org.vinegarhq.Sober' ;;
  modrinth|minecraft) NAME=modrinth; CMD='exec flatpak run --no-documents-portal com.modrinth.ModrinthApp' ;;
  steam) NAME=steam; CMD='exec env SDL_VIDEO_X11_XRANDR=0 /usr/games/steam -no-cef-sandbox -cef-disable-gpu' ;;
  *) echo "usage: cinder-app-gpu sober|modrinth|steam" >&2; exit 2 ;;
esac
U=cinder-app-$NAME
if systemctl is-active --quiet "$U"; then exit 0; fi
systemctl reset-failed "$U" 2>/dev/null || true
exec systemd-run --quiet --collect --unit="$U" \
  -p User=cinder -p Group=cinder -p Slice=cinder.slice -p WorkingDirectory=$H \
  -p BindPaths=$H/.sys/tmp:/tmp -p BindPaths=$H/.sys/var-tmp:/var/tmp -p BindReadOnlyPaths=/tmp/.X11-unix \
  -p MemoryMax=6G -p TimeoutStopSec=2 -p "InaccessiblePaths=-/dev/nvidia-uvm-tools -/dev/dri/card0" \
  -p StandardOutput=null -p StandardError=null \
  --setenv=HOME=$H --setenv=DISPLAY=:2 --setenv=XAUTHORITY=/run/cinder-x/auth2 --setenv=XDG_RUNTIME_DIR=/run/user/1001 \
  --setenv=__GLX_VENDOR_LIBRARY_NAME=nvidia --setenv=__EGL_VENDOR_LIBRARY_FILENAMES=/usr/share/glvnd/egl_vendor.d/10_nvidia.json \
  --setenv=VK_ICD_FILENAMES=/usr/share/vulkan/icd.d/nvidia_icd.json \
  /bin/bash -lc "for s in /tmp/dbus-*; do [ -S \"\$s\" ] && export DBUS_SESSION_BUS_ADDRESS=unix:path=\$s && break; done; $CMD"
