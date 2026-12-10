using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public static partial class PyHtml
{
    static readonly Dictionary<int, string> invalidCharrefs = new()
    {
        [0x00] = "�", [0x0d] = "\r", [0x80] = "€", [0x81] = "\x81", [0x82] = "‚", [0x83] = "ƒ", [0x84] = "„",
        [0x85] = "…", [0x86] = "†", [0x87] = "‡", [0x88] = "ˆ", [0x89] = "‰", [0x8a] = "Š", [0x8b] = "‹",
        [0x8c] = "Œ", [0x8d] = "\x8d", [0x8e] = "Ž", [0x8f] = "\x8f", [0x90] = "\x90", [0x91] = "‘", [0x92] = "’",
        [0x93] = "“", [0x94] = "”", [0x95] = "•", [0x96] = "–", [0x97] = "—", [0x98] = "˜", [0x99] = "™",
        [0x9a] = "š", [0x9b] = "›", [0x9c] = "œ", [0x9d] = "\x9d", [0x9e] = "ž", [0x9f] = "Ÿ",
    };

    static bool InvalidCodepoint(long n) =>
        (n >= 0x1 && n <= 0x8) || (n >= 0xe && n <= 0x1f) || (n >= 0x7f && n <= 0x9f) || (n >= 0xfdd0 && n <= 0xfdef) || n == 0xb
        || (n <= 0x10ffff && (n & 0xfffe) == 0xfffe);

    static bool IsDigit(char c) => c >= '0' && c <= '9';

    static bool IsHex(char c) => IsDigit(c) || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    static bool NameStop(char c) => c is '\t' or '\n' or '\f' or ' ' or '<' or '&' or '#' or ';';

    static long Number(string digits, int radix)
    {
        long n = 0;
        foreach (var c in digits)
        {
            n = n * radix + (IsDigit(c) ? c - '0' : (c | 0x20) - 'a' + 10);
            if (n > 0x10FFFF) return 0x110000;
        }
        return n;
    }

    static string Numeric(long num)
    {
        if (num <= int.MaxValue && invalidCharrefs.TryGetValue((int)num, out var fixedUp)) return fixedUp;
        if ((num >= 0xD800 && num <= 0xDFFF) || num > 0x10FFFF) return "�";
        if (InvalidCodepoint(num)) return "";
        return char.ConvertFromUtf32((int)num);
    }

    static string Named(string s)
    {
        if (html5.TryGetValue(s, out var whole)) return whole;
        var cuts = new List<int>();
        for (var at = 0; at < s.Length; at += char.IsSurrogatePair(s, at) ? 2 : 1) cuts.Add(at);
        for (var x = cuts.Count - 1; x > 1; x--)
            if (html5.TryGetValue(s[..cuts[x]], out var head)) return head + s[cuts[x]..];
        return "&" + s;
    }

    public static string Unescape(string s)
    {
        if (!s.Contains('&')) return s;
        var sb = new StringBuilder();
        var i = 0;
        while (i < s.Length)
        {
            var amp = s.IndexOf('&', i);
            if (amp < 0)
            {
                sb.Append(s, i, s.Length - i);
                break;
            }
            sb.Append(s, i, amp - i);
            var p = amp + 1;
            string? got = null;
            var end = p;
            if (p < s.Length && s[p] == '#')
            {
                var q = p + 1;
                while (q < s.Length && IsDigit(s[q])) q++;
                if (q > p + 1)
                {
                    var num = Number(s[(p + 1)..q], 10);
                    end = q < s.Length && s[q] == ';' ? q + 1 : q;
                    got = Numeric(num);
                }
                else if (p + 1 < s.Length && (s[p + 1] == 'x' || s[p + 1] == 'X'))
                {
                    q = p + 2;
                    while (q < s.Length && IsHex(s[q])) q++;
                    if (q > p + 2)
                    {
                        var num = Number(s[(p + 2)..q], 16);
                        end = q < s.Length && s[q] == ';' ? q + 1 : q;
                        got = Numeric(num);
                    }
                }
            }
            else
            {
                var q = p;
                var count = 0;
                while (q < s.Length && count < 32 && !NameStop(s[q]))
                {
                    q += char.IsSurrogatePair(s, q) ? 2 : 1;
                    count++;
                }
                if (count > 0)
                {
                    end = q < s.Length && s[q] == ';' ? q + 1 : q;
                    got = Named(s[p..end]);
                }
            }
            if (got == null)
            {
                sb.Append('&');
                i = amp + 1;
            }
            else
            {
                sb.Append(got);
                i = end;
            }
        }
        return sb.ToString();
    }
}

public abstract class PyHtmlParser
{
    static readonly Regex starttagopen = new(@"\G<[a-zA-Z]", RegexOptions.CultureInvariant);
    static readonly Regex endtagopen = new(@"\G</[a-zA-Z]", RegexOptions.CultureInvariant);
    static readonly Regex commentclose = new(@"--!?>", RegexOptions.CultureInvariant);
    static readonly Regex commentabruptclose = new(@"\G-?>", RegexOptions.CultureInvariant);
    static readonly Regex tagfind = new(@"\G([a-zA-Z][^\t\n\r\f />]*)(?:[\t\n\r\f ]|/(?!>))*", RegexOptions.CultureInvariant);
    static readonly Regex attrfind = new(
        @"\G((?<=['""\t\n\r\f /])[^\t\n\r\f />][^\t\n\r\f /=>]*)([\t\n\r\f ]*=[\t\n\r\f ]*('[^']*'|""[^""]*""|(?!['""])[^>\t\n\r\f ]*))?(?:[\t\n\r\f ]|/(?!>))*",
        RegexOptions.CultureInvariant);
    static readonly Regex locatetagend = new(
        @"\G[a-zA-Z][^\t\n\r\f />]*[\t\n\r\f /]*(?:(?<=['""\t\n\r\f /])[^\t\n\r\f />][^\t\n\r\f /=>]*(?:[\t\n\r\f ]*=[\t\n\r\f ]*(?:'[^']*'|""[^""]*""|(?!['""])[^>\t\n\r\f ]*))?[\t\n\r\f /]*)*>?",
        RegexOptions.CultureInvariant);

    static readonly string[] cdataElements = ["script", "style", "xmp", "iframe", "noembed", "noframes"];
    static readonly string[] rcdataElements = ["textarea", "title"];

    string rawdata = "";
    string? cdataElem;
    bool escapable = true;
    readonly List<string> pending = [];
    long pendingLen;
    long parseThreshold = 1;

    protected abstract void HandleStartTag(string tag);

    protected abstract void HandleEndTag(string tag);

    protected abstract void HandleData(string data);

    static int CodepointLength(string s) => s.Length - s.Count(char.IsLowSurrogate);

    public void Feed(string data)
    {
        pendingLen += CodepointLength(data);
        if (pendingLen < parseThreshold)
        {
            pending.Add(data);
            return;
        }
        if (pending.Count == 0) rawdata += data;
        else
        {
            pending.Add(data);
            rawdata += string.Concat(pending);
            pending.Clear();
        }
        pendingLen = 0;
        var n = CodepointLength(rawdata);
        Goahead(false);
        parseThreshold = CodepointLength(rawdata) < n ? 1 : CodepointLength(rawdata);
    }

    public void Close()
    {
        if (pending.Count > 0)
        {
            rawdata += string.Concat(pending);
            pending.Clear();
            pendingLen = 0;
        }
        Goahead(true);
    }

    void SetCdataMode(string elem, bool canEscape)
    {
        cdataElem = Py.Lower(elem);
        escapable = canEscape;
    }

    void ClearCdataMode()
    {
        cdataElem = null;
        escapable = true;
    }

    static bool AsciiEqualsIgnoreCase(string s, int at, string want)
    {
        if (at + want.Length > s.Length) return false;
        for (var k = 0; k < want.Length; k++)
        {
            var c = s[at + k];
            if (c >= 'A' && c <= 'Z') c = (char)(c | 0x20);
            if (c != want[k]) return false;
        }
        return true;
    }

    int FindCdataEnd(string s, int from)
    {
        if (cdataElem == "plaintext") return -1;
        var at = from;
        while ((at = s.IndexOf("</", at, StringComparison.Ordinal)) >= 0)
        {
            var after = at + 2 + cdataElem!.Length;
            if (AsciiEqualsIgnoreCase(s, at + 2, cdataElem) && after < s.Length && s[after] is '\t' or '\n' or '\r' or '\f' or ' ' or '/' or '>')
                return at;
            at++;
        }
        return -1;
    }

    static int BackCodepoints(string s, int count)
    {
        var at = s.Length;
        while (count > 0 && at > 0)
        {
            at--;
            if (at > 0 && char.IsLowSurrogate(s[at]) && char.IsHighSurrogate(s[at - 1])) at--;
            count--;
        }
        return count > 0 ? -1 : at;
    }

    void Data(string chunk) => HandleData(escapable ? PyHtml.Unescape(chunk) : chunk);

    void Goahead(bool end)
    {
        var raw = rawdata;
        var i = 0;
        var n = raw.Length;
        while (i < n)
        {
            int j;
            if (cdataElem == null)
            {
                j = raw.IndexOf('<', i);
                if (j < 0)
                {
                    var back = BackCodepoints(raw, 34);
                    var amppos = raw.LastIndexOf('&', n - 1, n - Math.Max(i, back < 0 ? i : back));
                    if (amppos >= 0 && raw.IndexOfAny(['\t', '\n', '\r', '\f', ' ', ';'], amppos) < 0) break;
                    j = n;
                }
            }
            else
            {
                j = FindCdataEnd(raw, i);
                if (j < 0) break;
            }
            if (i < j) Data(raw[i..j]);
            i = j;
            if (i == n) break;
            int k;
            if (starttagopen.IsMatch(raw, i)) k = ParseStartTag(raw, i);
            else if (string.CompareOrdinal(raw, i, "</", 0, 2) == 0) k = ParseEndTag(raw, i);
            else if (string.CompareOrdinal(raw, i, "<!--", 0, 4) == 0) k = ParseComment(raw, i);
            else if (string.CompareOrdinal(raw, i, "<?", 0, 2) == 0) k = Find(raw, '>', i + 2) is var pi and >= 0 ? pi + 1 : -1;
            else if (string.CompareOrdinal(raw, i, "<!", 0, 2) == 0) k = ParseDeclaration(raw, i);
            else if (i + 1 < n || end)
            {
                HandleData("<");
                k = i + 1;
            }
            else break;
            if (k < 0)
            {
                if (!end) break;
                if (!starttagopen.IsMatch(raw, i) && string.CompareOrdinal(raw, i, "</", 0, 2) == 0 && i + 2 == n) HandleData("</");
                k = n;
            }
            i = k;
        }
        if (end && i < n)
        {
            Data(raw[i..n]);
            i = n;
        }
        rawdata = raw[i..];
    }

    static int Find(string s, char c, int from) => from >= s.Length ? -1 : s.IndexOf(c, from);

    static int ParseComment(string raw, int i)
    {
        var m = commentclose.Match(raw, Math.Min(i + 4, raw.Length));
        if (!m.Success)
        {
            m = commentabruptclose.Match(raw, Math.Min(i + 4, raw.Length));
            if (!m.Success) return -1;
        }
        return m.Index + m.Length;
    }

    static int ParseDeclaration(string raw, int i)
    {
        if (string.CompareOrdinal(raw, i, "<!--", 0, 4) == 0) return ParseComment(raw, i);
        if (string.CompareOrdinal(raw, i, "<![CDATA[", 0, 9) == 0)
        {
            var j = raw.IndexOf("]]>", Math.Min(i + 9, raw.Length), StringComparison.Ordinal);
            return j < 0 ? -1 : j + 3;
        }
        if (AsciiEqualsIgnoreCase(raw, i, "<!doctype"))
        {
            var gt = Find(raw, '>', i + 9);
            return gt < 0 ? -1 : gt + 1;
        }
        var pos = Find(raw, '>', i + 2);
        return pos < 0 ? -1 : pos + 1;
    }

    int ParseStartTag(string raw, int i)
    {
        var endpos = WholeTagEnd(raw, i + 1);
        if (endpos < 0) return endpos;
        var m = tagfind.Match(raw, i + 1);
        var k = m.Index + m.Length;
        var tag = Py.Lower(m.Groups[1].Value);
        while (k < endpos)
        {
            var a = attrfind.Match(raw, k);
            if (!a.Success) break;
            k = a.Index + a.Length;
        }
        var tail = k < endpos ? Py.Strip(raw[k..endpos]) : "";
        if (tail != ">" && tail != "/>")
        {
            HandleData(raw[i..endpos]);
            return endpos;
        }
        if (tail == "/>")
        {
            HandleStartTag(tag);
            HandleEndTag(tag);
        }
        else
        {
            HandleStartTag(tag);
            if (cdataElements.Contains(tag) || tag == "plaintext") SetCdataMode(tag, false);
            else if (rcdataElements.Contains(tag)) SetCdataMode(tag, true);
        }
        return endpos;
    }

    static int WholeTagEnd(string raw, int at)
    {
        var m = locatetagend.Match(raw, at);
        var j = m.Index + m.Length;
        return raw[j - 1] != '>' ? -1 : j;
    }

    int ParseEndTag(string raw, int i)
    {
        if (Find(raw, '>', i + 2) < 0) return -1;
        if (!endtagopen.IsMatch(raw, i))
        {
            if (i + 2 < raw.Length && raw[i + 2] == '>') return i + 3;
            var pos = Find(raw, '>', i + 2);
            return pos < 0 ? -1 : pos + 1;
        }
        var j = WholeTagEnd(raw, i + 2);
        if (j < 0) return -1;
        var tag = Py.Lower(tagfind.Match(raw, i + 2).Groups[1].Value);
        HandleEndTag(tag);
        ClearCdataMode();
        return j;
    }
}
