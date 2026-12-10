using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed class Convo
{
    static double EnvSecs(string name, double fallback)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrEmpty(raw) ? fallback : Py.ParseFloat(raw);
    }

    public static double SecsSet { get; set; } = EnvSecs("CONVO_SECS", 150);
    public static double MostSet { get; set; } = EnvSecs("CONVO_MAX_SECS", 360);
    public const int Quick = 20;

    public const string AskSet =
        "Cinder is a cat girl in a small friends' discord server. She just said something in the chat. " +
        "Is the LAST message a reply to Cinder's last message, or meant for her? " +
        "YES if it answers her, reacts to what she said, or keeps talking to her. " +
        "NO if it is aimed at somebody else, starts a new topic with someone else, or carries on a talk she wasn't part of. " +
        "Answer with one word, YES or NO.";

    public static readonly IReadOnlyList<(string Chat, string Answer)> AskShots =
    [
        ("Cinder: dumplings, and it isn't close\njoe: nah pizza wins", "YES"),
        ("Cinder: told you day old rice hits different\nmia: joe are you coming tonight", "NO"),
        ("Cinder: hades if you want to die a lot\nmia: wait is it on switch", "YES"),
        ("Cinder: lol same\njoe: mia did you send it\nmia: yeah check your dms", "NO"),
    ];

    public const string FollowNote = "They're probably still talking to you, so answer if it makes sense, but stay quiet if it was meant for someone else.";
    public const string Lean = "She's feeling chatty today: also say YES when the last message is a question to the room, a joke, some news, " +
        "or something that invites a reaction, unless it's clearly between two people or someone is upset.";
    public const string ReactNote = "If all you'd add is agreement or a laugh, skip the text and just put one emoji reaction on their message with the react tool.";
    public const string QuestionNote = "If it fits, end with a short follow-up question to keep it going.";

    public static readonly PyRegex At = Py.Re(@"@\w");
    public static readonly PyRegex GoesOn = Py.Re(@"^\W*(?:you|u|ur|your|yours|yeah|yea|yes|yep|ya|nah|no|nope|lol|lmao|haha\w*|what|why|how|wait|wdym|huh|ok|okay|true|same|fr|really|and|but|so|exactly|agreed|thats|that's|wym)\b|\?\s*$", PyReFlags.I);
    public static readonly PyRegex QuietAsk = Py.Re(
        @"\b(?:shu+t+\s*(?:u+p+|it)|shutup|stfu|sh+\s*up|b(?:e|ee)?\s+qu?(?:ie|ei|i|e)a?t+e?|quiet\s+down|stop\s+(?:ta?l?k\w*|yap\w*|spam\w*|chatt?\w*)|" +
        @"go\s+a+wa+y+|leave\s+(?:us|me)\s+(?:a+lone|alon)|(?<!un)mute(?:\s+(?:yourself|urself|it))?|zip\s+it|hush)\b", PyReFlags.I);
    public static readonly PyRegex Unquiet = Py.Re(@"\b(?:un-?mute\w*|un-?quiet|you\s+can\s+(?:talk|speak|chat)\s+(?:again|now)|u\s+can\s+(?:talk|speak)\s+(?:again|now)|talk\s+again)\b", PyReFlags.I);
    public static readonly PyRegex ComeBack = Py.Re(@"\bcome\s+back\b", PyReFlags.I);
    public static readonly PyRegex Not = Py.Re(@"\b(?:don'?t|dont|do\s+not|no\s+need\s+to|never|not|didn'?t|didnt)\W+(?:\w+\W+){0,2}$", PyReFlags.I);
    public static readonly PyRegex Rude = Py.Re(@"\b(?:stfu|fuck\w*|shut\s+(?:the|your|ur)\b|stupid|dumb\w*|idiot\w*|nobody\s+asked|bitch\w*|annoying|cringe|useless|trash)\b", PyReFlags.I);
    public static readonly IReadOnlyList<string> Acks = ["ok ok, going quiet", "fine, zipping it", "got it, i'll stay quiet for a bit", "alright, shutting up now", "say less, going quiet"];
    public static readonly PyRegex Vent = Py.Re(@"\b(sad|depressed|depressing|vent\w*|crying|cried|lonely|anxious|anxiety|panic\w*|hate\s+my\s+life|my\s+life\s+sucks|breakup|broke\s+up|funeral|died|passed\s+away|grief|kms|kill\s*my\s*self|kill\s+me|suicid\w*|self\s*harm|wanna\s+die|want\s+to\s+die|end\s+it\s+all|unalive\w*|hurt\s+my\s*self)\b", PyReFlags.I);

    static readonly PyRegex triple = Py.Re(@"(.)\1{2,}");

    public static string Squeeze(object? text) => triple.Sub(@"\1\1", Py.Lower(Py.Str(text)));

    public static bool WantsQuiet(object? text)
    {
        var low = Squeeze(text);
        if (Unquiet.Search(low) != null) return false;
        var hit = QuietAsk.Search(low);
        return hit != null && Not.Search(Py.Slice(low, 0, hit.Start())) == null;
    }

    public static bool WantsBack(object? text, bool direct = false)
    {
        var low = Squeeze(text);
        return Unquiet.Search(low) != null || (direct && ComeBack.Search(low) != null);
    }

    public sealed class Window
    {
        public HashSet<long> With { get; } = new();
        public double Start { get; set; }
        public double Last { get; set; }
    }

    public Convo(ILlmClient? llm, Platform platform, IGpu? gpu = null, Func<double>? clock = null, double? secs = null, double? most = null)
    {
        Clock = clock ?? platform.Clock.Monotonic;
        Secs = secs ?? SecsSet;
        Most = most ?? MostSet;
        Ask = new Decider(llm, platform, cooldown: 0, clock: Clock, gpu: gpu, prompt: AskSet, shots: AskShots);
    }

    public Func<double> Clock { get; set; }
    public double Secs { get; set; }
    public double Most { get; set; }
    public OrderedDictionary<long, Window> Open { get; } = new();
    public Decider Ask { get; }

    public void Spoke(long channelId, long authorId = 0)
    {
        var now = Clock();
        var w = Live(channelId, now);
        if (w == null) Open[channelId] = w = new Window { Start = now, Last = now };
        w.Last = now;
        if (authorId != 0) w.With.Add(authorId);
    }

    public Window? Live(long channelId, double? now = null)
    {
        var at = now ?? Clock();
        if (Open.TryGetValue(channelId, out var w) && at - w.Last < Secs && at - w.Start < Most) return w;
        Open.Remove(channelId);
        return null;
    }

    public void End(long channelId) => Open.Remove(channelId);

    public string? Rule(Incoming msg, IReadOnlyList<Row>? recent = null)
    {
        var now = Clock();
        var w = Live(msg.ChannelId, now);
        if (w == null || msg.FromBot) return null;
        if (msg.RepliedOther || At.Search(msg.Text) != null) return null;
        var rows = (recent ?? []).ToList();
        if (rows.Count > 0 && Equals(rows[^1].Get("message_id"), msg.Id)) rows = rows.Take(rows.Count - 1).ToList();
        var after = 0;
        for (var i = rows.Count - 1; i >= 0; i--)
        {
            if (Py.Truthy(rows[i].Get("is_bot"))) break;
            after++;
        }
        var names = rows.Skip(Math.Max(0, rows.Count - 12))
            .Where(r => !Py.Truthy(r.Get("is_bot")) && !Equals(r.Get("author_id"), msg.AuthorId))
            .Select(r => r.ContainsKey("author_name") ? Py.Str(r.Get("author_name")) : "")
            .ToHashSet();
        if (names.Any(n => Py.Len(n) >= 3 && Py.Re(Py.F(@"\b%s\b", Py.ReEscape(n)), PyReFlags.I).Search(msg.Text) != null)) return "maybe";
        if (w.With.Contains(msg.AuthorId)) return "yes";
        if (after == 0 && (now - w.Last <= Quick || GoesOn.Search(msg.Text) != null)) return "yes";
        return "maybe";
    }

    public async Task<bool> Follows(Incoming msg, IReadOnlyList<Row> recent, string transcript)
    {
        var verdict = Rule(msg, recent);
        if (verdict == "maybe") return await Ask.ShouldSpeak(msg.ChannelId, transcript);
        return verdict == "yes";
    }

    public bool VoiceFollows(long channelId, long authorId)
    {
        var w = Live(channelId);
        return w != null && w.With.Contains(authorId);
    }

    public static List<string> Extras(Initiative init, IRandom rng)
    {
        var knobs = init.Knobs();
        var output = new List<string>();
        if (rng.Random() < Initiative.K(knobs, "react")) output.Add(ReactNote);
        if (rng.Random() < 0.25) output.Add(QuestionNote);
        return output;
    }

    public static async Task Acknowledge(CinderCore core, Incoming msg, string line)
    {
        var ctx = new RunContext
        {
            ChannelId = msg.ChannelId,
            GuildId = msg.GuildId,
            TriggerMessageId = msg.Id,
            AuthorId = msg.AuthorId,
            AuthorName = msg.AuthorName,
            TriggerText = msg.Text,
            ViaVoice = msg.ViaVoice,
        };
        await core.SayPlain(msg, ctx, line);
    }

    public static async Task<string?> Hush(CinderCore core, Incoming msg, bool direct, IReadOnlyList<Row> recent, string transcript, JsonObject info)
    {
        var init = core.Initiative;
        var now = init.Clock();
        init.Saw(msg, now);
        if (init.Quiet(now))
        {
            if (WantsBack(msg.Text, direct))
            {
                init.Unquiet(now, "asked");
                return null;
            }
            if (direct && WantsQuiet(msg.Text)) return "hushed";
            return direct ? null : "quiet";
        }
        var follow = false;
        if (!direct)
        {
            if (msg.ViaVoice) follow = core.Convo.VoiceFollows(msg.ChannelId, msg.AuthorId);
            else follow = await core.Convo.Follows(msg, recent, transcript);
        }
        if ((direct || follow) && WantsQuiet(msg.Text))
        {
            init.Hush(now);
            core.Convo.End(msg.ChannelId);
            var voice = (core.Agent.Tools as Tools)?.Voice;
            if (voice != null && voice.Connected)
            {
                var here = msg.ViaVoice;
                if (!here) here = await core.Surface.VoiceChannelOf(msg.AuthorId) == voice.ChannelId;
                if (here)
                {
                    init.Left(voice.ChannelId ?? 0, now);
                    try
                    {
                        await voice.LeaveVc("told to be quiet");
                    }
                    catch (Exception err) when (!Errs.Cancel(err))
                    {
                        core.Platform.Out.Print(Py.F("leaving on quiet failed: %r", err));
                    }
                }
            }
            if (Rude.Search(msg.Text) == null) await Acknowledge(core, msg, core.Platform.Random.Choice(Acks));
            return "hushed";
        }
        if (follow)
        {
            info["follow"] = true;
            info["talk"] = string.Join("\n\n", new[] { FollowNote }.Concat(Extras(init, core.Platform.Random)));
            core.Poked = core.Clock();
        }
        return null;
    }

    public static async Task<bool> Chime(CinderCore core, Incoming msg, string transcript, JsonObject info)
    {
        var init = core.Initiative;
        var (ok, _) = init.Allowed("reply", msg.ChannelId, init.Clock());
        if (!ok || Vent.Search(msg.Text) != null || !init.Allowed("chime", msg.ChannelId, init.Clock()).Ok) return false;
        if (Py.Str(core.Memory.GetState("verify_channel") ?? "") == Py.Str(msg.ChannelId)) return false;
        if (await core.Surface.RestrictedChannel(msg.ChannelId)) return false;
        if (!await core.Decider.ShouldSpeak(msg.ChannelId, transcript, Lean)) return false;
        info["chime"] = true;
        info["talk"] = string.Join("\n\n", Extras(init, core.Platform.Random));
        return true;
    }

    public static void Sent(CinderCore core, Incoming msg, JsonObject info, RunResult result)
    {
        if (result.Sent.Count == 0) return;
        core.Convo.Spoke(msg.ChannelId, msg.AuthorId);
        var init = core.Initiative;
        var now = init.Clock();
        if (msg.Dm) return;
        init.SawOwn(msg.ChannelId, now, voice: msg.ViaVoice);
        if (info["chime"] is { } c && Py.Truthy(PyJson.ToPlain(c))) { init.Mark("reply", msg.ChannelId, now, "sent"); init.Mark("chime", msg.ChannelId, now, "sent"); }
    }
}
