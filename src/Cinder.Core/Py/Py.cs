using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Cinder.Core;

public static partial class Py
{
    public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static bool InRanges(int[] ranges, int cp)
    {
        int lo = 0, hi = ranges.Length / 2 - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            if (cp < ranges[mid * 2]) hi = mid - 1;
            else if (cp > ranges[mid * 2 + 1]) lo = mid + 1;
            else return true;
        }
        return false;
    }

    public static bool IsSpace(int cp) => InRanges(PyUnicodeData.Space, cp);
    public static bool IsCombining(int cp) => InRanges(PyUnicodeData.Combining, cp);
    public static bool IsDigit(int cp) => InRanges(PyUnicodeData.Digit, cp);
    public static bool IsDecimal(int cp) => InRanges(PyUnicodeData.Decimal, cp);
    public static bool IsAlpha(int cp) => InRanges(PyUnicodeData.Alpha, cp);
    public static bool IsNumeric(int cp) => InRanges(PyUnicodeData.Numeric, cp);
    public static bool IsAlnum(int cp) => IsAlpha(cp) || IsNumeric(cp);
    public static bool IsPrintable(int cp) => InRanges(PyUnicodeData.Printable, cp);
    public static bool IsLineBreak(int cp) => InRanges(PyUnicodeData.LineBreak, cp);
    public static bool IsWord(int cp) => cp == '_' || IsAlnum(cp);

    static bool HasSurrogates(string s)
    {
        foreach (var c in s)
            if (char.IsSurrogate(c)) return true;
        return false;
    }

    public static int[] CodePoints(string s)
    {
        var list = new List<int>(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                list.Add(char.ConvertToUtf32(c, s[i + 1]));
                i++;
            }
            else list.Add(c);
        }
        return list.ToArray();
    }

    public static string FromCodePoints(IEnumerable<int> cps)
    {
        var sb = new StringBuilder();
        foreach (var cp in cps) AppendCp(sb, cp);
        return sb.ToString();
    }

    static void AppendCp(StringBuilder sb, int cp)
    {
        if (cp >= 0x10000) sb.Append(char.ConvertFromUtf32(cp));
        else sb.Append((char)cp);
    }

    public static string Chr(int cp) => cp >= 0x10000 ? char.ConvertFromUtf32(cp) : ((char)cp).ToString();

    public static int Ord(string s)
    {
        var cps = CodePoints(s);
        if (cps.Length != 1) throw new TypeError("ord() expected a character, but string of length " + cps.Length + " found");
        return cps[0];
    }

    public static int Len(string s) => HasSurrogates(s) ? CodePoints(s).Length : s.Length;

    static (int start, int stop) Bounds(int len, int? start, int? stop)
    {
        var a = start ?? 0;
        var b = stop ?? len;
        if (a < 0) a = Math.Max(0, len + a);
        if (b < 0) b = Math.Max(0, len + b);
        a = Math.Min(a, len);
        b = Math.Min(b, len);
        return (a, Math.Max(a, b));
    }

    public static string Slice(string s, int? start, int? stop = null)
    {
        if (!HasSurrogates(s))
        {
            var (a, b) = Bounds(s.Length, start, stop);
            return s.Substring(a, b - a);
        }
        var cps = CodePoints(s);
        var (x, y) = Bounds(cps.Length, start, stop);
        return FromCodePoints(cps.Skip(x).Take(y - x));
    }

    public static string Head(string s, int n) => Slice(s, 0, n);

    public static int Find(string s, string sub, int start = 0)
    {
        if (!HasSurrogates(s) && !HasSurrogates(sub))
        {
            if (start > s.Length) return sub.Length == 0 && start == s.Length ? start : -1;
            return s.IndexOf(sub, Math.Max(0, start), StringComparison.Ordinal);
        }
        var cps = CodePoints(s);
        var pre = start <= 0 ? "" : FromCodePoints(cps.Take(start));
        var idx = s.IndexOf(sub, pre.Length, StringComparison.Ordinal);
        return idx < 0 ? -1 : Len(s.Substring(0, idx));
    }

    public static int RFind(string s, string sub)
    {
        var idx = s.LastIndexOf(sub, StringComparison.Ordinal);
        if (sub.Length == 0) return Len(s);
        return idx < 0 ? -1 : Len(s.Substring(0, idx));
    }

    public static string Lower(string s) => MapCase(s, PyUnicodeData.LowerKeys, PyUnicodeData.LowerValues);

    public static string Upper(string s) => MapCase(s, PyUnicodeData.UpperKeys, PyUnicodeData.UpperValues);

    static string MapCase(string s, int[] keys, string[] values)
    {
        var ascii = true;
        foreach (var c in s)
            if (c >= 0x80) { ascii = false; break; }
        if (ascii)
            return ReferenceEquals(keys, PyUnicodeData.LowerKeys) ? s.ToLowerInvariant() : s.ToUpperInvariant();
        var sb = new StringBuilder(s.Length);
        var cps = CodePoints(s);
        var lower = ReferenceEquals(keys, PyUnicodeData.LowerKeys);
        for (var n = 0; n < cps.Length; n++)
        {
            var cp = cps[n];
            if (lower && cp == 0x3A3)
            {
                sb.Append(FinalSigma(cps, n) ? '\u03C2' : '\u03C3');
                continue;
            }
            var i = Array.BinarySearch(keys, cp);
            if (i >= 0) sb.Append(values[i]);
            else AppendCp(sb, cp);
        }
        return sb.ToString();
    }

    static bool Cased(int cp)
    {
        var cat = CharUnicodeInfo.GetUnicodeCategory(cp);
        return cat is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter;
    }

    static bool CaseIgnorable(int cp)
    {
        if (cp is '\'' or '.' or ':' or '^' or '`' or 0xB7 or 0x2019) return true;
        var cat = CharUnicodeInfo.GetUnicodeCategory(cp);
        return cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format or UnicodeCategory.ModifierLetter or UnicodeCategory.ModifierSymbol;
    }

    static bool FinalSigma(int[] cps, int at)
    {
        var j = at - 1;
        while (j >= 0 && CaseIgnorable(cps[j])) j--;
        if (j < 0 || !Cased(cps[j])) return false;
        j = at + 1;
        while (j < cps.Length && CaseIgnorable(cps[j])) j++;
        return j >= cps.Length || !Cased(cps[j]);
    }

    public static string Capitalize(string s)
    {
        var cps = CodePoints(s);
        if (cps.Length == 0) return s;
        return Upper(Chr(cps[0])) + Lower(FromCodePoints(cps.Skip(1)));
    }

    public static bool IsSpaceStr(string s)
    {
        var cps = CodePoints(s);
        return cps.Length > 0 && cps.All(IsSpace);
    }

    public static bool IsDigitStr(string s)
    {
        var cps = CodePoints(s);
        return cps.Length > 0 && cps.All(IsDigit);
    }

    public static bool IsAlnumStr(string s)
    {
        var cps = CodePoints(s);
        return cps.Length > 0 && cps.All(IsAlnum);
    }

    public static string Strip(string s, string? chars = null) => RStrip(LStrip(s, chars), chars);

    public static string LStrip(string s, string? chars = null)
    {
        var cps = CodePoints(s);
        var set = chars == null ? null : new HashSet<int>(CodePoints(chars));
        var i = 0;
        while (i < cps.Length && (set == null ? IsSpace(cps[i]) : set.Contains(cps[i]))) i++;
        return i == 0 ? s : FromCodePoints(cps.Skip(i));
    }

    public static string RStrip(string s, string? chars = null)
    {
        var cps = CodePoints(s);
        var set = chars == null ? null : new HashSet<int>(CodePoints(chars));
        var j = cps.Length;
        while (j > 0 && (set == null ? IsSpace(cps[j - 1]) : set.Contains(cps[j - 1]))) j--;
        return j == cps.Length ? s : FromCodePoints(cps.Take(j));
    }

    public static List<string> Split(string s, int maxsplit = -1)
    {
        var cps = CodePoints(s);
        var parts = new List<string>();
        var i = 0;
        while (i < cps.Length)
        {
            while (i < cps.Length && IsSpace(cps[i])) i++;
            if (i >= cps.Length) break;
            if (maxsplit >= 0 && parts.Count == maxsplit)
            {
                var rest = FromCodePoints(cps.Skip(i));
                parts.Add(RStrip(rest));
                return parts;
            }
            var j = i;
            while (j < cps.Length && !IsSpace(cps[j])) j++;
            parts.Add(FromCodePoints(cps.Skip(i).Take(j - i)));
            i = j;
        }
        return parts;
    }

    public static List<string> Split(string s, string sep, int maxsplit = -1)
    {
        if (sep.Length == 0) throw new ValueError("empty separator");
        var parts = new List<string>();
        var start = 0;
        while (maxsplit < 0 || parts.Count < maxsplit)
        {
            var idx = s.IndexOf(sep, start, StringComparison.Ordinal);
            if (idx < 0) break;
            parts.Add(s.Substring(start, idx - start));
            start = idx + sep.Length;
        }
        parts.Add(s.Substring(start));
        return parts;
    }

    public static List<string> RSplit(string s, string sep, int maxsplit = -1)
    {
        if (sep.Length == 0) throw new ValueError("empty separator");
        var parts = new List<string>();
        var end = s.Length;
        while (maxsplit < 0 || parts.Count < maxsplit)
        {
            var idx = end == 0 ? -1 : s.LastIndexOf(sep, end - 1, StringComparison.Ordinal);
            if (idx < 0 || idx + sep.Length > end) break;
            parts.Insert(0, s.Substring(idx + sep.Length, end - idx - sep.Length));
            end = idx;
        }
        parts.Insert(0, s.Substring(0, end));
        return parts;
    }

    public static (string head, string sep, string tail) Partition(string s, string sep)
    {
        var idx = s.IndexOf(sep, StringComparison.Ordinal);
        return idx < 0 ? (s, "", "") : (s.Substring(0, idx), sep, s.Substring(idx + sep.Length));
    }

    public static (string head, string sep, string tail) RPartition(string s, string sep)
    {
        var idx = s.LastIndexOf(sep, StringComparison.Ordinal);
        return idx < 0 ? ("", "", s) : (s.Substring(0, idx), sep, s.Substring(idx + sep.Length));
    }

    public static List<string> SplitLines(string s, bool keepends = false)
    {
        var lines = new List<string>();
        var cps = CodePoints(s);
        var start = 0;
        var i = 0;
        while (i < cps.Length)
        {
            var cp = cps[i];
            if (IsLineBreak(cp))
            {
                var eol = i + 1;
                if (cp == '\r' && i + 1 < cps.Length && cps[i + 1] == '\n') eol = i + 2;
                lines.Add(FromCodePoints(cps.Skip(start).Take((keepends ? eol : i) - start)));
                start = eol;
                i = eol;
            }
            else i++;
        }
        if (start < cps.Length) lines.Add(FromCodePoints(cps.Skip(start)));
        return lines;
    }

    public static string Join(string sep, IEnumerable<string> parts) => string.Join(sep, parts);

    public static string Translate(string s, IReadOnlyDictionary<int, string?> table)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var cp in CodePoints(s))
        {
            if (table.TryGetValue(cp, out var to))
            {
                if (to != null) sb.Append(to);
            }
            else AppendCp(sb, cp);
        }
        return sb.ToString();
    }

    public static Dictionary<int, string?> MakeTrans(string from, string to)
    {
        var a = CodePoints(from);
        var b = CodePoints(to);
        if (a.Length != b.Length) throw new ValueError("the first two maketrans arguments must have equal length");
        var table = new Dictionary<int, string?>();
        for (var i = 0; i < a.Length; i++) table[a[i]] = Chr(b[i]);
        return table;
    }

    public static string Nfkc(string s) => s.IsNormalized(NormalizationForm.FormKC) ? s : s.Normalize(NormalizationForm.FormKC);
    public static string Nfkd(string s) => s.IsNormalized(NormalizationForm.FormKD) ? s : s.Normalize(NormalizationForm.FormKD);
    public static string Nfc(string s) => s.IsNormalized(NormalizationForm.FormC) ? s : s.Normalize(NormalizationForm.FormC);
    public static string Nfd(string s) => s.IsNormalized(NormalizationForm.FormD) ? s : s.Normalize(NormalizationForm.FormD);

    public static string DropCombining(string s) => FromCodePoints(CodePoints(s).Where(cp => !IsCombining(cp)));

    public static int Compare(string a, string b)
    {
        var x = CodePoints(a);
        var y = CodePoints(b);
        for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
            if (x[i] != y[i]) return x[i].CompareTo(y[i]);
        return x.Length.CompareTo(y.Length);
    }

    public static readonly IComparer<string> Ordinal = Comparer<string>.Create(Compare);

    public static List<T> Sorted<T, TKey>(IEnumerable<T> items, Func<T, TKey> key, bool reverse = false, IComparer<TKey>? cmp = null)
    {
        var list = items.ToList();
        var c = cmp ?? DefaultComparer<TKey>();
        var idx = Enumerable.Range(0, list.Count).ToArray();
        var keys = list.Select(key).ToArray();
        Array.Sort(idx, (i, j) =>
        {
            var r = c.Compare(keys[i], keys[j]);
            if (reverse) r = -r;
            return r != 0 ? r : i.CompareTo(j);
        });
        return idx.Select(i => list[i]).ToList();
    }

    public static List<string> Sorted(IEnumerable<string> items, bool reverse = false) => Sorted(items, x => x, reverse);

    static IComparer<TKey> DefaultComparer<TKey>()
    {
        if (typeof(TKey) == typeof(string)) return (IComparer<TKey>)(object)Ordinal;
        if (typeof(TKey) == typeof(bool)) return (IComparer<TKey>)(object)Comparer<bool>.Create((a, b) => (a ? 1 : 0).CompareTo(b ? 1 : 0));
        return Comparer<TKey>.Default;
    }

    public static bool Truthy(object? o) => o switch
    {
        null => false,
        bool b => b,
        string s => s.Length > 0,
        int i => i != 0,
        long l => l != 0,
        double d => d != 0.0,
        ICollection c => c.Count > 0,
        _ => true,
    };

    public static string TypeName(object? o) => o switch
    {
        null => "NoneType",
        bool => "bool",
        int or long or BigInteger => "int",
        double or float => "float",
        string => "str",
        byte[] => "bytes",
        IDictionary => "dict",
        System.Text.Json.Nodes.JsonObject => "dict",
        System.Text.Json.Nodes.JsonArray => "list",
        IList => "list",
        _ => o.GetType().Name,
    };

    public static long Int(object? o)
    {
        switch (o)
        {
            case null: throw new TypeError("int() argument must be a string, a bytes-like object or a real number, not 'NoneType'");
            case bool b: return b ? 1 : 0;
            case int i: return i;
            case long l: return l;
            case double d:
                if (double.IsNaN(d)) throw new ValueError("cannot convert float NaN to integer");
                if (double.IsInfinity(d)) throw new OverflowError("cannot convert float infinity to integer");
                return (long)Math.Truncate(d);
            case string s: return ParseInt(s);
            case System.Text.Json.Nodes.JsonNode n: return Int(PyJson.ToPlain(n));
            default: throw new TypeError("int() argument must be a string, a bytes-like object or a real number, not '" + TypeName(o) + "'");
        }
    }

    public static long? TryInt(object? o)
    {
        try { return Int(o); }
        catch (PyError) { return null; }
    }

    static string CleanNumber(string s, out bool ok)
    {
        var t = Strip(s);
        var sb = new StringBuilder();
        ok = true;
        var cps = CodePoints(t);
        for (var i = 0; i < cps.Length; i++)
        {
            var cp = cps[i];
            if (cp == '_')
            {
                if (i == 0 || i == cps.Length - 1 || !IsDecimal(cps[i - 1]) || !IsDecimal(cps[i + 1])) { ok = false; return ""; }
                continue;
            }
            if (cp > 127 && IsDecimal(cp))
            {
                sb.Append((char)('0' + (int)CharUnicodeInfo.GetDecimalDigitValue(Chr(cp), 0)));
                continue;
            }
            AppendCp(sb, cp);
        }
        return sb.ToString();
    }

    public static long ParseInt(string s)
    {
        var t = CleanNumber(s, out var ok);
        if (ok && t.Length > 0)
        {
            var body = t[0] == '+' || t[0] == '-' ? t.Substring(1) : t;
            if (body.Length > 0 && body.All(c => c >= '0' && c <= '9'))
            {
                var big = BigInteger.Parse(t, NumberStyles.AllowLeadingSign, Inv);
                if (big > long.MaxValue || big < long.MinValue) throw new OverflowError("Python int too large to convert to C long");
                return (long)big;
            }
        }
        throw new ValueError("invalid literal for int() with base 10: " + Repr(s));
    }

    public static double Float(object? o)
    {
        switch (o)
        {
            case null: throw new TypeError("float() argument must be a string or a real number, not 'NoneType'");
            case bool b: return b ? 1.0 : 0.0;
            case int i: return i;
            case long l: return l;
            case double d: return d;
            case string s: return ParseFloat(s);
            case System.Text.Json.Nodes.JsonNode n: return Float(PyJson.ToPlain(n));
            default: throw new TypeError("float() argument must be a string or a real number, not '" + TypeName(o) + "'");
        }
    }

    public static double ParseFloat(string s)
    {
        var t = CleanNumber(s, out var ok);
        if (ok && t.Length > 0)
        {
            var low = t.ToLowerInvariant();
            var sign = 1.0;
            var body = low;
            if (body.StartsWith('+') || body.StartsWith('-'))
            {
                sign = body[0] == '-' ? -1.0 : 1.0;
                body = body.Substring(1);
            }
            if (body is "inf" or "infinity") return sign * double.PositiveInfinity;
            if (body == "nan") return double.NaN;
            if (body.Length > 0 && body.All(c => c is >= '0' and <= '9' or '.' or 'e' or '+' or '-') && System.Text.RegularExpressions.Regex.IsMatch(body, @"^(\d+\.?\d*|\.\d+)(e[+-]?\d+)?$"))
                return sign * double.Parse(body, NumberStyles.Float, Inv);
        }
        throw new ValueError("could not convert string to float: " + Repr(s));
    }

    public static long Round(double x)
    {
        if (double.IsNaN(x)) throw new ValueError("cannot convert float NaN to integer");
        if (double.IsInfinity(x)) throw new OverflowError("cannot convert float infinity to integer");
        return (long)Math.Round(x, MidpointRounding.ToEven);
    }

    public static double Round(double x, int ndigits)
    {
        if (double.IsNaN(x) || double.IsInfinity(x) || x == 0.0) return x;
        var bits = BitConverter.DoubleToInt64Bits(x);
        var neg = bits < 0;
        var exp = (int)((bits >> 52) & 0x7FF);
        var frac = bits & 0xFFFFFFFFFFFFFL;
        BigInteger mant = exp == 0 ? frac : frac | (1L << 52);
        var e2 = (exp == 0 ? 1 : exp) - 1075;
        BigInteger num = mant, den = BigInteger.One;
        if (e2 >= 0) num <<= e2;
        else den <<= -e2;
        if (ndigits >= 0) num *= BigInteger.Pow(10, ndigits);
        else den *= BigInteger.Pow(10, -ndigits);
        var q = BigInteger.DivRem(num, den, out var r);
        var twice = r * 2;
        if (twice > den || (twice == den && !q.IsEven)) q += 1;
        string text;
        if (ndigits >= 0)
        {
            var digits = q.ToString(Inv).PadLeft(ndigits + 1, '0');
            text = ndigits == 0 ? digits : digits.Substring(0, digits.Length - ndigits) + "." + digits.Substring(digits.Length - ndigits);
        }
        else text = (q * BigInteger.Pow(10, -ndigits)).ToString(Inv);
        var v = double.Parse(text, NumberStyles.Float, Inv);
        return neg ? -v : v;
    }

    public static string FloatRepr(double d)
    {
        if (double.IsNaN(d)) return "nan";
        if (double.IsPositiveInfinity(d)) return "inf";
        if (double.IsNegativeInfinity(d)) return "-inf";
        if (d == 0.0) return BitConverter.DoubleToInt64Bits(d) < 0 ? "-0.0" : "0.0";
        var r = d.ToString("R", Inv);
        var neg = r.StartsWith('-');
        if (neg) r = r.Substring(1);
        var e = 0;
        var ei = r.IndexOfAny(['E', 'e']);
        if (ei >= 0)
        {
            e = int.Parse(r.Substring(ei + 1), NumberStyles.AllowLeadingSign, Inv);
            r = r.Substring(0, ei);
        }
        var dot = r.IndexOf('.');
        var intPart = dot < 0 ? r : r.Substring(0, dot);
        var fracPart = dot < 0 ? "" : r.Substring(dot + 1);
        var digits = (intPart + fracPart).TrimStart('0');
        var lead = (intPart + fracPart).Length - digits.Length;
        var decpt = intPart.Length - lead + e;
        digits = digits.TrimEnd('0');
        if (digits.Length == 0) digits = "0";
        string body;
        if (decpt > -4 && decpt <= 16)
        {
            if (decpt <= 0) body = "0." + new string('0', -decpt) + digits;
            else if (decpt >= digits.Length) body = digits + new string('0', decpt - digits.Length) + ".0";
            else body = digits.Substring(0, decpt) + "." + digits.Substring(decpt);
        }
        else
        {
            var x = decpt - 1;
            var m = digits.Length == 1 ? digits : digits.Substring(0, 1) + "." + digits.Substring(1);
            body = m + "e" + (x < 0 ? "-" : "+") + Math.Abs(x).ToString("00", Inv);
        }
        return neg ? "-" + body : body;
    }

    public static string Str(object? o) => o switch
    {
        null => "None",
        string s => s,
        bool b => b ? "True" : "False",
        double d => FloatRepr(d),
        float f => FloatRepr(f),
        int i => i.ToString(Inv),
        long l => l.ToString(Inv),
        BigInteger b => b.ToString(Inv),
        PyError e => e.PyStr,
        System.Text.Json.Nodes.JsonNode n => Str(PyJson.ToPlain(n)),
        _ => Repr(o),
    };

    public static string Repr(object? o)
    {
        switch (o)
        {
            case null: return "None";
            case string s: return ReprString(s);
            case bool b: return b ? "True" : "False";
            case double d: return FloatRepr(d);
            case float f: return FloatRepr(f);
            case int or long or BigInteger: return Str(o);
            case byte[] bytes: return ReprBytes(bytes);
            case PyError e: return e.PyRepr;
            case System.Text.Json.Nodes.JsonNode n: return Repr(PyJson.ToPlain(n));
            case IDictionary dict:
                {
                    var parts = new List<string>();
                    foreach (DictionaryEntry kv in dict) parts.Add(Repr(kv.Key) + ": " + Repr(kv.Value));
                    return "{" + string.Join(", ", parts) + "}";
                }
            case IEnumerable<KeyValuePair<string, object?>> pairs:
                return "{" + string.Join(", ", pairs.Select(kv => Repr(kv.Key) + ": " + Repr(kv.Value))) + "}";
            case System.Runtime.CompilerServices.ITuple tuple:
                {
                    var items = Enumerable.Range(0, tuple.Length).Select(i => Repr(tuple[i])).ToList();
                    return "(" + string.Join(", ", items) + (items.Count == 1 ? ",)" : ")");
                }
            case IEnumerable list:
                {
                    var items = new List<string>();
                    foreach (var item in list) items.Add(Repr(item));
                    return "[" + string.Join(", ", items) + "]";
                }
            default: return o.ToString() ?? "";
        }
    }

    static string ReprString(string s)
    {
        var quote = s.Contains('\'') && !s.Contains('"') ? '"' : '\'';
        var sb = new StringBuilder();
        sb.Append(quote);
        foreach (var cp in CodePoints(s))
        {
            if (cp == quote || cp == '\\') sb.Append('\\').Append((char)cp);
            else if (cp == '\t') sb.Append("\\t");
            else if (cp == '\n') sb.Append("\\n");
            else if (cp == '\r') sb.Append("\\r");
            else if (cp < 0x20 || cp == 0x7f) sb.Append("\\x").Append(cp.ToString("x2", Inv));
            else if (cp < 0x7f) sb.Append((char)cp);
            else if (IsPrintable(cp) && !(cp >= 0xD800 && cp <= 0xDFFF)) AppendCp(sb, cp);
            else if (cp <= 0xff) sb.Append("\\x").Append(cp.ToString("x2", Inv));
            else if (cp <= 0xffff) sb.Append("\\u").Append(cp.ToString("x4", Inv));
            else sb.Append("\\U").Append(cp.ToString("x8", Inv));
        }
        sb.Append(quote);
        return sb.ToString();
    }

    static string ReprBytes(byte[] bytes)
    {
        var quote = bytes.Contains((byte)'\'') && !bytes.Contains((byte)'"') ? '"' : '\'';
        var sb = new StringBuilder("b");
        sb.Append(quote);
        foreach (var b in bytes)
        {
            if (b == quote || b == '\\') sb.Append('\\').Append((char)b);
            else if (b == '\t') sb.Append("\\t");
            else if (b == '\n') sb.Append("\\n");
            else if (b == '\r') sb.Append("\\r");
            else if (b < 0x20 || b >= 0x7f) sb.Append("\\x").Append(b.ToString("x2", Inv));
            else sb.Append((char)b);
        }
        sb.Append(quote);
        return sb.ToString();
    }

    public static string ReEscape(string pattern)
    {
        var sb = new StringBuilder();
        foreach (var c in pattern)
        {
            if ("()[]{}?*+-|^$\\.&~# \t\n\r\v\f".Contains(c)) sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    public static string Hex(byte[] data) => Convert.ToHexStringLower(data);

    public static string Sha256Hex(byte[] data) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data));

    public static string UrlSafeB64(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

    public static string DecodeUtf8Replace(byte[] data) => new UTF8Encoding(false, false).GetString(data);
}
