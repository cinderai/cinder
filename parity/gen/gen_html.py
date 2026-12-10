import html
import json
import random
import sys
from html.entities import html5

sys.path.insert(0, sys.argv[1])

import webtools


def lit(s):
    out = []
    for ch in s:
        o = ord(ch)
        if ch == '"' or ch == "\\":
            out.append("\\" + ch)
        elif 32 <= o < 127:
            out.append(ch)
        elif o > 0xFFFF:
            out.append("\\U%08X" % o)
        else:
            out.append("\\u%04X" % o)
    return '"' + "".join(out) + '"'


lines = ["namespace Cinder.Core;", "", "public static partial class PyHtml", "{",
         "    static readonly Dictionary<string, string> html5 = new(StringComparer.Ordinal)", "    {"]
for k in sorted(html5):
    lines.append("        [%s] = %s," % (lit(k), lit(html5[k])))
lines += ["    };", "}", ""]
with open(sys.argv[2], "w", encoding="utf-8") as f:
    f.write("\n".join(lines))

docs = [
    "", "plain text", "<html><head><title>Cats</title><script>evil()</script></head><body><p>Cats are <b>great</b>.</p><style>p{}</style></body></html>",
    "<title>A &amp; B &lt;3</title><p>x &amp y &notit; &notin; &#65;&#x42;&#0;&#128;&#xD800;&#99999999999; &#1;</p>",
    "<p>a</p><p>b</p><br/>c<br>d<li>e</li>", "<!DOCTYPE html><!-- comment --><p>hi</p>", "<script>if (a < b && c > d) { x = '</p>'; }</script>after",
    "<scripT>x</SCRIPT >y", "<style>a</stylex>b</style>c", "<textarea>a &amp; <b>b</b></textarea>z", "<title>t<b>x</b></title>body",
    "<p>unclosed <b", "<p>broken &am", "<p>amp at end &", "text < more", "a <3 b", "</>gone", "</ p>bogus", "<!weird>x", "<?pi x?>y",
    "<![CDATA[ data ]]>z", "<!-- never closed", "<!--->x", "<!---->y", "<a href='x>y'>link</a>", "<a href=\"a&amp;b\" title=x>t</a>",
    "<img src=x/>after", "<div\nclass=a\n>multi\nline</div>", "<head><title>in head</title><meta charset=utf-8></head>visible",
    "<nav>menu</nav><main>main <footer>foot</footer>tail</main>", "<svg><text>no</text></svg>yes", "<form><input></form>after",
    "<iframe src=x>inside</iframe>out", "<noscript>ns</noscript>ok", "<template><p>t</p></template>shown", "<SCRIPT>x</script>y",
    "<plaintext><b>raw</b>", "<xmp><b>raw</b></xmp>after", "  spaced　out\x0b\x0c\r\n\n  \n x", "café \U0001F600 &hearts;&HilbertSpace;",
    "<p>" + "&" + "x" * 40 + "</p>", "end with amp &amp", "end with &#12", "&#x", "<", "<a", "</", "</a", "<!", "<!-", "<!--", "<?",
    "<p>a</p\n>b", "<p/>x</p/>", "<p attr=\"unterminated>text</p>", "<b>bold</b><i>it</i>", "<title>one</title><title>two</title>",
    "<head><head>x</head>y</head>z", "<script>a</script><script>b", "<style>s", "<title>t &amp", "x\u0085y z\u001cw", "<p>tab\there</p>",
    "<h1>T</h1><h2>S</h2><table><tr><td>1</td><td>2</td></tr></table>", "&lt;script&gt;alert(1)&lt;/script&gt;", "<ul><li>a<li>b</ul>",
    "<a href=x>&copy 2024 &copyx &amp;amp;</a>", "<p>\U0001F600\U0001F600 &#128512; &#x1F600;</p>",
]
rng = random.Random(20261205)
alphabet = ["<", ">", "/", "!", "-", "&", ";", "#", "x", "a", "p", "title", "script", "style", "head", "br", " ", "\n", "=", "'", '"', "amp", "lt", "é", "\U0001F600", "1", "?"]
for _ in range(300):
    docs.append("".join(rng.choice(alphabet) for _ in range(rng.randint(1, 30))))

cases = [[d, list(webtools.html_text(d))] for d in docs]
un = ["&amp;", "&amp", "&ampx", "&notit;", "&notin;", "&#0;", "&#x110000;", "&#55296;", "&#11;", "&#xfffe;", "&#65", "&#x41g", "&" + "a" * 40 + ";", "&hearts", "&Hearts;", "& x", "&#;", "&#x;", "&\U0001F600;", "&am\U0001F600p;"]
for _ in range(200):
    un.append("".join(rng.choice(["&", "#", "x", "1", "9", "a", "m", "p", "l", "t", ";", " ", "\U0001F600", "q"]) for _ in range(rng.randint(1, 16))))
with open(sys.argv[3], "w", encoding="utf-8") as f:
    json.dump({"html_text": cases, "unescape": [[s, html.unescape(s)] for s in un]}, f, ensure_ascii=True, separators=(",", ":"))
print(len(cases), "html cases,", len(un), "unescape,", len(html5), "entities")
