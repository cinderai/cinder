import sys
import unicodedata

OUT = sys.argv[1]


def lit(s):
    out = []
    for ch in s:
        cp = ord(ch)
        if 32 <= cp < 127 and ch not in '"\\':
            out.append(ch)
        elif cp <= 0xFFFF:
            out.append("\\u%04X" % cp)
        else:
            out.append("\\U%08X" % cp)
    return '"' + "".join(out) + '"'


def ranges(pred):
    out, start = [], None
    for cp in range(sys.maxunicode + 2):
        ok = cp <= sys.maxunicode and pred(cp)
        if ok and start is None:
            start = cp
        elif not ok and start is not None:
            out.append((start, cp - 1))
            start = None
    return out


def table(name, rs):
    flat = ", ".join("0x%X, 0x%X" % r for r in rs)
    return "    internal static readonly int[] %s = [%s];\n" % (name, flat)


def mapping(name, fn):
    keys, vals = [], []
    for cp in range(sys.maxunicode + 1):
        c = chr(cp)
        if 0xD800 <= cp <= 0xDFFF:
            continue
        m = fn(c)
        if m != c:
            keys.append("0x%X" % cp)
            vals.append(lit(m))
    return ("    internal static readonly int[] %sKeys = [%s];\n" % (name, ", ".join(keys)) +
            "    internal static readonly string[] %sValues = [%s];\n" % (name, ", ".join(vals)))


body = "namespace Cinder.Core;\n\ninternal static class PyUnicodeData\n{\n"
body += '    internal const string Version = "%s";\n' % unicodedata.unidata_version
body += table("Space", ranges(lambda cp: chr(cp).isspace()))
body += table("Combining", ranges(lambda cp: unicodedata.combining(chr(cp)) != 0))
body += table("Digit", ranges(lambda cp: chr(cp).isdigit()))
body += table("Decimal", ranges(lambda cp: chr(cp).isdecimal()))
body += table("Alpha", ranges(lambda cp: chr(cp).isalpha()))
body += table("Numeric", ranges(lambda cp: chr(cp).isnumeric()))
body += table("Printable", ranges(lambda cp: chr(cp).isprintable()))
body += table("LineBreak", ranges(lambda cp: len(("a" + chr(cp) + "b").splitlines()) == 2))
body += mapping("Lower", str.lower)
body += mapping("Upper", str.upper)
body += "}\n"
open(OUT, "w").write(body)
