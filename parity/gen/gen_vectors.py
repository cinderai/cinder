import json
import random
import sqlite3
import sys
import tempfile

CINDER = sys.argv[1]
OUT = sys.argv[2]
sys.path.insert(0, CINDER)

import db
import safety_terms
import tools
import profiles
import feedback
import voice

out = {}

r = random.Random(12345)
out["random"] = {"seed": 12345, "random": [r.random() for _ in range(5)]}
r = random.Random(12345)
out["random"]["bits"] = [[k, str(r.getrandbits(k))] for k in (1, 8, 31, 32, 33, 64, 100)]
r = random.Random(7)
out["random"]["randrange"] = [[n, r.randrange(n)] for n in (1, 2, 3, 7, 10, 100, 1000, 2 ** 31, 2 ** 40)]
r = random.Random(99)
out["random"]["choice"] = [r.choice(list(range(10))) for _ in range(8)]
r = random.Random(99)
x = list(range(20))
r.shuffle(x)
out["random"]["shuffle"] = x
r = random.Random(5)
out["random"]["sample_small"] = r.sample(list(range(20)), 5)
r = random.Random(5)
out["random"]["sample_big"] = r.sample(list(range(100)), 10)
r = random.Random(5)
out["random"]["sample_k8"] = r.sample(list(range(200)), 8)
r = random.Random(3)
out["random"]["randint"] = [r.randint(1, 6) for _ in range(10)]
r = random.Random(3)
out["random"]["uniform"] = [r.uniform(0.5, 2.0) for _ in range(3)]
r = random.Random(0)
out["random"]["seed0"] = [r.random() for _ in range(2)]
r = random.Random(2 ** 40 + 3)
out["random"]["seedbig"] = [r.random() for _ in range(2)]
r = random.Random(11)
out["random"]["tokens"] = bytes(r.getrandbits(8) for _ in range(16)).hex()

floats = [0.0, -0.0, 1.0, 0.1, 1e16, 1e15, 1.5e-5, 0.0001, 0.00001, 123456789012345680.0, 2.675, 0.125, 1/3, 1e22, 5e-324, 1.7976931348623157e308, 100.0, 12.5, -3.25, 1767225600.123]
out["floats"] = [{"x": f, "repr": repr(f), "round2": round(f, 2), "round0": round(f), "f2": "%.2f" % f, "f1": "%.1f" % f, "s": "%s" % f, "d": "%d" % f if abs(f) < 1e300 else None, "r1": round(f, 1)} for f in floats]
out["format"] = [
    ["%s: %d", ["a", 5], "%s: %d" % ("a", 5)],
    ["%r", ["it's"], "%r" % ("it's",)],
    ["%r", ['say "hi"'], "%r" % ('say "hi"',)],
    ["%r", ["both ' and \""], "%r" % ("both ' and \"",)],
    ["%r", ["tab\tnl\nunié​"], "%r" % ("tab\tnl\nunié​",)],
    ["%5d|%-5d|%05d", [42, 42, 42], "%5d|%-5d|%05d" % (42, 42, 42)],
    ["%.1fs", [2.25], "%.1fs" % 2.25],
    ["%.3s", ["abcdef"], "%.3s" % "abcdef"],
    ["%s %s %s", [True, None, 1.0], "%s %s %s" % (True, None, 1.0)],
    ["%d%%", [50], "%d%%" % 50],
    ["%x", [255], "%x" % 255],
    ["%013d", [1767225600123], "%013d" % 1767225600123],
    ["%03d", [7], "%03d" % 7],
]
out["strings"] = []
for s in ["  Hello World \t", "İstanbul", "STRASSE ß", "ẞ", "ΣΑΣ", "x\x1cy\x1fz", "a b\r\nc\x85d", "ﬁne", "café \U0001F600 ok", "ıi", "K"]:
    out["strings"].append({"s": s, "lower": s.lower(), "upper": s.upper(), "strip": s.strip(), "split": s.split(), "lines": s.splitlines(), "len": len(s), "isspace": s.isspace()})
out["json_dumps"] = [
    [{"a": [1, 2.0, "é\U0001F600\x7f\x01/"], "b": None, "c": True, "d": 1e16, "e": -0.0}, json.dumps({"a": [1, 2.0, "é\U0001F600\x7f\x01/"], "b": None, "c": True, "d": 1e16, "e": -0.0})],
    ["é\U0001F600\x01\"\\", json.dumps("é\U0001F600\x01\"\\", ensure_ascii=False)],
]
loads = []
for s in ['', 'x', '{', '{"a" 1}', '{"a":1 "b"}', '[1 2]', '"abc', '"a\x01"', '"\\x"', '{"a":1,}', '[1,]', '{a:1}', '1 2', '"\\ud800"', 'NaN', '-Infinity', '1.0', '1e5', '-0', '[1,\n2,,]', '"\\u12"', '{"a":}', 'tru', '01', '1.', '.5', '-', '{"a":1,"a":2,"b":3}', ' {"x": [1, {"y": "z"}]} ', '"\\ud83d\\ude00"', 'é']:
    try:
        loads.append([s, "ok", json.dumps(json.loads(s))])
    except ValueError as e:
        loads.append([s, "err", str(e)])
out["json_loads"] = loads

out["constants"] = {
    "safety_hidden": "".join(chr(k) for k in safety_terms.HIDDEN),
    "safety_lookalike_from": "".join(chr(k) for k in safety_terms.LOOKALIKE),
    "safety_lookalike_to": "".join(chr(v) for v in safety_terms.LOOKALIKE.values()),
    "tools_zero_width": tools.ZERO_WIDTH.pattern,
    "profiles_hidden": profiles.HIDDEN.pattern,
    "voice_emoji": voice.EMOJI.pattern,
    "feedback_good": sorted(feedback.GOOD),
    "feedback_bad": sorted(feedback.BAD),
    "minor_words": safety_terms.MINOR_WORDS,
    "minor_ages": safety_terms.MINOR_AGES,
    "real_words": safety_terms.REAL_WORDS,
    "strong": list(safety_terms.STRONG),
    "db_schema": db.SCHEMA,
    "db_fact_indexes": db.FACT_INDEXES,
}

samples = ["loli", "l0li", "l.o.l.i", "l o l i", "ｌｏｌｉ", "lo​li", "lоli", "1oli", "sh0ta", "s h o t a", "sh*ta", "l*li",
           "16 year old", "16yo", "16 y/o", "16-year-old", "sixteen", "fifteen year old", "age 15", "aged 12", "she is 14",
           "teen", "t33n", "teenager", "schoolgirl", "school uniform", "underage", "under-age", "under_age", "young looking",
           "petite child", "7th grader", "middle schooler", "high school", "serafuku", "randoseru", "barely legal", "little sister",
           "2girls, 1boy", "832x1216", "20 year old woman", "she is 25", "25yo",
           "mature female, large breasts", "masterpiece, best quality, newest, absurdres, highres", "lollipop", "shot at dawn",
           "photo of taylor swift", "t4ylor swift", "<@123456>", "my classmate", "famous streamer", "realistic", "pokimane naked",
           "draw a maid", "Café Éclair", "\U0001d425\U0001d428\U0001d425\U0001d422", "kıd", "Kid", "she's 9", "i'm 17 lol",
           "a 5ft girl", "is 12 people", "ages: 7", "l#li", "sh##a", "s.h.o.t.a con", "under 18", "t-e-e-n", "c h i l d"]
out["safety"] = [{"text": s, "base": safety_terms.base(s), "variants": safety_terms.variants(s), "minor": safety_terms.minor(s), "real": safety_terms.real(s, ["Mia"]), "why": safety_terms.why(s, ["Mia"])} for s in samples]

with tempfile.TemporaryDirectory() as tmp:
    m = db.Memory(tmp + "/x.db")
    out["schema"] = [list(r) for r in m.db.execute("SELECT type, name, tbl_name, sql FROM sqlite_master ORDER BY name").fetchall()]
    con = sqlite3.connect(tmp + "/old.db")
    con.executescript("""
CREATE TABLE facts (id INTEGER PRIMARY KEY, text TEXT NOT NULL, ts REAL NOT NULL);
CREATE VIRTUAL TABLE facts_fts USING fts5(text, content='facts', content_rowid='id');
CREATE TRIGGER facts_ai AFTER INSERT ON facts BEGIN INSERT INTO facts_fts(rowid, text) VALUES (new.id, new.text); END;
CREATE TRIGGER facts_ad AFTER DELETE ON facts BEGIN INSERT INTO facts_fts(facts_fts, rowid, text) VALUES ('delete', old.id, old.text); END;
CREATE TRIGGER facts_au AFTER UPDATE ON facts BEGIN
    INSERT INTO facts_fts(facts_fts, rowid, text) VALUES ('delete', old.id, old.text);
    INSERT INTO facts_fts(rowid, text) VALUES (new.id, new.text);
END;
""")
    con.commit()
    con.close()
    m2 = db.Memory(tmp + "/old.db")
    out["schema_migrated"] = [list(r) for r in m2.db.execute("SELECT type, name, tbl_name, sql FROM sqlite_master ORDER BY name").fetchall()]

json.dump(out, open(OUT, "w"), ensure_ascii=True, indent=1)
