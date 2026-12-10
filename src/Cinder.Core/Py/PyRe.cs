using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Cinder.Core;

[Flags]
public enum PyReFlags
{
    None = 0,
    I = 2,
    M = 8,
    S = 16,
    X = 64,
}

public static partial class Py
{
    public static PyRegex Re(string pattern, PyReFlags flags = PyReFlags.None) => new(pattern, flags);
}

public sealed class PyMatch
{
    readonly Match m;
    readonly PyRegex re;
    readonly string input;

    internal PyMatch(Match m, PyRegex re, string input)
    {
        this.m = m;
        this.re = re;
        this.input = input;
    }

    public Match Net => m;

    public string Value => m.Value;

    public string? Group(int n = 0) => m.Groups[n].Success ? m.Groups[n].Value : null;

    public string? Group(string name) => Group(re.GroupIndex(name));

    public string?[] Groups()
    {
        var list = new string?[re.GroupCount];
        for (var i = 0; i < list.Length; i++) list[i] = Group(i + 1);
        return list;
    }

    public int NetIndex => m.Index;

    public int NetEnd => m.Index + m.Length;

    public int Start(int n = 0) => m.Groups[n].Success ? Py.Len(input.Substring(0, m.Groups[n].Index)) : -1;

    public int End(int n = 0) => m.Groups[n].Success ? Py.Len(input.Substring(0, m.Groups[n].Index + m.Groups[n].Length)) : -1;

    public string Expand(string template) => PyRegex.ExpandTemplate(re, template, this);
}

public sealed class PyRegex
{
    const string Word = @"\p{L}\p{Nl}\p{No}\p{Nd}_";
    const string Pair = @"[\uD800-\uDBFF][\uDC00-\uDFFF]";
    const string NotPair = @"(?![\uD800-\uDBFF][\uDC00-\uDFFF])";
    const string MidPair = @"(?!(?<=[\uD800-\uDBFF])[\uDC00-\uDFFF])";
    static readonly string AstralWord = AstralSet(PyUnicodeData.Alpha, PyUnicodeData.Numeric);
    static readonly string AstralDigit = AstralSet(PyUnicodeData.Decimal);
    static readonly string WordClass = "(?:[" + Word + "]|" + AstralWord + ")";
    static readonly string NonWord = "(?:(?!" + AstralWord + ")" + Pair + "|" + NotPair + "[^" + Word + "])";
    static readonly string DigitClass = @"(?:\p{Nd}|" + AstralDigit + ")";
    static readonly string Boundary = "(?:(?<=" + WordClass + ")(?!" + WordClass + ")|(?<!" + WordClass + ")(?=" + WordClass + "))";
    static readonly string NonBoundary = "(?:(?<=" + WordClass + ")(?=" + WordClass + ")|(?<!" + WordClass + ")(?!" + WordClass + "))";
    static readonly string SpaceMembers = BuildSpace();
    static readonly string SpaceClass = "[" + SpaceMembers + "]";
    static readonly string NonSpace = "(?:" + Pair + "|" + NotPair + "[^" + SpaceMembers + "])";
    static readonly string NonDigit = "(?:(?!" + AstralDigit + ")" + Pair + "|" + NotPair + @"[^\p{Nd}])";

    static string AstralSet(params int[][] tables)
    {
        var lows = new SortedDictionary<int, List<(int lo, int hi)>>();
        foreach (var t in tables)
            for (var i = 0; i < t.Length; i += 2)
            {
                for (var cp = Math.Max(t[i], 0x10000); cp <= t[i + 1];)
                {
                    var high = 0xD800 + ((cp - 0x10000) >> 10);
                    var end = Math.Min(t[i + 1], 0x10000 + ((high - 0xD800 + 1) << 10) - 1);
                    if (!lows.TryGetValue(high, out var list)) lows[high] = list = new();
                    list.Add((0xDC00 + ((cp - 0x10000) & 0x3FF), 0xDC00 + ((end - 0x10000) & 0x3FF)));
                    cp = end + 1;
                }
            }
        var groups = new List<(int first, int last, string cls)>();
        foreach (var (high, list) in lows)
        {
            var merged = new List<(int lo, int hi)>();
            foreach (var r in list.OrderBy(x => x.lo))
            {
                if (merged.Count > 0 && r.lo <= merged[^1].hi + 1) merged[^1] = (merged[^1].lo, Math.Max(merged[^1].hi, r.hi));
                else merged.Add(r);
            }
            var cls = "[" + string.Concat(merged.Select(m => m.lo == m.hi ? Esc(m.lo) : Esc(m.lo) + "-" + Esc(m.hi))) + "]";
            if (groups.Count > 0 && groups[^1].last == high - 1 && groups[^1].cls == cls) groups[^1] = (groups[^1].first, high, cls);
            else groups.Add((high, high, cls));
        }
        if (groups.Count == 0) return "(?!)";
        return "(?:" + string.Join("|", groups.Select(g => (g.first == g.last ? Esc(g.first) : "[" + Esc(g.first) + "-" + Esc(g.last) + "]") + g.cls)) + ")";
    }

    readonly Dictionary<string, int> names = new();
    Regex? anchored;
    Regex? full;

    public PyRegex(string pattern, PyReFlags flags = PyReFlags.None)
    {
        Pattern = pattern;
        Flags = flags;
        Translated = Translate(pattern);
        Net = new Regex(MidPair + "(?:" + Translated + ")", Options);
    }

    public string Pattern { get; }
    public PyReFlags Flags { get; private set; }
    public string Translated { get; }
    public Regex Net { get; }
    public int GroupCount { get; private set; }

    RegexOptions Options => RegexOptions.CultureInvariant
        | ((Flags & PyReFlags.I) != 0 ? RegexOptions.IgnoreCase : 0)
        | ((Flags & PyReFlags.M) != 0 ? RegexOptions.Multiline : 0);

    public int GroupIndex(string name) => names.TryGetValue(name, out var i) ? i : throw new PyError("IndexError", "no such group");

    static string BuildSpace()
    {
        var sb = new StringBuilder();
        var r = PyUnicodeData.Space;
        for (var i = 0; i < r.Length; i += 2)
        {
            sb.Append(Esc(r[i]));
            if (r[i + 1] != r[i]) sb.Append('-').Append(Esc(r[i + 1]));
        }
        return sb.ToString();
    }

    static string Esc(int cp) => cp <= 0xFFFF ? "\\u" + cp.ToString("X4", CultureInfo.InvariantCulture) : throw new ArgumentException("astral");

    static string Lit(int cp) => cp <= 0xFFFF ? Esc(cp) : "(?:" + string.Concat(char.ConvertFromUtf32(cp).Select(c => Esc(c))) + ")";

    sealed class Reader(int[] cps)
    {
        public readonly int[] Cps = cps;
        public int Pos;
        public bool Done => Pos >= Cps.Length;
        public int Peek(int k = 0) => Pos + k < Cps.Length ? Cps[Pos + k] : -1;
        public int Next() => Cps[Pos++];
    }

    string Translate(string pattern)
    {
        var r = new Reader(Py.CodePoints(pattern));
        ReadGlobalFlags(r);
        var sb = new StringBuilder();
        var groupDepth = new Stack<PyReFlags>();
        while (!r.Done)
        {
            var c = r.Peek();
            if ((Flags & PyReFlags.X) != 0)
            {
                if (Py.IsSpace(c)) { r.Pos++; continue; }
                if (c == '#')
                {
                    while (!r.Done && r.Peek() != '\n') r.Pos++;
                    continue;
                }
            }
            switch (c)
            {
                case '\\':
                    sb.Append(Escape(r));
                    break;
                case '[':
                    r.Pos++;
                    sb.Append(Class(r));
                    break;
                case '.':
                    r.Pos++;
                    sb.Append((Flags & PyReFlags.S) != 0 ? "(?:" + Pair + "|" + NotPair + @"[\s\S])" : "(?:" + Pair + "|" + NotPair + @"[^\n])");
                    break;
                case '(':
                    {
                        var before = Flags;
                        sb.Append(Group(r));
                        groupDepth.Push(before);
                        break;
                    }
                case ')':
                    r.Pos++;
                    sb.Append(')');
                    if (groupDepth.Count > 0) Flags = groupDepth.Pop();
                    break;
                case '{':
                    sb.Append(Brace(r));
                    break;
                default:
                    r.Pos++;
                    sb.Append(Literal(c));
                    break;
            }
        }
        return sb.ToString();
    }

    void ReadGlobalFlags(Reader r)
    {
        while (r.Peek() == '(' && r.Peek(1) == '?')
        {
            var k = 2;
            var found = PyReFlags.None;
            while (true)
            {
                var c = r.Peek(k);
                var f = c switch { 'i' => PyReFlags.I, 'm' => PyReFlags.M, 's' => PyReFlags.S, 'x' => PyReFlags.X, 'u' => PyReFlags.None, _ => (PyReFlags?)null };
                if (f == null) break;
                found |= f.Value;
                k++;
            }
            if (k == 2 || r.Peek(k) != ')') return;
            Flags |= found;
            r.Pos += k + 1;
        }
    }

    string Literal(int c)
    {
        if ((Flags & PyReFlags.I) != 0)
        {
            if (c is 'i' or 'I') return "[iI\\u0130\\u0131]";
            if (c is 's' or 'S') return "[sS\\u017F]";
        }
        if (c > 0xFFFF) return Lit(c);
        if (c is '^' or '$' or '|' or ')' or '*' or '+' or '?') return ((char)c).ToString();
        if (c < 0x80 && (char.IsAsciiLetterOrDigit((char)c) || c == ' ' || c == '_' || c == '-' || c == ',' || c == ':' || c == '\'' || c == '"' || c == '<' || c == '>' || c == '=' || c == '!' || c == '@' || c == '/' || c == '%' || c == '&' || c == ';' || c == '~' || c == '`')) return ((char)c).ToString();
        return Esc(c);
    }

    string Brace(Reader r)
    {
        var start = r.Pos;
        r.Pos++;
        var lo = new StringBuilder();
        var hi = new StringBuilder();
        var comma = false;
        while (!r.Done && r.Peek() != '}')
        {
            var c = r.Next();
            if (c == ',' && !comma) { comma = true; continue; }
            if (c < '0' || c > '9') { r.Pos = start + 1; return Esc('{'); }
            (comma ? hi : lo).Append((char)c);
        }
        if (r.Done) { r.Pos = start + 1; return Esc('{'); }
        r.Pos++;
        if (!comma) return lo.Length == 0 ? Restart(r, start) : "{" + lo + "}";
        if (lo.Length == 0 && hi.Length == 0) return Restart(r, start);
        return "{" + (lo.Length == 0 ? "0" : lo.ToString()) + "," + hi + "}";
    }

    static string Restart(Reader r, int start)
    {
        r.Pos = start + 1;
        return Esc('{');
    }

    string Group(Reader r)
    {
        r.Pos++;
        if (r.Peek() != '?')
        {
            GroupCount++;
            return "(";
        }
        if (r.Peek(1) == 'P' && r.Peek(2) == '<')
        {
            r.Pos += 3;
            var name = new StringBuilder();
            while (r.Peek() != '>') name.Append((char)r.Next());
            r.Pos++;
            GroupCount++;
            names[name.ToString()] = GroupCount;
            return "(";
        }
        if (r.Peek(1) == 'P' && r.Peek(2) == '=')
        {
            r.Pos += 3;
            var name = new StringBuilder();
            while (r.Peek() != ')') name.Append((char)r.Next());
            r.Pos++;
            return "(?:\\" + GroupIndex(name.ToString()) + ")";
        }
        if (r.Peek(1) == '<' && r.Peek(2) != '=' && r.Peek(2) != '!')
        {
            r.Pos += 2;
            var name = new StringBuilder();
            while (r.Peek() != '>') name.Append((char)r.Next());
            r.Pos++;
            GroupCount++;
            names[name.ToString()] = GroupCount;
            return "(";
        }
        if (r.Peek(1) == '#')
        {
            while (!r.Done && r.Peek() != ')') r.Pos++;
            r.Pos++;
            return "";
        }
        var k = 1;
        var scoped = new StringBuilder();
        while (r.Peek(k) is 'i' or 'm' or 's' or 'x' or '-' or 'a' or 'u' or 'L')
        {
            scoped.Append((char)r.Peek(k));
            k++;
        }
        if (scoped.Length > 0 && r.Peek(k) == ':')
        {
            var s = scoped.ToString();
            if (s.Contains('a') || s.Contains('L')) throw new NotSupportedException("scoped regex flags a and L: " + Pattern);
            r.Pos += k + 1;
            var on = true;
            var net = new StringBuilder();
            foreach (var f in s)
            {
                if (f == '-')
                {
                    on = false;
                    net.Append('-');
                    continue;
                }
                var flag = f switch { 'i' => PyReFlags.I, 'm' => PyReFlags.M, 's' => PyReFlags.S, 'x' => PyReFlags.X, _ => PyReFlags.None };
                Flags = on ? Flags | flag : Flags & ~flag;
                if (f is 'i' or 'm') net.Append(f);
            }
            var text = net.ToString().TrimEnd('-');
            return text.Length == 0 || text == "-" ? "(?:" : "(?" + text + ":";
        }
        r.Pos += 1;
        return "(?";
    }

    string Escape(Reader r)
    {
        r.Pos++;
        if (r.Done) throw new ValueError("bad escape (end of pattern)");
        var c = r.Next();
        switch (c)
        {
            case 'w': return WordClass;
            case 'W': return NonWord;
            case 's': return SpaceClass;
            case 'S': return NonSpace;
            case 'd': return DigitClass;
            case 'D': return NonDigit;
            case 'b': return Boundary;
            case 'B': return NonBoundary;
            case 'A': return @"\A";
            case 'Z':
            case 'z': return @"\z";
            case 'n': return @"\n";
            case 't': return @"\t";
            case 'r': return @"\r";
            case 'f': return @"\f";
            case 'v': return @"\v";
            case 'a': return @"\a";
            case 'x':
            case 'u':
            case 'U':
                {
                    var n = c == 'x' ? 2 : c == 'u' ? 4 : 8;
                    var hex = new StringBuilder();
                    for (var i = 0; i < n; i++) hex.Append((char)r.Next());
                    return Literal(int.Parse(hex.ToString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                }
            case '0':
                {
                    var oct = "0";
                    while (oct.Length < 3 && r.Peek() is >= '0' and <= '7') oct += (char)r.Next();
                    return Literal(Convert.ToInt32(oct, 8));
                }
            default:
                if (c is >= '1' and <= '9')
                {
                    var num = ((char)c).ToString();
                    if (r.Peek() is >= '0' and <= '9') num += (char)r.Next();
                    return "(?:\\" + num + ")";
                }
                if (c < 0x80 && char.IsAsciiLetter((char)c)) throw new ValueError("bad escape \\" + (char)c);
                return c <= 0xFFFF ? Esc(c) : Lit(c);
        }
    }

    sealed class ClassParts
    {
        public readonly List<(int lo, int hi)> Ranges = new();
        public readonly List<string> Members = new();
        public readonly List<string> NegatedBranches = new();
        public readonly List<string> Raw = new();
    }

    string Class(Reader r)
    {
        var negate = false;
        if (r.Peek() == '^')
        {
            negate = true;
            r.Pos++;
        }
        var parts = new ClassParts();
        var first = true;
        while (true)
        {
            if (r.Done) throw new ValueError("unterminated character set");
            var c = r.Peek();
            if (c == ']' && !first)
            {
                r.Pos++;
                break;
            }
            first = false;
            int lo;
            if (c == '\\')
            {
                r.Pos++;
                var e = r.Next();
                switch (e)
                {
                    case 'w': parts.Members.Add(Word); parts.Raw.Add(AstralWord); continue;
                    case 's': parts.Members.Add(SpaceMembers); continue;
                    case 'd': parts.Members.Add(@"\p{Nd}"); parts.Raw.Add(AstralDigit); continue;
                    case 'W': parts.Raw.Add(NonWord); continue;
                    case 'S': parts.NegatedBranches.Add("[^" + SpaceMembers + "]"); continue;
                    case 'D': parts.Raw.Add(NonDigit); continue;
                    default: lo = ClassEscape(r, e); break;
                }
            }
            else
            {
                r.Pos++;
                lo = c;
            }
            if (r.Peek() == '-' && r.Peek(1) != ']' && r.Peek(1) != -1)
            {
                r.Pos++;
                int hi;
                var h = r.Next();
                if (h == '\\')
                {
                    var e = r.Next();
                    hi = ClassEscape(r, e);
                }
                else hi = h;
                if (hi < lo) throw new ValueError("bad character range");
                parts.Ranges.Add((lo, hi));
            }
            else parts.Ranges.Add((lo, lo));
        }
        if ((Flags & PyReFlags.I) != 0)
        {
            var extra = new List<(int, int)>();
            foreach (var (lo, hi) in parts.Ranges)
            {
                if (Covers(lo, hi, 'i') || Covers(lo, hi, 'I')) { extra.Add((0x130, 0x131)); }
                if (Covers(lo, hi, 's') || Covers(lo, hi, 'S')) { extra.Add((0x17F, 0x17F)); }
            }
            parts.Ranges.AddRange(extra);
        }
        var positive = Positive(parts);
        if (!negate) return positive;
        if (parts.NegatedBranches.Count == 0 && parts.Raw.Count == 0 && parts.Ranges.All(x => x.hi <= 0xFFFF))
            return "(?:" + Pair + "|" + NotPair + "[^" + BmpMembers(parts) + "])";
        return "(?:(?!" + positive + ")(?:" + Pair + @"|[\s\S]))";
    }

    static bool Covers(int lo, int hi, int c) => lo <= c && c <= hi;

    static string BmpMembers(ClassParts parts)
    {
        var sb = new StringBuilder();
        foreach (var (lo, hi) in parts.Ranges)
        {
            if (lo > 0xFFFF) continue;
            var top = Math.Min(hi, 0xFFFF);
            sb.Append(Esc(lo));
            if (top != lo) sb.Append('-').Append(Esc(top));
        }
        foreach (var m in parts.Members) sb.Append(m);
        return sb.ToString();
    }

    static string Positive(ClassParts parts)
    {
        var branches = new List<string>();
        var bmp = BmpMembers(parts);
        if (bmp.Length > 0) branches.Add("[" + bmp + "]");
        foreach (var (lo, hi) in parts.Ranges)
            if (hi > 0xFFFF) branches.AddRange(AstralRanges(Math.Max(lo, 0x10000), hi));
        foreach (var n in parts.NegatedBranches) branches.Add("(?:" + Pair + "|" + NotPair + n + ")");
        branches.AddRange(parts.Raw);
        if (branches.Count == 0) return "(?!)";
        return branches.Count == 1 && bmp.Length > 0 ? branches[0] : "(?:" + string.Join("|", branches) + ")";
    }

    static IEnumerable<string> AstralRanges(int lo, int hi)
    {
        var a = char.ConvertFromUtf32(lo);
        var b = char.ConvertFromUtf32(hi);
        int ha = a[0], la = a[1], hb = b[0], lb = b[1];
        if (ha == hb)
        {
            yield return Esc(ha) + "[" + Esc(la) + "-" + Esc(lb) + "]";
            yield break;
        }
        yield return Esc(ha) + "[" + Esc(la) + "-\\uDFFF]";
        if (hb - ha > 1) yield return "[" + Esc(ha + 1) + "-" + Esc(hb - 1) + "][\\uDC00-\\uDFFF]";
        yield return Esc(hb) + "[\\uDC00-" + Esc(lb) + "]";
    }

    static int ClassEscape(Reader r, int e)
    {
        switch (e)
        {
            case 'n': return '\n';
            case 't': return '\t';
            case 'r': return '\r';
            case 'f': return '\f';
            case 'v': return '\v';
            case 'a': return '\a';
            case 'b': return '\b';
            case 'x':
            case 'u':
            case 'U':
                {
                    var n = e == 'x' ? 2 : e == 'u' ? 4 : 8;
                    var hex = new StringBuilder();
                    for (var i = 0; i < n; i++) hex.Append((char)r.Next());
                    return int.Parse(hex.ToString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                }
            case >= '0' and <= '7':
                {
                    var oct = ((char)e).ToString();
                    while (oct.Length < 3 && r.Peek() is >= '0' and <= '7') oct += (char)r.Next();
                    return Convert.ToInt32(oct, 8);
                }
            default:
                if (e < 0x80 && char.IsAsciiLetterOrDigit((char)e)) throw new ValueError("bad escape \\" + (char)e);
                return e;
        }
    }

    int NetPos(string s, int pos)
    {
        if (pos <= 0) return 0;
        var cps = 0;
        for (var i = 0; i < s.Length; i++)
        {
            if (cps == pos) return i;
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) i++;
            cps++;
        }
        return s.Length;
    }

    public PyMatch? Search(string s, int pos = 0)
    {
        var m = Net.Match(s, NetPos(s, pos));
        return m.Success ? new PyMatch(m, this, s) : null;
    }

    public bool IsMatch(string s) => Net.IsMatch(s);

    public PyMatch? Match(string s, int pos = 0)
    {
        anchored ??= new Regex(@"\G(?:" + Translated + ")", Options);
        var m = anchored.Match(s, NetPos(s, pos));
        return m.Success ? new PyMatch(m, this, s) : null;
    }

    public PyMatch? FullMatch(string s)
    {
        full ??= new Regex(@"\G(?:" + Translated + @")\z", Options);
        var m = full.Match(s, 0);
        return m.Success ? new PyMatch(m, this, s) : null;
    }

    public List<PyMatch> FindIter(string s) => Net.Matches(s).Select(m => new PyMatch(m, this, s)).ToList();

    public List<object> FindAll(string s)
    {
        var list = new List<object>();
        foreach (var m in FindIter(s))
        {
            if (GroupCount == 0) list.Add(m.Value);
            else if (GroupCount == 1) list.Add(m.Group(1) ?? "");
            else list.Add(m.Groups().Select(g => g ?? "").ToArray());
        }
        return list;
    }

    public List<string> FindAllStrings(string s) => FindAll(s).Select(o => o as string ?? throw new InvalidOperationException("pattern has several groups")).ToList();

    public string Sub(Func<PyMatch, string> fn, string s, int count = 0)
    {
        return Net.Replace(s, m => fn(new PyMatch(m, this, s)), count == 0 ? -1 : count);
    }

    public string Sub(string template, string s, int count = 0) => Sub(m => ExpandTemplate(this, template, m), s, count);

    public (string text, int n) Subn(Func<PyMatch, string> fn, string s, int count = 0)
    {
        var n = 0;
        var text = Net.Replace(s, m =>
        {
            n++;
            return fn(new PyMatch(m, this, s));
        }, count == 0 ? -1 : count);
        return (text, n);
    }

    public List<string?> Split(string s, int maxsplit = 0)
    {
        var parts = new List<string?>();
        var last = 0;
        var n = 0;
        foreach (Match m in Net.Matches(s))
        {
            if (maxsplit > 0 && n >= maxsplit) break;
            parts.Add(s.Substring(last, m.Index - last));
            for (var g = 1; g <= GroupCount; g++) parts.Add(m.Groups[g].Success ? m.Groups[g].Value : null);
            last = m.Index + m.Length;
            n++;
        }
        parts.Add(s.Substring(last));
        return parts;
    }

    internal static string ExpandTemplate(PyRegex re, string template, PyMatch m)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];
            if (c != '\\' || i + 1 >= template.Length)
            {
                sb.Append(c);
                continue;
            }
            var e = template[++i];
            if (e == 'g' && i + 1 < template.Length && template[i + 1] == '<')
            {
                var end = template.IndexOf('>', i);
                var name = template.Substring(i + 2, end - i - 2);
                sb.Append((int.TryParse(name, out var gi) ? m.Group(gi) : m.Group(name)) ?? "");
                i = end;
            }
            else if (e >= '0' && e <= '9')
            {
                var num = e.ToString();
                if (i + 1 < template.Length && char.IsAsciiDigit(template[i + 1])) num += template[++i];
                sb.Append(m.Group(int.Parse(num, CultureInfo.InvariantCulture)) ?? "");
            }
            else
            {
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'v': sb.Append('\v'); break;
                    case 'a': sb.Append('\a'); break;
                    case '\\': sb.Append('\\'); break;
                    default:
                        if (char.IsAsciiLetter(e)) throw new ValueError("bad escape \\" + e);
                        sb.Append('\\').Append(e);
                        break;
                }
            }
        }
        return sb.ToString();
    }
}
