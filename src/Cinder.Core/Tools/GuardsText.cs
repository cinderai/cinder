using System.Text;
namespace Cinder.Core;

public static partial class Profiles
{
    public static readonly PyRegex Hidden = Py.Re("[\u200B-\u200F\u2028-\u202F\u2060-\u206F\uFEFF]");
    public static readonly PyRegex Reserved = Py.Re(@"discord|everyone|\bhere\b|clyde|wumpus|system|official|admin|moderator|\bmods?\b|staff|support|owner", PyReFlags.I);
    public static readonly PyRegex Lewd = Py.Re(@"\b(penis|dick|cock|pussy|vagina|cum|cumming|porn|porno|nsfw|nude|nudes|naked|boob|boobs|tits|titties|anal|blowjob|handjob|dildo|horny|sex|sexy|erotic|hentai|onlyfans|rape)\b", PyReFlags.I);

    public static string Plain(object? text) => Py.Strip(Hidden.Sub("", Py.Nfkc(Py.Str(text))));

    public static string CheckText(object? text)
    {
        var s = Plain(text);
        if (Tools.HasSlur(s)) throw new ValueError("can't use that word");
        if (Lewd.Search(s) != null) throw new ValueError("keep your profile clean, nothing sexual");
        if (Tools.Mass.Search(s) != null) throw new ValueError("no @everyone or @here");
        if (Tools.Invite.Search(s) != null) throw new ValueError("no invite links");
        return s;
    }

    public static string Short(string text, int size = 80) => Py.Len(text) <= size ? text : Py.RStrip(Py.Head(text, size - 3)) + "...";
}

public partial class Desktop
{
    static readonly Dictionary<string, string> modNames = new(StringComparer.Ordinal) { ["ctrl"] = "ctrl", ["control"] = "ctrl", ["alt"] = "alt", ["shift"] = "shift" };
    static readonly HashSet<string> badModNames = new(StringComparer.Ordinal) { "super", "win", "windows", "meta", "hyper", "cmd", "mod4" };
    static readonly PyRegex notAlnumSpace = Py.Re(@"[^a-z0-9]+");
    static readonly PyRegex fkey = Py.Re(@"f\d{1,2}");

    public static readonly PyRegex KeyName = Py.Re(@"^[A-Za-z0-9_]{1,24}$|^[^\sA-Za-z0-9+]$");
    public static readonly PyRegex Secrets = Py.Re(
        @"[A-Za-z0-9_-]{23,28}\.[A-Za-z0-9_-]{6,7}\.[A-Za-z0-9_-]{27,}"
        + @"|\bsk-[A-Za-z0-9_-]{16,}"
        + @"|\bgh[pousr]_[A-Za-z0-9]{30,}|\bgithub_pat_[A-Za-z0-9_]{30,}"
        + @"|\bxox[abprs]-[A-Za-z0-9-]{10,}"
        + @"|\bAKIA[0-9A-Z]{16}\b"
        + @"|-----BEGIN [A-Z ]*PRIVATE KEY-----");

    public static string Squeeze(object? text) => Py.Strip(notAlnumSpace.Sub(" ", Py.Lower(Py.Str(text))));

    public static string Short(object? text, int size = 80)
    {
        var s = string.Join(" ", Py.Split(Py.Str(text)));
        return Py.Len(s) <= size ? s : Py.Head(s, size - 3) + "...";
    }

    static long Div(long a, long b)
    {
        var q = a / b;
        if ((a % b != 0) && ((a < 0) != (b < 0))) q--;
        return q;
    }

    public static List<Row> ParseTsv(string tsv)
    {
        var lines = new Dictionary<string, (int Order, List<Row> Words)>(StringComparer.Ordinal);
        foreach (var row in Py.SplitLines(tsv).Skip(1))
        {
            var cols = Py.Split(row, "\t");
            if (cols.Count < 12 || cols[0] != "5") continue;
            var word = Py.Strip(cols[11]);
            double conf;
            long left, top, width, height;
            try
            {
                conf = Py.ParseFloat(cols[10]);
                left = Py.ParseInt(cols[6]);
                top = Py.ParseInt(cols[7]);
                width = Py.ParseInt(cols[8]);
                height = Py.ParseInt(cols[9]);
            }
            catch (ValueError)
            {
                continue;
            }
            if (word.Length == 0 || conf < 30) continue;
            var key = string.Join("\u0000", cols.GetRange(1, 4));
            if (!lines.TryGetValue(key, out var bucket)) lines[key] = bucket = (lines.Count, new List<Row>());
            bucket.Words.Add(new Row { ["text"] = word, ["left"] = left, ["top"] = top, ["right"] = left + width, ["bottom"] = top + height });
        }
        var found = new List<Row>();
        foreach (var (_, (_, words)) in lines.OrderBy(kv => kv.Value.Order))
        {
            var sorted = Py.Sorted(words, w => w.Long("left"));
            words.Clear();
            words.AddRange(sorted);
            var box = Span(words);
            var line = new Row { ["text"] = string.Join(" ", words.Select(w => w.Str("text"))), ["words"] = words };
            foreach (var kv in box) line[kv.Key] = kv.Value;
            found.Add(line);
        }
        return Py.Sorted(found, l => (Div(l.Long("top"), 10), l.Long("left")));
    }

    public static Row Span(IReadOnlyList<Row> words)
    {
        var left = words.Min(w => w.Long("left"));
        var top = words.Min(w => w.Long("top"));
        var right = words.Max(w => w.Long("right"));
        var bottom = words.Max(w => w.Long("bottom"));
        return new Row { ["left"] = left, ["top"] = top, ["x"] = Div(left + right, 2), ["y"] = Div(top + bottom, 2) };
    }

    public static List<Row> FindText(IReadOnlyList<Row> lines, object? query)
    {
        var want = Squeeze(query);
        if (want.Length == 0) return [];
        var size = Py.Split(want).Count;
        var hits = new List<Row>();
        foreach (var line in lines)
        {
            var words = (List<Row>)line["words"]!;
            var tokens = words.Select(w => Squeeze(w.Str("text"))).ToList();
            var i = 0;
            while (i < words.Count)
            {
                var end = Math.Min(words.Count, i + size);
                var chunk = string.Join(" ", tokens.GetRange(i, end - i).Where(t => t.Length > 0));
                if (chunk.Contains(want, StringComparison.Ordinal))
                {
                    var part = words.GetRange(i, end - i);
                    var box = Span(part);
                    hits.Add(new Row { ["text"] = string.Join(" ", part.Select(w => w.Str("text"))), ["x"] = box["x"], ["y"] = box["y"] });
                    i += size;
                }
                else i++;
            }
        }
        return hits;
    }

    public static List<(string Text, (long X, long Y) Spot)> Nearest(IReadOnlyList<Row> lines, object? query, int count = 5)
    {
        var options = new OrderedDictionary<string, (long, long)>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            options.TryAdd(line.Str("text"), (line.Long("x"), line.Long("y")));
            foreach (var w in (List<Row>)line["words"]!)
                options.TryAdd(w.Str("text"), (Div(w.Long("left") + w.Long("right"), 2), Div(w.Long("top") + w.Long("bottom"), 2)));
        }
        var picks = Difflib.GetCloseMatches(Py.Str(query), options.Keys, count, 0.4);
        if (picks.Count == 0)
        {
            var lowered = new OrderedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var k in options.Keys) lowered[Py.Lower(k)] = k;
            picks = Difflib.GetCloseMatches(Py.Lower(Py.Str(query)), lowered.Keys, count, 0.4).Select(k => lowered[k]).ToList();
        }
        return picks.Select(p => (p, options[p])).ToList();
    }

    public static List<Row> ParseWindows(string text)
    {
        var found = new List<Row>();
        foreach (var row in Py.SplitLines(text))
        {
            var parts = Py.Split(row, 3);
            if (parts.Count < 3 || parts[1] == "-1") continue;
            found.Add(new Row { ["id"] = parts[0], ["title"] = parts.Count > 3 ? parts[3] : "" });
        }
        return found;
    }

    public static string CheckCombo(object? combo)
    {
        var parts = Py.Split(Py.Strip(Py.Str(combo)), "+").Select(p => Py.Strip(p)).ToList();
        if (parts.Count == 0 || parts.Any(p => p.Length == 0) || parts.Count > 4)
            throw new ValueError("give one key or combo like ctrl+t, Return or alt+Tab");
        var key = parts[^1];
        var names = new List<string>();
        foreach (var mod in parts.Take(parts.Count - 1))
        {
            var lowMod = Py.Lower(mod);
            if (badModNames.Contains(lowMod)) throw new ValueError("super key combos are blocked");
            if (!modNames.TryGetValue(lowMod, out var name)) throw new ValueError(Py.F("%s isn't a modifier I can use, only ctrl, alt and shift", mod));
            names.Add(name);
        }
        var low = Py.Lower(key);
        if (badModNames.Contains(low) || low.StartsWith("super", StringComparison.Ordinal) || low.StartsWith("xf86", StringComparison.Ordinal) || low is "sys_req" or "print")
            throw new ValueError("that key is blocked");
        if (KeyName.Match(key) == null) throw new ValueError(Py.F("%s isn't a key name I know", key));
        if (names.Contains("ctrl") && names.Contains("alt") && (fkey.FullMatch(low) != null || low is "delete" or "del" or "backspace" or "end"))
            throw new ValueError("that combo is blocked");
        names.Add(key);
        return string.Join("+", names);
    }
}

public partial class Shell
{
    const int tidyCap = 3000;
    const string nope = "no sudo or root stuff, I stay in my own account";

    public static readonly PyRegex Bg = Py.Re(@"^(?P<cmd>.*[^&\s])\s*&\s*$", PyReFlags.S);
    public static readonly PyRegex Ansi = Py.Re(@"\x1b\[[0-9;?]*[ -/]*[@-~]|\x1b\][^\x07]*\x07|[\x00-\x08\x0b-\x1f\x7f]");
    public static readonly IReadOnlyList<(PyRegex Re, string Why)> Blocks = new (string, string)[]
    {
        (@"\b(sudo|pkexec|doas)\b|(?<![\w./-])su(?![\w./-])|\bsetcap\b", nope),
        (@"\bchmod\b[^;&|\n]*(\+[rwxXt]*s|\b0?[2-7][0-7]{3}\b)", nope),
        (@"\b(systemctl|journalctl|loginctl|machinectl|nsenter|unshare|docker|podman|u?mount)\b", "that's system stuff, not mine to touch"),
        (@"\b(ssh|scp|sftp)(?![\w-])", "no ssh from my computer"),
        (@"\b(ncat|socat)\b|\bnc\b[^;&|\n]*\s-\w*l", "no listening on ports"),
        (@"/srv/cinder/app|/home/ned\b|~ned\b|(?<![\w.-])/root\b|/etc/(g?shadow|sudoers)|cinder\.env|discord_token|deepseek|/proc/[^\s/]+/environ", "that's off limits"),
        (@":\s*\(\)\s*\{|\(\)\s*\{[^}]*\|[^}]*&", "no fork bombs"),
        (@"\brm\b[^;&|\n]*\s(--no-preserve-root|/\*?)(?=\s|$|[;&|])", "not wiping the disk"),
        (@"\bdd\b[^;&|\n]*\bif=|\bmkfs", "no raw disk stuff"),
    }.Select(b => (Py.Re(b.Item1, PyReFlags.I), b.Item2)).ToList();

    public static string? Blocked(string cmd, IReadOnlyList<string>? extra = null)
    {
        if (Desktop.Secrets.Search(cmd) != null || (extra ?? []).Any(s => cmd.Contains(s, StringComparison.Ordinal))) return "that has a secret in it";
        foreach (var (re, why) in Blocks) if (re.Search(cmd) != null) return why;
        return null;
    }

    static string ReplaceAll(string text, string old, string with)
    {
        if (old.Length > 0) return text.Replace(old, with, StringComparison.Ordinal);
        var cps = Py.CodePoints(text);
        var sb = new System.Text.StringBuilder(with);
        foreach (var cp in cps) sb.Append(Py.Chr(cp)).Append(with);
        return sb.ToString();
    }

    public static string Tidy(string text, IReadOnlyList<string>? extra = null)
    {
        text = Ansi.Sub("", text.Replace("\r\n", "\n").Replace("\r", "\n"));
        text = Desktop.Secrets.Sub("[hidden]", text);
        foreach (var s in extra ?? []) text = ReplaceAll(text, s, "[hidden]");
        text = Py.Strip(text, "\n");
        if (Py.Len(text) > tidyCap) text = Py.F("...(cut, last %d chars)\n%s", tidyCap, Py.Slice(text, -tidyCap));
        return text;
    }
}

public partial class WebTools
{
    public static readonly PyRegex Nsfw = Py.Re(
        @"\b(porn\w*|nsfw|nudes?|nudity|naked|sex\w*|hentai|xxx|boobs?|tits?|titties|lewd|rule\s*34|r34|onlyfans|fetish\w*|erotic\w*|explicit|topless|bottomless|lingerie|bikini|thong|ass|butt|dick|cock|pussy|genitals?|penis|vagina|milf|bdsm|gore|ecchi|ahegao|hot\s+(girls?|women|chicks)|thicc)\b",
        PyReFlags.I);
    static readonly PyRegex scheme = Py.Re(@"^\s*[a-z][a-z0-9+.-]*://", PyReFlags.I);

    public static string? Sniff(byte[] data)
    {
        ReadOnlySpan<byte> d = data;
        if (d.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return "png";
        if (d.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF })) return "jpeg";
        if (d.Length >= 6 && (d[..6].SequenceEqual("GIF87a"u8) || d[..6].SequenceEqual("GIF89a"u8))) return "gif";
        if (d.Length >= 12 && d[..4].SequenceEqual("RIFF"u8) && d[8..12].SequenceEqual("WEBP"u8)) return "webp";
        return null;
    }

    sealed class PageText : PyHtmlParser
    {
        static readonly HashSet<string> skip = new(StringComparer.Ordinal) { "script", "style", "noscript", "template", "svg", "iframe", "head", "nav", "footer", "form" };
        static readonly HashSet<string> block = new(StringComparer.Ordinal) { "p", "div", "br", "li", "tr", "h1", "h2", "h3", "h4", "h5", "h6", "section", "article", "blockquote", "pre", "table", "ul", "ol" };

        public readonly StringBuilder Parts = new();
        public readonly StringBuilder Title = new();
        int depth;
        bool inTitle;

        protected override void HandleStartTag(string tag)
        {
            if (tag == "title") inTitle = true;
            else if (skip.Contains(tag)) depth++;
            else if (block.Contains(tag)) Parts.Append('\n');
        }

        protected override void HandleEndTag(string tag)
        {
            if (tag == "title") inTitle = false;
            else if (skip.Contains(tag) && depth > 0) depth--;
            else if (block.Contains(tag)) Parts.Append('\n');
        }

        protected override void HandleData(string data)
        {
            if (inTitle) Title.Append(data);
            else if (depth == 0) Parts.Append(data);
        }
    }

    static readonly PyRegex htmlBlanks = Py.Re(@"[ \t\r\f\v]+");
    static readonly PyRegex htmlLines = Py.Re(@"\s*\n\s*");

    public static (string Title, string Body) HtmlText(string html)
    {
        var parser = new PageText();
        parser.Feed(html);
        parser.Close();
        var body = htmlBlanks.Sub(" ", parser.Parts.ToString());
        body = Py.Strip(htmlLines.Sub("\n", body));
        return (Py.Strip(parser.Title.ToString()), body);
    }

    public static bool IsUrl(object? text) => scheme.Match(Py.Str(text)) != null;

    public static bool SwitchOn(Memory memory, string key) => memory.GetState(key) != "0";

    public static string SwitchCommand(Memory memory, string key, string label, bool isOwner, string mode)
    {
        if (mode == "status") return Py.F("%s is %s", label, SwitchOn(memory, key) ? "on" : "off");
        if (!isOwner) return "owner only sorry";
        if (mode is not ("on" or "off")) return "say on, off or status";
        memory.SetState(key, mode == "on" ? "1" : "0");
        return Py.F("%s %s", label, mode);
    }

    public static string WebCommand(Memory memory, bool isOwner, string mode) => SwitchCommand(memory, "web_on", "web access", isOwner, mode);
}
