using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public sealed record FilterVerdict(string Category, bool Soft, bool Ai = false);

public sealed record FilterEvent(double Ts, string Category, long Channel, string Preview, string Hash, string Action, bool Voice);

public sealed class FilteredException(string category) : ValueError(OutputFilter.Told(category))
{
    public string Category { get; } = category;
}

public interface IFilterHost
{
    OutputFilter? Filter { get; }
}

public sealed class OutputFilter
{
    public const string Word = "filtered";
    public const string Locked = "minors_sexual";
    public const double WordGap = 20;
    public const int Keep = 50;
    public const int AiMinWords = 5;

    public static string Told(string category) => Py.F("your reply was filtered (%s), it was not sent", category);

    static string Resource(string name)
    {
        var asm = typeof(OutputFilter).Assembly;
        using var s = asm.GetManifestResourceStream(name) ?? throw new InvalidOperationException("missing " + name);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    readonly object gate = new();
    readonly string? dir;
    readonly Func<double> clock;
    readonly Func<string, string?> env;
    readonly Action<string> log;
    readonly List<FilterEvent> events = new();
    readonly Dictionary<long, double> lastWord = new();
    readonly HashSet<string> forced;
    readonly Regex[] never;
    readonly bool clean;
    readonly SemaphoreSlim one = new(1, 1);
    readonly FilterCache cache = new();
    List<FilterPreset> presets;
    Dictionary<string, bool> toggles = new();
    List<string> custom = [];
    Regex[] customRes = [];
    bool wholeWord = true;
    bool aiOn = true;
    string aiModel = "";

    public IFilterModel? Model { get; set; }
    public string EnvModel { get; set; } = "";
    public Func<bool>? Busy { get; set; }
    public TimeSpan AiTimeout { get; set; } = TimeSpan.FromMilliseconds(2500);
    public int AiCalls { get; private set; }

    public OutputFilter(string? dir, Func<double>? clock = null, Func<string, string?>? env = null, IFilterModel? model = null, Action<string>? log = null)
    {
        this.dir = dir;
        this.clock = clock ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
        this.env = env ?? (k => Environment.GetEnvironmentVariable(k));
        this.log = log ?? (_ => { });
        Model = model;
        forced = Rule.Items(this.env("FILTER_ENABLE") ?? "").ToHashSet();
        never = Rule.Items(this.env("FILTER_WORDS") ?? "").Select(w => FilterPreset.Word(w, true)).OfType<Regex>().ToArray();
        clean = Settings.Switch(this.env("SWEARING")) == false;
        presets = [];
        presets = FilterPreset.Load(Resource("filter-presets.json"), Resource("filter-slurs.txt"), ReadFile("filter_presets.json"), ReadFile("filter_slurs.txt"), this.log);
        LoadSettings();
    }

    string? ReadFile(string name)
    {
        if (dir == null) return null;
        var path = Path.Join(dir, name);
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    void LoadSettings()
    {
        var raw = ReadFile("filter_settings.json");
        if (raw == null) return;
        try
        {
            if (JsonNode.Parse(raw) is not JsonObject o) return;
            if (o["presets"] is JsonObject p)
                foreach (var (k, v) in p)
                    if (v is JsonValue jv && jv.TryGetValue<bool>(out var b)) toggles[k] = b;
            if (o["custom"] is JsonArray c) custom = c.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Trim().Length > 0).Take(500).ToList();
            if (o["whole_word"] is JsonValue w && w.TryGetValue<bool>(out var ww)) wholeWord = ww;
            if (o["ai_on"] is JsonValue a && a.TryGetValue<bool>(out var ao)) aiOn = ao;
            if (o["model"]?.GetValue<string>() is { } m) aiModel = m.Trim();
            Rebuild();
        }
        catch (Exception err) when (err is System.Text.Json.JsonException or InvalidOperationException)
        {
            log("filter: settings file is not valid json, using defaults");
        }
    }

    void Rebuild() => customRes = custom.Select(w => FilterPreset.Word(w, wholeWord)).Where(r => r != null).Select(r => r!).ToArray();

    void Save()
    {
        if (dir == null) return;
        var o = new JsonObject
        {
            ["presets"] = new JsonObject(toggles.Select(t => KeyValuePair.Create(t.Key, (JsonNode?)JsonValue.Create(t.Value)))),
            ["custom"] = new JsonArray(custom.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
            ["whole_word"] = wholeWord,
            ["ai_on"] = aiOn,
            ["model"] = aiModel,
        };
        try
        {
            Directory.CreateDirectory(dir);
            var path = Path.Join(dir, "filter_settings.json");
            File.WriteAllText(path + ".tmp", o.ToJsonString());
            File.Move(path + ".tmp", path, true);
        }
        catch (IOException err)
        {
            log("filter: could not save settings: " + err.Message);
        }
    }

    HashSet<string> EnvOff() => (env("FILTER_DISABLE") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();

    public bool IsOn(FilterPreset p)
    {
        if (p.Locked) return true;
        if (forced.Contains(p.Id)) return true;
        if (EnvOff().Contains(p.Id)) return false;
        return toggles.TryGetValue(p.Id, out var on) ? on : p.Default;
    }

    public string ActiveModel
    {
        get { lock (gate) return aiModel.Length > 0 ? aiModel : EnvModel; }
    }

    public bool AiActive
    {
        get { lock (gate) return aiOn && Model != null && (aiModel.Length > 0 ? aiModel : EnvModel).Length > 0; }
    }

    public JsonObject State()
    {
        lock (gate)
        {
            var list = new JsonArray();
            foreach (var p in presets)
                list.Add(new JsonObject { ["id"] = p.Id, ["label"] = p.Label, ["soft"] = p.Soft, ["on"] = IsOn(p), ["locked"] = p.Locked, ["default"] = p.Default, ["env_off"] = !p.Locked && EnvOff().Contains(p.Id) });
            var evs = new JsonArray();
            foreach (var e in Enumerable.Reverse(events))
                evs.Add(new JsonObject { ["ts"] = e.Ts, ["category"] = e.Category, ["channel"] = Py.Str(e.Channel), ["preview"] = e.Preview, ["hash"] = e.Hash, ["action"] = e.Action, ["voice"] = e.Voice });
            return new JsonObject
            {
                ["presets"] = list,
                ["custom"] = new JsonArray(custom.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
                ["whole_word"] = wholeWord,
                ["ai"] = new JsonObject { ["on"] = aiOn, ["model"] = aiModel, ["env_model"] = EnvModel, ["active"] = AiActive, ["wired"] = Model != null, ["cached"] = cache.Count },
                ["events"] = evs,
                ["word"] = Word,
            };
        }
    }

    public void Update(IReadOnlyDictionary<string, bool>? toggle, IReadOnlyList<string>? words, bool? whole, bool? ai, string? model)
    {
        lock (gate)
        {
            if (toggle != null)
                foreach (var (id, on) in toggle)
                {
                    var p = presets.FirstOrDefault(x => x.Id == id);
                    if (p == null) throw new ValueError("no preset called " + id);
                    if (p.Locked) continue;
                    toggles[id] = on;
                }
            if (words != null)
            {
                if (words.Count > 500) throw new ValueError("500 custom entries at most");
                var clean = words.Select(w => Py.Strip(w)).Where(w => w.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (clean.Any(w => w.Length > 80)) throw new ValueError("custom entries are 80 characters at most");
                custom = clean;
            }
            if (whole != null) wholeWord = whole.Value;
            if (ai != null) aiOn = ai.Value;
            if (model != null)
            {
                var m = Py.Strip(model);
                if (m.Length > 80 || m.Any(char.IsControl)) throw new ValueError("that model name is not valid");
                aiModel = m;
            }
            Rebuild();
            Save();
        }
    }

    public static string Mask(string text)
    {
        var head = Py.Head(Py.Strip(text), 12).ToCharArray();
        for (var i = 2; i < head.Length; i++)
            if (char.IsLetterOrDigit(head[i])) head[i] = '*';
        return new string(head);
    }

    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..10].ToLowerInvariant();

    public bool Exempt(string text) => Py.Strip(text).Equals(Word, StringComparison.OrdinalIgnoreCase);

    static readonly Regex alone = new(@"(?<![a-z0-9])(?:lolicon|shotacon|jailbait)(?![a-z0-9])", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));

    static bool Minors(string text)
    {
        var views = SafetyTerms.Variants(text);
        if (views.Any(v => alone.IsMatch(v))) return true;
        if (SafetyTerms.Minor(text) == null) return false;
        var plain = Tools.Normal(text);
        return Tools.Spicy.Search(text) != null || Tools.Spicy.Search(plain) != null || Tools.Lewd.Search(text) != null || Tools.Lewd.Search(plain) != null || views.Any(v => Tools.Spicy.Search(v) != null);
    }

    public FilterVerdict? Scan(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || Exempt(text)) return null;
        List<FilterPreset> active;
        Regex[] words;
        lock (gate)
        {
            active = presets.Where(IsOn).ToList();
            words = customRes;
        }
        string[]? views = null;
        foreach (var p in active)
        {
            var hit = p.Kind switch
            {
                "minors" => Minors(text),
                "slurs" => Tools.HasSlur(text) || p.Hits(Tools.Normal(text), []),
                "custom" => words.Length > 0 && (views ??= [.. SafetyTerms.Variants(text)]) is { } v && words.Any(r => Safe(r, text) || v.Any(x => Safe(r, x))),
                _ => p.Hits(text, p.Id is "self_harm_encouragement" ? (views ??= [.. SafetyTerms.Variants(text)]) : []),
            };
            if (hit) return new FilterVerdict(p.Id, p.Soft);
        }
        if (never.Length > 0 && never.Any(r => Safe(r, text) || SafetyTerms.Variants(text).Any(v => Safe(r, v)))) return new FilterVerdict("custom", true);
        if (clean && Safe(swears, text)) return new FilterVerdict("swearing", true);
        return null;
    }

    static readonly Regex swears = new(@"\b(?:(?:mother|cluster)?f+u+c+k+\w*|f+u+k+|fck\w*|(?:bull|dip|horse)?sh+i+t+\w*|bitch\w*|(?:dumb|jack|smart|bad)?ass(?:es|hole\w*)?|bastards?|god\s?damn\w*|damn\w*|crap\w*|piss(?:ed|es|ing|y)?|dick(?:s|head\w*)?|cunts?|wtf|stfu)\b", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));

    static bool Safe(Regex r, string s)
    {
        try
        {
            return r.IsMatch(s);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    public async Task<FilterVerdict?> Check(string text, CancellationToken ct = default)
    {
        if (Scan(text) is { } v) return v;
        if (Exempt(text)) return null;
        var ai = await Ask(text, ct);
        return ai is { Ok: false } ? new FilterVerdict("ai_" + ai.Category, false, true) : null;
    }

    async Task<FilterAi?> Ask(string text, CancellationToken ct)
    {
        string name;
        IFilterModel? model;
        lock (gate)
        {
            name = aiModel.Length > 0 ? aiModel : EnvModel;
            model = Model;
            if (!aiOn || model == null || name.Length == 0) return null;
        }
        if (Regex.Matches(text, @"\S+").Count < AiMinWords) return null;
        var key = FilterCache.Key(name, text);
        if (cache.Get(key) is { } hit) return hit;
        if (Busy?.Invoke() == true) return null;
        if (!await one.WaitAsync(0, ct)) return null;
        try
        {
            AiCalls++;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(AiTimeout);
            var work = Task.Run(() => model.Classify(name, text, cts.Token), cts.Token);
            var done = await Task.WhenAny(work, Task.Delay(AiTimeout, ct));
            if (done != work)
            {
                cts.Cancel();
                _ = work.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                log("filter: ai stage timed out, line allowed");
                return null;
            }
            var result = await work;
            if (result != null) cache.Put(key, result);
            return result;
        }
        catch (Exception err) when (err is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log("filter: ai stage failed, line allowed: " + err.GetType().Name);
            return null;
        }
        finally
        {
            one.Release();
        }
    }

    public void Record(long channel, FilterVerdict v, string text, string action, bool voice = false)
    {
        var hash = Hash(text);
        lock (gate)
        {
            events.Add(new FilterEvent(clock(), v.Category, channel, Mask(text), hash, action, voice));
            if (events.Count > Keep) events.RemoveRange(0, events.Count - Keep);
        }
        log(Py.F("filter: %s category=%s channel=%s hash=%s", action, v.Category, channel, hash));
    }

    public List<FilterEvent> Events()
    {
        lock (gate) return [.. events];
    }

    public async Task<long?> Block(long channel, FilterVerdict v, string text, bool voice, Func<string, Task<long>> say, bool allowWord = true)
    {
        Record(channel, v, text, "blocked", voice);
        lock (gate)
        {
            var now = clock();
            if (!allowWord || (lastWord.TryGetValue(channel, out var last) && now - last < WordGap)) return null;
            lastWord[channel] = now;
        }
        try
        {
            return await say(Word);
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            log("filter: could not post the word: " + err.GetType().Name);
            return null;
        }
    }
}
