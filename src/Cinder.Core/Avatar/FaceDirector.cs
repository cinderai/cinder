using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed class FaceDirector(AvatarBus bus)
{
    sealed record Beat(double At, Feeling Feel, double Ms, bool Hard);

    readonly object gate = new();
    readonly List<Beat> plan = new();
    readonly LinkedList<string> log = new();
    CancellationTokenSource? stopping;
    Task? runner;
    string? shown;
    int level;
    double since = -1e9;
    double until = -1e9;
    double lastEmit = -1e9;
    double listenUntil = -1e9;
    bool thinking;
    int? sendingLevel;
    (Feeling Feel, double Hold, double Keep)? waiting;
    List<(HashSet<string> Words, Feeling Feel)> hints = new();
    double hintsUntil = -1e9;
    double nextIdle = double.NaN;

    public AvatarBus Bus { get; } = bus;
    public IRandom Rng { get; set; } = new PyRandom(FaceRules.Seed);
    public Func<double, int> Hour { get; set; } = now => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)(now * 1000)), CinderCore.Zone).Hour;

    public List<string> Log()
    {
        lock (gate) return log.ToList();
    }

    public int Planned()
    {
        lock (gate) return plan.Count;
    }

    public string? Showing()
    {
        lock (gate) return Current(Bus.Clock());
    }

    string? Current(double now) => shown != null && now < until ? shown : null;

    string Base() => Bus.Mood != null && Avatar.MoodFace.TryGetValue(Bus.Mood, out var f) ? f : "neutral";

    bool Speaking(double now) => now < Bus.Until;

    void Note(double now, string what)
    {
        log.AddLast(Py.F("%.2f %s", now, what));
        while (log.Count > 40) log.RemoveFirst();
    }

    public void Saw(JsonObject ev)
    {
        lock (gate)
        {
            var now = Bus.Clock();
            switch ((string?)ev["type"])
            {
                case "emotion":
                    var emotion = (string)ev["emotion"]!;
                    lastEmit = now;
                    if (emotion == "neutral")
                    {
                        shown = null;
                        until = now;
                        break;
                    }
                    shown = emotion;
                    since = now;
                    until = now + (long)ev["ms"]! / 1000.0;
                    level = sendingLevel ?? 3;
                    break;
                case "speak":
                    thinking = false;
                    listenUntil = now;
                    var face = (string)ev["emotion"]!;
                    if (face == "neutral") break;
                    var env = ((JsonArray)ev["env"]!).Count;
                    var end = (long)ev["start_ms"]! / 1000.0 + (double)env / Avatar.Hz + FaceRules.SpeechTail;
                    if (face != shown || now >= until) since = now;
                    shown = face;
                    until = Math.Max(now, end);
                    level = sendingLevel ?? 2;
                    lastEmit = now;
                    break;
                case "idle":
                    thinking = false;
                    plan.Clear();
                    waiting = null;
                    break;
                case "thinking":
                    thinking = true;
                    break;
                case "listening":
                    listenUntil = now + FaceRules.ListenFor;
                    break;
            }
        }
    }

    bool Emit(string emotion, int lvl, double ms, double now, string why, bool idle = false)
    {
        sendingLevel = lvl;
        try
        {
            Avatar.Send("emotion", Bus, new JsonObject { ["emotion"] = emotion, ["ms"] = (long)Math.Round(Math.Max(500, Math.Min(15000, ms))) });
        }
        finally
        {
            sendingLevel = null;
        }
        if (idle) since = now - FaceRules.MinHold;
        if (lvl >= 3 && FaceRules.Emote.TryGetValue(emotion, out var kind)) Avatar.Send("emote", Bus, new JsonObject { ["kind"] = kind });
        Note(now, Py.F("%s %s L%d %dms %s", idle ? "idle" : "show", emotion, lvl, (long)ms, why));
        return true;
    }

    bool Offer(Feeling f, double hold, double now, string src)
    {
        if (!f.Some) return false;
        if (Bus.Pinned() != null)
        {
            Note(now, "pinned, skip " + f.Emotion);
            return false;
        }
        var cur = Current(now);
        if (cur == null && f.Emotion == Base() && f.Level < 2) return false;
        if (cur == f.Emotion)
        {
            if (now - lastEmit < FaceRules.SameGap && f.Level <= level) return false;
            return Emit(f.Emotion, Math.Max(f.Level, level), hold * 1000, now, src + " again " + f.Why);
        }
        if (cur != null && now - since < FaceRules.MinHold && f.Level < level + FaceRules.BreakThrough)
        {
            waiting = (f, hold, now + FaceRules.WaitKeep);
            Note(now, Py.F("hold %s, wait %s", cur, f.Emotion));
            return false;
        }
        return Emit(f.Emotion, f.Level, hold * 1000, now, src + " " + f.Why);
    }

    public string Speech(string text, long startMs, double seconds, string fallback)
    {
        lock (gate)
        {
            var now = Bus.Clock();
            plan.Clear();
            waiting = null;
            var parts = FaceRead.Sentences(text);
            var feels = parts.Select(p => Hinted(FaceRead.Read(p.Text, Bus.Mood), p.Text, now)).ToList();
            var first = feels[0];
            var emotion = first.Some ? first.Emotion : fallback;
            var cur = Current(now);
            if (cur != null && cur != emotion && now - since < FaceRules.MinHold && first.Level < level + FaceRules.BreakThrough && Bus.Pinned() == null)
            {
                Note(now, Py.F("speak holds %s over %s", cur, emotion));
                emotion = cur;
            }
            var start = startMs / 1000.0;
            var end = start + seconds;
            var total = Math.Max(1, text.Length);
            var prev = emotion;
            var changed = Math.Max(now, start);
            for (var i = 1; i < parts.Count; i++)
            {
                var f = feels[i];
                var want = f.Some ? f.Emotion : "neutral";
                if (want == prev || want == "neutral" && prev == Base()) continue;
                var at = Math.Max(start + seconds * parts[i].Start / total, changed + FaceRules.MinHold);
                if (at >= end - FaceRules.SpeechEndGap) break;
                plan.Add(new Beat(at, f.Some ? f : new Feeling("neutral", 1, 0, "calm"), (end - at + FaceRules.SpeechTail) * 1000, true));
                prev = want;
                changed = at;
            }
            Note(now, Py.F("speak %s L%d, %d beats, %s", emotion, first.Level, plan.Count, first.Why));
            return emotion;
        }
    }

    public void Reply(string text)
    {
        lock (gate)
        {
            var now = Bus.Clock();
            var parts = FaceRead.Sentences(text);
            var feels = parts.Select(p => FaceRead.Read(p.Text, Bus.Mood)).ToList();
            plan.RemoveAll(b => !b.Hard);
            var at = now;
            string? prev = null;
            for (var i = 0; i < parts.Count; i++)
            {
                var f = feels[i];
                var read = Math.Max(FaceRules.ReadMin, parts[i].Text.Trim().Length * FaceRules.ReadPerChar);
                if (f.Some && f.Emotion != prev)
                {
                    var hold = Math.Max(read, FaceRules.HoldFor[f.Level]);
                    if (i == 0) Offer(f, hold, now, "reply");
                    else plan.Add(new Beat(at, f, hold * 1000, false));
                    prev = f.Emotion;
                }
                at += read;
            }
            plan.Sort((a, b) => a.At.CompareTo(b.At));
        }
    }

    public void Hear(string text, string who, bool voice)
    {
        lock (gate)
        {
            var now = Bus.Clock();
            var heard = FaceRead.Hear(text);
            if (!voice && who.Length > 0 && !Speaking(now)) Avatar.Listening(who, Bus);
            var f = heard.Face;
            if (!f.Some) return;
            if (Speaking(now) && f.Level < 3) return;
            var hold = heard.Loud && f.Emotion == "surprised" && f.Level == 1 ? FaceRules.LoudBlipMs / 1000 : FaceRules.HearFor[f.Level];
            Offer(f, hold, now, "hear");
        }
    }

    Feeling Hinted(Feeling read, string part, double now)
    {
        if (now > hintsUntil || hints.Count == 0) return read;
        var words = FaceRead.WordSet(part);
        if (words.Count == 0) return read;
        var best = Feeling.None;
        var overlap = 0.0;
        foreach (var (have, feel) in hints)
        {
            var share = (double)words.Count(have.Contains) / words.Count;
            if (share > overlap)
            {
                overlap = share;
                best = feel;
            }
        }
        if (overlap < FaceRules.HintOverlap || !best.Some) return read;
        return !read.Some || best.Score > read.Score ? best with { Why = "hint " + best.Why } : read;
    }

    public void Sent(string text, bool voice)
    {
        if (voice)
            lock (gate)
            {
                hints = FaceRead.Sentences(FaceRead.Strip(text)).Select(p => (FaceRead.WordSet(p.Text), FaceRead.Read(p.Text, Bus.Mood))).ToList();
                hintsUntil = Bus.Clock() + FaceRules.HintKeep;
            }
        var marked = FaceRead.Marker(text);
        if (marked != null)
        {
            Avatar.Express(marked, voice ? 15 : 10, Bus);
            lock (gate) Note(Bus.Clock(), "marker " + marked);
            return;
        }
        if (!voice) Reply(text);
    }

    public void Tick()
    {
        lock (gate)
        {
            var now = Bus.Clock();
            while (plan.Count > 0 && plan[0].At <= now)
            {
                var beat = plan[0];
                plan.RemoveAt(0);
                if (Bus.Pinned() != null) continue;
                if (beat.Hard) Emit(beat.Feel.Emotion, beat.Feel.Level, beat.Ms, now, "beat " + beat.Feel.Why);
                else Offer(beat.Feel, beat.Ms / 1000, now, "reply");
            }
            if (waiting is { } w)
            {
                if (now > w.Keep) waiting = null;
                else if (Current(now) == null || now - since >= FaceRules.MinHold)
                {
                    waiting = null;
                    Offer(w.Feel, w.Hold, now, "late");
                }
            }
            Idle(now);
        }
    }

    void Idle(double now)
    {
        if (!Bus.Live())
        {
            nextIdle = double.NaN;
            return;
        }
        var mood = Bus.Mood ?? "";
        var pace = FaceRules.IdlePace.GetValueOrDefault(mood, 1.0);
        if (double.IsNaN(nextIdle)) nextIdle = now + Rng.Uniform(FaceRules.IdleMin, FaceRules.IdleMax) * pace;
        var busy = Speaking(now) || thinking || now < listenUntil || Current(now) != null || Bus.Pinned() != null || plan.Count > 0 || waiting != null;
        if (busy)
        {
            nextIdle = Math.Max(nextIdle, now + FaceRules.IdleAfterBusy);
            return;
        }
        if (now < nextIdle) return;
        var face = Base();
        string? pick;
        double ms;
        if (FaceRules.NightHours.Contains(Hour(now)) && face != "sleepy" && Rng.Random() < FaceRules.NightDroop)
        {
            pick = "sleepy";
            ms = FaceRules.NightDroopMs;
        }
        else
        {
            var choices = (FaceRules.Idle.GetValueOrDefault(mood) ?? FaceRules.Idle[""]).Where(c => c.Face != face).ToList();
            pick = null;
            if (choices.Count > 0)
            {
                var roll = Rng.Random() * choices.Sum(c => c.Weight);
                foreach (var (f, wgt) in choices)
                {
                    roll -= wgt;
                    pick = f;
                    if (roll <= 0) break;
                }
            }
            ms = Rng.Uniform(FaceRules.IdleMsMin, FaceRules.IdleMsMax);
        }
        if (pick != null) Emit(pick, 1, ms, now, "idle " + mood, idle: true);
        nextIdle = now + ms / 1000 + Rng.Uniform(FaceRules.IdleMin, FaceRules.IdleMax) * pace;
    }

    public void Start()
    {
        if (runner != null && !runner.IsCompleted) return;
        stopping = new CancellationTokenSource();
        var ct = stopping.Token;
        runner = Aio.Spawn(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(FaceRules.TickSeconds), ct);
                    Tick();
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception err)
                {
                    Avatar.Oops("face", err);
                }
            }
        });
    }

    public async Task Stop()
    {
        stopping?.Cancel();
        if (runner != null)
        {
            try
            {
                await runner;
            }
            catch (OperationCanceledException)
            {
            }
        }
        runner = null;
    }
}
