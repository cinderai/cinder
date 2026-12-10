using System.Buffers.Binary;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed class QueueFull() : PyError("QueueFull", "") { }

public sealed class AvatarQueue(int size)
{
    readonly Queue<JsonObject?> items = new();
    readonly Queue<TaskCompletionSource<JsonObject?>> getters = new();
    readonly List<TaskCompletionSource<bool>> waiters = new();

    public int MaxSize { get; } = size;

    public int QSize() => items.Count;

    public bool Empty() => items.Count == 0;

    public void PutNowait(JsonObject? ev)
    {
        while (getters.Count > 0)
        {
            var g = getters.Dequeue();
            if (g.TrySetResult(ev)) return;
        }
        if (MaxSize > 0 && items.Count >= MaxSize) throw new QueueFull();
        items.Enqueue(ev);
        foreach (var w in waiters) w.TrySetResult(true);
        waiters.Clear();
    }

    public AvatarQueue Reader => this;

    public async ValueTask<bool> WaitToReadAsync(CancellationToken ct = default)
    {
        if (items.Count > 0) return true;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        waiters.Add(tcs);
        using (ct.Register(() => tcs.TrySetCanceled(ct))) return await tcs.Task;
    }

    public JsonObject? GetNowait()
    {
        if (items.Count == 0) throw new PyError("QueueEmpty", "") { NoArgs = true };
        return items.Dequeue();
    }

    public Task<JsonObject?> Get()
    {
        if (items.Count > 0) return Task.FromResult(items.Dequeue());
        var tcs = new TaskCompletionSource<JsonObject?>(TaskCreationOptions.RunContinuationsAsynchronously);
        getters.Enqueue(tcs);
        return tcs.Task;
    }
}

public sealed class AvatarSub(int size)
{
    public AvatarQueue Q { get; } = new(size);

    public bool Dead { get; set; }

    public bool Empty => Q.Empty();

    public int Count => Q.QSize();

    public JsonObject? Take() => Q.GetNowait();

    public bool TryTake(out Row? ev)
    {
        ev = null;
        if (Q.Empty()) return false;
        ev = PyJson.ToPlain(Q.GetNowait()) as Row;
        return true;
    }

    public void End()
    {
        Dead = true;
        while (!Q.Empty()) Q.GetNowait();
        Q.PutNowait(null);
    }
}

public sealed class AvatarBus(int size = 64, Func<double>? clock = null, double keepS = 60)
{
    public readonly List<AvatarSub> Subs = new();
    public int Size { get; } = size;
    public Func<double> Clock { get; set; } = clock ?? (() => Avatar.Clock());
    public double Keep { get; } = keepS;
    public string? Mood { get; set; }
    public JsonObject? Last { get; set; }
    public SynchronizationContext? Loop { get; set; }
    public double Until { get; set; }
    public Func<JsonObject?, bool>? PublishHook { get; set; }
    public (string Face, double Until)? Pin { get; set; }
    public LinkedList<(double At, string Text)> Said { get; } = new();
    FaceDirector? director;

    public FaceDirector Director => director ??= new FaceDirector(this);

    public void Spoke(string text)
    {
        Said.AddLast((Clock(), text.Length > 400 ? text[..400] : text));
        while (Said.Count > 12) Said.RemoveFirst();
    }

    public string? Pinned()
    {
        if (Pin is { } pin && Clock() < pin.Until) return pin.Face;
        Pin = null;
        return null;
    }

    public Func<JsonObject?, bool>? Patched
    {
        get => PublishHook;
        set => PublishHook = value;
    }

    public bool Live() => Subs.Count > 0;

    public List<JsonObject> Replay()
    {
        var output = new List<JsonObject>();
        var now = (long)Math.Floor(Clock() * 1000);
        if (!string.IsNullOrEmpty(Mood)) output.Add(new JsonObject { ["t"] = now, ["type"] = "mood", ["mood"] = Mood });
        var last = Last;
        if (last != null && now - (long)last["t"]! < Keep * 1000)
        {
            if ((string?)last["type"] != "speak" || (long)last["start_ms"]! + ((JsonArray)last["env"]!).Count * 1000 / Avatar.Hz > now)
            {
                var copy = (JsonObject)last.DeepClone();
                copy["t"] = now;
                output.Add(copy);
            }
        }
        output.AddRange(Scenes.Replay(this, now));
        output.AddRange(Outfits.Replay(this, now));
        return output;
    }

    public AvatarSub Subscribe()
    {
        Loop = SynchronizationContext.Current;
        var sub = new AvatarSub(Size);
        foreach (var ev in Replay()) sub.Q.PutNowait(ev);
        if (!Subs.Contains(sub)) Subs.Add(sub);
        return sub;
    }

    public void Drop(AvatarSub sub)
    {
        sub.Dead = true;
        Subs.Remove(sub);
    }

    public void Close()
    {
        foreach (var sub in Subs.ToList())
        {
            sub.End();
            Subs.Remove(sub);
        }
    }

    public bool Publish(JsonObject? raw)
    {
        if (PublishHook != null) return PublishHook(raw);
        var ev = Avatar.Clean(raw);
        if (ev == null) return false;
        var type = (string)ev["type"]!;
        if (type == "emotion") Pin = null;
        if (type == "mood") Mood = (string?)ev["mood"];
        else if (Avatar.Stateful.Contains(type)) Last = ev;
        director?.Saw(ev);
        if (Subs.Count == 0) return false;
        var running = SynchronizationContext.Current;
        if (Loop != null && running != Loop) Loop.Post(_ => Push(ev), null);
        else Push(ev);
        return true;
    }

    public void Push(JsonObject ev)
    {
        foreach (var sub in Subs.ToList())
        {
            try
            {
                sub.Q.PutNowait(ev);
            }
            catch (QueueFull)
            {
                Drop(sub);
                sub.End();
            }
        }
    }
}

public static partial class Avatar
{
    public static readonly string[] Emotions = ["neutral", "happy", "smug", "sad", "surprised", "laugh", "sleepy", "annoyed"];
    public static readonly string[] Emotes = ["heart", "sweat", "spark", "anger"];
    public static readonly string[] Moods = ["hyper", "smug", "sleepy", "sassy", "curious", "chaotic", "soft"];
    public static readonly Dictionary<string, string> Tags = new() { ["laugh"] = "laugh", ["giggle"] = "happy", ["sigh"] = "sad", ["gasp"] = "surprised", ["hmm"] = "smug", ["aww"] = "happy" };
    public static readonly Dictionary<string, string> MoodFace = new() { ["hyper"] = "happy", ["smug"] = "smug", ["sleepy"] = "sleepy", ["sassy"] = "smug", ["curious"] = "neutral", ["chaotic"] = "happy", ["soft"] = "happy" };
    public static readonly Dictionary<string, string> Aliases = new() { ["angry"] = "annoyed", ["mad"] = "annoyed", ["irritated"] = "annoyed", ["wide"] = "surprised", ["shocked"] = "surprised", ["excited"] = "happy", ["joy"] = "happy", ["giggle"] = "happy", ["cheeky"] = "smug", ["sly"] = "smug", ["tired"] = "sleepy", ["bored"] = "sleepy", ["sigh"] = "sad", ["upset"] = "sad", ["blank"] = "neutral", ["calm"] = "neutral", ["lol"] = "laugh", ["laughing"] = "laugh" };
    public static readonly string[] Visemes = ["closed", "a", "i", "o", "e", "smile", "sad", "laugh"];
    public static readonly string[] Eyes = ["open", "half", "closed", "wide", "happy", "sad"];
    public static readonly PyRegex Tag = Py.Re(@"\[(laugh|giggle|sigh|gasp|hmm|aww)(?:s|ing)?\]", PyReFlags.I);
    public static readonly PyRegex File = Py.Re(@"^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}\.png$");
    public const int Hz = 50;
    public const int MaxEnv = 90 * Hz;
    public static readonly string[] Stateful = ["speak", "idle", "thinking", "listening"];

    static readonly PyRegex spaces = Py.Re(@"\s+");
    static readonly PyRegex junk = Py.Re(@"[\x00-\x1f\x7f<>]");

    public static Func<double> Clock { get; set; } = SystemClock.Instance.Time;

    public static AvatarBus Bus { get; set; } = new();

    public static IOutput Out { get; set; } = ConsoleOutput.Instance;

    public static Func<byte[], List<double>> EnvelopeHook { get; set; } = w => Envelope(w);

    public static Func<byte[], List<double>> EnvelopeOf
    {
        get => EnvelopeHook;
        set => EnvelopeHook = value;
    }

    public static long NowMs() => (long)Math.Floor(Clock() * 1000);

    public static double Rms(ReadOnlySpan<byte> chunk, int width)
    {
        var n = chunk.Length / width;
        if (n == 0) return 0;
        double sum = 0;
        for (var i = 0; i < n; i++)
        {
            var at = chunk.Slice(i * width, width);
            double v = width switch
            {
                1 => (sbyte)at[0],
                2 => BinaryPrimitives.ReadInt16LittleEndian(at),
                3 => ((at[0] | (at[1] << 8) | (at[2] << 16)) << 8) >> 8,
                _ => BinaryPrimitives.ReadInt32LittleEndian(at),
            };
            sum += v * v;
        }
        return (uint)Math.Sqrt(sum / n);
    }

    sealed class WaveError : Exception;

    static (int Channels, int Width, int Rate, byte[] Raw) ReadWave(byte[] wav)
    {
        if (wav.Length < 12 || wav[0] != 'R' || wav[1] != 'I' || wav[2] != 'F' || wav[3] != 'F' || wav[8] != 'W' || wav[9] != 'A' || wav[10] != 'V' || wav[11] != 'E') throw new WaveError();
        var pos = 12;
        int channels = 0, width = 0, rate = 0;
        var fmt = false;
        while (true)
        {
            if (pos + 8 > wav.Length) throw new WaveError();
            var id = System.Text.Encoding.ASCII.GetString(wav, pos, 4);
            var size = (long)BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(pos + 4));
            var body = pos + 8;
            if (id == "fmt ")
            {
                if (body + 14 > wav.Length || size < 14) throw new WaveError();
                var tag = BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(body));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(body + 2));
                rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(body + 4));
                if (body + 16 > wav.Length || size < 16) throw new WaveError();
                var bits = BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(body + 14));
                if (tag != 1 && tag != 0xFFFE) throw new WaveError();
                if (tag == 0xFFFE && (body + 40 > wav.Length || wav[body + 24] != 1 || wav[body + 25] != 0)) throw new WaveError();
                width = (bits + 7) / 8;
                if (channels == 0 || width == 0) throw new WaveError();
                fmt = true;
            }
            else if (id == "data")
            {
                if (!fmt) throw new WaveError();
                var frame = channels * width;
                var frames = size / frame;
                var want = (int)Math.Min(frames * frame, wav.Length - body);
                return (channels, width, rate, wav.AsSpan(body, Math.Max(0, want)).ToArray());
            }
            pos = (int)Math.Min(int.MaxValue, body + size + (size & 1));
        }
    }

    public static List<double> Envelope(byte[] wav, int hz = Hz, double gate = 0.1, double attack = 0.65, double release = 0.3)
    {
        int channels, width, rate;
        byte[] raw;
        try
        {
            (channels, width, rate, raw) = ReadWave(wav);
        }
        catch (WaveError)
        {
            return [];
        }
        if (rate == 0 || width < 1 || width > 4) return [];
        var step = Math.Max(1, rate / hz) * channels * width;
        var levels = new List<double>();
        var stop = Math.Min(raw.Length, (long)step * MaxEnv);
        for (long i = 0; i < stop; i += step)
            levels.Add(Rms(raw.AsSpan((int)i, (int)Math.Min(step, raw.Length - i)), width));
        var loud = levels.Where(v => v > 0).OrderBy(v => v).ToList();
        if (loud.Count == 0) return levels.Select(_ => 0.0).ToList();
        var reference = loud[Math.Min(loud.Count - 1, (int)(loud.Count * 0.95))];
        if (reference == 0) reference = 1;
        var output = new List<double>();
        var last = 0.0;
        foreach (var v in levels)
        {
            var x = Math.Min(1.0, v / reference);
            x = x < gate ? 0.0 : (x - gate) / (1 - gate);
            last += (x - last) * (x > last ? attack : release);
            output.Add(Py.Round(last, 3));
        }
        return output;
    }

    public static List<double> Guess(int nChars, int seed = 7)
    {
        var n = Math.Max(Hz / 2, Math.Min(MaxEnv, (int)(nChars * 3.4)));
        var output = new List<double>();
        for (var i = 0; i < n; i++)
        {
            var x = Math.Abs(Math.Sin(i * 0.55 + seed)) * (0.55 + 0.45 * Math.Abs(Math.Sin(i * 0.13 + seed * 3)));
            output.Add(Py.Round(i % 23 > 19 ? 0.0 : x, 3));
        }
        return output;
    }

    public static int PlainLen(string? text) => Py.Len(Py.Strip(spaces.Sub(" ", Tag.Sub(" ", text ?? ""))));

    public static (string Face, string? Tag) Feel(string? text, string? mood = null)
    {
        var m = Tag.Search(text ?? "");
        if (m != null)
        {
            var tag = Py.Lower(m.Group(1)!);
            return (Tags[tag], tag);
        }
        return (mood != null && MoodFace.TryGetValue(mood, out var face) ? face : "neutral", null);
    }

    static bool IsInt(JsonNode? n) => n is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number && PyJson.ToPlain(v) is long;

    static string? Text(JsonNode? n) => n is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.String ? (string)v! : null;

    static bool In(JsonNode? n, IEnumerable<string> set) => Text(n) is { } s && set.Contains(s);

    static long IntOr(JsonNode? n, long fallback)
    {
        var plain = n == null ? null : PyJson.ToPlain(n);
        return Py.Truthy(plain) ? Py.Int(plain) : fallback;
    }

    public static JsonObject? Clean(object? raw)
    {
        if (raw is not JsonObject ev) return null;
        var kind = Text(ev["type"]);
        long t = IsInt(ev["t"]) ? Py.Int(PyJson.ToPlain(ev["t"])) : NowMs();
        if (kind == "speak")
        {
            var env = new JsonArray();
            if (ev["env"] is JsonArray src && src.Count > 0)
                foreach (var x in src.Take(MaxEnv)) env.Add(Py.Round(Math.Min(1.0, Math.Max(0.0, Py.Float(PyJson.ToPlain(x)))), 3));
            var output = new JsonObject
            {
                ["t"] = t,
                ["type"] = "speak",
                ["text_len"] = IntOr(ev["text_len"], 0),
                ["env"] = env,
                ["emotion"] = In(ev["emotion"], Emotions) ? Text(ev["emotion"]) : "neutral",
                ["start_ms"] = IntOr(ev["start_ms"], t),
            };
            if (In(ev["tag"], Tags.Keys)) output["tag"] = Text(ev["tag"]);
            if (In(ev["mood"], Moods)) output["mood"] = Text(ev["mood"]);
            return output;
        }
        if (kind == "scene") return Scenes.Clean(ev, t);
        if (kind == "outfit") return Outfits.Clean(ev, t);
        if (kind == "touch") return Touches.Clean(ev, t);
        if (kind is "idle" or "thinking") return new JsonObject { ["t"] = t, ["type"] = kind };
        if (kind == "mood") return In(ev["mood"], Moods) ? new JsonObject { ["t"] = t, ["type"] = "mood", ["mood"] = Text(ev["mood"]) } : null;
        if (kind == "listening")
        {
            var who = Py.Head(junk.Sub("", Py.Str(Py.Truthy(PyJson.ToPlain(ev["who"])) ? PyJson.ToPlain(ev["who"]) : "")), 32);
            return new JsonObject { ["t"] = t, ["type"] = "listening", ["who"] = who };
        }
        if (kind == "react")
        {
            var emoji = Py.Head(junk.Sub("", Py.Str(Py.Truthy(PyJson.ToPlain(ev["emoji"])) ? PyJson.ToPlain(ev["emoji"]) : "")), 16);
            return emoji.Length > 0 ? new JsonObject { ["t"] = t, ["type"] = "react", ["emoji"] = emoji } : null;
        }
        if (kind == "emote") return In(ev["kind"], Emotes) ? new JsonObject { ["t"] = t, ["type"] = "emote", ["kind"] = Text(ev["kind"]) } : null;
        if (kind == "emotion")
        {
            if (!In(ev["emotion"], Emotions)) return null;
            return new JsonObject { ["t"] = t, ["type"] = "emotion", ["emotion"] = Text(ev["emotion"]), ["ms"] = Math.Max(500, Math.Min(15000, IntOr(ev["ms"], 3500))) };
        }
        return null;
    }

    public static byte[] Sse(Row ev) => Sse((JsonObject)PyJson.FromPlain(ev)!);

    public static byte[] Sse(JsonObject ev) => Py.Utf8(Py.F("data: %s\n\n", PyJson.Dumps(ev, JsonStyle.Compact)));

    public static void Oops(string where, Exception err) => Out.Print(Py.F("avatar: %s failed: %s", where, Errs.Repr(err)));

    public static JsonObject? Speaking(byte[] wav, string text, long? startMs = null, AvatarBus? to = null)
    {
        to ??= Bus;
        try
        {
            to.Spoke(text ?? "");
            if (!to.Live()) return null;
            var (emotion, tag) = Feel(text, to.Mood);
            var pinned = tag == null ? to.Pinned() : null;
            var n = PlainLen(text);
            var env = EnvelopeHook(wav);
            if (env.Count == 0) env = Guess(n);
            var start = startMs ?? NowMs();
            emotion = pinned ?? to.Director.Speech(text ?? "", start, (double)env.Count / Hz, Feel("", to.Mood).Face);
            to.Until = start / 1000.0 + (double)env.Count / Hz;
            var ev = new JsonObject { ["type"] = "speak", ["text_len"] = n, ["emotion"] = emotion, ["env"] = new JsonArray(env.Select(x => (JsonNode?)x).ToArray()), ["start_ms"] = start };
            if (tag != null) ev["tag"] = tag;
            to.Publish(ev);
            return ev;
        }
        catch (Exception err)
        {
            Oops("speak", err);
            return null;
        }
    }

    public static bool Send(string kind, AvatarBus? to = null, JsonObject? info = null)
    {
        try
        {
            var ev = info ?? new JsonObject();
            ev["type"] = kind;
            return (to ?? Bus).Publish(ev);
        }
        catch (Exception err)
        {
            Oops(kind, err);
            return false;
        }
    }

    public static bool Done(AvatarBus? to = null) => Send("idle", to);

    public static bool Settle(AvatarBus? to = null)
    {
        to ??= Bus;
        if (to.Last == null || (string?)to.Last["type"] != "thinking") return false;
        return Send("idle", to);
    }

    public static bool Thinking(AvatarBus? to = null) => Send("thinking", to);

    public static bool Listening(string who, AvatarBus? to = null)
    {
        to ??= Bus;
        if (!to.Live()) return false;
        return Send("listening", to, new JsonObject { ["who"] = who });
    }

    public static bool React(string emoji, AvatarBus? to = null) => Send("react", to, new JsonObject { ["emoji"] = emoji });

    static readonly PyRegex notLetters = Py.Re(@"[^a-z]");

    public static string? Resolve(object? name, IReadOnlyCollection<string>? allowed = null)
    {
        allowed ??= Emotions;
        var key = notLetters.Sub("", Py.Lower(Py.Str(Py.Truthy(name) ? name : "")));
        key = Aliases.TryGetValue(key, out var alias) ? alias : key;
        return allowed.Contains(key) ? key : null;
    }

    public static string? Express(object? name, double seconds = 6, AvatarBus? to = null)
    {
        to ??= Bus;
        var emotion = Resolve(name);
        if (emotion == null) return null;
        var ms = Math.Max(1000, Math.Min(15000, (long)Math.Truncate(seconds * 1000)));
        Send("emotion", to, new JsonObject { ["emotion"] = emotion, ["ms"] = ms });
        to.Pin = (emotion, to.Clock() + ms / 1000.0);
        return emotion;
    }

    public static bool Mood(string? name, AvatarBus? to = null)
    {
        to ??= Bus;
        if (name == to.Mood) return false;
        return Send("mood", to, new JsonObject { ["mood"] = name });
    }
}
