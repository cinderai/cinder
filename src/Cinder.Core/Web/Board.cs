using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed class Ring<T>(int max) : IEnumerable<T>
{
    readonly LinkedList<T> items = new();

    public int Max { get; } = max;

    public int Count => items.Count;

    public void Add(T item)
    {
        items.AddLast(item);
        while (items.Count > Max) items.RemoveFirst();
    }

    public void Clear() => items.Clear();

    public IEnumerator<T> GetEnumerator() => items.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class Tally : OrderedDictionary<string, long>
{
    public void Bump(string key, long n = 1) => this[key] = (TryGetValue(key, out var v) ? v : 0) + n;

    public long Of(string key) => TryGetValue(key, out var v) ? v : 0;
}

public sealed partial class Board
{
    public Board(Func<double>? clock = null)
    {
        Clock = clock ?? SystemClock.Instance.Time;
    }

    public Func<double> Clock { get; set; }
    public Ring<Row> Heard { get; } = new(50);
    public Ring<Row> Decisions { get; } = new(50);
    public Ring<string> Logs { get; } = new(1000);
    public OrderedDictionary<long, Tally> Hours { get; } = new();
    public OrderedDictionary<long, Tally> Busy { get; } = new();
    public OrderedDictionary<string, Row> Packets { get; } = new();
    public Ring<Row> Vram { get; } = new(360);
    public Ring<Row> Turns { get; } = new(20);
    public OrderedDictionary<string, Row> Tools { get; } = new();
    public Ring<Row> Blocked { get; } = new(50);
    public Ring<Row> WebCalls { get; } = new(50);
    public Redactor Redact { get; set; } = new();

    static object? Get(JsonObject info, string key, object? fallback = null) =>
        info.TryGetPropertyValue(key, out var n) ? PyJson.ToPlain(n) : fallback;

    public void Add(string kind, string text = "", JsonObject? info = null)
    {
        info ??= new JsonObject();
        var now = Clock();
        if (kind == "heard")
        {
            Heard.Add(new Row { ["ts"] = now, ["name"] = Get(info, "name", "?"), ["text"] = text, ["ms"] = Get(info, "ms"), ["whisper_ms"] = Get(info, "whisper_ms") });
        }
        else if (kind == "decision")
        {
            var res = Get(info, "result");
            var result = Py.Truthy(res) ? (string)res! : "failed";
            var ch = Get(info, "channel");
            var channel = Py.Truthy(ch) ? Py.Str(ch) : "";
            var tools = Get(info, "tools") is List<object?> t ? new List<object?>(t) : new List<object?>();
            Decisions.Add(new Row
            {
                ["ts"] = now,
                ["author"] = Get(info, "author", "?"),
                ["channel"] = channel,
                ["direct"] = Py.Truthy(Get(info, "direct")),
                ["result"] = result,
                ["rounds"] = Get(info, "rounds", 0L),
                ["tools"] = tools,
                ["ms"] = Get(info, "ms"),
            });
            var hour = (long)Math.Floor(now / 3600);
            Book(Hours, hour).Bump(result);
            if (channel.Length > 0 && result != "ignored") Book(Busy, hour).Bump(channel);
            foreach (var book in new[] { Hours, Busy })
                foreach (var old in book.Keys.Where(h => h <= hour - 24).ToList())
                    book.Remove(old);
        }
        else if (kind == "packets")
        {
            if (Get(info, "counts") is IEnumerable<KeyValuePair<string, object?>> counts)
                foreach (var (name, n) in counts)
                {
                    if (!Packets.TryGetValue(name, out var row)) Packets[name] = row = new Row { ["last"] = 0L, ["total"] = 0L, ["at"] = now };
                    row["last"] = n;
                    row["total"] = Add(row["total"], n);
                    row["at"] = now;
                }
        }
        else if (kind == "turn")
        {
            var row = new Row { ["ts"] = now, ["name"] = Get(info, "name", "?") };
            foreach (var key in new[] { "cut", "whisper", "brain", "tts", "total" }) row[key] = WebMod.Finite(Get(info, key), 1000);
            Turns.Add(row);
        }
        else if (kind == "tool")
        {
            var ms = Get(info, "ms");
            Tool(Py.Str(Get(info, "name", "?")), text, ms is null ? null : (int)Py.Int(ms));
        }
        else
        {
            Log(Py.F("[%s] %s", kind, text));
        }
    }

    static object? Add(object? a, object? b) => a is double || b is double ? Py.Float(a) + Py.Float(b) : Py.Int(a) + Py.Int(b);

    static Tally Book(OrderedDictionary<long, Tally> book, long hour)
    {
        if (!book.TryGetValue(hour, out var c)) book[hour] = c = new Tally();
        return c;
    }

    public void Tool(string name, string? output, int? ms = null)
    {
        var now = Clock();
        if (!Tools.TryGetValue(name, out var row))
            Tools[name] = row = new Row { ["calls"] = 0L, ["errors"] = 0L, ["blocked"] = 0L, ["last_error"] = null, ["last_at"] = null, ["ms"] = 0L };
        row["calls"] = row.Long("calls") + 1;
        row["last_at"] = now;
        row["ms"] = row.Long("ms") + (ms ?? 0);
        var output2 = output ?? "";
        var failed = output2.StartsWith("error:", StringComparison.Ordinal);
        var reason = WebMod.BlockedReason(output2);
        if (failed)
        {
            row["errors"] = row.Long("errors") + 1;
            row["last_error"] = Redact.Invoke(Py.Head(output2, 200));
        }
        if (reason != null)
        {
            row["blocked"] = row.Long("blocked") + 1;
            Blocked.Add(new Row { ["ts"] = now, ["tool"] = name, ["reason"] = reason });
        }
        if (WebMod.WebTools.Contains(name))
            WebCalls.Add(new Row { ["ts"] = now, ["tool"] = name, ["ok"] = !failed && reason == null, ["ms"] = ms is null ? null : (long)ms });
    }

    public void Log(string line)
    {
        line = Redact.Invoke(Py.RStrip(line, "\r\n"));
        if (Py.Strip(line).Length > 0) Logs.Add(line);
    }

    public List<Row> PerHour()
    {
        var now = (long)Math.Floor(Clock() / 3600);
        var output = new List<Row>();
        for (var hour = now - 23; hour < now + 1; hour++)
        {
            var c = Hours.TryGetValue(hour, out var t) ? t : new Tally();
            var row = new Row { ["hour"] = hour * 3600 };
            foreach (var r in WebMod.Results) row[r] = c.Of(r);
            output.Add(row);
        }
        return output;
    }

    public List<(string Channel, long Count)> Busiest(int top = 8)
    {
        var total = new Tally();
        foreach (var c in Busy.Values)
            foreach (var (k, v) in c) total.Bump(k, v);
        return Py.Sorted(total.Select(kv => (kv.Key, kv.Value)), kv => kv.Value, reverse: true).Take(top).ToList();
    }
}

public sealed class Tee(TextWriter stream, Action<string> sink) : TextWriter
{
    string part = "";

    public override Encoding Encoding => stream.Encoding;

    public TextWriter Stream => stream;

    public override void Write(char value) => Write(value.ToString());

    public override void Write(string? s)
    {
        s ??= "";
        stream.Write(s);
        try
        {
            part += s;
            var lines = part.Split('\n');
            part = lines[^1];
            foreach (var line in lines[..^1]) sink(line);
            if (Py.Len(part) > 4000)
            {
                sink(part);
                part = "";
            }
        }
        catch (Exception)
        {
            part = "";
        }
    }

    public override void WriteLine(string? s) => Write((s ?? "") + "\n");

    public override void Flush() => stream.Flush();
}

public static partial class WebMod
{
    public static readonly string[] Results = ["answered", "quiet", "skipped", "ignored", "failed"];
    public static readonly string[] WebTools = ["web_search", "fetch_page", "image_search", "post_web_image", "set_avatar_from_url", "set_banner_from_url"];

    public static Board Board { get; set; } = new();

    public static Func<double> Mono { get; set; } = SystemClock.Instance.Monotonic;

    static readonly AsyncLocal<List<string>?> Used = new();
    static readonly ConditionalWeakTable<IToolbox, object> Watched = new();

    public static void RecordEvent(string kind, string text = "", JsonObject? info = null)
    {
        try
        {
            Board.Add(kind, text, info);
        }
        catch (Exception err)
        {
            Board.Log("record_event failed: " + Repr(err));
        }
    }

    public static string Repr(Exception err) => err is PyError p ? p.PyRepr : err.GetType().Name + "(" + Py.Repr(err.Message) + ")";

    public static async Task<string> Watch(Incoming msg, Func<Incoming, JsonObject, Task<string>> run, Platform platform)
    {
        var names = new List<string>();
        var info = new JsonObject { ["direct"] = false, ["rounds"] = 0 };
        var before = Used.Value;
        Used.Value = names;
        var start = platform.Clock.Monotonic();
        var result = "failed";
        try
        {
            result = await run(msg, info);
            return result;
        }
        finally
        {
            Used.Value = before;
            RecordEvent("decision", info: new JsonObject
            {
                ["author"] = msg.AuthorName,
                ["channel"] = msg.ChannelId,
                ["direct"] = info["direct"]?.DeepClone(),
                ["result"] = result,
                ["rounds"] = info["rounds"]?.DeepClone(),
                ["tools"] = new JsonArray(names.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()),
                ["ms"] = (long)Math.Floor((platform.Clock.Monotonic() - start) * 1000),
            });
        }
    }

    public static void WatchTools(IToolbox tools, Board? target = null, Func<double>? mono = null)
    {
        if (Watched.TryGetValue(tools, out _)) return;
        var clock = mono ?? Mono;
        var outer = tools.Around;
        tools.Around = async (name, args, ctx, inner) =>
        {
            Used.Value?.Add(name);
            var start = clock();
            var output = outer != null ? await outer(name, args, ctx, inner) : await inner();
            try
            {
                (target ?? Board).Tool(name, output, (int)Math.Floor((clock() - start) * 1000));
            }
            catch (Exception err)
            {
                Board.Log("tool stats failed: " + Repr(err));
            }
            return output;
        };
        Watched.AddOrUpdate(tools, true);
    }

    public static void Capture(IReadOnlyList<string> secretValues, Board? target = null)
    {
        var board = target ?? Board;
        board.Redact = new Redactor(secretValues);
        if (Console.Out is not Tee) Console.SetOut(new Tee(Console.Out, board.Log));
        if (Console.Error is not Tee) Console.SetError(new Tee(Console.Error, board.Log));
    }

    public static string CleanBase(string? b)
    {
        var s = Py.RStrip(Py.Strip(b ?? ""), "/");
        if (s.Length > 0 && !s.StartsWith('/')) s = "/" + s;
        return s;
    }

    public static double? Finite(object? x, double scale = 1)
    {
        double v;
        try
        {
            if (x is null) return null;
            v = Py.Float(x);
        }
        catch (PyError e) when (e.PyName is "TypeError" or "ValueError")
        {
            return null;
        }
        return double.IsFinite(v) ? Py.Round(v * scale, 1) : null;
    }

    public static string? Sid(object? x) => Py.Truthy(x) ? Py.Str(x) : null;

    public static byte[] Digest(string s) => System.Security.Cryptography.SHA256.HashData(Py.Utf8(s));

    public static List<Row> ParseSmi(string text)
    {
        var gpus = new List<Row>();
        foreach (var line in Py.SplitLines(Py.Strip(text)))
        {
            var parts = Py.Split(line, ",").Select(p => Py.Strip(p)).ToList();
            if (parts.Count < 3) continue;
            gpus.Add(new Row
            {
                ["name"] = parts[0],
                ["used_mb"] = Finite(parts[1]),
                ["total_mb"] = Finite(parts[2]),
                ["util"] = parts.Count > 3 ? Finite(parts[3]) : null,
            });
        }
        return gpus;
    }

    public static List<Row> ParseApps(string text)
    {
        var apps = new List<Row>();
        foreach (var line in Py.SplitLines(Py.Strip(text)))
        {
            var parts = Py.Split(line, ",").Select(p => Py.Strip(p)).ToList();
            if (parts.Count >= 3)
                apps.Add(new Row { ["pid"] = parts[0], ["name"] = Py.Head(Py.RSplit(parts[1], "/", 1)[^1], 60), ["used_mb"] = Finite(parts[2]) });
        }
        return apps;
    }
}
