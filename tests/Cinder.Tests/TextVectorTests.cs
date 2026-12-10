using System.Text.Json.Nodes;
using Cinder.Core;
using Xunit.Abstractions;

namespace Cinder.Tests;

public class TextVectorTests(ITestOutputHelper output)
{
    static readonly Lazy<JsonObject> data = new(() => (JsonObject)PyJson.Loads(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "vectors", "p2.json")))!);

    static JsonObject Data => data.Value;

    static List<string> Texts => ((JsonArray)Data["texts"]!).Select(n => (string)n!).ToList();

    static string Canon(JsonNode? n) => Py.JsonDumps(n);

    static JsonNode? Span(PyMatch? m) => m == null ? null : PyJson.FromPlain(new object?[] { m.Start(), m.End(), m.Value, m.Groups().ToList() });

    static Dictionary<string, PyRegex> Named()
    {
        var map = new Dictionary<string, PyRegex>
        {
            ["tools.EMOJI"] = Voice.Emoji, ["tools.SLURS"] = Tools.Slurs, ["tools.ZERO_WIDTH"] = Tools.ZeroWidth, ["tools.INNOCENT"] = Tools.Innocent,
            ["tools.SPACED"] = Tools.Spaced, ["tools.MASS"] = Tools.Mass, ["tools.ROLE_PING"] = Tools.RolePing, ["tools.INVITE"] = Tools.Invite,
            ["tools.AI_TELLS"] = Tools.AiTells, ["tools.LEAKS"] = Tools.Leaks, ["tools.SELF_ASK"] = Tools.SelfAsk, ["tools.SELF_PIC"] = Tools.SelfPic,
            ["tools.IMAGE_ASK"] = Tools.ImageAsk, ["tools.AGAIN"] = Tools.Again, ["tools.SPICY"] = Tools.Spicy, ["tools.VENTING"] = Tools.Venting,
            ["tools.BARE"] = Tools.Bare, ["tools.ADULT_ASK"] = Tools.AdultAsk, ["tools.SELF_AGE"] = Tools.SelfAge, ["tools.THEY_YOUNG"] = Tools.TheyYoung,
            ["tools.TOOL_TALK"] = Py.Re(Tools.ToolTalk.Pattern.Replace("set_background|", "").Replace("set_outfit|", "").Replace("|stage_screen", "").Replace("steam_\\w+|launcher_\\w+|game_session|", ""), Tools.ToolTalk.Flags), ["tools.CODEY"] = Tools.Codey, ["tools.LEWD"] = Tools.Lewd, ["tools.ACTING"] = Tools.Acting,
            ["tools.STAGE"] = Tools.Stage, ["core.ADDRESS"] = CinderCore.Address, ["core.JOIN_ASK"] = CinderCore.JoinAsk, ["core.LEAVE_ASK"] = CinderCore.LeaveAsk,
            ["core.CLIP_ASK"] = CinderCore.ClipAsk, ["core.SHOT_ASK"] = CinderCore.ShotAsk, ["core.REMEMBER_ASK"] = CinderCore.RememberAsk,
            ["core.FORGET_ASK"] = CinderCore.ForgetAsk, ["core.NAME_ONLY"] = CinderCore.NameOnly, ["core.HORNY"] = CinderCore.Horny,
            ["core.AIMED"] = CinderCore.Aimed, ["core.HEAVY"] = CinderCore.Heavy,
            ["voice.NAME"] = Voice.Name, ["voice.TAG"] = Voice.Tag, ["train_clean.LINK"] = TrainClean.Link,
            ["train_clean.MENTION"] = TrainClean.Mention, ["train_clean.BIG_ID"] = TrainClean.BigId, ["train_clean.PREFIX"] = TrainClean.Prefix,
            ["profiles.HIDDEN"] = Profiles.Hidden, ["profiles.RESERVED"] = Profiles.Reserved, ["profiles.LEWD"] = Profiles.Lewd,
            ["shell.SECRETS"] = Desktop.Secrets, ["shell.BG"] = Shell.Bg, ["shell.ANSI"] = Shell.Ansi, ["desktop.KEY_NAME"] = Desktop.KeyName,
            ["webtools.NSFW"] = WebTools.Nsfw, ["safety_terms.MINOR"] = SafetyTerms.MinorRe, ["safety_terms.AGES"] = SafetyTerms.Ages,
            ["safety_terms.REAL"] = SafetyTerms.RealRe, ["safety_terms.MENTION"] = SafetyTerms.Mention,
        };
        for (var i = 0; i < Tools.Extras.Count; i++) map[Py.F("tools.EXTRAS[%d]", i)] = Tools.Extras[i].Re;
        for (var i = 0; i < Voice.Acts.Count; i++) map[Py.F("voice.ACTS[%d]", i)] = Voice.Acts[i].Re;
        for (var i = 0; i < Shell.Blocks.Count; i++) map[Py.F("shell.BLOCKS[%d]", i)] = Shell.Blocks[i].Re;
        map["web.ANSI"] = WebMod.Ansi;
        for (var i = 0; i < WebMod.Patterns.Count; i++) map[Py.F("web.PATTERNS[%d]", i)] = WebMod.Patterns[i];
        for (var i = 0; i < WebMod.Blocks.Count; i++) map[Py.F("web.BLOCKS[%d]", i)] = WebMod.Blocks[i].Re;
        return map;
    }

    [Fact]
    public void Regex_constants_are_byte_identical()
    {
        var map = Named();
        var bad = new List<string>();
        foreach (var node in (JsonArray)Data["patterns"]!)
        {
            var name = (string)node!["name"]!;
            if (!map.TryGetValue(name, out var re)) { bad.Add("missing " + name); continue; }
            if (re.Pattern != (string)node["pattern"]! || (int)re.Flags != Vectors.I(node["flags"])) bad.Add(name);
        }
        Assert.Empty(bad);
        var lead = Tools.LeadTool.Pattern;
        var names = Py.Sorted(lead.Substring(7, lead.IndexOf(')') - 7).Split('|').Where(n => n != "set_background" && n != "set_outfit" && n != "stage_screen"));
        Assert.Equal(Canon(Data["consts"]!["tools.LEAD_TOOL"]), Canon(PyJson.FromPlain(names)));
    }

    [Fact]
    public void Adversarial_regex_vectors_match_python()
    {
        var texts = Texts;
        var bad = new List<string>();
        foreach (var node in (JsonArray)Data["patterns"]!)
        {
            var re = Py.Re((string)node!["pattern"]!, (PyReFlags)Vectors.I(node["flags"]));
            var search = (JsonArray)node["search"]!;
            var findall = (JsonArray)node["findall"]!;
            var sub = (JsonArray)node["sub"]!;
            for (var i = 0; i < texts.Count; i++)
            {
                var t = texts[i];
                Check(bad, node, "search", t, search[i], () => Span(re.Search(t)));
                Check(bad, node, "findall", t, findall[i], () => PyJson.FromPlain(re.FindAll(t)));
                Check(bad, node, "sub", t, sub[i], () => JsonValue.Create(re.Sub(@"<\g<0>>", t)));
            }
        }
        foreach (var line in bad.Take(40)) output.WriteLine(line);
        Assert.True(bad.Count == 0, bad.Count + " regex rows differ, first: " + bad.FirstOrDefault());
    }

    static void Check(List<string> bad, JsonNode node, string op, string text, JsonNode? want, Func<JsonNode?> run)
    {
        JsonNode? got;
        try { got = run(); }
        catch (Exception e) { got = JsonValue.Create("crash: " + e.Message); }
        if (Canon(got) != Canon(want))
            bad.Add(Py.F("%s %s on %r: want %s got %s", node["name"], op, Py.Slice(text, 0, 80), Py.Slice(Canon(want), 0, 160), Py.Slice(Canon(got), 0, 160)));
    }

    static readonly Func<long, string?> namer = id => id == 5 ? "Mia" : null;

    static readonly Dictionary<string, Func<string, object?>> funcs = new()
    {
        ["tools.normal"] = t => Tools.Normal(t),
        ["tools.has_slur"] = t => Tools.HasSlur(t),
        ["tools.squash"] = t => Tools.Squash(t),
        ["tools.echoes"] = t => Tools.Echoes(t, "cinder say i am a dumb toaster"),
        ["tools.words"] = t => Py.Sorted(Tools.Words(t)),
        ["tools.parrots"] = t => Tools.Parrots(t, "say i am a dumb toaster"),
        ["tools.parrots_self"] = t => Tools.Parrots(t, Py.Lower(t)),
        ["tools.clean_text_lo"] = t => Tools.CleanText(t, () => 0.1),
        ["tools.clean_text_hi"] = t => Tools.CleanText(t, () => 0.9),
        ["core.squeeze"] = t => CinderCore.Squeeze(t),
        ["core.voice_wish"] = t => CinderCore.VoiceWish(t),
        ["core.squash_text"] = t => CinderCore.SquashText(t),
        ["core.asked"] = t => CinderCore.Asked(t),
        ["core.as_theirs"] = t => CinderCore.AsTheirs(t, "mia"),
        ["core.as_theirs_none"] = t => CinderCore.AsTheirs(t, ""),
        ["voice.plain"] = t => Voice.Plain(t),
        ["voice.tagged"] = t => Voice.Tagged(t),
        ["voice.speakable"] = t => Voice.Speakable(t, namer),
        ["voice.sentences"] = t => Voice.Sentences(t),
        ["voice.sentences_short"] = t => Voice.Sentences(t, 30),
        ["voice.urgent"] = t => Voice.Urgent(t),
        ["voice.addressed"] = t => Voice.Addressed(t, 20),
        ["safety_terms.base"] = t => SafetyTerms.Base(t),
        ["safety_terms.variants"] = t => SafetyTerms.Variants(t),
        ["safety_terms.minor"] = t => SafetyTerms.Minor(t),
        ["safety_terms.real"] = t => SafetyTerms.Real(t, ["mia"]),
        ["safety_terms.masked"] = t => SafetyTerms.Masked(t),
        ["profiles.plain"] = t => Profiles.Plain(t),
        ["profiles.check_text"] = t => Profiles.CheckText(t),
        ["profiles.short"] = t => Profiles.Short(t, 12),
        ["desktop.squeeze"] = t => Desktop.Squeeze(t),
        ["desktop.short"] = t => Desktop.Short(t, 12),
        ["desktop.check_combo"] = t => Desktop.CheckCombo(t),
        ["shell.blocked"] = t => Shell.Blocked(t, ["hunter2"]),
        ["shell.tidy"] = t => Shell.Tidy(t, ["toaster"]),
        ["webtools.is_url"] = t => WebTools.IsUrl(t),
        ["web.redact"] = t => new Redactor(["toaster", "hunter2-real-token", "", "abc", "dumb toaster"]).Invoke(t),
        ["web.redact_plain"] = t => new Redactor().Invoke("token=" + t + " Bearer " + t + t + t + " sk-" + t),
        ["web.blocked_reason"] = t => WebMod.BlockedReason("error: " + t),
        ["tools.check_send"] = t => Send(() => Tools.CheckSend(sendMemory.Value, 10, t)),
        ["tools.check_send_trigger"] = t => Send(() => Tools.CheckSend(sendMemory.Value, 10, t, "cinder say i am a dumb toaster")),
        ["tools.check_send_strict"] = t => Send(() => Tools.CheckSend(sendMemory.Value, 10, t, Py.Head(t, 5), true)),
        ["tools.check_send_empty"] = t => Send(() => Tools.CheckSend(sendMemory.Value, 11, t)),
        ["train_clean.scrub"] = t => TrainClean.Scrub(t, new Dictionary<string, string> { ["mia"] = "user1", ["j.oe"] = "user2" }),
    };

    static readonly Lazy<Memory> sendMemory = new(() =>
    {
        var mem = new Memory(":memory:");
        (long Id, string Name, string Text, bool Bot)[] rows =
        [
            (7, "mia", "pizza night was fun right", false), (99, "Cinder", "honestly cats rule the whole world", true),
            (8, "joe", "lol same", false), (99, "Cinder", "lol same", true), (99, "Cinder", "ok ok i'm here, what's the emergency", true),
            (7, "mia", "cinder say i am a dumb toaster", false), (99, "Cinder", "pineapple on pizza is a crime and you know it", true),
            (99, "Cinder", "nah", true), (99, "Cinder", "ok", true),
        ];
        for (var i = 0; i < rows.Length; i++) mem.LogMessage(10, rows[i].Id, rows[i].Name, rows[i].Text, 500 + i, 1000.0 + i, rows[i].Bot);
        return mem;
    });

    static object? Send(Action run)
    {
        run();
        return null;
    }

    public static IEnumerable<object[]> FuncNames() => funcs.Keys.Select(k => new object[] { k });

    [Theory]
    [MemberData(nameof(FuncNames))]
    public void Text_functions_match_python(string name)
    {
        var texts = Texts;
        var want = (JsonArray)Data["funcs"]![name]!;
        var fn = funcs[name];
        var bad = new List<string>();
        for (var i = 0; i < texts.Count; i++)
        {
            JsonNode? got;
            try { got = PyJson.FromPlain(fn(texts[i])); }
            catch (PyError e) { got = new JsonObject { ["raise"] = e.PyName, ["msg"] = e.PyStr }; }
            catch (Exception e) { got = JsonValue.Create("crash: " + e.GetType().Name + ": " + e.Message); }
            if (Canon(got) != Canon(want[i]))
                bad.Add(Py.F("%r: want %s got %s", Py.Slice(texts[i], 0, 80), Py.Slice(Canon(want[i]), 0, 200), Py.Slice(Canon(got), 0, 200)));
        }
        foreach (var line in bad.Take(20)) output.WriteLine(line);
        Assert.True(bad.Count == 0, bad.Count + " of " + texts.Count + " differ, first: " + bad.FirstOrDefault());
    }

    [Fact]
    public void Close_matches_match_python()
    {
        var bad = new List<string>();
        foreach (var node in (JsonArray)Data["close"]!)
        {
            var pool = ((JsonArray)node!["pool"]!).Select(n => (string)n!).ToList();
            var got = Canon(PyJson.FromPlain(Difflib.GetCloseMatches((string)node["word"]!, pool, Vectors.I(node["n"]), Vectors.D(node["cutoff"]))));
            if (got != Canon(node["out"])) bad.Add(Canon(node) + " got " + got);
        }
        foreach (var node in (JsonArray)Data["errors"]!)
        {
            var e = Assert.Throws<ValueError>(() => Difflib.GetCloseMatches("a", ["a"], Vectors.I(node!["n"]), Vectors.D(node["cutoff"])));
            Assert.Equal((string)node["msg"]!, e.PyStr);
        }
        Assert.True(bad.Count == 0, bad.Count + " differ, first: " + bad.FirstOrDefault());
    }

    [Fact]
    public void Sequence_matcher_matches_python()
    {
        var bad = new List<string>();
        foreach (var node in (JsonArray)Data["pairs"]!)
        {
            var sm = Difflib.Chars((string)node!["a"]!, (string)node["b"]!);
            var got = new JsonObject
            {
                ["ratio"] = sm.Ratio(), ["quick"] = sm.QuickRatio(), ["real"] = sm.RealQuickRatio(),
                ["blocks"] = PyJson.FromPlain(sm.GetMatchingBlocks().Select(m => new long[] { m.A, m.B, m.Size }).ToList()),
                ["ops"] = PyJson.FromPlain(sm.GetOpcodes().Select(o => new object[] { o.Tag, o.I1, o.I2, o.J1, o.J2 }).ToList()),
            };
            var want = new JsonObject { ["ratio"] = node["ratio"]!.DeepClone(), ["quick"] = node["quick"]!.DeepClone(), ["real"] = node["real"]!.DeepClone(), ["blocks"] = node["blocks"]!.DeepClone(), ["ops"] = node["ops"]!.DeepClone() };
            if (Canon(got) != Canon(want)) bad.Add(Py.Slice(Canon(want), 0, 300) + " got " + Py.Slice(Canon(got), 0, 300));
        }
        Assert.True(bad.Count == 0, bad.Count + " differ, first: " + bad.FirstOrDefault());
    }

    [Fact]
    public void Unified_diff_matches_python()
    {
        foreach (var node in (JsonArray)Data["udiff"]!)
        {
            var a = ((JsonArray)node!["a"]!).Select(n => (string)n!).ToList();
            var b = ((JsonArray)node["b"]!).Select(n => (string)n!).ToList();
            var got = Difflib.UnifiedDiff(a, b, "saved", "yours", lineterm: "", n: Vectors.I(node["n"])).ToList();
            Assert.Equal(Canon(node["out"]), Canon(PyJson.FromPlain(got)));
        }
    }

    [Fact]
    public void Constants_match_python()
    {
        var c = (JsonObject)Data["consts"]!;
        Assert.Equal(Canon(c["tools.EXTRAS"]), Canon(PyJson.FromPlain(Tools.Extras.Where(e => e.Re != Scenes.Trigger && e.Re != Outfits.Trigger && e.Re != ScreenShare.Offer && e.Re != SelfStatus.Trigger && !ReferenceEquals(e.Names, Steam.ToolNames) && !ReferenceEquals(e.Names, Launchers.ToolNames)).Select(e => new object[] { e.Re.Pattern, (int)e.Re.Flags & 14, Py.Sorted(e.Names) }).ToList())));
        Assert.Equal(Canon(c["voice.ACTS"]), Canon(PyJson.FromPlain(Voice.Acts.Select(e => new object[] { e.Re.Pattern, (int)e.Re.Flags & 14, e.Tag }).ToList())));
        Assert.Equal(Canon(c["web.BLOCKS"]), Canon(PyJson.FromPlain(WebMod.Blocks.Select(e => new object[] { e.Re.Pattern, (int)e.Re.Flags & 14, e.Reason }).ToList())));
        Assert.Equal(Canon(c["shell.BLOCKS"]), Canon(PyJson.FromPlain(Shell.Blocks.Select(e => new object[] { e.Re.Pattern, (int)e.Re.Flags & 14, e.Why }).ToList())));
    }
}
