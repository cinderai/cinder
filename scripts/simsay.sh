#!/bin/bash
mode=dm
wait=90
while [ $# -gt 0 ]; do
  case "$1" in
    --voice) mode=voice; shift ;;
    --wait) wait="$2"; shift 2 ;;
    *) break ;;
  esac
done
text="$*"
[ -n "$text" ] || { echo "usage: simsay.sh [--voice] [--wait secs] \"text\"" >&2; exit 2; }
body=$(python3 -I -c 'import json,sys; print(json.dumps({"text":sys.argv[1],"mode":sys.argv[2],"wait":float(sys.argv[3])}))' "$text" "$mode" "$wait") || exit 2
printf '%s' "$body" | ssh user@cinder-host 'python3 -I -c "
import json,sys,subprocess,urllib.request,http.cookiejar
env=subprocess.run([\"sudo\",\"-n\",\"cat\",\"/srv/cinder/app/cinder.env\"],capture_output=True,text=True).stdout
key=base=\"\"
port=\"8097\"
for l in env.splitlines():
    k,_,v=l.partition(\"=\")
    if k==\"WEB_KEY\": key=v.strip().strip(chr(34)+chr(39))
    if k==\"BASE_PATH\": base=v.strip().strip(chr(34)+chr(39)).rstrip(\"/\")
    if k==\"WEB_PORT\": port=v.strip()
if not key: sys.exit(\"no WEB_KEY\")
body=sys.stdin.buffer.read()
root=\"http://127.0.0.1:%s%s\"%(port,base)
jar=http.cookiejar.CookieJar()
op=urllib.request.build_opener(urllib.request.HTTPCookieProcessor(jar))
h={\"X-Cinder-Key\":key,\"Remote-User\":\"ned\"}
sess=json.load(op.open(urllib.request.Request(root+\"/api/session\",headers=h)))
h.update({\"X-Cinder-Csrf\":sess[\"csrf\"],\"X-Cinder-Ask\":\"1\",\"Content-Type\":\"application/json\"})
try:
    r=op.open(urllib.request.Request(root+\"/api/sim\",data=body,headers=h,method=\"POST\"),timeout=330)
    print(r.read().decode())
except urllib.error.HTTPError as e:
    print(e.read().decode()); sys.exit(1)
"' | python3 -I -c '
import json,sys
raw=sys.stdin.read()
try:
    d=json.loads(raw)
except ValueError:
    print(raw); sys.exit(1)
if d.get("error"):
    print("error:", d["error"]); sys.exit(1)
print("run %s [%s] %.1fs %s" % (d["id"], d["mode"], d["elapsed"], "done" if d["done"] else "STILL WORKING"))
for t in d["tools"]:
    print("  tool %s%s %s -> %s (%dms)" % ("FAILED " if t["failed"] else "", t["name"], t["args"][:120], t["result"][:120], t["ms"]))
for r in d["replies"]:
    print("cinder:", r)
if d["result"]: print("result:", d["result"])
if d["error"]: print("error:", d["error"])
'
