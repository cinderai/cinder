using System.Text.Json.Nodes;

namespace Cinder.Core;

public class VoiceUnavailable(string message) : PyError("VoiceUnavailable", message);

public class NoVoiceChannel(long channelId) : VoiceUnavailable(Py.F("no voice channel %s", channelId))
{
    public long ChannelId { get; } = channelId;
}

public static class Snowflake
{
    public static long? Match(IEnumerable<long> known, long given)
    {
        var ids = known.ToList();
        if (ids.Contains(given)) return given;
        var close = ids.Where(id => (double)id == (double)given).Distinct().ToList();
        return close.Count == 1 ? close[0] : null;
    }
}

public sealed class VoiceTurn
{
    public long Seq;
    public string Name = "";
    public long? User;
    public double End;
    public double Cut;
    public double Heard;
    public double? Picked;
    public double? Asked;
    public double? Held;
    public string Text = "";
    public bool Directed;
    public bool Small;
    public bool Brief;
    public int Merged;
}

public static partial class Voice
{
    public static readonly string[] Hush = ["secret_key", "token", "WebSocket Event"];
    public const int Rate = 48000;
    public const int Width = 2;
    public const int Channels = 2;
    public const int Frame = Rate * Width * Channels / 50;
    public const int OutRate = 16000;
    public const int SpokenTags = spokenTags;
    public const int StaleAfter = 14;
    public static Func<string?>? Status;
    public static Func<IReadOnlyCollection<string>?>? Members { get; set; }
    public static IReadOnlyList<string> UrgentSet => urgentWords;
    public static readonly AsyncLocal<VoiceTurn?> Turn = new();
    public static readonly byte[] Silence = [0xf8, 0xff, 0xfe];
    public static readonly byte[] Marker = [0xfa, 0xfa];
    public static readonly byte[] QuietFrame = new byte[3840];

    public static void Log(IOutput output, params object?[] parts) => output.Print("voice: " + string.Join(" ", parts.Select(Py.Str)));

    public static string Show(Exception e) => e is PyError p ? p.PyRepr : e.GetType().Name + "(" + Py.Repr(e.Message) + ")";

    public static long MsOf(byte[] pcm) => (long)pcm.Length * 1000 / (Rate * Width * Channels);

    public static byte[] ToWav(byte[] pcm, int padMs = 250, double ceiling = 0.7, double boost = 20.0)
    {
        var mono = Audio.ToMono(pcm, Width, 0.5, 0.5);
        mono = Audio.RateCv(mono, Width, 1, Rate, OutRate, null).Data;
        var peak = mono.Length > 0 ? Audio.MaxAbs(mono, Width) : 0;
        if (peak != 0) mono = Audio.Mul(mono, Width, Math.Min(boost, ceiling * 32767 / peak));
        var pad = new byte[OutRate * Width * padMs / 1000];
        return Audio.Wav([.. pad, .. mono, .. pad], 1, Width, OutRate);
    }

    public static Tape? MakeTape(Env env, Func<double>? clock = null, IOutput? output = null)
    {
        if (env.Get("VOICE_DEBUG") != "1") return null;
        return new Tape(env.Or("VOICE_DEBUG_DIR", "/srv/cinder/tmp/voice-debug"), clock: clock, output: output);
    }
}

public sealed class Every(double gap, Func<double> clock)
{
    public double Gap { get; set; } = gap;
    public double? Last { get; set; }

    public bool Ready()
    {
        var now = clock();
        if (Last == null || now - Last >= Gap)
        {
            Last = now;
            return true;
        }
        return false;
    }
}

public sealed class Segmenter
{
    public sealed class State
    {
        public string Name = "";
        public List<byte> Buf = new();
        public int Pre;
        public double Last;
    }

    public Segmenter(int threshold = 500, int silenceMs = 550, int minMs = 300, int maxMs = 30000, int prerollMs = 300)
    {
        Threshold = threshold;
        Silence = silenceMs / 1000.0;
        MinBytes = MsToBytes(minMs);
        MaxBytes = MsToBytes(maxMs);
        Preroll = MsToBytes(prerollMs);
    }

    public int Threshold { get; set; }
    public double Silence { get; set; }
    public long MinBytes { get; set; }
    public long MaxBytes { get; set; }
    public long Preroll { get; set; }
    public OrderedDictionary<long, State> Users { get; } = new();
    public Dictionary<long, List<byte>> Tails { get; } = new();

    public static long MsToBytes(double ms) => (long)(Voice.Rate * Voice.Width * Voice.Channels * ms / 1000);

    public bool Feed(long userId, string name, byte[] pcm, double now)
    {
        var loud = Loud(pcm);
        var started = false;
        if (!Users.TryGetValue(userId, out var state))
        {
            if (!loud)
            {
                if (Preroll != 0)
                {
                    if (!Tails.TryGetValue(userId, out var t)) Tails[userId] = t = new List<byte>();
                    t.AddRange(pcm);
                    var cut = (int)Math.Max(0, t.Count - Preroll);
                    t.RemoveRange(0, Math.Min(cut, t.Count));
                }
                return false;
            }
            var tail = Tails.Remove(userId, out var had) ? had : new List<byte>();
            state = new State { Name = name, Buf = new List<byte>(tail), Pre = tail.Count, Last = now };
            Users[userId] = state;
            started = true;
        }
        state.Buf.AddRange(pcm);
        if (loud) state.Last = now;
        return started;
    }

    public bool Speaking() => Users.Count > 0;

    public bool Loud(byte[] pcm) => Audio.Rms(pcm, Voice.Width) >= Threshold;

    public List<(long UserId, string Name, byte[] Pcm)> Poll(double now)
    {
        var done = new List<(long, string, byte[])>();
        foreach (var (userId, state) in Users.ToList())
        {
            var quiet = now - state.Last >= Silence;
            if (quiet || state.Buf.Count >= MaxBytes)
            {
                Users.Remove(userId);
                if (state.Buf.Count - state.Pre >= MinBytes) done.Add((userId, state.Name, state.Buf.ToArray()));
            }
        }
        return done;
    }

    public void Clear()
    {
        Users.Clear();
        Tails.Clear();
    }
}

public sealed class Tape(string folder, int keep = 8, Func<double>? clock = null, IOutput? output = null, IFileSystem? files = null)
{
    static readonly PyRegex unsafeName = Py.Re(@"[^\w-]+");

    public string Folder { get; } = folder;
    public int Keep { get; } = keep;
    readonly Func<double> clock = clock ?? SystemClock.Instance.Time;
    readonly IOutput output = output ?? ConsoleOutput.Instance;
    readonly IFileSystem files = files ?? RealFileSystem.Instance;

    public string? Save(string name, byte[] wav, string? text)
    {
        try
        {
            files.MakeDirs(Folder);
            var stem = Py.F("%d-%s", (long)(clock() * 1000), Py.Head(unsafeName.Sub("_", name), 24));
            var path = Path.Join(Folder, stem);
            files.WriteBytes(path + ".wav", wav);
            files.WriteText(path + ".txt", text ?? "");
            var stems = files.List(Folder).Where(f => f.EndsWith(".wav", StringComparison.Ordinal) || f.EndsWith(".txt", StringComparison.Ordinal))
                .Select(f => Py.RSplit(f, ".", 1)[0]).Distinct().Order(Py.Ordinal).ToList();
            var drop = Keep == 0 ? 0 : Math.Max(0, stems.Count - Keep);
            foreach (var old in stems.Take(drop))
            {
                foreach (var ext in new[] { ".wav", ".txt" })
                {
                    try
                    {
                        files.Delete(Path.Join(Folder, old + ext));
                    }
                    catch (PyError e) when (e.PyName == "FileNotFoundError")
                    {
                    }
                }
            }
            return path + ".wav";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException || e is PyError { PyName: "FileNotFoundError" or "OSError" or "PermissionError" })
        {
            Voice.Log(output, Py.F("couldn't save debug wav: %s", Voice.Show(e)));
            return null;
        }
    }
}

public sealed partial class VoiceManager : IVoice
{
    readonly Platform platform;
    readonly AsyncLock speakLock = new();
    readonly Func<double> clock;
    VoiceListener? listener;
    CancellationTokenSource? listening;
    Dictionary<string, long> counts = new();

    public VoiceManager(Platform platform, ITtsClient? tts = null, IWhisperClient? whisper = null, IGpu? gpu = null, VoiceConnector? connector = null, double stubborn = 0.65, Func<double>? rng = null,
        Func<double>? clock = null, Segmenter? segmenter = null, double tick = 0.1, int bargeMs = 900, int graceMs = 400, int gapMs = 300,
        int holdMs = 4000, double recentS = 12, Tape? tape = null, int gapAfterMs = 700, int shortMs = 1200, int maxReplies = 7, double windowS = 60, bool tapeOff = false)
    {
        this.platform = platform;
        Tts = tts;
        Whisper = whisper;
        Gpu = gpu;
        Connector = connector;
        Stubborn = stubborn;
        Voice.Status = StatusNote;
        Rng = rng ?? platform.Random.Random;
        this.clock = clock ?? platform.Clock.Monotonic;
        Segmenter = segmenter ?? new Segmenter(silenceMs: (int)Py.ParseFloat(platform.Env.Or("VOICE_SILENCE_MS", "550")));
        Tick = tick;
        Report = new Every(5, this.clock);
        BargeMs = bargeMs;
        Grace = graceMs / 1000.0;
        Gap = gapMs / 1000.0;
        Hold = holdMs / 1000.0;
        Recent = recentS;
        GapAfter = gapAfterMs / 1000.0;
        ShortMs = shortMs;
        MaxReplies = maxReplies;
        Window = windowS;
        Tape = tapeOff ? null : tape ?? Voice.MakeTape(platform.Env, platform.Clock.Time, platform.Out);
    }

    public ITtsClient? Tts { get; set; }
    public VoiceOverride? Tune { get; set; }
    public Func<bool> SelfVoice { get; set; } = () => true;

    public string? ChangeVoice(double? pitch, double? speed, bool reset)
    {
        if (Tune == null) return null;
        if (!reset && (pitch != null || speed != null) && !SelfVoice()) return "changing my own voice is switched off";
        return Tune.Set(pitch, speed, reset);
    }
    public IWhisperClient? Whisper { get; set; }
    public IGpu? Gpu { get; set; }
    public VoiceConnector? Connector { get; set; }

    public Func<long, long?>? Finder { get; set; }
    public Func<long, string?>? Refuse { get; set; }
    public double Stubborn { get; set; }
    public Func<double> Rng { get; set; }
    public Segmenter Segmenter { get; set; }
    public double Tick { get; set; }
    public long? ChannelId { get; private set; }
    public IVoiceLink? Link { get; private set; }
    public bool Talking { get; private set; }
    public string? NowSaying { get; private set; }
    public string? LastLine { get; private set; }
    public double SaidAt { get; private set; }

    public string? StatusNote()
    {
        var now = clock();
        if (NowSaying != null) return Py.F("Right now you are speaking out loud: %r (you started %d seconds ago). If they are replying to something you are still saying, answer their reply and don't repeat what you were saying.", Py.Head(NowSaying, 160), (long)Math.Max(0, now - SaidAt));
        if (LastLine != null && LastSpoke > double.NegativeInfinity) return Py.F("You are not speaking right now. You finished your last spoken line %d seconds ago: %r.", (long)Math.Max(0, now - LastSpoke), Py.Head(LastLine, 160));
        return "You are not speaking right now and haven't said anything out loud yet.";
    }
    public bool StubbornNow { get; set; }
    public Task? Listening => listenTask;
    Task? listenTask;
    public IReadOnlyDictionary<string, long> Counts => counts;
    public IReadOnlyDictionary<string, long> PacketCounts => counts;
    public JsonObject? DaveInfo => Link?.Dave?.Info();
    public Every Report { get; }
    public double BargeMs { get; set; }
    public double Grace { get; set; }
    public double Gap { get; set; }
    public double Hold { get; set; }
    public double Recent { get; set; }
    public double GapAfter { get; set; }
    public double ShortMs { get; set; }
    public int MaxReplies { get; set; }
    public double Window { get; set; }
    public List<double> Replies { get; set; } = new();
    public VoiceQueue Queue { get; } = new();
    public long? Answered { get; set; }
    public double Attention { get; set; } = 8;
    public Dictionary<long, double> NamedAt { get; } = new();
    public Dictionary<long, int> Junked { get; } = new();
    public long OwnerId { get; set; }
    public Func<IReadOnlyCollection<string>>? Others { get; set; }
    public Dictionary<string, long> Tickets { get; } = new();
    bool pumping;
    public double LastLoud { get; set; } = double.NegativeInfinity;
    public Dictionary<long, (double Total, double Last)> Voiced { get; } = new();
    public double StartedAt { get; set; }
    public Func<long, string?>? Namer { get; set; }
    public Func<int>? Crowd { get; set; }
    public Tape? Tape { get; set; }
    public double LastSpoke { get; set; } = double.NegativeInfinity;
    public long Seq { get; set; }
    public long Latest { get; set; }
    public Dictionary<string, long> LatestBy { get; set; } = new();
    public long Ticket { get; set; }
    public bool Cut { get; set; }
    public Action<string, string, JsonObject> Record { get; set; } = WebMod.RecordEvent;

    public bool Connected => ChannelId != null;

    public IOutput Output => platform.Out;

    void Log(params object?[] parts) => Voice.Log(platform.Out, parts);

    public void SetListener(VoiceListener callback) => listener = callback;

    public async Task JoinVc(long channelId)
    {
        if (Connector == null) throw new VoiceUnavailable("voice isn't wired up");
        if (Finder != null) channelId = Finder(channelId) ?? throw new NoVoiceChannel(channelId);
        if (Refuse?.Invoke(channelId) is { } why) throw new VoiceUnavailable(why);
        if (Connected) await LeaveVc(Py.F("switching to %s", channelId));
        counts.Clear();
        Report.Last = null;
        Link = await Connector(channelId, OnPcm);
        ChannelId = channelId;
        var mine = Link;
        mine.WatchDrop(() =>
        {
            if (ReferenceEquals(Link, mine)) _ = Aio.Spawn(() => Rejoin(mine, channelId));
        });
        listening = new CancellationTokenSource();
        var token = listening.Token;
        listenTask = Aio.Spawn(() => ListenLoop(token));
    }

    async Task Rejoin(IVoiceLink dead, long channelId)
    {
        Log("voice connection dropped, rejoining");
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            await platform.Clock.Sleep(3 * attempt);
            if (!ReferenceEquals(Link, dead) && Connected) return;
            try
            {
                if (Connected) await LeaveVc("connection dropped");
                await JoinVc(channelId);
                Log("rejoined the voice channel");
                return;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Log(Py.F("rejoin try %d failed: %s", attempt, Voice.Show(e)));
            }
        }
    }

    public async Task LeaveVc(string reason = "asked")
    {
        if (!Connected) throw new VoiceUnavailable("not in a voice channel");
        Log(Py.F("leaving %s (%s)", ChannelId, reason));
        if (listening != null)
        {
            listening.Cancel();
            listening = null;
            listenTask = null;
        }
        var link = Link!;
        Link = null;
        ChannelId = null;
        Segmenter.Clear();
        Queue.Clear();
        Answered = null;
        NamedAt.Clear();
        Junked.Clear();
        await link.Stop();
        await link.Disconnect();
    }

    public void OnPcm(long userId, string name, byte[] pcm)
    {
        counts[name] = counts.GetValueOrDefault(name) + 1;
        var now = clock();
        if (Segmenter.Feed(userId, name, pcm, now)) Avatar.Listening(name);
        if (Segmenter.Loud(pcm) && !Noisy(userId)) LastLoud = now;
        if (Talking) Barge(userId, name, pcm, now);
    }

    public void ShutUp()
    {
        Cut = true;
        var link = Link ?? throw new PyError("AttributeError", "'NoneType' object has no attribute 'stop'");
        _ = Aio.Spawn(() => link.Stop());
    }

    public void Barge(long userId, string name, byte[] pcm, double now)
    {
        if (StubbornNow || now - StartedAt < Grace || !Segmenter.Loud(pcm) || Noisy(userId)) return;
        var (total, last) = Voiced.TryGetValue(userId, out var v) ? v : (0.0, now);
        if (now - last > Gap) total = 0;
        total += pcm.Length * 1000.0 / (Voice.Rate * Voice.Width * Voice.Channels);
        Voiced[userId] = (total, now);
        if (total < BargeMs) return;
        Voiced.Clear();
        if (Rng() < Stubborn)
        {
            StubbornNow = true;
            Log(Py.F("%s talked over me for %d ms, staying stubborn", name, total));
        }
        else
        {
            Log(Py.F("%s talked over me for %d ms, shutting up", name, total));
            ShutUp();
        }
    }

    public void FlushCounts()
    {
        if (counts.Count == 0 || !Report.Ready()) return;
        var parts = counts.OrderBy(kv => kv.Key, Py.Ordinal).Select(kv => Py.F("%s=%d", kv.Key, kv.Value)).ToList();
        var dave = Link?.Dave;
        if (dave != null) parts.Add(dave.Line());
        Log("packets", string.Join(" ", parts));
        var snapshot = new JsonObject();
        foreach (var (k, n) in counts) snapshot[k] = n;
        Record("packets", "", new JsonObject { ["counts"] = snapshot });
        counts.Clear();
    }

    public int Humans()
    {
        try
        {
            return Crowd != null ? Crowd() : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    public bool Stale(VoiceTurn? turn) => StaleWhy(turn) != null;

    public string? StaleWhy(VoiceTurn? turn)
    {
        if (turn == null) return null;
        if (turn.Seq < LatestBy.GetValueOrDefault(turn.Name)) return Py.F("%s said something newer to me", turn.Name);
        var age = clock() - (turn.Picked ?? turn.Heard);
        return age > Voice.StaleAfter ? Py.F("older than %ds", (long)Voice.StaleAfter) : null;
    }

    public bool Noisy(long userId) => Junked.GetValueOrDefault(userId) >= 3;

    public bool Busy()
    {
        var now = clock();
        Replies = Replies.Where(t => now - t < Window).ToList();
        return Replies.Count >= MaxReplies;
    }

    public async Task HoldForQuiet()
    {
        var n = Math.Max(1, (long)(Hold / Tick));
        for (var i = 0; i < n; i++)
        {
            if (!Segmenter.Users.Keys.Any(u => !Noisy(u)) && clock() - LastLoud >= GapAfter) return;
            await platform.Clock.Sleep(Tick);
        }
    }

    public async Task Speak(string text)
    {
        if (!Connected) throw new VoiceUnavailable("not in a voice channel");
        if (Tts == null) throw new VoiceUnavailable("no tts service");
        var tts = Tts;
        var turn = Voice.Turn.Value;
        if (turn != null) turn.Asked = clock();
        var parts = Voice.Sentences(Voice.Speakable(text, Namer));
        if (parts.Count == 0)
        {
            Log("nothing speakable, skipping");
            return;
        }
        var key = turn?.Name ?? "";
        var mine = Tickets[key] = Tickets.GetValueOrDefault(key) + 1;
        if (turn == null) Ticket = mine;
        using (await speakLock.Hold())
        {
            if (mine != Tickets[key])
            {
                Log(turn == null ? "dropped: a newer reply is waiting" : Py.F("dropped: a newer reply to %s is waiting", turn.Name));
                return;
            }
            if (StaleWhy(turn) is { } why)
            {
                Log(Py.F("dropped: reply to %s, %s", turn!.Name, why));
                return;
            }
            await HoldForQuiet();
            if (StaleWhy(turn) is { } late)
            {
                Log(Py.F("dropped: reply to %s went stale while waiting, %s", turn!.Name, late));
                return;
            }
            NowSaying = text;
            SaidAt = clock();
            if (turn != null)
            {
                turn.Held = clock();
                if (turn.User is { } who) Answered = who;
            }
            if (Gpu != null) await Gpu.Ensure("tts");
            Cut = false;
            Log(Py.F("tts start, %d chars in %d parts", parts.Sum(Py.Len), parts.Count));
            var tune = Tune?.Next();
            (Task<byte[]> Task, CancellationTokenSource Cts)? pending = Fetch(tts, parts[0], tune);
            try
            {
                for (var i = 0; i < parts.Count; i++)
                {
                    var wav = await pending!.Value.Task;
                    pending = i + 1 < parts.Count ? Fetch(tts, parts[i + 1], tune) : null;
                    if (i == 0)
                    {
                        Log(Py.F("tts done, %d bytes", wav.Length));
                        Timing(turn);
                        Replies.Add(clock());
                    }
                    if (Cut || !Connected) break;
                    Avatar.Speaking(wav, parts[i]);
                    await Play(wav);
                    if (Cut) break;
                }
            }
            finally
            {
                pending?.Cts.Cancel();
                LastSpoke = clock();
                if (NowSaying != null) LastLine = NowSaying;
                NowSaying = null;
                Avatar.Done();
            }
        }
    }

    static (Task<byte[]>, CancellationTokenSource) Fetch(ITtsClient tts, string part, JsonObject? tune)
    {
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        return (Aio.Spawn(() => tts.Speak(part, tune, token)), cts);
    }

    public void Timing(VoiceTurn? turn)
    {
        if (turn == null) return;
        var now = clock();
        var asked = turn.Asked ?? now;
        var picked = turn.Picked ?? turn.Heard;
        var held = turn.Held ?? asked;
        Record("turn", "", new JsonObject
        {
            ["name"] = turn.Name,
            ["cut"] = turn.Cut - turn.End,
            ["whisper"] = turn.Heard - turn.Cut,
            ["queue"] = picked - turn.Heard,
            ["brain"] = asked - picked,
            ["hold"] = held - asked,
            ["tts"] = now - held,
            ["total"] = now - turn.End,
        });
        Log(Py.F("turn %s: speech end->cut %.2fs, whisper %.2fs, queue %.2fs, brain %.2fs, hold %.2fs, tts %.2fs, total %.2fs",
            turn.Name, turn.Cut - turn.End, turn.Heard - turn.Cut, picked - turn.Heard, asked - picked, held - asked, now - held, now - turn.End));
    }

    public async Task Play(byte[] wav)
    {
        var path = Path.Join(Path.GetTempPath(), "tmp" + Guid.NewGuid().ToString("N")[..8] + ".wav");
        try
        {
            platform.Files.WriteBytes(path, wav);
            Talking = true;
            StubbornNow = false;
            Voiced.Clear();
            StartedAt = clock();
            LastSpoke = StartedAt;
            Log("playing");
            await Link!.Play(path);
            Log("done playing");
        }
        finally
        {
            Talking = false;
            StubbornNow = false;
            platform.Files.Delete(path);
        }
    }

    public async Task Handle(long userId, string name, byte[] pcm, double? end = null)
    {
        if (Whisper == null || listener == null) return;
        var seq = ++Seq;
        var cut = clock();
        if (Gpu != null) await Gpu.Ensure("whisper");
        var wav = Voice.ToWav(pcm);
        var text = await Whisper.Transcribe(wav);
        var heard = clock();
        Log(Py.F("whisper heard %s: %r (%.2fs)", name, text, heard - cut));
        Record("heard", text, new JsonObject { ["name"] = name, ["ms"] = (long)pcm.Length * 1000 / (Voice.Rate * Voice.Width * Voice.Channels), ["whisper_ms"] = (long)((heard - cut) * 1000) });
        Tape?.Save(name, wav, text);
        if (Voice.Junk(text) is { } junk)
        {
            Junked[userId] = Junked.GetValueOrDefault(userId) + 1;
            if (!string.IsNullOrEmpty(text) || Junked[userId] == 3) Log(Py.F("dropped: %s from %s %r%s", junk, name, text ?? "", Noisy(userId) ? ", treating them as background noise" : ""));
            return;
        }
        Junked.Remove(userId);
        if (Talking && Voice.Hurry(text) && ((OwnerId != 0 && userId == OwnerId) || Rng() >= 0.5))
        {
            Log(Py.F("%s said something urgent, shutting up", name));
            Cut = true;
            await Link!.Stop();
        }
        var humans = Humans();
        var small = 0 < humans && humans <= 2;
        var (directed, why) = Directed(userId, text, Voice.MsOf(pcm), heard, humans);
        var turn = new VoiceTurn { Seq = seq, Name = name, User = userId, End = end ?? cut, Cut = cut, Heard = heard, Text = text, Directed = directed, Small = small };
        if (!directed)
        {
            Log(Py.F("%s isn't talking to me (%s), just listening", name, why));
            Voice.Turn.Value = turn;
            await listener(userId, name, text, false, small, true);
            return;
        }
        Latest = Math.Max(Latest, seq);
        if (text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 3 || text.Contains('?')) LatestBy[name] = Math.Max(LatestBy.GetValueOrDefault(name), seq);
        var dropped = new List<(VoiceTurn Turn, string Why)>();
        var fresh = Queue.Add(turn, dropped);
        Log(fresh ? Py.F("%s is talking to me (%s), %d waiting", name, why, Queue.Count) : Py.F("%s is talking to me (%s), added to their waiting line", name, why));
        foreach (var (t, w) in dropped) Log(Py.F("dropped: %s's line %r, %s", t.Name, Py.Head(t.Text, 60), w));
        await Pump();
    }

    readonly Dictionary<long, double> spoke = [];

    public static double FollowUp { get; set; } = 25;

    static readonly PyRegex Asking = Py.Re(@"\?\s*$|^\s*(who|what|why|how|when|where|which|can|could|do|does|did|is|are|am|will|would|should|isn't|aren't|wanna|want)\b", PyReFlags.I);

    public static bool AskedQuestion(string text) => Asking.Match(text ?? "") != null;

    public (bool Directed, string Why) Directed(long userId, string text, long ms, double heard, int humans)
    {
        var talkedOver = spoke.Any(kv => kv.Key != userId && kv.Value > LastSpoke);
        spoke[userId] = heard;
        var (aim, how) = NameUse.Read(text, owner: OwnerId != 0 && userId == OwnerId, others: Others?.Invoke());
        if (aim == Aim.Called)
        {
            NamedAt[userId] = heard;
            return (true, "named, " + how);
        }
        if (aim == Aim.About) return (false, "talking about me, " + how);
        var busy = Busy();
        var words = Voice.WordCount(text);
        if (busy) return (false, "too many replies this minute");
        if (words < 2 || ms < ShortMs || Voice.Confused(text)) return (false, ms < ShortMs || words < 2 ? "short" : "not for me");
        if (humans == 1) return (true, "only one here");
        if (NamedAt.TryGetValue(userId, out var named) && heard - named < Attention) return (true, "just called me");
        if (heard - LastSpoke < Math.Min(Recent, 7) && Answered == userId && !talkedOver) return (true, "answering me");
        if (heard - LastSpoke < FollowUp && Answered == userId && !talkedOver && words >= 3) return (true, "following up with me");
        var owner = OwnerId != 0 && userId == OwnerId;
        if (owner && words >= 4 && AskedQuestion(text) && !spoke.Any(kv => kv.Key != userId && heard - kv.Value < 4)) return (true, "owner asked, nobody else is talking");
        return (false, "not for me");
    }

    public async Task Pump()
    {
        if (pumping) return;
        pumping = true;
        try
        {
            while (Connected && listener != null)
            {
                var dropped = new List<(VoiceTurn Turn, string Why)>();
                var turn = Queue.Take(clock(), dropped);
                foreach (var (t, w) in dropped) Log(Py.F("dropped: %s's line %r, %s", t.Name, Py.Head(t.Text, 60), w));
                if (turn == null) break;
                turn.Picked = clock();
                Voice.Turn.Value = turn;
                try
                {
                    await listener(turn.User ?? 0, turn.Name, turn.Text, true, turn.Small, false);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Log(Py.F("turn for %s failed: %s", turn.Name, Voice.Show(e)));
                }
                Log(Py.F("brain done for %s: queue %.2fs, brain %.2fs%s", turn.Name, turn.Picked - turn.Heard, clock() - turn.Picked!.Value, turn.Brief ? ", brief" : ""));
            }
        }
        finally
        {
            pumping = false;
        }
    }

    public async Task ListenLoop(CancellationToken ct = default)
    {
        try
        {
            while (Connected)
            {
                await platform.Clock.Sleep(Tick, ct);
                ct.ThrowIfCancellationRequested();
                FlushCounts();
                var now = clock();
                foreach (var (userId, name, pcm) in Segmenter.Poll(now))
                {
                    Log(Py.F("utterance from %s, %d ms", name, Voice.MsOf(pcm)));
                    var end = now - Segmenter.Silence;
                    _ = Aio.Spawn(() => SafeHandle(userId, name, pcm, end));
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task SafeHandle(long userId, string name, byte[] pcm, double? end = null)
    {
        try
        {
            await Handle(userId, name, pcm, end);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log(Py.F("utterance failed: %s", Voice.Show(e)));
        }
    }
}
