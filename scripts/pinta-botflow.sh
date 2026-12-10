#!/bin/bash
# replays what paint_open + paint_do emit for: red filled circle, blue line, green rectangle, black text; verifies by pixels
HOST=${HOST:-user@cinder-host}
OUT=${OUT:-/tmp/pinta-botflow.png}
SHOT=/tmp/pinta-botflow-step.png
WX=0; WY=27; WB=1080
FAILS=0
D="sudo -u cinder env HOME=/srv/cinder/home/cinder DISPLAY=:2 XAUTHORITY=/run/cinder-x/auth2"

x() { ssh "$HOST" "$D xdotool $(printf '%q ' "$@")"; }
snap() { ssh "$HOST" "$D scrot -o /tmp/pinta-botflow-step.png" && scp -q "$HOST:/tmp/pinta-botflow-step.png" "$SHOT"; }
click() { x mousemove $(($1+3)) $(($2+3)) sleep 0.1 mousemove "$1" "$2" sleep "${4:-0.25}" click 1; sleep "${3:-1}"; }
title() { x getactivewindow getwindowname; }
drag() {
  local args=(mousemove $(($1+3)) $(($2+3)) sleep 0.1 mousemove "$1" "$2" sleep 0.2 mousedown 1 sleep 0.15)
  for i in $(seq 1 12); do args+=(mousemove $(($1+($3-$1)*i/12)) $(($2+($4-$2)*i/12)) sleep 0.06); done
  x "${args[@]}" sleep 0.3 mouseup 1; sleep 1.5
}
sample() {
  python3 -I - "$SHOT" "$@" <<'PY'
import sys
from PIL import Image
im = Image.open(sys.argv[1]).convert('RGB')
px, py, r, g, b, rad = map(int, sys.argv[2:8])
best = None
for dx in range(-rad, rad + 1):
    for dy in range(-rad, rad + 1):
        p = im.getpixel((px + dx, py + dy))
        d = abs(p[0]-r) + abs(p[1]-g) + abs(p[2]-b)
        if best is None or d < best[0]: best = (d, p)
print(best[0], best[1])
PY
}
expect() {
  local name=$1 got ok=0
  for try in 1 2 3 4 5 6; do
    snap; got=$(sample "$2" "$3" "$4" "$5" "$6" "${7:-4}")
    [ "${got%% *}" -le 60 ] && { ok=1; break; }
    sleep 2
  done
  if [ $ok = 1 ]; then echo "ok    $name $got"; else echo "WRONG $name $got"; FAILS=$((FAILS+1)); fi
}
set_color() {
  local hex=$1 r g b
  r=$((16#${hex:0:2})); g=$((16#${hex:2:2})); b=$((16#${hex:4:2}))
  for attempt in 1 2 3; do
    click $((WX+20)) $((WB-34)) $((2+attempt)) 0.25
    x mousemove 1063 409 mousemove 1056 398 sleep 0.3 click 1; sleep 0.8
    x key ctrl+a; sleep 0.3
    x type --delay 80 "$hex"; sleep $((1+attempt))
    click 1229 346 3
    for look in 1 2 3; do
      sleep 1; snap
      got=$(sample 20 1046 $r $g $b 2)
      if [ "${got%% *}" -le 45 ]; then echo "ok    color $hex swatch $got (attempt $attempt)"; return 0; fi
    done
  done
  echo "WRONG color $hex swatch $got"; FAILS=$((FAILS+1)); return 1
}
pick() { click $((WX+26)) $((WY+$1)) 1.5; }
set_fill() { click $((WX+420)) $((WY+69)) 1; click $((WX+395)) $((WY+69+$1)) 1; }
set_width() { click $((WX+200)) $((WY+69)) 0.5; x key ctrl+a; x type --delay 60 "$1"; x key Tab; sleep 1.5; }
commit() { x key Return; sleep 3; }

for i in 1 2 3 4 5 6 7 8 9 10; do
  t=$(title)
  case "$t" in
    *"Unsaved Image"*) x key ctrl+w; sleep 1.5; case "$t" in *'*'*) x key Tab; sleep 0.5; x key Return; sleep 1.5;; esac;;
    *) break;;
  esac
done
ssh "$HOST" "$D wmctrl -r Pinta -b add,maximized_vert,maximized_horz"
x key ctrl+n; sleep 5
x key ctrl+a; x type --delay 30 1000; x key Tab; x key ctrl+a; x type --delay 30 1000; sleep 2; x key Return; sleep 4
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

set_color ff0000
pick 891; set_fill 85
read ax ay < <(at 100 100); read bx by < <(at 400 400)
drag "$ax" "$ay" "$bx" "$by"; commit
read px py < <(at 250 250)
expect "red filled circle" $px $py 255 0 0

set_color 0000ff
pick 762; set_width 8
read ax ay < <(at 500 150); read bx by < <(at 900 450)
drag "$ax" "$ay" "$bx" "$by"; commit
read px py < <(at 700 300)
expect "blue line" $px $py 0 0 255
read px py < <(at 250 250)
expect "circle still red" $px $py 255 0 0

set_color 00aa00
pick 805; set_fill 85
read ax ay < <(at 100 550); read bx by < <(at 500 900)
drag "$ax" "$ay" "$bx" "$by"; commit
read px py < <(at 300 700)
expect "green rectangle" $px $py 0 170 0
read px py < <(at 250 250)
expect "circle still red after rectangle" $px $py 255 0 0

set_color 000000
pick 719
click $((WX+205)) $((WY+69)) 4
sleep 3
fid=$(ssh "$HOST" "$D xdotool search --onlyvisible --name 'Pick a Font'" | head -1)
if [ -n "$fid" ]; then
  read fx fy fw fh < <(ssh "$HOST" "$D xwininfo -id $fid" | awk '/Absolute upper-left X/{a=$4}/Absolute upper-left Y/{b=$4}/Width:/{c=$2}/Height:/{d=$2}END{print a,b,c,d}')
  click $((fx + fw * 745 / 1000)) $((fy + fh * 804 / 1000)) 1
  x key ctrl+a; sleep 0.5; x type --delay 80 28; sleep 1; x key Tab; sleep 2.5
  click $((fx + fw * 8675 / 10000)) $((fy + fh * 894 / 1000)) 4
  if ssh "$HOST" "$D xdotool search --onlyvisible --name 'Pick a Font'" | grep -q .; then x key Escape; sleep 2; echo "note  font window had to be cancelled"; fi
  ssh "$HOST" "$D wmctrl -a Pinta"; sleep 1
else
  echo "WRONG font window did not open"; FAILS=$((FAILS+1))
fi
read tx ty < <(at 560 600)
click "$tx" "$ty" 3 0.5
x type --delay 40 "HOUSE"; sleep 3; x key Escape; sleep 3
snap
python3 -I - "$SHOT" "$tx" "$ty" <<'PY'
import sys
from PIL import Image
im = Image.open(sys.argv[1]).convert('RGB')
tx, ty = int(sys.argv[2]), int(sys.argv[3])
dark = sum(1 for dx in range(0, 200) for dy in range(-10, 60) if sum(im.getpixel((tx + dx, ty + dy))) < 90)
print("ok    black text" if dark > 150 else "WRONG black text", dark, "dark pixels")
sys.exit(0 if dark > 150 else 1)
PY
[ $? = 0 ] || FAILS=$((FAILS+1))
snap; cp "$SHOT" "$OUT"
if [ $FAILS = 0 ]; then echo "flow verified (screenshot $OUT)"; else echo "$FAILS step(s) wrong"; exit 1; fi
