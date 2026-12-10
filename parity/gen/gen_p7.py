import json
import re
import sys

sys.path.insert(0, sys.argv[1])

import avatar
import convo
import initiative

base = json.load(open(sys.argv[2], encoding="utf-8"))["texts"]
extra = [
    "lol \U0001F602", "\U0001F600 hi", "\U0001F480\U0001F480 dead", "☀☁☔ weather", "\U0001F923", "xdd",
    "shuut upp", "b quiet", "be quite", "leave me alon", "unmute pls", "dont shut up", "don't you dare go away",
    "Cinder (you): wait who won", "you: lol no", "<think>x</think>\n\n\"skip\"", "cinder:  \"hey\"  ", "SKIP", "  skip it", "skipping",
    "favorite game?", "pizza or tacos?", "hot take: tuna is mid", "did yall see that", "anyone up?", "@joe you there", "I'm so depressed lately",
    "horny dude", "joe!!", "Mia_99", "x" * 30, "a.b-c'd", "general-chat", "bot-logs", "welcome", "Angry", "smug!!", "LAUGHING",
]
texts = base + extra


def span(m):
    if m is None:
        return None
    return [m.start(), m.end(), m.group(0), list(m.groups())]


def keep(flags):
    return flags & (re.I | re.M | re.S | re.X)


named = [
    ("initiative.SKIP_NAMES", initiative.SKIP_NAMES), ("initiative.QUESTION", initiative.QUESTION), ("initiative.LAUGH", initiative.LAUGH),
    ("initiative.EMOJI", initiative.EMOJI), ("initiative.HOT", initiative.HOT), ("initiative.VENT", initiative.VENT), ("initiative.AT", initiative.AT),
    ("initiative.TAKE", initiative.TAKE), ("initiative.WORD", initiative.WORD), ("convo.AT", convo.AT), ("convo.GOES_ON", convo.GOES_ON),
    ("convo.QUIET_ASK", convo.QUIET_ASK), ("convo.UNQUIET", convo.UNQUIET), ("convo.COME_BACK", convo.COME_BACK), ("convo.NOT", convo.NOT),
    ("convo.RUDE", convo.RUDE), ("convo.VENT", convo.VENT),
]
patterns = []
for name, r in named:
    patterns.append({
        "name": name, "pattern": r.pattern, "flags": keep(r.flags),
        "search": [span(r.search(t)) for t in texts],
        "findall": [r.findall(t) for t in texts],
        "sub": [r.sub("<\\g<0>>", t) for t in texts],
    })


def safe(fn):
    def run(t):
        try:
            return fn(t)
        except Exception as e:
            return "raised %s: %s" % (type(e).__name__, e)
    return run


funcs = {
    "convo.squeeze": convo.squeeze,
    "convo.wants_quiet": convo.wants_quiet,
    "convo.wants_back": convo.wants_back,
    "convo.wants_back_direct": lambda t: convo.wants_back(t, True),
    "initiative.first_line": initiative.first_line,
    "initiative.fine_name": initiative.fine_name,
    "avatar.resolve": avatar.resolve,
    "avatar.resolve_mood": lambda t: avatar.resolve(t, avatar.MOODS),
}
out = {
    "texts": texts,
    "patterns": patterns,
    "funcs": {k: [safe(f)(t) for t in texts] for k, f in funcs.items()},
    "consts": {
        "initiative.CHIME": initiative.CHIME, "initiative.STARTER": initiative.STARTER, "initiative.VOICE_STARTER": initiative.VOICE_STARTER,
        "initiative.HELLOS": list(initiative.HELLOS), "initiative.GREETS": list(initiative.GREETS), "initiative.TABLE": initiative.TABLE,
        "initiative.DULL": sorted(initiative.DULL), "convo.ASK": convo.ASK, "convo.ASK_SHOTS": [list(p) for p in convo.ASK_SHOTS],
        "convo.FOLLOW_NOTE": convo.FOLLOW_NOTE, "convo.LEAN": convo.LEAN, "convo.REACT_NOTE": convo.REACT_NOTE,
        "convo.QUESTION_NOTE": convo.QUESTION_NOTE, "convo.ACKS": list(convo.ACKS), "avatar.ALIASES": avatar.ALIASES,
    },
}
with open(sys.argv[3], "w", encoding="utf-8") as f:
    json.dump(out, f, ensure_ascii=True, separators=(",", ":"))
print(len(texts), "texts,", len(patterns), "patterns,", len(funcs), "funcs")
