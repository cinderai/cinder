using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed record JsonStyle(string ItemSep = ", ", string KeySep = ": ", bool EnsureAscii = true, bool SortKeys = false, bool AllowNan = true, int? Indent = null)
{
    public static readonly JsonStyle Default = new();
    public static readonly JsonStyle Compact = new(",", ":");
    public static readonly JsonStyle Canonical = new(",", ":", false, true);
    public static readonly JsonStyle Utf8 = new(EnsureAscii: false);
}

public static partial class Py
{
    public static string JsonDumps(object? value, JsonStyle? style = null) => PyJson.Dumps(value, style ?? JsonStyle.Default);

    public static JsonNode? JsonLoads(string text) => PyJson.Loads(text);
}

public static class PyJson
{
    public static string Dumps(object? value, JsonStyle style)
    {
        var sb = new StringBuilder();
        Write(sb, value, style, 0);
        return sb.ToString();
    }

    static string Newline(JsonStyle style, int depth) => "\n" + new string(' ', style.Indent!.Value * depth);

    static void Write(StringBuilder sb, object? value, JsonStyle style, int depth)
    {
        switch (value)
        {
            case null:
                sb.Append("null");
                return;
            case JsonNode node:
                WriteNode(sb, node, style, depth);
                return;
            case string s:
                WriteString(sb, s, style.EnsureAscii);
                return;
            case bool b:
                sb.Append(b ? "true" : "false");
                return;
            case int or long or System.Numerics.BigInteger:
                sb.Append(Py.Str(value));
                return;
            case double d:
                sb.Append(FloatText(d, style));
                return;
            case float f:
                sb.Append(FloatText(f, style));
                return;
            case IDictionary dict:
                {
                    var pairs = new List<KeyValuePair<string, object?>>();
                    foreach (DictionaryEntry kv in dict) pairs.Add(new(KeyText(kv.Key), kv.Value));
                    WriteObject(sb, pairs, style, depth);
                    return;
                }
            case IEnumerable<KeyValuePair<string, object?>> map:
                WriteObject(sb, map.ToList(), style, depth);
                return;
            case System.Runtime.CompilerServices.ITuple tuple:
                WriteArray(sb, Enumerable.Range(0, tuple.Length).Select(i => tuple[i]).ToList(), style, depth);
                return;
            case IEnumerable list:
                {
                    var items = new List<object?>();
                    foreach (var item in list) items.Add(item);
                    WriteArray(sb, items, style, depth);
                    return;
                }
            default:
                throw new TypeError("Object of type " + value.GetType().Name + " is not JSON serializable");
        }
    }

    static string KeyText(object? key) => key switch
    {
        string s => s,
        bool b => b ? "true" : "false",
        null => "null",
        double d => FloatText(d, JsonStyle.Default),
        _ => Py.Str(key),
    };

    static void WriteNode(StringBuilder sb, JsonNode node, JsonStyle style, int depth)
    {
        switch (node)
        {
            case JsonObject obj:
                WriteObject(sb, obj.Select(kv => new KeyValuePair<string, object?>(kv.Key, kv.Value)).ToList(), style, depth);
                return;
            case JsonArray arr:
                WriteArray(sb, arr.Select(x => (object?)x).ToList(), style, depth);
                return;
            default:
                Write(sb, ToPlain(node), style, depth);
                return;
        }
    }

    static void WriteObject(StringBuilder sb, List<KeyValuePair<string, object?>> pairs, JsonStyle style, int depth)
    {
        if (pairs.Count == 0)
        {
            sb.Append("{}");
            return;
        }
        if (style.SortKeys) pairs = Py.Sorted(pairs, p => p.Key);
        sb.Append('{');
        var first = true;
        foreach (var (k, v) in pairs)
        {
            if (!first) sb.Append(style.Indent != null ? style.ItemSep.TrimEnd() : style.ItemSep);
            first = false;
            if (style.Indent != null) sb.Append(Newline(style, depth + 1));
            WriteString(sb, k, style.EnsureAscii);
            sb.Append(style.KeySep);
            Write(sb, v, style, depth + 1);
        }
        if (style.Indent != null) sb.Append(Newline(style, depth));
        sb.Append('}');
    }

    static void WriteArray(StringBuilder sb, List<object?> items, JsonStyle style, int depth)
    {
        if (items.Count == 0)
        {
            sb.Append("[]");
            return;
        }
        sb.Append('[');
        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0) sb.Append(style.Indent != null ? style.ItemSep.TrimEnd() : style.ItemSep);
            if (style.Indent != null) sb.Append(Newline(style, depth + 1));
            Write(sb, items[i], style, depth + 1);
        }
        if (style.Indent != null) sb.Append(Newline(style, depth));
        sb.Append(']');
    }

    static string FloatText(double d, JsonStyle style)
    {
        if (double.IsFinite(d)) return Py.FloatRepr(d);
        var text = double.IsNaN(d) ? "NaN" : d > 0 ? "Infinity" : "-Infinity";
        if (!style.AllowNan) throw new ValueError("Out of range float values are not JSON compliant: " + Py.FloatRepr(d));
        return text;
    }

    public static void WriteString(StringBuilder sb, string s, bool ensureAscii)
    {
        sb.Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    if (c < 0x20 || (ensureAscii && c > 0x7e)) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }

    public static object? ToPlain(JsonNode? node)
    {
        switch (node)
        {
            case null: return null;
            case JsonObject obj:
                {
                    var d = new Row();
                    foreach (var kv in obj) d[kv.Key] = ToPlain(kv.Value);
                    return d;
                }
            case JsonArray arr: return arr.Select(ToPlain).ToList();
            case JsonValue v:
                if (v.TryGetValue<string>(out var s)) return s;
                if (v.TryGetValue<bool>(out var b)) return b;
                if (v.TryGetValue<long>(out var l) && !IsFloatNode(v)) return l;
                if (v.TryGetValue<int>(out var i) && !IsFloatNode(v)) return (long)i;
                if (v.TryGetValue<double>(out var d2)) return d2;
                if (v.TryGetValue<float>(out var f)) return (double)f;
                if (v.TryGetValue<System.Text.Json.JsonElement>(out var el))
                {
                    var raw = el.GetRawText();
                    if (el.ValueKind == System.Text.Json.JsonValueKind.Number)
                        return raw.IndexOfAny(['.', 'e', 'E']) >= 0 ? double.Parse(raw, CultureInfo.InvariantCulture) : long.Parse(raw, CultureInfo.InvariantCulture);
                    if (el.ValueKind == System.Text.Json.JsonValueKind.String) return el.GetString();
                    if (el.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False) return el.GetBoolean();
                    return null;
                }
                return v.ToString();
            default: return null;
        }
    }

    static bool IsFloatNode(JsonValue v)
    {
        if (v.TryGetValue<System.Text.Json.JsonElement>(out var el) && el.ValueKind == System.Text.Json.JsonValueKind.Number)
            return el.GetRawText().IndexOfAny(['.', 'e', 'E']) >= 0;
        return v.TryGetValue<double>(out _) && !v.TryGetValue<long>(out _);
    }

    public static JsonNode? FromPlain(object? value) => value switch
    {
        null => null,
        JsonNode n => n.DeepClone(),
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        int i => JsonValue.Create((long)i),
        long l => JsonValue.Create(l),
        double d => JsonValue.Create(d),
        float f => JsonValue.Create((double)f),
        IDictionary dict => FromDict(dict),
        IEnumerable<KeyValuePair<string, object?>> map => FromPairs(map),
        IEnumerable list => new JsonArray(list.Cast<object?>().Select(FromPlain).ToArray()),
        _ => throw new TypeError("Object of type " + value.GetType().Name + " is not JSON serializable"),
    };

    static JsonObject FromDict(IDictionary dict)
    {
        var o = new JsonObject();
        foreach (DictionaryEntry kv in dict) o[KeyText(kv.Key)] = FromPlain(kv.Value);
        return o;
    }

    static JsonObject FromPairs(IEnumerable<KeyValuePair<string, object?>> map)
    {
        var o = new JsonObject();
        foreach (var kv in map) o[kv.Key] = FromPlain(kv.Value);
        return o;
    }

    public static JsonNode? Loads(string text)
    {
        var p = new Parser(text);
        var start = p.SkipWs(0);
        var (value, end) = p.Value(start);
        end = p.SkipWs(end);
        if (end != p.Cps.Length) throw p.Error("Extra data", end);
        return value;
    }

    public static (JsonNode? value, int end) RawDecode(string text, int idx = 0)
    {
        var p = new Parser(text);
        return p.Value(idx);
    }

    sealed class Parser(string text)
    {
        public readonly int[] Cps = Py.CodePoints(text);

        public JsonDecodeError Error(string msg, int pos)
        {
            var line = 1;
            var lastNl = -1;
            for (var i = 0; i < pos && i < Cps.Length; i++)
                if (Cps[i] == '\n') { line++; lastNl = i; }
            var col = pos - lastNl;
            return new JsonDecodeError(string.Format(CultureInfo.InvariantCulture, "{0}: line {1} column {2} (char {3})", msg, line, col, pos), pos);
        }

        public int SkipWs(int i)
        {
            while (i < Cps.Length && Cps[i] is ' ' or '\t' or '\n' or '\r') i++;
            return i;
        }

        bool At(int i, string word)
        {
            if (i + word.Length > Cps.Length) return false;
            for (var k = 0; k < word.Length; k++)
                if (Cps[i + k] != word[k]) return false;
            return true;
        }

        public (JsonNode? value, int end) Value(int i)
        {
            if (i >= Cps.Length) throw Error("Expecting value", i);
            var c = Cps[i];
            if (c == '"')
            {
                var (s, end) = Str(i + 1);
                return (JsonValue.Create(s), end);
            }
            if (c == '{') return Object(i + 1);
            if (c == '[') return Array(i + 1);
            if (c == 'n' && At(i, "null")) return (null, i + 4);
            if (c == 't' && At(i, "true")) return (JsonValue.Create(true), i + 4);
            if (c == 'f' && At(i, "false")) return (JsonValue.Create(false), i + 5);
            if (c == 'N' && At(i, "NaN")) return (JsonValue.Create(double.NaN), i + 3);
            if (c == 'I' && At(i, "Infinity")) return (JsonValue.Create(double.PositiveInfinity), i + 8);
            if (c == '-' && At(i, "-Infinity")) return (JsonValue.Create(double.NegativeInfinity), i + 9);
            return Number(i);
        }

        (JsonNode? value, int end) Number(int i)
        {
            var j = i;
            if (j < Cps.Length && Cps[j] == '-') j++;
            if (j >= Cps.Length || Cps[j] < '0' || Cps[j] > '9') throw Error("Expecting value", i);
            if (Cps[j] == '0') j++;
            else while (j < Cps.Length && Cps[j] >= '0' && Cps[j] <= '9') j++;
            var isFloat = false;
            if (j + 1 < Cps.Length && Cps[j] == '.' && Cps[j + 1] >= '0' && Cps[j + 1] <= '9')
            {
                isFloat = true;
                j++;
                while (j < Cps.Length && Cps[j] >= '0' && Cps[j] <= '9') j++;
            }
            if (j < Cps.Length && Cps[j] is 'e' or 'E')
            {
                var k = j + 1;
                if (k < Cps.Length && Cps[k] is '+' or '-') k++;
                if (k < Cps.Length && Cps[k] >= '0' && Cps[k] <= '9')
                {
                    while (k < Cps.Length && Cps[k] >= '0' && Cps[k] <= '9') k++;
                    isFloat = true;
                    j = k;
                }
            }
            var raw = new string(Cps[i..j].Select(x => (char)x).ToArray());
            if (isFloat) return (JsonValue.Create(double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture)), j);
            if (long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l)) return (JsonValue.Create(l), j);
            return (JsonValue.Create(double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture)), j);
        }

        public (string value, int end) Str(int i)
        {
            var begin = i - 1;
            var sb = new StringBuilder();
            while (true)
            {
                if (i >= Cps.Length) throw Error("Unterminated string starting at", begin);
                var c = Cps[i];
                if (c == '"') return (sb.ToString(), i + 1);
                if (c < 0x20) throw Error("Invalid control character at", i);
                if (c != '\\')
                {
                    if (c >= 0x10000) sb.Append(char.ConvertFromUtf32(c));
                    else sb.Append((char)c);
                    i++;
                    continue;
                }
                if (i + 1 >= Cps.Length) throw Error("Unterminated string starting at", begin);
                var esc = Cps[i + 1];
                if (esc != 'u')
                {
                    var mapped = esc switch
                    {
                        '"' => "\"",
                        '\\' => "\\",
                        '/' => "/",
                        'b' => "\b",
                        'f' => "\f",
                        'n' => "\n",
                        'r' => "\r",
                        't' => "\t",
                        _ => null,
                    };
                    if (mapped == null) throw Error("Invalid \\escape", i);
                    sb.Append(mapped);
                    i += 2;
                    continue;
                }
                var u = Hex4(i + 2) ?? throw Error("Invalid \\uXXXX escape", i + 1);
                i += 6;
                if (u >= 0xD800 && u <= 0xDBFF && i + 1 < Cps.Length && Cps[i] == '\\' && Cps[i + 1] == 'u')
                {
                    var low = Hex4(i + 2);
                    if (low is >= 0xDC00 and <= 0xDFFF)
                    {
                        sb.Append((char)u).Append((char)low.Value);
                        i += 6;
                        continue;
                    }
                }
                sb.Append((char)u);
            }
        }

        int? Hex4(int i)
        {
            if (i + 4 > Cps.Length) return null;
            var v = 0;
            for (var k = 0; k < 4; k++)
            {
                var c = Cps[i + k];
                int d = c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
                if (d < 0) return null;
                v = v * 16 + d;
            }
            return v;
        }

        (JsonNode? value, int end) Object(int i)
        {
            var obj = new JsonObject();
            i = SkipWs(i);
            if (i < Cps.Length && Cps[i] == '}') return (obj, i + 1);
            while (true)
            {
                if (i >= Cps.Length || Cps[i] != '"') throw Error("Expecting property name enclosed in double quotes", i);
                var (key, end) = Str(i + 1);
                i = SkipWs(end);
                if (i >= Cps.Length || Cps[i] != ':') throw Error("Expecting ':' delimiter", i);
                i = SkipWs(i + 1);
                var (value, after) = Value(i);
                if (obj.ContainsKey(key)) obj[key] = value;
                else obj.Add(key, value);
                i = SkipWs(after);
                if (i < Cps.Length && Cps[i] == '}') return (obj, i + 1);
                if (i >= Cps.Length || Cps[i] != ',') throw Error("Expecting ',' delimiter", i);
                var comma = i;
                i = SkipWs(i + 1);
                if (i < Cps.Length && Cps[i] == '}') throw Error("Illegal trailing comma before end of object", comma);
            }
        }

        (JsonNode? value, int end) Array(int i)
        {
            var arr = new JsonArray();
            i = SkipWs(i);
            if (i < Cps.Length && Cps[i] == ']') return (arr, i + 1);
            while (true)
            {
                var (value, after) = Value(i);
                arr.Add(value);
                i = SkipWs(after);
                if (i < Cps.Length && Cps[i] == ']') return (arr, i + 1);
                if (i >= Cps.Length || Cps[i] != ',') throw Error("Expecting ',' delimiter", i);
                var comma = i;
                i = SkipWs(i + 1);
                if (i < Cps.Length && Cps[i] == ']') throw Error("Illegal trailing comma before end of array", comma);
            }
        }
    }
}
