#!/usr/bin/env python3
import os
import sys
import time

USER_UID = int(os.environ.get("PATCH_UID", "1001"))
OFFSET = int(os.environ.get("PATCH_OFFSET", "0x201b275"), 16)
PROLOGUE = bytes.fromhex("554889e5")
CALL_AT = 0x57
CALL = bytes.fromhex("ff90f8000000")
PATCHED = b"\xc3"
GIVE_UP = 90.0
SEEN = {}


def log(text):
    print(text, flush=True)


def owner(pid):
    try:
        with open("/proc/%s/status" % pid) as f:
            for line in f:
                if line.startswith("Uid:"):
                    return int(line.split()[1])
    except OSError:
        return None
    return None


def started(pid):
    try:
        with open("/proc/%s/stat" % pid) as f:
            return f.read().rsplit(")", 1)[1].split()[19]
    except (OSError, IndexError):
        return None


def base_of(pid):
    best = None
    try:
        with open("/proc/%s/maps" % pid) as f:
            for line in f:
                p = line.split()
                if len(p) >= 6 and p[5] == "/memfd:" and p[2] == "00000000" and p[1].startswith("r-x"):
                    lo, hi = (int(x, 16) for x in p[0].split("-"))
                    if hi - lo > 0x2000000:
                        best = lo
                        break
    except OSError:
        return None
    return best


def patch(pid):
    base = base_of(pid)
    if base is None:
        return "wait"
    addr = base + OFFSET
    try:
        with open("/proc/%s/mem" % pid, "r+b", buffering=0) as m:
            m.seek(addr)
            head = m.read(CALL_AT + len(CALL))
            if head[:1] == PATCHED and head[1:4] == PROLOGUE[1:]:
                return "done"
            if head[: len(PROLOGUE)] != PROLOGUE or head[CALL_AT : CALL_AT + len(CALL)] != CALL:
                return "unknown"
            m.seek(addr)
            m.write(PATCHED)
            m.seek(addr)
            ok = m.read(1) == PATCHED
            return "done" if ok else "failed"
    except OSError as err:
        return "error " + str(err)


def main():
    log("sober battery patch watching uid %d offset %s" % (USER_UID, hex(OFFSET)))
    while True:
        try:
            pids = [d for d in os.listdir("/proc") if d.isdigit()]
        except OSError:
            time.sleep(1)
            continue
        live = set()
        for pid in pids:
            try:
                with open("/proc/%s/comm" % pid) as f:
                    if f.read().strip() != "Main":
                        continue
            except OSError:
                continue
            if owner(pid) != USER_UID:
                continue
            key = (pid, started(pid))
            live.add(key)
            state = SEEN.get(key)
            if state and state[0] in ("done", "unknown", "failed"):
                continue
            first = state[1] if state else time.time()
            result = patch(pid)
            if result == "wait" and time.time() - first > GIVE_UP:
                result = "unknown"
            if result == "wait":
                SEEN[key] = ("wait", first)
                continue
            SEEN[key] = (result.split()[0], first)
            log("pid %s: %s" % (pid, result))
        for key in [k for k in SEEN if k not in live]:
            del SEEN[key]
        time.sleep(0.5)


if __name__ == "__main__":
    sys.exit(main())
