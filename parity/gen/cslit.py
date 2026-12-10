import re, sys
sys.path.insert(0, sys.argv[1])
import tools, core, voice, train_clean, profiles, shell, desktop, webtools, web

def lit(s):
    if all(32 <= ord(c) < 127 for c in s):
        return '@"' + s.replace('"', '""') + '"'
    out = []
    for c in s:
        o = ord(c)
        if c == '\\': out.append('\\\\')
        elif c == '"': out.append('\\"')
        elif 32 <= o < 127: out.append(c)
        elif o < 0x10000: out.append('\\u%04X' % o)
        else: out.append('\\U%08X' % o)
    return '"' + ''.join(out) + '"'

def fl(f):
    names = [n for n, b in (("I", re.I), ("M", re.M), ("S", re.S), ("X", re.X)) if f & b]
    return " | ".join("PyReFlags." + n for n in names) or None

for mod in (tools, core, voice, train_clean, profiles, shell, desktop, webtools, web):
    for k, v in vars(mod).items():
        if isinstance(v, re.Pattern):
            f = fl(v.flags)
            print("%s.%s = Py.Re(%s%s);" % (mod.__name__, k, lit(v.pattern), ", " + f if f else ""))
