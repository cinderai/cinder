using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Cinder.Core;

public static partial class Py
{
    public static string F(string fmt, params object?[] args) => PyFormat.Format(fmt, args);
}

public static class PyFormat
{
    public static string Format(string fmt, params object?[] args)
    {
        var sb = new StringBuilder();
        var argi = 0;
        IDictionary? mapping = args.Length == 1 && args[0] is IDictionary d ? d : null;
        var i = 0;
        while (i < fmt.Length)
        {
            var c = fmt[i];
            if (c != '%')
            {
                sb.Append(c);
                i++;
                continue;
            }
            i++;
            if (i >= fmt.Length) throw new ValueError("incomplete format");
            string? key = null;
            if (fmt[i] == '(')
            {
                var end = fmt.IndexOf(')', i);
                key = fmt.Substring(i + 1, end - i - 1);
                i = end + 1;
            }
            var flags = "";
            while (i < fmt.Length && "-+ #0".Contains(fmt[i])) flags += fmt[i++];
            int? width = null;
            if (i < fmt.Length && fmt[i] == '*') { width = (int)Py.Int(args[argi++]); i++; }
            else
            {
                var start = i;
                while (i < fmt.Length && char.IsAsciiDigit(fmt[i])) i++;
                if (i > start) width = int.Parse(fmt.AsSpan(start, i - start), CultureInfo.InvariantCulture);
            }
            int? prec = null;
            if (i < fmt.Length && fmt[i] == '.')
            {
                i++;
                if (i < fmt.Length && fmt[i] == '*') { prec = (int)Py.Int(args[argi++]); i++; }
                else
                {
                    var start = i;
                    while (i < fmt.Length && char.IsAsciiDigit(fmt[i])) i++;
                    prec = i > start ? int.Parse(fmt.AsSpan(start, i - start), CultureInfo.InvariantCulture) : 0;
                }
            }
            while (i < fmt.Length && "hlL".Contains(fmt[i])) i++;
            if (i >= fmt.Length) throw new ValueError("incomplete format");
            var conv = fmt[i++];
            if (conv == '%')
            {
                sb.Append('%');
                continue;
            }
            object? arg;
            if (key != null)
            {
                if (mapping == null) throw new TypeError("format requires a mapping");
                arg = mapping[key];
            }
            else
            {
                if (argi >= args.Length) throw new TypeError("not enough arguments for format string");
                arg = args[argi++];
            }
            sb.Append(Pad(Convert(conv, arg, flags, prec), width, flags, conv));
        }
        if (mapping == null && argi < args.Length) throw new TypeError("not all arguments converted during string formatting");
        return sb.ToString();
    }

    static string Pad(string s, int? width, string flags, char conv)
    {
        var len = Py.Len(s);
        if (width == null || len >= width) return s;
        var fill = width.Value - len;
        if (flags.Contains('-')) return s + new string(' ', fill);
        if (flags.Contains('0') && "diouxXeEfFgG".Contains(conv))
        {
            var sign = s.Length > 0 && (s[0] == '-' || s[0] == '+' || s[0] == ' ') ? s.Substring(0, 1) : "";
            return sign + new string('0', fill) + s.Substring(sign.Length);
        }
        return new string(' ', fill) + s;
    }

    static string Sign(bool neg, string flags) => neg ? "-" : flags.Contains('+') ? "+" : flags.Contains(' ') ? " " : "";

    static string Convert(char conv, object? arg, string flags, int? prec)
    {
        switch (conv)
        {
            case 's':
                {
                    var s = Py.Str(arg);
                    return prec != null ? Py.Slice(s, 0, prec.Value) : s;
                }
            case 'r':
            case 'a':
                {
                    var s = Py.Repr(arg);
                    return prec != null ? Py.Slice(s, 0, prec.Value) : s;
                }
            case 'd':
            case 'i':
            case 'u':
                {
                    var n = ToInteger(arg, conv);
                    return Sign(n < 0, flags) + BigInteger.Abs(n).ToString(CultureInfo.InvariantCulture);
                }
            case 'x':
            case 'X':
                {
                    var n = ToInteger(arg, conv);
                    var h = BigInteger.Abs(n).ToString(conv == 'x' ? "x" : "X", CultureInfo.InvariantCulture).TrimStart('0');
                    if (h.Length == 0) h = "0";
                    return Sign(n < 0, flags) + (flags.Contains('#') ? (conv == 'x' ? "0x" : "0X") : "") + h;
                }
            case 'f':
            case 'F':
                {
                    var v = ToDouble(arg, conv);
                    if (double.IsNaN(v)) return Sign(false, flags) + (conv == 'f' ? "nan" : "NAN");
                    if (double.IsInfinity(v)) return Sign(v < 0, flags) + (conv == 'f' ? "inf" : "INF");
                    var neg = v < 0 || (v == 0 && BitConverter.DoubleToInt64Bits(v) < 0);
                    return Sign(neg, flags) + Math.Abs(v).ToString("F" + (prec ?? 6), CultureInfo.InvariantCulture);
                }
            case 'e':
            case 'E':
                {
                    var v = ToDouble(arg, conv);
                    var s = Math.Abs(v).ToString((conv == 'e' ? "e" : "E") + (prec ?? 6), CultureInfo.InvariantCulture);
                    var at = s.IndexOfAny(['e', 'E']);
                    var exp = int.Parse(s.Substring(at + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                    s = s.Substring(0, at + 1) + (exp < 0 ? "-" : "+") + Math.Abs(exp).ToString("00", CultureInfo.InvariantCulture);
                    return Sign(v < 0, flags) + s;
                }
            case 'g':
            case 'G':
                {
                    var v = ToDouble(arg, conv);
                    var p = prec ?? 6;
                    if (p == 0) p = 1;
                    if (v == 0) return Sign(BitConverter.DoubleToInt64Bits(v) < 0, flags) + "0";
                    var exp = (int)Math.Floor(Math.Log10(Math.Abs(v)));
                    var probe = Math.Abs(v).ToString("e" + (p - 1), CultureInfo.InvariantCulture);
                    exp = int.Parse(probe.Substring(probe.IndexOf('e') + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                    string body;
                    if (exp < -4 || exp >= p)
                    {
                        var m = probe.Substring(0, probe.IndexOf('e'));
                        if (!flags.Contains('#') && m.Contains('.')) m = m.TrimEnd('0').TrimEnd('.');
                        body = m + (conv == 'g' ? "e" : "E") + (exp < 0 ? "-" : "+") + Math.Abs(exp).ToString("00", CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        body = Math.Abs(v).ToString("F" + Math.Max(0, p - 1 - exp), CultureInfo.InvariantCulture);
                        if (!flags.Contains('#') && body.Contains('.')) body = body.TrimEnd('0').TrimEnd('.');
                    }
                    return Sign(v < 0, flags) + body;
                }
            case 'c':
                return arg is string cs ? cs : Py.Chr((int)Py.Int(arg));
            default:
                throw new ValueError("unsupported format character '" + conv + "'");
        }
    }

    static BigInteger ToInteger(object? arg, char conv) => arg switch
    {
        bool b => b ? 1 : 0,
        int i => i,
        long l => l,
        BigInteger b => b,
        double d => double.IsFinite(d) ? new BigInteger(Math.Truncate(d)) : throw new OverflowError("cannot convert float infinity to integer"),
        System.Text.Json.Nodes.JsonNode n => ToInteger(PyJson.ToPlain(n), conv),
        _ => throw new TypeError("%" + conv + " format: a real number is required, not " + Py.TypeName(arg)),
    };

    static double ToDouble(object? arg, char conv) => arg switch
    {
        bool b => b ? 1 : 0,
        int i => i,
        long l => l,
        double d => d,
        float f => f,
        BigInteger b => (double)b,
        System.Text.Json.Nodes.JsonNode n => ToDouble(PyJson.ToPlain(n), conv),
        _ => throw new TypeError("must be real number, not " + Py.TypeName(arg)),
    };
}
