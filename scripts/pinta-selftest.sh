#!/bin/bash
# draws a house on cinder's live Pinta (:2), checks every step by sampling screenshot colours
HOST=${HOST:-user@cinder-host}
OUT=${OUT:-/tmp/pinta-selftest.png}
SHOT=/tmp/pinta-selftest-step.png
WX=0; WY=27; WB=1080
FAILS=0

x() {
  ssh "$HOST" "sudo -u cinder env HOME=/srv/cinder/home/cinder DISPLAY=:2 XAUTHORITY=/run/cinder-x/auth2 xdotool $(printf '%q ' "$@")"
}
snap() {
  ssh "$HOST" "sudo -u cinder env HOME=/srv/cinder/home/cinder DISPLAY=:2 XAUTHORITY=/run/cinder-x/auth2 scrot -o /tmp/pinta-selftest-step.png" && scp -q "$HOST:/tmp/pinta-selftest-step.png" "$SHOT"
}
click() { x mousemove $(($1+3)) $(($2+3)) sleep 0.1 mousemove "$1" "$2" sleep 0.25 click 1; sleep "${3:-1}"; }
title() { x getactivewindow getwindowname; }
drag() {
  local args=(mousemove $(($1+3)) $(($2+3)) sleep 0.1 mousemove "$1" "$2" sleep 0.25 mousedown 1 sleep 0.2)
  for i in $(seq 1 16); do
    args+=(mousemove $(($1+($3-$1)*i/16)) $(($2+($4-$2)*i/16)) sleep 0.07)
  done
  x "${args[@]}" sleep 0.4 mouseup 1; sleep 1.5
}
set_color() {
  click $((WX+20)) $((WB-34)) 3
  x mousemove 1063 409 mousemove 1056 398 sleep 0.3 click 1; sleep 0.5
  x key ctrl+a; sleep 0.3
  x type --delay 80 "$1"; sleep 2
  click 1229 346 3
}
pick() { click $((WX+26)) $((WY+$1)) 1.5; }
set_fill() { click $((WX+420)) $((WY+69)) 1; click $((WX+395)) $((WY+69+$1)) 1; }
set_width() { click $((WX+200)) $((WY+69)) 0.5; x key ctrl+a; x type --delay 60 "$1"; x key Tab; sleep 1.5; }
commit() { x key Return; sleep 3; }

expect() {
  local name=$1 px=$2 py=$3 r=$4 g=$5 b=$6
  local got ok=0
  for try in 1 2 3 4 5 6; do
    snap
    got=$(python3 -I - "$SHOT" "$px" "$py" "$r" "$g" "$b" <<'PY'
import sys
from PIL import Image
im = Image.open(sys.argv[1]).convert('RGB')
px, py, r, g, b = map(int, sys.argv[2:7])
best = None
for dx in range(-4, 5):
    for dy in range(-4, 5):
        p = im.getpixel((px + dx, py + dy))
        d = abs(p[0]-r) + abs(p[1]-g) + abs(p[2]-b)
        if best is None or d < best[0]: best = (d, p)
print(best[0], best[1])
PY
)
    [ "${got%% *}" -le 60 ] && { ok=1; break; }
    sleep 2
  done
  if [ $ok = 1 ]; then echo "ok    $name $got"; else echo "WRONG $name $got"; FAILS=$((FAILS+1)); fi
}

for i in 1 2 3 4 5 6 7 8; do
  t=$(title)
  case "$t" in
    *"Unsaved Image"*) x key ctrl+w; sleep 1.5; case "$t" in *'*'*) x key Tab; sleep 0.5; x key Return; sleep 1.5;; esac;;
    *) break;;
  esac
done
ssh "$HOST" "sudo -u cinder env HOME=/srv/cinder/home/cinder DISPLAY=:2 XAUTHORITY=/run/cinder-x/auth2 wmctrl -r Pinta -b add,maximized_vert,maximized_horz"

x key ctrl+n; sleep 5
x key ctrl+a; x type --delay 30 800; x key Tab; x key ctrl+a; x type --delay 30 600; sleep 2; x key Return; sleep 4
x key ctrl+b; sleep 3

snap
read IX IY IW IH < <(python3 -I - "$SHOT" <<'PY'
import sys
from PIL import Image
im = Image.open(sys.argv[1]).convert('RGB')
def white(p): return p[0] >= 254 and p[1] >= 254 and p[2] >= 254
def longest(vals):
    best = (0, 0); start = None
    for i, v in enumerate(vals + [False]):
        if v and start is None: start = i
        if not v and start is not None:
            if i - start > best[1]: best = (start, i - start)
            start = None
    return best
xs, xw = longest([white(im.getpixel((a, 580))) for a in range(104, 1672)])
xs += 104
ys, yh = longest([white(im.getpixel((xs + xw // 2, b))) for b in range(130, 1031)])
print(xs, ys + 130, xw, yh)
PY
)
echo "image box $IX,$IY ${IW}x${IH}"
[ "$IW" -gt 100 ] || { echo "FAIL: no image found"; exit 1; }
at() { echo $((IX + $1 * (IW - 1) / 1000)) $((IY + $2 * (IH - 1) / 1000)); }

set_color 87ceeb
pick 590
read ax ay < <(at 500 300); click "$ax" "$ay" 3
expect "sky" $ax $ay 135 206 235

set_color 228b22
pick 805
set_fill 85
read ax ay < <(at 0 780); read bx by < <(at 1000 1000)
drag "$ax" "$ay" "$bx" "$by"; commit
read px py < <(at 500 900)
expect "ground" $px $py 34 139 34

set_color f5deb3
pick 805
set_fill 85
read ax ay < <(at 300 480); read bx by < <(at 700 790)
drag "$ax" "$ay" "$bx" "$by"; commit
read px py < <(at 400 600)
expect "house body" $px $py 245 222 179

set_color 8b0000
pick 762
set_width 10
read ax ay < <(at 260 480); read bx by < <(at 500 260)
drag "$ax" "$ay" "$bx" "$by"; commit
read ax ay < <(at 500 260); read bx by < <(at 740 480)
drag "$ax" "$ay" "$bx" "$by"; commit
read px py < <(at 380 370)
expect "roof left" $px $py 139 0 0
read px py < <(at 620 370)
expect "roof right" $px $py 139 0 0

set_color ff0000
pick 805
set_fill 85
read ax ay < <(at 450 620); read bx by < <(at 550 790)
drag "$ax" "$ay" "$bx" "$by"; commit
read px py < <(at 500 700)
expect "door" $px $py 255 0 0

set_color ffff00
pick 891
set_fill 85
read ax ay < <(at 760 50); read bx by < <(at 900 250)
drag "$ax" "$ay" "$bx" "$by"; commit
read px py < <(at 830 150)
expect "sun" $px $py 255 255 0

sleep 2
snap
cp "$SHOT" "$OUT"
if [ $FAILS = 0 ]; then echo "house drawn, all steps verified (screenshot $OUT)"; else echo "$FAILS step(s) wrong"; exit 1; fi
