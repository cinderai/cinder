using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Fakes;

namespace Cinder.Tests;

public class FaceReadTests
{
    public static readonly (string Text, string Want)[] Labeled =
    [
        ("lmao you actually fell for that", "laugh"),
        ("hahahaha no way you did that", "laugh"),
        ("lol ok", "laugh"),
        ("😂😂 i can't", "laugh"),
        ("i'm dead 💀", "laugh"),
        ("[laugh] stop it you're killing me", "laugh"),
        ("xD that's so dumb", "laugh"),
        ("pffft okay", "laugh"),
        ("yay you're back!!", "happy"),
        ("aww thank you, that's so sweet", "happy"),
        ("i love this song", "happy"),
        ("good morning chat ^_^", "happy"),
        ("this is so cool :D", "happy"),
        ("hehe okay fine", "happy"),
        ("let's go!!! we won", "happy"),
        ("you're the best 🥰", "happy"),
        ("nice, glad it worked", "happy"),
        ("cute cat <3", "happy"),
        ("heh, skill issue", "smug"),
        ("obviously i was right", "smug"),
        ("nice try 😏", "smug"),
        ("told you so ;)", "smug"),
        ("oh great, just great. another bug", "smug"),
        ("yeah right, like that's gonna happen", "smug"),
        ("i'm not surprised at all", "smug"),
        ("wow thanks for nothing /s", "smug"),
        ("as expected, i win again~", "smug"),
        ("too easy honestly", "smug"),
        ("i'm so sorry that happened", "sad"),
        ("i miss you guys T_T", "sad"),
        ("that's really sad 😢", "sad"),
        ("i'm not happy about it", "sad"),
        ("nobody wants to play with me...", "sad"),
        ("[sigh] fine, whatever you say", "sad"),
        ("oh no, rip your save file", "sad"),
        ("i've been crying all day ;_;", "sad"),
        ("wait what?!", "surprised"),
        ("no way!! really?", "surprised"),
        ("omg did you see that", "surprised"),
        ("whoa, that's huge", "surprised"),
        ("[gasp] you didn't", "surprised"),
        ("holy crap o_O", "surprised"),
        ("wtf just happened 😱", "surprised"),
        ("you're kidding me", "surprised"),
        ("*yawns* so sleepy", "sleepy"),
        ("i'm exhausted, going to bed", "sleepy"),
        ("zzz", "sleepy"),
        ("five more minutes... 😴", "sleepy"),
        ("eepy time", "sleepy"),
        ("it's so late, i'm tired", "sleepy"),
        ("ugh, stop it", "annoyed"),
        ("shut up, that's so annoying", "annoyed"),
        ("bruh. seriously?", "annoyed"),
        ("i hate mondays 😡", "annoyed"),
        ("-_- not again", "annoyed"),
        ("that's not funny", "annoyed"),
        ("leave me alone >:(", "annoyed"),
        ("how dare you 🙄", "annoyed"),
        ("ok", "neutral"),
        ("the server restarts at 5", "neutral"),
        ("i'm playing minecraft right now", "neutral"),
        ("send me the link", "neutral"),
        ("what time is it there", "neutral"),
        ("i was at the store earlier", "neutral"),
        ("it's not bad", "neutral"),
        ("i'm not mad", "neutral"),
        ("check https://example.com/a/b", "neutral"),
        ("meet at 10:30 tomorrow", "neutral"),
    ];

    public const double Target = 0.92;

    [Fact]
    public void Labeled_lines_hit_the_target()
    {
        Assert.True(Labeled.Length >= 60);
        var misses = new List<string>();
        foreach (var (text, want) in Labeled)
        {
            var got = FaceRead.Read(text);
            if (got.Emotion != want) misses.Add(Py.F("%r want %s got %s (%s)", text, want, got.Emotion, got.Why));
        }
        var hit = 1.0 - (double)misses.Count / Labeled.Length;
        Assert.True(hit >= Target, Py.F("accuracy %.3f below %.2f:\n%s", hit, Target, string.Join("\n", misses)));
    }

    [Fact]
    public void Every_label_is_a_face_the_avatar_has()
    {
        foreach (var (_, want) in Labeled) Assert.Contains(want, Avatar.Emotions);
        foreach (var e in FaceRules.Order) Assert.Contains(e, Avatar.Emotions);
        foreach (var faces in FaceRules.Idle.Values)
            foreach (var (face, _) in faces) Assert.Contains(face, Avatar.Emotions);
        foreach (var (k, _) in FaceRules.MoodBias) Assert.Contains(k, Avatar.Moods);
    }

    [Theory]
    [InlineData("i love it", "happy")]
    [InlineData("i don't love it", "sad")]
    [InlineData("that's funny lol", "laugh")]
    [InlineData("not funny", "annoyed")]
    [InlineData("i'm not sad", "neutral")]
    [InlineData("never been so happy", "sad")]
    public void Negation_flips_or_cancels(string text, string want) => Assert.Equal(want, FaceRead.Read(text).Emotion);

    [Theory]
    [InlineData("T_T", "sad")]
    [InlineData(";_;", "sad")]
    [InlineData("-_-", "annoyed")]
    [InlineData("^_^", "happy")]
    [InlineData(">:(", "annoyed")]
    [InlineData(">:)", "smug")]
    [InlineData("o_O", "surprised")]
    [InlineData("uwu", "happy")]
    public void Kaomoji_read_right(string text, string want) => Assert.Equal(want, FaceRead.Read(text).Emotion);

    [Fact]
    public void Punctuation_and_caps_raise_the_level()
    {
        var calm = FaceRead.Read("nice");
        var loud = FaceRead.Read("NICE!!! so cool");
        Assert.Equal("happy", calm.Emotion);
        Assert.True(loud.Level > calm.Level, loud.Why);
        Assert.Equal("surprised", FaceRead.Read("you did what?!").Emotion);
        Assert.Equal(3, FaceRead.Read("HAHAHAHA 😂😂").Level);
    }

    [Fact]
    public void Mood_tips_close_calls()
    {
        var line = "heh nice";
        Assert.Equal("smug", FaceRead.Read(line, "smug").Emotion);
        Assert.Equal("happy", FaceRead.Read(line, "soft").Emotion);
        Assert.Equal("sleepy", FaceRead.Read("mmh okay...", "sleepy").Emotion);
        Assert.Equal("neutral", FaceRead.Read("send the file", "hyper").Emotion);
    }

    [Fact]
    public void Sentences_keep_their_offsets()
    {
        var text = "haha okay. that's sad though... wait what?!";
        var parts = FaceRead.Sentences(text);
        Assert.Equal(3, parts.Count);
        foreach (var (start, part) in parts) Assert.Equal(part, text.Substring(start, part.Length));
        Assert.Equal(["laugh", "sad", "surprised"], parts.Select(p => FaceRead.Read(p.Text).Emotion).ToArray());
    }

    [Theory]
    [InlineData("you're so dumb", "annoyed")]
    [InlineData("shut up cinder", "annoyed")]
    [InlineData("good job cinder, proud of you", "happy")]
    [InlineData("lmao cinder", "happy")]
    [InlineData("my cat died today", "sad")]
    [InlineData("CINDER LOOK AT THIS", "surprised")]
    [InlineData("what are you doing", "neutral")]
    public void Hearing_maps_to_a_listening_face(string text, string want) => Assert.Equal(want, FaceRead.Hear(text).Face.Emotion);

    [Fact]
    public void Questions_and_loud_lines_are_flagged()
    {
        Assert.True(FaceRead.Hear("what are you doing?").Question);
        Assert.True(FaceRead.Hear("do you like cats").Question);
        Assert.False(FaceRead.Hear("i like cats").Question);
        Assert.True(FaceRead.Hear("NO WAY THAT HAPPENED").Loud);
    }

    [Fact]
    public void Markers_are_stripped_but_sound_tags_stay()
    {
        Assert.Equal("smug", FaceRead.Marker("[smug] you wish"));
        Assert.Equal("annoyed", FaceRead.Marker("ugh [Angry]"));
        Assert.Null(FaceRead.Marker("[laugh] okay"));
        Assert.Equal("  you wish", FaceRead.Strip("[smug] you wish"));
        Assert.Equal("[laugh] ok [sigh]", FaceRead.Strip("[laugh] ok [sigh]"));
        Assert.Equal("you wish", Tools.CleanText("[smug] you wish", () => 0.9));
    }
}

[Collection("core")]
public class FaceDirectorTests
{
    sealed class Rig
    {
        public double Now = 1000;
        public readonly AvatarBus Bus;
        public readonly AvatarSub Sub;
        public readonly FaceDirector Face;

        public Rig(string? mood = null, int hour = 14)
        {
            Bus = new AvatarBus(clock: () => Now);
            Sub = Bus.Subscribe();
            Bus.Loop = null;
            if (mood != null) Bus.Publish(new JsonObject { ["type"] = "mood", ["mood"] = mood });
            Face = Bus.Director;
            Face.Hour = _ => hour;
            Drain();
        }

        public List<JsonObject> Drain()
        {
            var output = new List<JsonObject>();
            while (!Sub.Empty) output.Add(Sub.Take()!);
            return output;
        }

        public List<string> Faces() => Drain().Where(e => (string?)e["type"] == "emotion").Select(e => (string)e["emotion"]!).ToList();

        public void Run(double seconds, double step = 0.1)
        {
            var end = Now + seconds;
            while (Now < end - 1e-9)
            {
                Now = Math.Round(Now + step, 6);
                Face.Tick();
            }
        }
    }

    [Fact]
    public void A_reply_shows_its_face_then_drifts_back()
    {
        var r = new Rig();
        r.Face.Reply("lmao no way");
        var ev = r.Drain().Single();
        Assert.Equal("laugh", (string)ev["emotion"]!);
        var ms = (long)ev["ms"]!;
        Assert.InRange(ms, 1200, 6000);
        r.Now += ms / 1000.0 + 0.01;
        Assert.Null(r.Face.Showing());
    }

    [Fact]
    public void Plain_text_moves_nothing()
    {
        var r = new Rig();
        r.Face.Reply("the server restarts at 5");
        Assert.Empty(r.Drain());
    }

    [Fact]
    public void Faces_hold_at_least_the_minimum_before_a_switch()
    {
        var r = new Rig();
        r.Face.Reply("aww thanks");
        Assert.Equal(["happy"], r.Faces());
        r.Now += 0.4;
        r.Face.Reply("ugh, stop");
        Assert.Empty(r.Faces());
        r.Run(FaceRules.MinHold - 0.4 - 0.15);
        Assert.Empty(r.Faces());
        r.Run(0.3);
        Assert.Equal(["annoyed"], r.Faces());
    }

    [Fact]
    public void A_much_stronger_feeling_breaks_through_the_hold()
    {
        var r = new Rig();
        r.Face.Reply("ok cool");
        Assert.Equal(["happy"], r.Faces());
        r.Now += 0.2;
        r.Face.Reply("HAHAHAHA 😂😂🤣");
        Assert.Equal(["laugh"], r.Faces());
    }

    [Fact]
    public void Same_face_does_not_flicker()
    {
        var r = new Rig();
        for (var i = 0; i < 6; i++)
        {
            r.Face.Reply("nice");
            r.Now += 0.3;
        }
        Assert.Single(r.Faces());
    }

    [Fact]
    public void Stale_waiting_faces_are_dropped()
    {
        var r = new Rig();
        r.Face.Reply("yay!!");
        r.Drain();
        r.Now += 0.2;
        r.Face.Reply("sorry");
        r.Now += FaceRules.WaitKeep + 1;
        r.Face.Tick();
        Assert.Empty(r.Faces());
    }

    [Fact]
    public void Speech_changes_face_per_sentence_on_the_timeline()
    {
        var r = new Rig();
        var text = "haha that was great. but now i'm sad about it. wait what?!";
        var start = (long)(r.Now * 1000);
        var said = r.Face.Speech(text, start, 6.0, "neutral");
        Assert.Equal("laugh", said);
        Assert.Equal(2, r.Face.Planned());
        r.Run(1.0);
        Assert.Empty(r.Faces());
        r.Run(2.5);
        Assert.Equal(["sad"], r.Faces());
        r.Run(2.0);
        var last = r.Drain().Single(e => (string?)e["type"] == "emotion");
        Assert.Equal("surprised", (string)last["emotion"]!);
        Assert.True((long)last["ms"]! >= FaceRules.SpeechTail * 1000);
    }

    [Fact]
    public void Speech_beats_keep_the_minimum_spacing()
    {
        var r = new Rig();
        var said = r.Face.Speech("lol. sad. omg. ugh. yay.", (long)(r.Now * 1000), 2.0, "neutral");
        Assert.Equal("laugh", said);
        var times = new List<double>();
        var last = r.Now;
        for (var i = 0; i < 40; i++)
        {
            r.Run(0.1);
            if (r.Faces().Count > 0) times.Add(r.Now);
        }
        Assert.True(times.Count <= 1);
        if (times.Count == 1) Assert.True(times[0] - last >= FaceRules.MinHold - 0.11);
    }

    [Fact]
    public void Calm_sentence_mid_speech_returns_to_baseline()
    {
        var r = new Rig();
        r.Face.Speech("hahaha oh man. anyway the update is out tomorrow and you can grab it then.", (long)(r.Now * 1000), 5.0, "neutral");
        r.Run(5);
        Assert.Equal(["neutral"], r.Faces());
    }

    [Fact]
    public void Pinned_face_beats_the_classifier()
    {
        var r = new Rig();
        Avatar.Express("smug", 6, r.Bus);
        r.Drain();
        r.Face.Reply("i'm so sorry 😢");
        r.Face.Hear("you're dumb", "mia", false);
        Assert.Empty(r.Faces());
        var said = Avatar.Speaking("x"u8.ToArray(), "oh no that's sad", to: r.Bus);
        Assert.Equal("smug", (string?)said!["emotion"]);
        r.Now += 7;
        r.Face.Reply("i'm so sorry 😢");
        Assert.Equal(["sad"], r.Faces());
    }

    [Fact]
    public void Speaking_uses_the_classifier_and_falls_back_to_mood()
    {
        var r = new Rig("soft");
        Avatar.EnvelopeOf = _ => Enumerable.Repeat(0.5, 150).ToList();
        try
        {
            Assert.Equal("happy", (string?)Avatar.Speaking("x"u8.ToArray(), "the server restarts at 5", to: r.Bus)!["emotion"]);
            r.Now += 5;
            Assert.Equal("sad", (string?)Avatar.Speaking("x"u8.ToArray(), "oh no, i'm so sorry", to: r.Bus)!["emotion"]);
            r.Now += 5;
            Assert.Equal("laugh", (string?)Avatar.Speaking("x"u8.ToArray(), "[laugh] okay", to: r.Bus)!["emotion"]);
        }
        finally
        {
            Avatar.EnvelopeOf = w => Avatar.Envelope(w);
        }
    }

    [Fact]
    public void Hearing_a_question_turns_her_head_and_insults_make_her_wince()
    {
        var r = new Rig();
        r.Face.Hear("cinder what are you doing?", "mia", false);
        var evs = r.Drain();
        Assert.Equal(["listening"], evs.Select(e => (string)e["type"]!));
        Assert.Equal("mia", (string)evs[0]["who"]!);
        r.Now += 5;
        r.Face.Hear("shut up cinder", "mia", false);
        Assert.Equal(["annoyed"], r.Faces());
        r.Now += 5;
        r.Face.Hear("SHUT UP CINDER YOU'RE SO DUMB", "mia", false);
        var loud = r.Drain();
        Assert.Contains(loud, e => (string?)e["type"] == "emote" && (string?)e["kind"] == "anger");
    }

    [Fact]
    public void Voice_hearing_skips_the_listening_event()
    {
        var r = new Rig();
        r.Face.Hear("good job cinder", "mia", true);
        var evs = r.Drain();
        Assert.Equal(["emotion"], evs.Select(e => (string)e["type"]!));
        Assert.Equal("happy", (string)evs[0]["emotion"]!);
    }

    [Fact]
    public void Loud_lines_make_a_short_startle()
    {
        var r = new Rig();
        r.Face.Hear("CINDER LOOK AT THIS", "mia", true);
        var ev = r.Drain().Single();
        Assert.Equal("surprised", (string)ev["emotion"]!);
        Assert.Equal((long)FaceRules.LoudBlipMs, (long)ev["ms"]!);
    }

    [Fact]
    public void She_does_not_react_over_her_own_speech()
    {
        var r = new Rig();
        r.Bus.Until = r.Now + 3;
        r.Face.Hear("aww thanks", "mia", true);
        Assert.Empty(r.Drain());
    }

    [Fact]
    public void Idle_micro_expressions_are_seeded_and_mood_shaped()
    {
        List<string> Day(string mood, int hour)
        {
            var r = new Rig(mood, hour);
            var seen = new List<string>();
            for (var i = 0; i < 1200; i++)
            {
                r.Run(0.5, 0.5);
                seen.AddRange(r.Faces());
            }
            return seen;
        }
        var a = Day("smug", 14);
        Assert.Equal(a, Day("smug", 14));
        Assert.InRange(a.Count, 15, 120);
        Assert.DoesNotContain("smug", a);
        var hyper = Day("hyper", 14);
        Assert.True(hyper.Count > a.Count);
        var night = Day("hyper", 2);
        Assert.True(night.Count(f => f == "sleepy") > night.Count / 3);
        Assert.DoesNotContain("sleepy", hyper);
    }

    [Fact]
    public void Idle_waits_while_she_is_busy()
    {
        var r = new Rig("hyper");
        Avatar.Thinking(r.Bus);
        r.Run(60, 0.5);
        Assert.Empty(r.Faces());
        Avatar.Done(r.Bus);
        r.Run(60, 0.5);
        Assert.NotEmpty(r.Faces());
    }

    [Fact]
    public void No_viewers_means_no_idle_work()
    {
        var bus = new AvatarBus(clock: () => 0);
        var now = 0.0;
        bus.Clock = () => now;
        for (var i = 0; i < 600; i++)
        {
            now += 0.5;
            bus.Director.Tick();
        }
        Assert.Empty(bus.Director.Log());
    }

    public static readonly (string Text, string Want)[] VoiceLines =
    [
        ("i miss you guys T_T", "sad"),
        ("that's rough 😢", "sad"),
        ("nice try 😏", "smug"),
        ("five more minutes... 😴", "sleepy"),
        ("as expected, i win again~", "smug"),
        ("this is so cool :D", "happy"),
        ("leave me alone >:(", "annoyed"),
        ("lol ok", "laugh"),
        ("wait what?!", "surprised"),
        ("i hate mondays 😡", "annoyed"),
    ];

    [Fact]
    public void Voice_parts_keep_the_feeling_the_speech_pipeline_strips()
    {
        var misses = new List<string>();
        foreach (var (text, want) in VoiceLines)
        {
            var r = new Rig();
            r.Face.Sent(text, true);
            var parts = Cinder.Core.Voice.Sentences(Cinder.Core.Voice.Speakable(text));
            var got = r.Face.Speech(parts[0], (long)(r.Now * 1000), 2, "neutral");
            if (got != want) misses.Add(Py.F("%r -> %r want %s got %s", text, parts[0], want, got));
        }
        Assert.True(misses.Count <= 1, string.Join("\n", misses));
    }

    [Fact]
    public void Voice_hints_expire()
    {
        var r = new Rig();
        r.Face.Sent("that's rough 😢", true);
        r.Now += FaceRules.HintKeep + 1;
        Assert.Equal("neutral", r.Face.Speech("that's rough", (long)(r.Now * 1000), 2, "neutral"));
    }

    [Fact]
    public void Idle_ends_the_speech_plan()
    {
        var r = new Rig();
        r.Face.Speech("haha ok. so sad. wow!", (long)(r.Now * 1000), 8, "neutral");
        Assert.True(r.Face.Planned() > 0);
        Avatar.Done(r.Bus);
        Assert.Equal(0, r.Face.Planned());
    }

    [Fact]
    public void Emote_events_pass_clean_only_with_known_kinds()
    {
        Assert.Equal("anger", (string?)Avatar.Clean(new JsonObject { ["type"] = "emote", ["kind"] = "anger" })!["kind"]);
        Assert.Null(Avatar.Clean(new JsonObject { ["type"] = "emote", ["kind"] = "boom" }));
    }

    [Fact]
    public void Mood_change_moves_the_baseline()
    {
        var r = new Rig("soft");
        r.Face.Reply("nice");
        Assert.Empty(r.Faces());
        Avatar.Mood("sassy", r.Bus);
        r.Drain();
        r.Face.Reply("nice");
        Assert.Equal(["happy"], r.Faces());
    }
}

[Collection("core")]
public class FaceToolTests
{
    [Fact]
    public void Inline_marker_pins_the_face_and_never_reaches_chat()
    {
        var bus = new AvatarBus();
        Avatar.Bus = bus;
        var sub = bus.Subscribe();
        bus.Loop = null;
        var r = new ToolRig();
        var output = r.Call("send_message", """{"text": "[smug] you wish you could beat me"}""");
        Assert.StartsWith("sent", output);
        Assert.DoesNotContain(r.Surface.Events, e => e.Any(x => x is string t && t.Contains("[smug]")));
        Assert.Contains(r.Surface.Events, e => e.Any(x => x is string t && t.Contains("you wish")));
        Assert.Equal("smug", bus.Pinned());
        var evs = new List<JsonObject>();
        while (!sub.Empty) evs.Add(sub.Take()!);
        Assert.Equal(["smug"], evs.Where(e => (string?)e["type"] == "emotion").Select(e => (string)e["emotion"]!));
    }

    [Fact]
    public void Text_reply_moves_her_face()
    {
        var bus = new AvatarBus();
        Avatar.Bus = bus;
        var sub = bus.Subscribe();
        bus.Loop = null;
        var r = new ToolRig();
        r.Call("send_message", """{"text": "lmao no way you did that 😂"}""");
        var evs = new List<JsonObject>();
        while (!sub.Empty) evs.Add(sub.Take()!);
        Assert.Contains(evs, e => (string?)e["type"] == "emotion" && (string?)e["emotion"] == "laugh");
    }
}
