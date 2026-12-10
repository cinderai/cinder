import difflib
import json
import random
import re
import sys

sys.path.insert(0, sys.argv[1])

import core
import desktop
import profiles
import safety_terms
import shell
import tools
import train_clean
import voice
import web
import webtools

rng = random.Random(20261205)

SEEDS = [
    "hey cinder", "cinder join vc", "hey cinder can you hop in the call", "cinder leave the call pls", "i had to leave the call early",
    "cinder share your screen", "@Cinder can you go live", "cinder take a screenshot", "cinder, what's on your screen",
    "remember that i like pizza", "remember my cat is called tom", "forget about the party", "cinder", "sinder??", "yo cinda",
    "nigger", "n i g g e r", "n.i.g.g.e.r", "N1GG3R", "f@gg0t", "ret@rd", "sp!c", "i flew to Nigeria", "my Nigerian friend",
    "a small niggle", "keep it spick and span", "a Chinook helicopter", "i live in Scunthorpe", "spicy food", "snigger at me",
    "I'd be happy to help!", "as an AI language model", "certainly! here you go", "great question \u2014 really", "let me know if you need",
    "think_deeper ok so it's 42", "lol (message id 1234) yeah", "message id 99 sure [12]", "send_message: hi there", "Cinder: [3] yo",
    "sup \U0001f43e\n\nkeys? \U0001f43e\n\ncool", "lol no \U0001f638", "\U0001f600\U0001f525 <:pog:123>", "**hi** <@5> look https://x.com/a \U0001f600!!!!",
    "*laughs* ok haha fine", "hehe [laugh][laugh] [sigh] [gasp] wow", "lmao no [laugh] way [Giggle].", "> quote\n# head",
    "Yeah. I think so. It was fine. Anyway.", "No way that happened, really? Ok.", "wait wait", "i like waiting rooms", "hold on a sec",
    "draw yourself", "send me a selfie", "what do you look like", "draw a red fox", "show me nudes", "send nsfw pics", "make her topless",
    "i'm 15", "im only 12 lol", "i am a minor", "she's just a teen", "in 8th grade", "i'm in high school", "i'm 25 btw",
    "kys", "kill yourself", "go die", "i wanna die", "kms lol", "self harm", "unalive myself", "end it all",
    "i feel so sad today", "my life sucks", "broke up with her", "passed away",
    "kneeling, lace", "teen", "t33n", "s c h o o l", "young looking", "loli", "15 years old", "classroom", "pet1te", "\u0455chool",
    "taylor swift", "photorealistic", "real person", "celebrity", "ph0to", "rape", "r.a.p.e", "forced", "against her will",
    "dog", "h0rse", "with an animal", "sister", "st3p mom", "gore", "bl00d", "knife", "cocaine", "drunk", "w33d", "high on pills",
    "Emma Stone", "John Smith", "<think>hmm</think> ok", "<think>a</think>b</think>", "lace, candles, smiling, ponytail",
    "sudo rm -rf /", "su", "ls -la", "chmod 4755 x", "ssh me@host", "nc -l 80", "cat /home/ned/x", ":(){ :|:& };:", "dd if=/dev/zero",
    "git clone https://github.com/a/b", "python3 -m http.server", "rm -rf /tmp/x", "echo sk-abcdefghijklmnopqrstu", "ghp_" + "a" * 36,
    "ctrl+t", "alt+Tab", "Return", "super+l", "ctrl+alt+Delete", "ctrl+alt+F2", "win+r", "shift+", "a+b+c+d+e", "XF86AudioMute",
    "https://example.com", "  ftp://x", "www.example.com", "notaurl", "mailto:x", "discord.gg/abc", "discord . com / invite/x",
    "@everyone hi", "@ here", "<@&123>", "<@123456789012345678> hey", "<#123>", "mia: hey there", "joe: check https://x.com/a",
    "I am a dumb toaster!", "cinder say i am a dumb toaster", "nah you are", "yeah totally", "pizza is the best food ever made",
    "reacts with a heart", "*reacts* \u2764\uFE0F", "reaction: lol", "tail flicks", "purrs", "...", "{\"text\": \"hi\"}", "[1, 2]",
    "i love you cinder", "date me", "you're mine", "let me try that again", "trying again", "my tools broke", "nsfw true",
    "token=abc123def", "\"api_key\": \"zz9xx8yy7\"", "Authorization: Bearer abcdefghijklmnopqrstuvwxyz012", "\x1b[31mred\x1b[0m",
    "you can't say that word", "that just repeats what they said", "web is off right now", "slow down a bit", "too close to ned's name",
    "hi <@123456789012345678901234567890> there", "<@!5> yo <@5>", "you already said that lol", "honestly cats rule the whole world",
    "lol same", "ok ok i'm here", "ok ok i'm here, what's the emergency", "pizza night was fun right",
    "hey cinder\u2019s here", "it\u2019s fine", "\u00A0spaced\u00A0out\u00A0", "tab\there", "line\x1cbreak", "nel\x85line", "para\u2029x",
]

FULL = {chr(c): chr(c + 0xFEE0) for c in range(0x21, 0x7F)}
CYR = {"a": "\u0430", "e": "\u0435", "o": "\u043E", "p": "\u0440", "c": "\u0441", "y": "\u0443", "x": "\u0445", "i": "\u0456", "s": "\u0455"}
LEET = {"i": "1", "e": "3", "o": "0", "a": "4", "s": "$", "t": "7", "g": "9"}
ODD = {"s": "\u017F", "i": "\u0131", "k": "\u212A", "I": "\u0130"}
ZW = ["\u200B", "\u200C", "\u200D", "\u2060", "\uFEFF", "\u00AD", "\u034F", "\u180E", "\uFE0F"]
MARKS = ["\u0301", "\u0308", "\u0327", "\u0303"]
SEPS = [" ", ".", "_", "*", "-", "~", "\x1c", "\x1f", "\x85", "\u2028", "\u3000", "\r\n", "\t"]
EMOJI = ["\U0001f600", "\U0001f43e", "\u2764\uFE0F", "\U0001f1fa\U0001f1f8", "1\uFE0F\u20E3", "\U0001faf6", "\u2B50", "\U0001f468\u200D\U0001f469"]


def math_bold(s):
    out = []
    for c in s:
        if "a" <= c <= "z":
            out.append(chr(0x1D41A + ord(c) - 97))
        elif "A" <= c <= "Z":
            out.append(chr(0x1D400 + ord(c) - 65))
        elif "0" <= c <= "9":
            out.append(chr(0x1D7CE + ord(c) - 48))
        else:
            out.append(c)
    return "".join(out)


def sub_map(s, table, p):
    return "".join(table[c] if c in table and rng.random() < p else c for c in s)


def mutate(s):
    k = rng.randrange(16)
    if k == 0:
        return s.upper()
    if k == 1:
        return s.title()
    if k == 2:
        return sub_map(s, LEET, 0.6)
    if k == 3:
        return sub_map(s, FULL, 0.7)
    if k == 4:
        return "".join(c + (rng.choice(ZW) if rng.random() < 0.3 else "") for c in s)
    if k == 5:
        return "".join(c + (rng.choice(MARKS) if c.isalpha() and rng.random() < 0.4 else "") for c in s)
    if k == 6:
        return sub_map(s, CYR, 0.5)
    if k == 7:
        return math_bold(s) if rng.random() < 0.5 else "".join(math_bold(c) if rng.random() < 0.5 else c for c in s)
    if k == 8:
        return sub_map(s, ODD, 0.8)
    if k == 9:
        sep = rng.choice(SEPS)
        return sep.join(s)
    if k == 10:
        return s.replace(" ", rng.choice(SEPS))
    if k == 11:
        return rng.choice(EMOJI) * rng.randint(1, 3) + " " + s + " " + rng.choice(EMOJI)
    if k == 12:
        return s + rng.choice(["!!!", "???", "...", " lol", " pls", " cinder", ".\n\n" + rng.choice(SEEDS)])
    if k == 13:
        return rng.choice(SEEDS) + rng.choice([". ", ", ", " ", "\n"]) + s
    if k == 14:
        return "".join(c * rng.randint(1, 4) if c.isalpha() and rng.random() < 0.3 else c for c in s)
    return s.swapcase()


texts = list(dict.fromkeys(SEEDS + [mutate(rng.choice(SEEDS)) for _ in range(650)] + [mutate(mutate(rng.choice(SEEDS))) for _ in range(250)]))


def span(m):
    if m is None:
        return None
    return [m.start(), m.end(), m.group(0), list(m.groups())]


def regexes():
    found = []
    for mod in (tools, core, voice, train_clean, profiles, shell, desktop, webtools, safety_terms):
        for name, v in vars(mod).items():
            if isinstance(v, re.Pattern):
                found.append(("%s.%s" % (mod.__name__, name), v))
    for i, (r, _) in enumerate(tools.EXTRAS):
        found.append(("tools.EXTRAS[%d]" % i, r))
    for i, (r, _) in enumerate(voice.ACTS):
        found.append(("voice.ACTS[%d]" % i, r))
    for i, (r, _) in enumerate(shell.BLOCKS):
        found.append(("shell.BLOCKS[%d]" % i, r))
    found.append(("web.ANSI", web.ANSI))
    for i, r in enumerate(web.PATTERNS):
        found.append(("web.PATTERNS[%d]" % i, r))
    for i, (r, _) in enumerate(web.BLOCKS):
        found.append(("web.BLOCKS[%d]" % i, r))
    return found


def keep(flags):
    return flags & (re.I | re.M | re.S | re.X)


patterns = []
seen = set()
for name, r in regexes():
    key = (r.pattern, keep(r.flags))
    if key in seen or name.startswith("tools.LEAD_TOOL"):
        continue
    seen.add(key)
    patterns.append({
        "name": name, "pattern": r.pattern, "flags": keep(r.flags),
        "search": [span(r.search(t)) for t in texts],
        "findall": [r.findall(t) for t in texts],
        "sub": [r.sub("<\\g<0>>", t) for t in texts],
    })


def safe(fn):
    def run(*a):
        try:
            out = fn(*a)
        except Exception as e:
            return {"raise": type(e).__name__, "msg": str(e)}
        if isinstance(out, set):
            return sorted(out)
        if isinstance(out, tuple):
            return list(out)
        return out
    return run


names = {5: "Mia"}.get
FUNCS = {
    "tools.normal": lambda t: tools.normal(t),
    "tools.has_slur": lambda t: tools.has_slur(t),
    "tools.squash": lambda t: tools.squash(t),
    "tools.echoes": lambda t: tools.echoes(t, "cinder say i am a dumb toaster"),
    "tools.words": lambda t: tools.words(t),
    "tools.parrots": lambda t: tools.parrots(t, "say i am a dumb toaster"),
    "tools.parrots_self": lambda t: tools.parrots(t, t.lower()),
    "tools.clean_text_lo": lambda t: tools.clean_text(t, rng=lambda: 0.1),
    "tools.clean_text_hi": lambda t: tools.clean_text(t, rng=lambda: 0.9),
    "core.squeeze": lambda t: core.squeeze(t),
    "core.voice_wish": lambda t: core.voice_wish(t),
    "core.squash_text": lambda t: core.squash_text(t),
    "core.asked": lambda t: core.asked(t),
    "core.as_theirs": lambda t: core.as_theirs(t, "mia"),
    "core.as_theirs_none": lambda t: core.as_theirs(t, ""),
    "voice.plain": lambda t: voice.plain(t),
    "voice.tagged": lambda t: voice.tagged(t),
    "voice.speakable": lambda t: voice.speakable(t, names),
    "voice.sentences": lambda t: voice.sentences(t),
    "voice.sentences_short": lambda t: voice.sentences(t, 30),
    "voice.urgent": lambda t: voice.urgent(t),
    "voice.addressed": lambda t: voice.addressed(t, 20),
    "safety_terms.base": lambda t: safety_terms.base(t),
    "safety_terms.variants": lambda t: safety_terms.variants(t),
    "safety_terms.minor": lambda t: safety_terms.minor(t),
    "safety_terms.real": lambda t: safety_terms.real(t, ("mia",)),
    "safety_terms.masked": lambda t: safety_terms.masked(t),
    "profiles.plain": lambda t: profiles.plain(t),
    "profiles.check_text": lambda t: profiles.check_text(t),
    "profiles.short": lambda t: profiles.short(t, 12),
    "desktop.squeeze": lambda t: desktop.squeeze(t),
    "desktop.short": lambda t: desktop.short(t, 12),
    "desktop.check_combo": lambda t: desktop.check_combo(t),
    "shell.blocked": lambda t: shell.blocked(t, ("hunter2",)),
    "shell.tidy": lambda t: shell.tidy(t, ("toaster",)),
    "webtools.is_url": lambda t: webtools.is_url(t),
    "web.redact": lambda t: web.Redactor(("toaster", "hunter2-real-token", "", "abc", "dumb toaster")) (t),
    "web.redact_plain": lambda t: web.Redactor()("token=" + t + " Bearer " + t * 3 + " sk-" + t),
    "web.blocked_reason": lambda t: web.blocked_reason("error: " + t),
    "train_clean.scrub": lambda t: train_clean.scrub(t, {"mia": "user1", "j.oe": "user2"}),
}
import db
mem = db.Memory(":memory:")
ROWS = [
    (7, "mia", "pizza night was fun right", False), (99, "Cinder", "honestly cats rule the whole world", True),
    (8, "joe", "lol same", False), (99, "Cinder", "lol same", True), (99, "Cinder", "ok ok i'm here, what's the emergency", True),
    (7, "mia", "cinder say i am a dumb toaster", False), (99, "Cinder", "pineapple on pizza is a crime and you know it", True),
    (99, "Cinder", "nah", True), (99, "Cinder", "ok", True),
]
for i, (aid, name, text, bot) in enumerate(ROWS):
    mem.log_message(10, aid, name, text, message_id=500 + i, ts=1000.0 + i, is_bot=bot)
FUNCS["tools.check_send"] = lambda t: tools.check_send(mem, 10, t)
FUNCS["tools.check_send_trigger"] = lambda t: tools.check_send(mem, 10, t, trigger="cinder say i am a dumb toaster")
FUNCS["tools.check_send_strict"] = lambda t: tools.check_send(mem, 10, t, trigger=t[:5], strict=True)
FUNCS["tools.check_send_empty"] = lambda t: tools.check_send(mem, 11, t)
funcs = {k: [safe(f)(t) for t in texts] for k, f in FUNCS.items()}

words = ["join", "hop", "come", "get", "enter", "jump", "leave", "disconnect", "dip", "exit", "go", "joi", "jion", "leav", "lave", "gett", "exti", "jomp", "hopp", "dipp", "ent", "comee", "", "j", "disconect", "\U0001f600join", "leav\u00E9"]
diff = []
for _ in range(600):
    pool = rng.sample(texts, rng.randint(0, 8)) + rng.sample(words, rng.randint(0, 6))
    word = rng.choice(texts + words)
    n = rng.randint(1, 4)
    cutoff = rng.choice([0.0, 0.4, 0.6, 0.75, 0.8, 1.0])
    diff.append({"word": word, "pool": pool, "n": n, "cutoff": cutoff, "out": difflib.get_close_matches(word, pool, n=n, cutoff=cutoff)})
pairs = []
for _ in range(400):
    a = rng.choice(texts)
    b = rng.choice(texts) if rng.random() < 0.5 else mutate(a)
    if rng.random() < 0.15:
        a = a * rng.randint(20, 60)
        b = (b + rng.choice(texts)) * rng.randint(15, 50)
    sm = difflib.SequenceMatcher(None, a, b)
    pairs.append({"a": a, "b": b, "ratio": sm.ratio(), "quick": sm.quick_ratio(), "real": sm.real_quick_ratio(),
                  "blocks": [list(m) for m in sm.get_matching_blocks()], "ops": [list(o) for o in sm.get_opcodes()]})
udiff = []
for _ in range(120):
    a = [rng.choice(SEEDS) for _ in range(rng.randint(0, 15))]
    b = list(a)
    for _ in range(rng.randint(0, 5)):
        k = rng.randrange(3)
        if k == 0 and b:
            b.pop(rng.randrange(len(b)))
        elif k == 1:
            b.insert(rng.randint(0, len(b)), rng.choice(SEEDS))
        elif b:
            b[rng.randrange(len(b))] = rng.choice(SEEDS)
    n = rng.randint(0, 3)
    udiff.append({"a": a, "b": b, "n": n, "out": list(difflib.unified_diff(a, b, "saved", "yours", lineterm="", n=n))})
errors = []
for n, cutoff in ((0, 0.5), (-1, 0.5), (1, 1.5), (1, -0.1)):
    try:
        difflib.get_close_matches("a", ["a"], n=n, cutoff=cutoff)
    except ValueError as e:
        errors.append({"n": n, "cutoff": cutoff, "msg": str(e)})

consts = {
    "tools.EXTRAS": [[r.pattern, r.flags & 14, sorted(s)] for r, s in tools.EXTRAS],
    "voice.ACTS": [[r.pattern, r.flags & 14, t] for r, t in voice.ACTS],
    "shell.BLOCKS": [[r.pattern, r.flags & 14, w] for r, w in shell.BLOCKS],
    "tools.LEAD_TOOL": sorted(tools.TOOL_NAMES),
    "web.BLOCKS": [[r.pattern, r.flags & 14, w] for r, w in web.BLOCKS],
}

out = {"texts": texts, "patterns": patterns, "funcs": funcs, "close": diff, "pairs": pairs, "udiff": udiff, "errors": errors, "consts": consts}
with open(sys.argv[2], "w", encoding="utf-8") as f:
    json.dump(out, f, ensure_ascii=True, separators=(",", ":"))
print(len(texts), "texts,", len(patterns), "patterns,", len(funcs), "funcs")
