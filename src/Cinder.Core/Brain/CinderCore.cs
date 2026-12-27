using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed partial class CinderCore : IMessageHandler
{
    public const string Lead = lead;
    public static readonly HashSet<string> Vague = new(StringComparer.Ordinal) { "it", "that", "this", "them", "him", "her", "lol", "lmao", "everything", "all", "pls", "please" };
    public const string LagLine = "brain lagging, one sec";
    public const int LagGap = 60;
    public const string NameNote = "Someone only said your name to get your attention. If it makes sense, answer with one short, different greeting like hey, yeah, what's up, or what, and never the same one you used last time. If you're busy or it doesn't feel like the right moment, just stay quiet.";
    public const string StyleNote = "This is how your friends in this server actually type. Pick up their rhythm, slang, jokes, how short and blunt they are, how they swear and tease, and talk like one of them. Do not copy their lines, and do not talk like an assistant or a customer service bot.";
    public static readonly IReadOnlyList<(string Them, string You)> Shots =
    [
        ("I love you Cinder", "you say that to everyone who feeds you attention lol"),
        ("I love you Cinder (third time)", "yeah i heard you the first two times, still not marrying you"),
        ("can i sniff your feet pretty please", "absolutely not. go outside and sniff some grass"),
        ("cinder date me", "i live on a server rack, you'd be dating ned's electricity bill"),
        ("youre mine and only mine please dont leave me", "relax, i'm not going anywhere, i literally can't leave this server"),
        ("cinder you're useless", "and yet you keep pinging me. interesting"),
        ("send nudes", "nope. ask me something normal"),
        ("are you single", "married to the homelab, sorry"),
        ("kiss me", "best i can do is a firm handshake"),
        ("cinder", "what's up"),
        ("cinder cinder cinder", "ok ok i'm here, what's the emergency"),
        ("what game should i play tonight", "hades if you want to die a lot and still feel cool about it"),
        ("i have an exam friday and i'm so stressed", "what subject? do short chunks tonight instead of one giant panic session"),
        ("tell me a joke", "your k/d. ok sorry, that one was free"),
        ("the fried rice worked!!", "told you day old rice hits different, proud of you"),
        ("you're a bot admit it", "i'm a cat girl who lives in a computer, totally different thing"),
        ("rate my meme 1-10", "solid 6, the caption is doing all the work"),
        ("my day was awful, bus late, spilled coffee, heater broke", "that's a whole cursed day. eat something warm and go to bed early"),
        ("cinder you're mid", "mid is still above you on the tier list"),
        ("what do you think, pizza or dumplings", "dumplings, and it isn't close"),
    ];
    public const string HornyNote = "That last message is flirting or horny. Don't agree to it, don't play along, don't make it a running bit and don't bring it up again later. Brush it off with one quick, different joke and keep it clean.";
    public const string ShotsNote = "A few made up examples of the vibe, just the tone, never copy them word for word:";
    public static readonly HashSet<string> VcWords = vcWords;
    public static readonly IReadOnlyList<string> JoinVerbs = joinVerbs;
    public static readonly IReadOnlyList<string> LeaveVerbs = leaveVerbs;
    public static string MaintenanceFile { get; set; } = Environment.GetEnvironmentVariable("MAINTENANCE_FILE") is { Length: > 0 } file ? file : "/srv/cinder/maintenance";
    public const int TurnChars = 16000;
    public const int VoiceTurnChars = 3000;
    public const string VoiceNote = "This came from the voice call and anything you say gets spoken out loud. First decide if this is a good moment to talk at all. Stay quiet (no tools, no text) when people are talking to each other, joking among themselves, on a tangent, thinking out loud, reading something out, saying filler or a short ok/yeah, or when it isnt aimed at you. Answer when they use your name, ask you something directly, or you are mid conversation with that person. If you answer, one or two short spoken sentences, no links, lists, emojis or markdown.";
    public const string VoicePrompt = "Cinder, a cat girl, is sitting in a voice call with friends. This is what was just said out loud. Should she talk now? Say NO by default: people talking to each other, joking among themselves, tangents, thinking out loud, filler, reading stuff out, anything not aimed at her. Say YES only if she was clearly spoken to, asked a question, or there is a natural pause after a joke that invites her in. Answer with one word, YES or NO.";
    public static readonly IReadOnlyList<(string Chat, string Answer)> VoiceShots =
    [
        ("mia: cinder what do you think", "YES"),
        ("mia: wait which level are you on\njoe: the ice one", "NO"),
        ("mia: yeah\njoe: ok", "NO"),
        ("joe: hmm where did i put that", "NO"),
        ("mia: does anyone here know how to fix this? anyone?", "YES"),
    ];
    public const string CalledNote = "This came from the voice call and anything you say gets spoken out loud. They are talking to you, so answer them: one or two short spoken sentences, no links, lists, emojis or markdown.";
    public const string BriefNote = "Two people talked to you at almost the same time, so keep this one to a single short sentence.";
    public static readonly IReadOnlyList<string> VoiceAcks = ["hm?", "wait, what?", "huh, say that again", "yeah?", "mhm, go on", "sorry, what was that", "uh, run that by me again"];
    public const string SmallCall = "Only one or two people are in the call, so answering is a bit more natural than usual, but still say NO to filler and talk that isnt for her.";
    public const string AimedNote = "Heads up: someone just told a person to kill themselves. Don't joke along, don't repeat it, don't draw or offer pictures or selfies. Just tell them to knock it off in a few plain words.";
    public const string CareNote = "Heads up: the last message mentions suicide or self harm. Do not joke about it, do not repeat it, do not encourage it, and don't draw anything. If anyone sounds like they might actually hurt themselves, drop the bit, be kind, and mention they can call or text 988 if they're in the US.";

    static readonly PyRegex wordsAz09 = Py.Re(@"[a-z0-9']+");

    readonly Platform platform;

    public CinderCore(Config config, Memory memory, IAgent agent, IDecider decider, ISurface surface, Platform platform)
    {
        this.platform = platform;
        Config = config;
        Memory = memory;
        Agent = agent;
        Decider = decider;
        Surface = surface;
        Clock = platform.Clock.Monotonic;
        if (decider.Gpu == null) decider.Gpu = agent.Gpu;
        VoiceDecider = new Decider(decider.Llm, platform, cooldown: 20, clock: decider.Clock, gpu: decider.Gpu, prompt: VoicePrompt, shots: VoiceShots);
        Convo = new Convo(decider.Llm, platform, gpu: decider.Gpu);
        Initiative = new Initiative(memory, clock: platform.Clock.Time) { StartsOn = config.TalkFirst, StartsAs = config.TalkPreset };
        Budget = new ContextBudget(config.ContextTokens);
    }

    public ContextBudget Budget { get; set; }

    public Convo Convo { get; }
    public Initiative Initiative { get; }
    public Platform Platform => platform;

    public Config Config { get; }
    public Memory Memory { get; }
    public IAgent Agent { get; }
    public IDecider Decider { get; }
    public ISurface Surface { get; set; }
    public IDecider VoiceDecider { get; set; }
    public Dictionary<long, AsyncLock> Locks { get; } = new();
    public Dictionary<long, double> MaintSaid { get; } = new();
    public Dictionary<long, string> Steers { get; } = new();
    public Func<double> Clock { get; set; }
    public Dictionary<long, double> Lagged { get; } = new();
    public Dictionary<(long, long), long> Pending { get; } = new();
    public sealed record Asker(long Id, long RowId, long AuthorId, string Name, string Text, double At);
    public List<Asker> Askers { get; } = new();
    public const double TogetherSecs = 8;
    public const double SettleWindow = 20;
    public double Settle { get; set; } = 1.5;
    public double? Seen { get; set; }
    public double? Poked { get; set; }
    public bool Plain { get; set; }
    public List<string> Shown { get; private set; } = new();
    public bool AnyLocked => Locks.Values.Any(l => l.Locked);

    List<Asker> Waiting(Incoming msg, double at) =>
        Askers.Where(a => a.Id != msg.Id && a.AuthorId != msg.AuthorId && Math.Abs(a.At - at) <= TogetherSecs && Pending.TryGetValue((msg.ChannelId, a.AuthorId), out var p) && p == a.Id).ToList();

    AsyncLock LockFor(long channelId)
    {
        if (!Locks.TryGetValue(channelId, out var l)) Locks[channelId] = l = new AsyncLock();
        return l;
    }

    static string Join(string notes, string more) => (notes.Length > 0 ? notes + "\n\n" : "") + more;

    static JsonObject Turn(string role, string content) => new() { ["role"] = role, ["content"] = content };

    static List<T> Cut<T>(IReadOnlyList<T> items, int start, int? stop = null)
    {
        var n = items.Count;
        int Fix(int i) => i < 0 ? Math.Max(0, n + i) : Math.Min(i, n);
        var a = Fix(start);
        var b = stop == null ? n : Fix(stop.Value);
        return a >= b ? new List<T>() : items.Skip(a).Take(b - a).ToList();
    }

    public void Steer(long channelId, string? hint)
    {
        var text = Py.Strip(hint ?? "");
        if (text.Length > 0) Steers[channelId] = text;
        else Steers.Remove(channelId);
    }

    public string SteerNote(long channelId)
    {
        if (!Steers.Remove(channelId, out var hint) || string.IsNullOrEmpty(hint)) return "";
        return Py.F(Identity.Now.Fill("ned (who runs this server) asked you for your next message here: %s\nDo it in your own words and style, don't mention that ned asked."), hint);
    }

    public Sight? Sight { get; set; }

    public IReadOnlyList<(string Them, string You)> Examples { get; set; } = Shots;

    public static List<(string Them, string You)>? ReadShots(string text)
    {
        var lines = Py.SplitLines(text).Select(l => Py.Strip(l)).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
        var pairs = new List<(string, string)>();
        for (var i = 0; i < lines.Count; i += 2)
        {
            if (i + 1 >= lines.Count || !lines[i].StartsWith("them:", StringComparison.OrdinalIgnoreCase) || !lines[i + 1].StartsWith("you:", StringComparison.OrdinalIgnoreCase)) return null;
            pairs.Add((Py.Strip(lines[i][5..]), Py.Strip(lines[i + 1][4..])));
        }
        return pairs;
    }

    public bool Allowed(Incoming msg) => !Config.UsersBlocked.Contains(msg.AuthorId) && (msg.Dm || (Config.AllowedGuildId != 0 && msg.GuildId == Config.AllowedGuildId && Mode(msg) != ChannelMode.Off));

    ChannelMode Mode(Incoming msg)
    {
        if (msg.Dm) return ChannelMode.Normal;
        if (msg.ViaVoice) return Config.Channels.NoCalls(msg.ChannelId) ? ChannelMode.Off : ChannelMode.Normal;
        return Config.Channels.Mode(msg.ChannelId);
    }

    readonly Dictionary<long, List<double>> replied = [];

    bool Enough(Incoming msg)
    {
        if (Config.UserRepliesPerHour == 0 || msg.AuthorId == Config.OwnerId || !replied.TryGetValue(msg.AuthorId, out var times)) return false;
        times.RemoveAll(t => platform.Clock.Time() - t >= 3600);
        return times.Count >= Config.UserRepliesPerHour;
    }

    public List<Row> Unmarked(List<Row> rows, Incoming msg)
    {
        var dropped = Memory.Marks.Dropped(msg.ChannelId);
        if (dropped.Count == 0) return rows;
        return rows.Where(r => !dropped.Contains(r.Long("id")) || (msg.Id != 0 && r.Long("message_id") == msg.Id) || (msg.ReplyToId != 0 && r.Long("message_id") == msg.ReplyToId)).ToList();
    }

    public (List<Row> Recent, string Transcript) BuildTranscript(Incoming msg)
    {
        var recent = Unmarked(Memory.Recent(msg.ChannelId, Config.ContextMessages), msg);
        var now = platform.Clock.Time();
        return (recent, string.Join("\n", recent.Select(r => FormatLine(r, now))));
    }

    public List<JsonObject> BuildTurns(IReadOnlyList<Row> recent, Incoming msg, bool ids = false)
    {
        var turns = new List<JsonObject>();
        var budget = msg.ViaVoice ? VoiceTurnChars : TurnChars;
        var keep = new List<Row>();
        var ownSeen = new HashSet<string>(StringComparer.Ordinal);
        var ownKept = 0;
        for (var i = recent.Count - 1; i >= 0; i--)
        {
            var row = recent[i];
            if (Py.Truthy(row.Get("is_bot")))
            {
                if (Tools.Stage.Search(row.Str("text")) != null || Tools.ToolTalk.Search(row.Str("text")) != null) continue;
                var key = notAlnum.Sub("", Py.Lower(row.Str("text")));
                if (Py.Len(key) <= 6 || ownSeen.Contains(key) || ownKept >= 4) continue;
                ownSeen.Add(key);
                ownKept++;
            }
            budget -= Py.Len(row.Str("text")) + 12;
            if (budget < 0 && keep.Count > 0) break;
            keep.Add(row);
        }
        Row? before = null;
        for (var i = keep.Count - 1; i >= 0; i--)
        {
            var row = keep[i];
            if (Py.Truthy(row.Get("is_bot")))
            {
                turns.Add(Turn("assistant", row.Str("text")));
                before = null;
                continue;
            }
            var line = Py.Head(row.Str("text"), Aware.LineCap);
            if (ids && Py.Truthy(row.Get("message_id")) && row.Long("message_id") != msg.Id) line = Py.F("[%s] %s", row.Get("message_id"), line);
            var arrow = Arrow(row, recent, Memory);
            if (!ids && before != null && turns.Count > 0 && (string?)turns[^1]["role"] == "user" && Equals(before.Get("author_id"), row.Get("author_id")) && arrow.Length == 0 && ((string)turns[^1]["content"]!).Length + line.Length < Aware.RunCap)
            {
                turns[^1]["content"] = (string)turns[^1]["content"]! + " / " + line;
                before = row;
                continue;
            }
            var when = Py.Truthy(row.Get("ts")) ? Ago(row.Get("ts"), platform.Clock.Time()) : "";
            turns.Add(Turn("user", Py.F("%s%s%s: %s", row.Get("author_name"), arrow, when, line)));
            before = row;
        }
        if (turns.Count > 0 && (string?)turns[^1]["role"] == "user")
            turns[^1]["content"] = (string)turns[^1]["content"]! + Py.F("\n(message id %s)", msg.Id);
        return turns;
    }

    public (List<JsonObject> Turns, string Notes) FitContext(Incoming msg, IReadOnlyList<Row> recent, List<JsonObject> turns, string notes, bool tagged, RunContext ctx)
    {
        int Used(IEnumerable<JsonObject> t, string n) => Budget.Estimate(Agent.SystemPrompt(n)) + t.Sum(x => Budget.Estimate((string)x["content"]!));
        var used = Used(turns, notes);
        if (!Budget.Over(used)) return (turns, Join(notes, Budget.Note(used)));
        var protect = new HashSet<long>(Memory.Marks.PinIds(msg.ChannelId)) { msg.Id, msg.ReplyToId };
        var fixedTokens = Used([], notes);
        var cut = Budget.Trim(recent, protect, fixedTokens);
        var shown = BuildTurns(cut.Rows, msg, true);
        if (cut.Digest.Length > 0) shown.Insert(0, Turn("user", "(" + cut.Digest + ")"));
        ctx.ContextPressure = true;
        var after = Used(shown, notes);
        var line = Budget.Note(after, used);
        if (cut.Removed == 0) line = line.Replace("; older chatter is being summarized", "");
        return (shown, Join(notes, line));
    }

    static string Arrow(Row row, IReadOnlyList<Row> recent, Memory? memory = null)
    {
        var to = row.Long("reply_to");
        if (to == 0) return "";
        var quote = memory?.QuoteName(to);
        var target = recent.FirstOrDefault(r => r.Long("message_id") == to);
        if (target == null) return quote == null ? "" : " -> " + quote;
        return " -> " + (Py.Truthy(target.Get("is_bot")) ? "you" : target.Str("author_name"));
    }

    public const string VoiceChangeNote = "you can change your voice with set_voice (pitch, speed); reset: true to go back";

    public const string BrowseNote = "your browser on your computer is Brave. to browse: desktop_open app browser, desktop_key ctrl+l to focus the address bar, desktop_type the url or a search with enter true, then desktop_look. do it with the tools, don't just say you will.";

    public string BuildNotes(Incoming msg, IReadOnlyList<Row> recent)
    {
        var notes = new List<string> { ClockNote(platform.Clock.Time()) };
        var aim = NameUse.Read(msg.Text, owner: Config.OwnerId != 0 && msg.AuthorId == Config.OwnerId, others: recent.Where(r => !Py.Truthy(r.Get("is_bot"))).Select(r => Py.Str(r.Get("author_name"))).Distinct().ToList()).Aim;
        notes.Add(Aware.State(recent, msg, platform.Clock.Time(), aim, msg.ViaVoice ? Voice.Members?.Invoke() : null));
        notes.AddRange(Situation.Notes(msg, recent, platform.Clock.Time(), Config.OwnerId != 0 && msg.AuthorId == Config.OwnerId));
        if (AutoShare.Current?.TakeNote() is { Length: > 0 } shared) notes.Add(shared);
        if (Aimed.Search(msg.Text) != null) notes.Add(AimedNote);
        if (Heavy.Search(msg.Text) != null) notes.Add(CareNote);
        var pinned = Memory.Marks.PinBlock(msg.ChannelId);
        if (pinned.Length > 0) notes.Add(pinned);
        var skip = recent.Select(r => r.Long("id")).Concat(Memory.Marks.Dropped(msg.ChannelId)).Distinct().ToList();
        var older = msg.ViaVoice ? new List<Row>() : Memory.Search(msg.Text, channelId: msg.ChannelId, limit: 4, excludeIds: skip);
        if (older.Count > 0)
        {
            var now = platform.Clock.Time();
            notes.Add("Older messages that might matter:\n" + string.Join("\n", older.Select(r => FormatLine(r, now))));
        }
        var kept = !Config.NotesOn ? "" : Mind.Notes(Memory, msg.ChannelId, msg.AuthorId, msg.Text, recent);
        if (kept.Length > 0) notes.Insert(0, kept);
        if (!Plain)
        {
            Vibe.Drift(Memory, msg.Text, platform.Clock.Time(), platform.Random);
            notes.Add(Vibe.Note(Memory, rng: platform.Random, jokes: Config.NotesOn));
            var lived = Life.Note(Memory, msg.Text, platform.Clock.Time(), platform.Random);
            if (lived.Length > 0) notes.Add(lived);
        }
        notes.AddRange(Touches.Note());
        if (!msg.ViaVoice) notes.AddRange(Feedback.Note(Memory, msg.Text, platform.Random, platform.Out));
        var allow = Memory.OptedInIds();
        if (Config.OwnerId != 0) allow.Add(Config.OwnerId);
        var shown = allow.Count > 0 ? Memory.StyleSamples(allow, limit: msg.ViaVoice ? 8 : 24) : new List<string>();
        Shown = shown;
        if (shown.Count >= 6) notes.Add(StyleNote + "\n" + string.Join("\n", shown.Select(s => "- " + s)));
        var picked = platform.Random.Sample(Examples, Math.Min(Examples.Count, msg.ViaVoice ? 3 : 5));
        if (picked.Count > 0) notes.Add(ShotsNote + "\n" + string.Join("\n", picked.Select(p => Identity.Now.Fill(Py.F("them: %s\nyou: %s", p.Them, p.You)))));
        if (Sharing.Note() is { Length: > 0 } sight) notes.Add(sight);
        if (RemoteControl.Note() is { Length: > 0 } control) notes.Add(Identity.Now.Fill(control));
        if (Eyes.Note() is { Length: > 0 } eyes) notes.Add(eyes);
        if (Aware.AppAsk.Search(msg.Text) != null) notes.Add(BrowseNote);
        if (msg.ViaVoice && Tools.VoiceAsk(msg.Text)) notes.Add(VoiceChangeNote);
        if (Steam.PlayingNote() is { Length: > 0 } playing) notes.Add(playing + ". You can mention it if it comes up, and you can stop it with steam_stop.");
        return string.Join("\n\n", notes);
    }

    public string EchoNote(Incoming msg, IReadOnlyList<Row> recent)
    {
        var mine = recent.Where(r => Py.Truthy(r.Get("is_bot")) && Tools.Stage.Search(r.Str("text")) == null && Tools.ToolTalk.Search(r.Str("text")) == null).Select(r => r.Str("text")).ToList();
        mine = Cut(mine, -8);
        var starts = new List<string>();
        foreach (var t in mine)
        {
            var start = string.Join(" ", letters.FindAllStrings(Py.Lower(t)).Take(2));
            if (start.Length > 0 && !starts.Contains(start)) starts.Add(start);
        }
        var parts = new List<string>();
        if (starts.Count > 0)
            parts.Add(Py.F("You started your last messages here with: %s. Start this one differently.", string.Join(", ", starts.Select(s => Py.F("\"%s\"", s)))));
        var key = SquashText(msg.Text);
        var theirs = Cut(recent, -30, -1).Where(r => !Py.Truthy(r.Get("is_bot")) && Equals(r.Get("author_id"), msg.AuthorId) && SquashText(r.Str("text")) == key).ToList();
        if (key.Length > 0 && theirs.Count > 0)
            parts.Add(Py.F("%s already sent this exact message %d time%s just before. You've answered it, so don't answer it the same way again: notice they keep saying it and react to that, different from last time.", msg.AuthorName, theirs.Count, theirs.Count == 1 ? "" : "s"));
        return string.Join("\n\n", parts);
    }

    public const string OffNote = "They asked for something that's turned off here, so it didn't happen. Tell them you can't do that here in a few words, don't claim you did it.";

    bool Can(params string[] names) => Agent.Tools is not Tools box || names.All(box.Allows);

    public async Task<string> MemoryRequest(Incoming msg, RunContext ctx, string notes)
    {
        var text = Asked(msg.Text);
        var hit = RememberAsk.Search(text);
        var name = "remember";
        JsonObject args;
        if (hit != null)
        {
            var fact = AsTheirs(hit.Group(1) is { Length: > 0 } g1 ? g1 : hit.Group(2)!, msg.AuthorName);
            if (Py.Split(fact).Count < 3)
                return Join(notes, "They asked you to remember something but didn't say what it is, so nothing was saved. Ask them, don't say you saved it.");
            args = new JsonObject { ["fact"] = fact };
            if (hit.Group(2) is { Length: > 0 } || Py.Re(Py.ReEscape(msg.AuthorName) + @"\b", PyReFlags.I).Match(fact) != null)
                args["about"] = Py.Str(msg.AuthorId);
        }
        else
        {
            hit = ForgetAsk.Search(text);
            if (hit == null) return notes;
            name = "forget_fact";
            var query = AsTheirs(hit.Group(1)!, msg.AuthorName);
            if (!wordsAz09.FindAllStrings(Py.Lower(query)).Any(w => !Vague.Contains(w))) return notes;
            args = new JsonObject { ["query"] = query };
        }
        if (!Can(name)) return Join(notes, OffNote);
        var output = await Agent.Tools.Dispatch(name, args, ctx);
        return Join(notes, Py.F("You already ran %s for this message and it said: %s. Tell them what really happened in a few words, don't claim anything else.", name, output));
    }

    public async Task Rescue(Incoming msg, RunContext ctx, IReadOnlyList<JsonObject> turns, string notes)
    {
        ctx.Lenient = true;
        var ask = Py.F("%s said: %s\nReply to them like a real friend would, 6 to 25 words, react to what they actually said, don't start with sup, yeah, hey or hm, no emoji, no stage directions.", msg.AuthorName, Py.Head(msg.Text, 300));
        var messages = new List<JsonObject> { Turn("system", Agent.SystemPrompt(notes)) };
        messages.AddRange(Cut(turns, -6).Select(t => (JsonObject)t.DeepClone()));
        messages.Add(Turn("user", ask));
        JsonObject reply;
        try
        {
            reply = await Agent.Llm.Chat(messages, temperature: 1.05);
        }
        catch (TypeError)
        {
            reply = await Agent.Llm.Chat(messages);
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            platform.Out.Print(Py.F("rescue failed: %s", Errs.Repr(err)));
            return;
        }
        var text = Py.Strip(Content(reply));
        if (text.Length == 0) return;
        var output = await Agent.Tools.Dispatch("reply_to", new JsonObject { ["message_id"] = msg.Id, ["text"] = text }, ctx);
        platform.Out.Print(Py.F("rescue: %s", !output.StartsWith("error", StringComparison.Ordinal) ? "ok" : Py.Head(output, 90)));
    }

    static string Content(JsonObject? reply)
    {
        var c = reply?["content"];
        var plain = c == null ? null : PyJson.ToPlain(c);
        return Py.Truthy(plain) ? Py.Str(plain) : "";
    }

    public Task<string> MoodRequest(Incoming msg, RunContext ctx, string notes)
    {
        var wanted = Vibe.AskMood(Asked(msg.Text), Memory.GetState("mood"), platform.Random);
        if (wanted == null) return Task.FromResult(notes);
        Vibe.ApplyMood(Memory, wanted.Value.Name, wanted.Value.Minutes, platform.Clock.Time());
        var verdict = Py.F("You just switched your mood to %s on purpose and it really changed. Act it out in this reply and keep being it, don't explain the mood system and don't ask what mood they want.", wanted.Value.Name);
        return Task.FromResult(Join(notes, verdict));
    }

    public async Task<string> VoiceRequest(Incoming msg, RunContext ctx, string notes)
    {
        (string Name, JsonObject Args)? call = null;
        var text = Asked(msg.Text);
        var wish = VoiceWish(text);
        if (LeaveAsk.Search(text) != null || wish == "leave_voice") call = ("leave_voice", new JsonObject());
        else if (JoinAsk.Search(text) != null || wish == "join_voice") call = ("join_voice", new JsonObject());
        else if (!Can("stage_screen") && ScreenShare.Ask.Search(text) != null) return Join(notes, OffNote);
        else if (ScreenShare.Ask.Search(text) != null && await ScreenShare.Request(ScreenShare.Stage, msg.AuthorName, Config.OwnerId != 0 && msg.AuthorId == Config.OwnerId, async () => msg.ViaVoice || await Surface.VoiceChannelOf(msg.AuthorId) != null) is { } shared)
            return Join(notes, Identity.Now.Fill(shared));
        else if (ClipAsk.Search(text) != null) call = ("screen_clip", new JsonObject { ["seconds"] = 8 });
        else if (!Can("screenshot", "desktop_window") && ShotOf.Search(text) != null) return Join(notes, OffNote);
        else if (ShotOf.Search(text) is { } of && DeskAsk.Who(of.Group(1)!, text) is { Ok: true, Window: { Length: > 0 } shotWindow } && !(Config.OwnerId != 0 && msg.AuthorId != Config.OwnerId))
        {
            var raised = await Agent.Tools.Dispatch("desktop_window", new JsonObject { ["action"] = "raise", ["window"] = shotWindow }, ctx);
            await platform.Clock.Sleep(1.5);
            var snap = await Agent.Tools.Dispatch("screenshot", new JsonObject(), ctx);
            return Join(notes, Py.F("You brought %s to the front (%s) and took a screenshot: %s. Tell them in a few words, don't claim anything else.", shotWindow, raised, snap));
        }
        else if (ShotAsk.Search(text) != null) call = ("screenshot", new JsonObject());
        if (call == null) return notes;
        if (!Can(call.Value.Name)) return Join(notes, OffNote);
        if (call.Value.Name == "leave_voice" && Config.OwnerId != 0 && msg.AuthorId != Config.OwnerId)
            return Join(notes, Py.F(Identity.Now.Fill("%s told you to leave the call but only ned can send you away. You did not leave and you are staying. Answer them playfully in a few words, and don't mention rules or tools."), msg.AuthorName));
        var output = await Agent.Tools.Dispatch(call.Value.Name, call.Value.Args, ctx);
        return Join(notes, Py.F("You already ran %s and it said: %s. Tell them what really happened, don't claim anything else.", call.Value.Name, output));
    }

    public async Task<string> RobloxRequest(Incoming msg, RunContext ctx, string notes)
    {
        if (Launchers.Instance is not { } launchers || !Can("roblox_play")) return notes;
        if (RobloxAsk.Parse(Asked(msg.Text)) is not { } wish)
        {
            if (launchers.KnownGame(Asked(msg.Text)) is { } known)
            {
                var said = await launchers.Hop(ctx, known);
                if (said != null) return Join(notes, Py.F("You already handled that game request and the result was: %s. Say it in a few plain words. You are NOT in the game unless that result says it is open, and never claim you are in a game or doing something you have not done.", said));
            }
            return RobloxAsk.Mentions(Asked(msg.Text)) ? Join(notes, Identity.Now.Fill("They want you on a Roblox game. Call roblox_play with the game's name exactly as they said it, even if it sounds misheard, and never look for the game by clicking around the app. ned approves the game, so just say you're asking him.")) : notes;
        }
        var output = await launchers.Hop(ctx, wish.Game);
        if (output == null) return notes;
        return Join(notes, Py.F("You already handled that Roblox request and the result was: %s. Say it in a few plain words, nothing about tools, and don't do it again.", output));
    }

    const int BrowserWait = 12;

    async Task<string?> Step(RunContext ctx, string name, JsonObject args, string ok, List<string> said)
    {
        var output = await Agent.Tools.Dispatch(name, args, ctx);
        said.Add(output);
        return output.StartsWith(ok, StringComparison.Ordinal) ? null : output;
    }

    public async Task<string> BrowserRequest(Incoming msg, RunContext ctx, string notes)
    {
        if ((Agent.Tools as Tools)?.DesktopGroup is not Desktop desk || !WebTools.SwitchOn(Memory, "desktop_on")) return notes;
        if (DeskAsk.Browser(Asked(msg.Text)) is not { } wish) return notes;
        if (!Can("desktop_open", "desktop_type")) return Join(notes, OffNote);
        if (wish.Refused || (wish.Url != null && desk.TargetBlocked(wish.Url + " " + wish.Query, Config.OwnerId != 0 && msg.AuthorId == Config.OwnerId)))
            return Join(notes, "They asked you to open a link or search you won't do (private, unsafe or not something you pull up). You did not open anything. Brush it off in a few words, don't claim you opened it.");
        ctx.Hide.UnionWith(Cinder.Core.Tools.Desktop);
        ctx.Hide.UnionWith(["web_search", "fetch_page"]);
        var said = new List<string>();
        var stuck = await Step(ctx, "desktop_open", new JsonObject { ["app"] = "browser" }, "opening", said);
        var what = wish.Url == null ? "" : " and loaded " + wish.What;
        if (stuck == null && wish.Url != null)
        {
            if (!await desk.WaitForWindow("brave", BrowserWait))
                return Join(notes, Py.F("You told your computer to open the browser (%s) but no Brave window showed up yet, so nothing was loaded. Say it's still starting, don't claim you opened %s.", said[0], wish.What));
            var wait = new JsonObject { ["seconds"] = 1 };
            stuck = await Step(ctx, "desktop_focus", new JsonObject { ["title"] = "Brave" }, "focused", said)
                ?? await Step(ctx, "desktop_wait", wait, "waited", said)
                ?? await Step(ctx, "desktop_key", new JsonObject { ["combo"] = "ctrl+l" }, "pressed", said)
                ?? await Step(ctx, "desktop_wait", wait, "waited", said)
                ?? await Step(ctx, "desktop_type", new JsonObject { ["text"] = wish.Url }, "typed", said)
                ?? await Step(ctx, "desktop_key", new JsonObject { ["combo"] = "Return" }, "pressed", said);
        }
        if (stuck == null && wish.Url != null && Py.Re(@"\b(?:screen\s*shot|screenshot|pic|picture|show\s+me)\b", PyReFlags.I).Search(Asked(msg.Text)) != null)
        {
            var key = Py.Split(Py.Lower(wish.Query ?? "")).FirstOrDefault(w => w.Length >= 3) ?? "google";
            await desk.WaitForWindow(key, 24);
            await platform.Clock.Sleep(2);
            await Agent.Tools.Dispatch("desktop_window", new JsonObject { ["action"] = "raise", ["window"] = key }, ctx);
            await platform.Clock.Sleep(1.5);
            said.Add(said[0] + "; then screenshot: " + await Agent.Tools.Dispatch("screenshot", new JsonObject(), ctx));
            said.RemoveAt(0);
        }
        if (stuck != null) return Join(notes, Py.F("You tried to open the browser%s but it stopped and said: %s. Tell them what really happened in a few words, don't claim it worked.", what, stuck));
        return Join(notes, Py.F("You already opened the browser%s: %s. Tell them in a few words, don't claim anything you didn't see; you can use the Cinder Browser tools (page_snapshot, read_page) or desktop_look to read the page. Don't open it again.", what, said[0]));
    }

    public async Task<string> WindowRequest(Incoming msg, RunContext ctx, string notes)
    {
        if (!WebTools.SwitchOn(Memory, "desktop_on") || (Agent.Tools as Tools)?.DesktopGroup is not Desktop) return notes;
        if (DeskAsk.Window(Asked(msg.Text)) is not { } wish) return notes;
        if (!Can("desktop_window")) return Join(notes, OffNote);
        var args = new JsonObject { ["action"] = wish.Action };
        if (wish.Window != null) args["window"] = wish.Window;
        ctx.Hide.UnionWith(Cinder.Core.Tools.Desktop);
        var output = await Agent.Tools.Dispatch("desktop_window", args, ctx);
        return Join(notes, Py.F("You already ran desktop_window (%s%s) for this message and it said: %s. Tell them what really happened in a few words, don't claim anything else and don't do it again.", wish.Action, wish.Window != null ? " on " + wish.Window : "", output));
    }

    public async Task<string> DeskKeyRequest(Incoming msg, RunContext ctx, string notes)
    {
        if (!WebTools.SwitchOn(Memory, "desktop_on") || (Agent.Tools as Tools)?.DesktopGroup is not Desktop) return notes;
        if (DeskKeys.Parse(Asked(msg.Text)) is not { } step) return notes;
        if (!Can(step.Tool)) return Join(notes, OffNote);
        var args = new JsonObject();
        foreach (var (key, value) in step.Args) args[key] = value is int n ? n : value?.ToString();
        ctx.Hide.UnionWith(Cinder.Core.Tools.Desktop);
        ctx.Hide.UnionWith(["generate_image", "image_search", "post_web_image"]);
        var output = await Agent.Tools.Dispatch(step.Tool, args, ctx);
        return Join(notes, Py.F("You already ran %s (%s) for this message and it said: %s. Tell them what really happened in a few words, don't claim anything else and don't do it again.", step.Tool, step.What, output));
    }

    public async Task<string> MessageRequest(Incoming msg, RunContext ctx, string notes)
    {
        if ((Agent.Tools as Tools)?.MessagingGroup is not Messaging mess || !Can("dm_user")) return notes;
        var output = await mess.Request(Asked(msg.Text), ctx);
        if (output == null) return notes;
        return Join(notes, Py.F("You already handled that message request and the result was: %s. Say it in a few plain words, nothing about tools, and don't do it again.", output));
    }

    public Task<string> OnMessage(Incoming msg) => WebMod.Watch(msg, Handle, platform);

    public async Task<string> Handle(Incoming msg, JsonObject info)
    {
        if (msg.FromBot || !Allowed(msg) || (Py.Strip(msg.Text).Length == 0 && msg.Files is not { Count: > 0 })) return "ignored";
        Steam.Heard(msg.Text, msg.Dm);
        if (msg.Dm) Memory.MarkDmChannel(msg.ChannelId);
        var usage = Memory.Usage;
        var row = Memory.LogMessage(msg.ChannelId, msg.AuthorId, msg.AuthorName, msg.Text, messageId: msg.Id);
        Memory.NoteReply(msg.Id, msg.ReplyToId);
        if (msg.Reply is { } quoted && !quoted.Mine) Memory.NoteQuote(quoted.Id, quoted.AuthorName);
        if (!msg.ViaVoice) usage.Add(msg.Dm ? Use.Dms : Use.Msgs);
        var (recent, transcript) = BuildTranscript(msg);
        var (aim, how) = NameUse.Read(msg.Text, owner: Config.OwnerId != 0 && msg.AuthorId == Config.OwnerId, others: recent.Where(r => !Py.Truthy(r.Get("is_bot"))).Select(r => Py.Str(r.Get("author_name"))).Distinct().ToList());
        var direct = msg.Mentioned || msg.RepliedToMe || aim == Aim.Called;
        var mode = Mode(msg);
        if (mode == ChannelMode.Silent || mode == ChannelMode.Mention && !direct || Enough(msg)) return "skipped";
        if (platform.Files.Exists(MaintenanceFile))
        {
            if (direct && !msg.ViaVoice)
            {
                if (!MaintSaid.TryGetValue(msg.ChannelId, out var last) || Clock() - last > 60)
                {
                    MaintSaid[msg.ChannelId] = Clock();
                    await Surface.Send(msg.ChannelId, "I'm retraining my look right now, so my brain is offline for a bit. Back soon.", replyTo: msg.Id);
                }
            }
            return "maintenance";
        }
        Seen = Clock();
        if (direct || msg.ViaVoice) Poked = Seen;
        if (direct || msg.ViaVoice) Avatar.Bus.Director.Hear(msg.Text, msg.AuthorName, msg.ViaVoice);
        info["direct"] = direct;
        platform.Out.Print(Py.F("msg from %s direct=%s", msg.AuthorName, direct));
        if (aim == Aim.About && !direct) platform.Out.Print(Py.F("name used about me, not to me: %s", how));
        var hushed = await Convo.Hush(this, msg, direct, recent, transcript, info);
        if (!string.IsNullOrEmpty(hushed)) return hushed;
        if (msg.ListenOnly) return "skipped";
        var follow = info["follow"] is { } fw && Py.Truthy(PyJson.ToPlain(fw));
        var about = aim == Aim.About && !direct && !msg.ViaVoice;
        if (about && follow)
        {
            follow = false;
            info["follow"] = false;
            info.Remove("talk");
        }
        if (about && platform.Random.Random() >= (Config.AboutChance ?? NameUse.AboutChance))
        {
            platform.Out.Print("staying out of it, they're talking about me");
            return "skipped";
        }
        if (!direct && !follow && msg.ViaVoice)
        {
            if (!await VoiceDecider.ShouldSpeak(msg.ChannelId, transcript, msg.SmallCall ? SmallCall : "")) return "skipped";
        }
        else if (!direct && !follow)
        {
            var (hold, why) = Aware.Hold(msg, recent, platform.Clock.Time(), direct, follow, Config.OwnerId != 0 && msg.AuthorId == Config.OwnerId);
            if (hold)
            {
                platform.Out.Print(Py.F("staying out of it: %s", why));
                info["hold"] = why;
                return "skipped";
            }
            if (!await Convo.Chime(this, msg, transcript, info)) return "skipped";
        }
        var force = direct && !msg.ViaVoice;
        var who = (msg.ChannelId, msg.AuthorId);
        if (force) Pending[who] = msg.Id;
        var together = force && !msg.ViaVoice && !msg.Dm;
        var mine = new Asker(msg.Id, row, msg.AuthorId, msg.AuthorName, msg.Text, platform.Clock.Time());
        if (together)
        {
            Askers.RemoveAll(a => mine.At - a.At > 60);
            Askers.Add(mine);
        }
        var gate = LockFor(msg.ChannelId);
        using (await gate.Hold())
        {
            if (force && (!Pending.TryGetValue(who, out var p) || p != msg.Id)) return "superseded";
            Pending.Remove(who);
            Askers.RemoveAll(a => a.Id == msg.Id);
            var typing = false;
            async Task Early()
            {
                if (typing || msg.ViaVoice) return;
                typing = true;
                await Surface.StartTyping(msg.ChannelId);
            }
            var mates = new List<Asker>();
            var upto = row;
            if (together)
            {
                mates = Waiting(msg, mine.At);
                if (mates.Count == 0 && Settle > 0 && Aware.Talking(Unmarked(Memory.Recent(msg.ChannelId, Config.ContextMessages), msg), platform.Clock.Time()).Any(t => t.Name != msg.AuthorName && t.Ago <= SettleWindow))
                {
                    await Early();
                    await platform.Clock.Sleep(Settle);
                    mates = Waiting(msg, mine.At);
                }
                foreach (var m in mates) Pending.Remove((msg.ChannelId, m.AuthorId));
                if (mates.Count > 0) upto = Math.Max(row, mates.Max(m => m.RowId));
            }
            recent = Unmarked(Memory.Recent(msg.ChannelId, Config.ContextMessages).Where(r => Py.Truthy(r.Get("is_bot")) || r.Long("id") <= upto).ToList(), msg);
            var ctx = new RunContext
            {
                ChannelId = msg.ChannelId,
                GuildId = msg.GuildId,
                TriggerMessageId = msg.Id,
                AuthorId = msg.AuthorId,
                AuthorName = msg.AuthorName,
                TriggerText = msg.Text,
                ViaVoice = msg.ViaVoice,
                Owner = Config.OwnerId != 0 && msg.AuthorId == Config.OwnerId,
                Force = force,
                BaseOnly = mode == ChannelMode.Chat ? [.. Tools.ChatOnly] : null,
            };
            var tagged = Tools.CurateAsk(msg.Text);
            var turns = BuildTurns(recent, msg, tagged);
            var notes = BuildNotes(msg, recent);
            if (mates.Count > 0) notes = Join(notes, Aware.TogetherNote(mates.Prepend(mine).Select(a => (a.Name, a.Text)).ToList()));
            if (mode != ChannelMode.Chat && Bridge?.Join(ctx) is { Length: > 0 } played) notes = Join(notes, played);
            try
            {
                if (Sight != null && !msg.ViaVoice && (msg.Files is { Count: > 0 } || msg.Reply != null))
                {
                    await Early();
                    var seen = await Sight.Look(msg);
                    if (seen.Length > 0)
                    {
                        notes = Join(notes, seen);
                        ctx.Seen = seen;
                    }
                }
                if ((Agent.Tools as Tools)?.DesktopGroup is Desktop desk && (Tools.DesktopOffered(msg.Text) || Tools.PaintAsk(msg.Text) || desk.PaintSeen))
                {
                    await Early();
                    if (await desk.LayoutNote() is { Length: > 0 } layout) notes = Join(notes, layout);
                }
                if (!msg.ViaVoice && force && Situation.Reasons().Count > 0) await Early();
            }
            catch (Exception err) when (!Errs.Cancel(err))
            {
                if (typing) await Surface.StopTyping(msg.ChannelId);
                throw;
            }
            ctx.Avoid = Shown.Concat(Examples.Select(p => Identity.Now.Fill(p.You))).ToList();
            var again = EchoNote(msg, recent);
            if (again.Length > 0) notes = Join(notes, again);
            if (NameOnly.Match(Identity.Now.Hear(Py.Strip(msg.Text))) != null) notes = Join(notes, NameNote);
            if (Horny.Search(msg.Text) != null) notes = Join(notes, HornyNote);
            if (force) notes = Join(notes, "The last message pinged you or replied to you, so you really should answer. Staying quiet is allowed if you truly dont want to, but keep that rare.");
            if (info["talk"] is { } talk && Py.Truthy(PyJson.ToPlain(talk))) notes = Join(notes, Py.Str(PyJson.ToPlain(talk)));
            var steer = SteerNote(msg.ChannelId);
            if (steer.Length > 0) notes = Join(notes, steer);
            if (msg.Called) notes = Join(notes, Voice.Turn.Value is { Brief: true } ? Join(CalledNote, BriefNote) : CalledNote);
            else if (msg.ViaVoice) notes = Join(Join(notes, VoiceNote), Voice.Status?.Invoke() is { Length: > 0 } st ? st : "").TrimEnd();
            else await Early();
            (turns, notes) = FitContext(msg, recent, turns, notes, tagged, ctx);
            RunResult result;
            try
            {
                if (direct && mode != ChannelMode.Chat)
                {
                    if (AutoShare.ShowAsk.Search(msg.Text) != null) AutoShare.Current?.Want();
                    notes = await MoodRequest(msg, ctx, notes);
                    notes = await MemoryRequest(msg, ctx, notes);
                    notes = await VoiceRequest(msg, ctx, notes);
                    notes = await RobloxRequest(msg, ctx, notes);
                    notes = await BrowserRequest(msg, ctx, notes);
                    notes = await WindowRequest(msg, ctx, notes);
                    notes = await DeskKeyRequest(msg, ctx, notes);
                    notes = await MessageRequest(msg, ctx, notes);
                }
                Avatar.Thinking();
                result = await Agent.Run(ctx, turns, notes);
                AddRounds(info, result.Rounds);
                if (msg.Called && result.Sent.Count == 0)
                {
                    if (result.Failed.Length == 0)
                    {
                        platform.Out.Print(Py.F("voice: empty answer to %s, trying once more", msg.AuthorName));
                        if (ctx.Tried.Count > 0) turns = turns.Where(t => (string?)t["role"] == "user").ToList();
                        result = await Agent.Run(ctx, turns, Join(notes, Nudge(msg)));
                        AddRounds(info, result.Rounds);
                    }
                    if (result.Sent.Count == 0)
                    {
                        var line = result.Failed.Length > 0 ? LagLine : platform.Random.Choice(VoiceAcks);
                        platform.Out.Print(Py.F("voice: still nothing for %s, saying %r", msg.AuthorName, line));
                        await SayPlain(msg, ctx, line);
                        result.Sent = ctx.Sent.ToList();
                    }
                }
                var must = force || (direct && msg.ViaVoice && !msg.Called && ctx.Tried.Count > 0);
                if (must && result.Sent.Count == 0 && result.Failed.Length == 0)
                {
                    var why = ctx.Why.Length > 0 ? Py.F(" Your last try wasn't sent because: %s.", ctx.Why) : "";
                    var tried = string.Concat(Cut(ctx.Tried, -3).Select(t => "\n- " + Py.Head(t, 150)));
                    if (tried.Length > 0) why += " These were refused, write nothing like them:" + tried + "\n";
                    if (ctx.Tried.Count > 0) turns = turns.Where(t => (string?)t["role"] == "user").ToList();
                    var retry = notes + Py.F("\n\nYou stayed quiet on someone who pinged you.%s Answer what they actually said now, in new words, don't repeat anyone or yourself.", why);
                    result = await Agent.Run(ctx, turns, retry);
                    AddRounds(info, result.Rounds);
                }
                if (must && result.Sent.Count == 0 && result.Failed.Length == 0) await Rescue(msg, ctx, turns, notes);
                if (must && result.Sent.Count == 0)
                {
                    if (result.Failed.Length > 0) await LagLineFor(msg, ctx);
                    result.Sent = ctx.Sent.ToList();
                }
            }
            finally
            {
                if (ctx.Sent.Count == 0)
                    foreach (var m in mates) Pending[(msg.ChannelId, m.AuthorId)] = m.Id;
                await Surface.StopTyping(msg.ChannelId);
                Avatar.Settle();
            }
            if (result.Sent.Count > 0)
            {
                Decider.MarkSpoke(msg.ChannelId);
                if (Config.UserRepliesPerHour > 0)
                {
                    if (!replied.TryGetValue(msg.AuthorId, out var times)) replied[msg.AuthorId] = times = [];
                    times.Add(platform.Clock.Time());
                }
                if (msg.ViaVoice) VoiceDecider.MarkSpoke(msg.ChannelId);
            }
            Convo.Sent(this, msg, info, result);
            try { ToolHealth.Record(Memory, Agent.Llm.Model, result, platform.Clock.Time()); }
            catch (Exception err) when (!Errs.Cancel(err)) { }
            platform.Out.Print(Py.F("done sent=%d rounds=%d tools=%d failed=%r", result.Sent.Count, result.Rounds, result.ToolCalls, result.Failed));
            return result.Sent.Count > 0 ? "answered" : "quiet";
        }
    }

    static string Nudge(Incoming msg)
    {
        var heard = Py.Head(Py.Strip(msg.Text), 200);
        return Py.F("%s is talking to you in the voice call and you said nothing. They said: \"%s\". Answer them now in one short spoken sentence, in your own voice.", msg.AuthorName, heard);
    }

    static void AddRounds(JsonObject info, int rounds) => info["rounds"] = Py.Int(PyJson.ToPlain(info["rounds"])) + rounds;

    public async Task SayPlain(Incoming msg, RunContext ctx, string line)
    {
        line = Py.Strip(FaceRead.Strip(line));
        long sentId;
        try
        {
            if (msg.ViaVoice) sentId = await Surface.Say(msg.ChannelId, line);
            else sentId = await Surface.Send(msg.ChannelId, line, replyTo: msg.Id);
        }
        catch (FilteredException)
        {
            return;
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            platform.Out.Print(Py.F("sending %r failed: %s", line, Errs.Repr(err)));
            return;
        }
        Agent.Tools.LogOwn(ctx, line, sentId);
    }

    public async Task LagLineFor(Incoming msg, RunContext ctx)
    {
        var now = Clock();
        if (Lagged.TryGetValue(msg.ChannelId, out var last) && now - last < LagGap) return;
        Lagged[msg.ChannelId] = now;
        await SayPlain(msg, ctx, LagLine);
    }

    public async Task<RunResult> Nudge(long channelId, string hint)
    {
        using (await LockFor(channelId).Hold())
        {
            var recent = Unmarked(Memory.Recent(channelId, Config.ContextMessages), new Incoming(0, channelId, 0, 0, "", ""));
            Row? last = null;
            for (var i = recent.Count - 1; i >= 0; i--)
                if (!Py.Truthy(recent[i].Get("is_bot")))
                {
                    last = recent[i];
                    break;
                }
            long Num(string k) => last != null && Py.Truthy(last.Get(k)) ? Py.Int(last.Get(k)) : 0;
            string Txt(string k) => last != null && Py.Truthy(last.Get(k)) ? Py.Str(last.Get(k)) : "";
            var ctx = new RunContext
            {
                ChannelId = channelId,
                GuildId = Config.AllowedGuildId,
                TriggerMessageId = Num("message_id"),
                AuthorId = Num("author_id"),
                AuthorName = Txt("author_name"),
                TriggerText = Txt("text"),
            };
            var turns = new List<JsonObject>();
            foreach (var row in Cut(recent, -30))
            {
                if (Py.Truthy(row.Get("is_bot"))) turns.Add(Turn("assistant", row.Str("text")));
                else turns.Add(Turn("user", Py.F("%s: %s", row.Get("author_name"), row.Get("text"))));
            }
            if (turns.Count == 0 || (string?)turns[^1]["role"] != "user") turns.Add(Turn("user", "(nobody said anything new)"));
            Steers.Remove(channelId);
            var notes = BuildNotes(new Incoming(0, channelId, 0, 0, "", ""), recent);
            notes = Join(notes, Py.F(Identity.Now.Fill("ned (who runs this server) wants you to say something now: %s\nDo it in your own words and style, don't mention that ned asked."), hint));
            await Surface.StartTyping(channelId);
            RunResult result;
            try
            {
                result = await Agent.Run(ctx, turns, notes);
            }
            finally
            {
                await Surface.StopTyping(channelId);
            }
            if (result.Sent.Count > 0) Decider.MarkSpoke(channelId);
            return result;
        }
    }
}
