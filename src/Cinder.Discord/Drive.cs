using System.Text.Json.Nodes;

namespace Cinder.Discord;

public interface IDriveSide
{
    CinderCore Core { get; }

    IVoiceControl Voice { get; }

    Memory Memory { get; }

    Config Config { get; }

    Platform Platform { get; }

    long? SelfId { get; }

    IServer? GetGuild(long id);

    IChan? GetChannel(long id);

    int VoiceHumans();
}

public sealed class Drive(IDriveSide client, Func<double>? clock = null, IRandom? rng = null)
{
    public IDriveSide Client => client;
    public Func<double> Clock { get; set; } = clock ?? client.Platform.Clock.Time;
    public IRandom Rng { get; set; } = rng ?? new PyRandom();
    public OrderedDictionary<long, double> Crowd { get; } = new();
    public long? WasIn { get; set; }
    public bool MineLeave { get; set; }
    public Dictionary<long, double> Greeted { get; } = new();
    public double LastAck { get; set; } = double.NegativeInfinity;
    public const string JoinGreetKey = "join_greet_on";

    public bool JoinGreetOn => client.Memory.GetState(JoinGreetKey) is { } v ? v == "1" : client.Platform.Env.Get("AWARE_JOIN_GREET") == "1";
    public bool Busy { get; set; }

    public CinderCore Core => client.Core;
    public Initiative Init => Core.Initiative;
    public IVoiceControl Voice => client.Voice;
    IOutput Out => client.Platform.Out;

    public IServer? Guild() => client.GetGuild(client.Config.AllowedGuildId);

    static readonly HashSet<ChannelType> textKinds = [ChannelType.Text, ChannelType.News, ChannelType.PublicThread];

    public (bool Ok, string Why) TextOk(long channelId)
    {
        if (Initiative.SkipIds.Contains(channelId)) return (false, "skip list");
        if (client.Config.Channels.Mode(channelId) is not (ChannelMode.Normal or ChannelMode.Chat)) return (false, "channel rules");
        var guild = Guild();
        var channel = client.GetChannel(channelId);
        if (guild == null || channel == null || channel.Guild?.Id != guild.Id) return (false, "no channel");
        if (Py.Str(client.Memory.GetState("verify_channel") ?? "") == Py.Str(channelId)) return (false, "start-here");
        if (channel.AgeRestricted || (channel.Parent != null && channel.Parent.AgeRestricted)) return (false, "age-restricted");
        if (!textKinds.Contains(channel.Type ?? ChannelType.Text)) return (false, "not text");
        if (Initiative.SkipNames.Search(channel.Name ?? "") != null) return (false, "log channel");
        var perms = channel.PermissionsFor(guild.Me);
        if (!perms.SendMessages || !perms.ViewChannel) return (false, "can't send");
        return (true, "");
    }

    public List<(long Id, int Humans)> Rooms()
    {
        var guild = Guild();
        if (guild == null) return [];
        var output = new List<(long, int)>();
        var afk = guild.AfkChannel;
        foreach (var channel in guild.VoiceChannels)
        {
            if (Initiative.SkipIds.Contains(channel.Id) || channel.AgeRestricted || (afk != null && afk.Id == channel.Id) || client.Config.NoCall(channel.Id) != null) continue;
            var perms = channel.PermissionsFor(guild.Me);
            if (!(perms.Connect && perms.Speak && perms.ViewChannel)) continue;
            output.Add((channel.Id, channel.Members.Count(m => !m.Bot)));
        }
        return output;
    }

    public int HumansHere()
    {
        try
        {
            return client.VoiceHumans();
        }
        catch (Exception)
        {
            return 0;
        }
    }

    public async Task Tick()
    {
        if (Busy) return;
        Busy = true;
        try
        {
            var now = Clock();
            Init.Freeze();
            await WatchVoice(now);
            if (!await VoiceSide(now)) await TextSide(now);
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            Out.Print(Py.F("initiative tick failed: %r", err));
        }
        finally
        {
            Init.Thaw();
            Busy = false;
        }
    }

    public async Task WatchVoice(double now)
    {
        var voice = Voice;
        long? here = voice.Connected ? voice.ChannelId : null;
        if (WasIn != null && here != WasIn)
        {
            if (!MineLeave) Init.Left(WasIn.Value, now);
            MineLeave = false;
        }
        WasIn = here;
        if (here != null && HumansHere() == 0)
        {
            MineLeave = true;
            await voice.LeaveVc("nobody left");
            Init.Log("leave", here, true, "nobody left", now);
            WasIn = null;
        }
        var seen = new HashSet<long>();
        foreach (var (channelId, humans) in Rooms())
        {
            if (humans >= 2)
            {
                Crowd.TryAdd(channelId, now);
                seen.Add(channelId);
            }
        }
        foreach (var channelId in Crowd.Keys.ToList())
            if (!seen.Contains(channelId)) Crowd.Remove(channelId);
    }

    public async Task<bool> VoiceSide(double now)
    {
        var voice = Voice;
        var init = Init;
        var k = init.Knobs();
        if (voice.Connected)
        {
            if (HumansHere() < 2) return false;
            if (!init.Allowed("voice", voice.ChannelId, now).Ok) return false;
            var p = init.Chance(voice.ChannelId ?? 0, now, voice: true);
            if (p <= 0 || Rng.Random() >= p) return false;
            await SpeakFirst(voice.ChannelId ?? 0, now);
            return true;
        }
        if (client.Config.VoiceJoin != "anyone" || client.Config.ToolsOff.Contains("join_voice")) return false;
        foreach (var (channelId, since) in Py.Sorted(Crowd.ToList(), kv => kv.Value))
        {
            if (now - since < Initiative.K(k, "crowd_secs") || !init.Allowed("join", channelId, now).Ok) continue;
            if (Rng.Random() >= Initiative.K(k, "join_p")) continue;
            init.Thaw();
            try
            {
                await voice.JoinVc(channelId);
            }
            catch (Exception err) when (!Errs.Cancel(err))
            {
                init.Skip("join", channelId, "join failed", now);
                Out.Print(Py.F("initiative join failed: %r", err));
                return true;
            }
            WasIn = channelId;
            init.Mark("join", channelId, now, "joined");
            if (Rng.Random() < Initiative.K(k, "hello_p"))
            {
                await Say(channelId, Rng.Choice(Initiative.Hellos));
                init.Log("hello", channelId, true, "said hello", now);
            }
            return true;
        }
        return false;
    }

    public async Task Say(long channelId, string line)
    {
        var surface = Core.Surface;
        var tools = Core.Agent.Tools;
        var ctx = new RunContext { ChannelId = channelId, GuildId = client.Config.AllowedGuildId, ViaVoice = true };
        long sentId;
        try
        {
            sentId = await surface.Say(channelId, line);
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            Out.Print(Py.F("initiative say failed: %r", err));
            return;
        }
        tools.LogOwn(ctx, line, sentId);
        Init.SawOwn(channelId, Clock(), voice: true);
    }

    public async Task<bool> Greet(IMember member, long channelId)
    {
        var voice = Voice;
        var init = Init;
        var now = Clock();
        if (member.Bot || !voice.Connected || channelId != voice.ChannelId) return false;
        if (now - (Greeted.TryGetValue(member.Id, out var last) ? last : -1e18) < 1800 || !init.Allowed("greet", channelId, now).Ok) return false;
        if (Rng.Random() >= Initiative.K(init.Knobs(), "greet_p")) return false;
        var name = Initiative.FineName(member.DisplayName);
        if (name.Length == 0)
        {
            init.Skip("greet", channelId, "name filtered", now);
            return false;
        }
        Greeted[member.Id] = now;
        init.Mark("greet", channelId, now, "greeted");
        await Say(channelId, Rng.Choice(Initiative.Greets).Replace("{name}", name));
        return true;
    }

    public async Task Moved(IMember member, long? before, long? after)
    {
        if (client.SelfId is { } me && member.Id == me) return;
        var voice = Voice;
        if (!voice.Connected) return;
        if (HumansHere() == 0)
        {
            MineLeave = true;
            var here = voice.ChannelId;
            await voice.LeaveVc("nobody left");
            Init.Log("leave", here, true, "nobody left");
            WasIn = null;
            return;
        }
        if (JoinGreetOn && !member.Bot)
        {
            var joined = after != null && after == voice.ChannelId && before != after;
            var left = before != null && before == voice.ChannelId && before != after;
            if (joined || left) await Acknowledge(member, voice.ChannelId!.Value, joined);
            return;
        }
        if (after != null && after == voice.ChannelId && (before == null || before != after)) await Greet(member, after.Value);
    }

    public async Task<bool> Acknowledge(IMember member, long channelId, bool joined)
    {
        var init = Init;
        var now = Clock();
        var recent = client.Memory.Recent(channelId, 4);
        var last = recent.LastOrDefault(r => !Py.Truthy(r.Get("is_bot")));
        double? heard = last == null ? null : now - last.Dbl("ts");
        var (ok, why) = Aware.AckOk(now, LastAck, Greeted.TryGetValue(member.Id, out var g) ? g : double.NegativeInfinity, heard);
        if (!ok)
        {
            init.Skip("greet", channelId, why, now);
            return false;
        }
        if (!init.Allowed("greet", channelId, now).Ok) return false;
        var name = Initiative.FineName(member.DisplayName);
        if (name.Length == 0)
        {
            init.Skip("greet", channelId, "name filtered", now);
            return false;
        }
        LastAck = now;
        if (joined) Greeted[member.Id] = now;
        init.Mark("greet", channelId, now, joined ? "greeted" : "said bye");
        await Say(channelId, Rng.Choice(joined ? Initiative.Greets : Aware.Farewells).Replace("{name}", name));
        return true;
    }

    public async Task<bool> TextSide(double now)
    {
        var init = Init;
        long? voiceHere = Voice.Connected ? Voice.ChannelId : null;
        foreach (var (channelId, rows) in init.Chans.ToList())
        {
            if (channelId == voiceHere || rows.Count == 0 || rows[^1].Voice) continue;
            var chime = init.Chiming(channelId, now);
            var kind = chime ? "chime" : "start";
            if (!init.Allowed(kind, channelId, now).Ok) continue;
            var p = init.Chance(channelId, now, chime: chime);
            if (p <= 0 || Rng.Random() >= p) continue;
            var (ok, why) = TextOk(channelId);
            if (!ok)
            {
                init.Skip(kind, channelId, why, now);
                init.Marks["back"][channelId] = now + 6 * 3600;
                continue;
            }
            await Start(channelId, now, chime: chime);
            return true;
        }
        return false;
    }

    public async Task<(string? Text, List<Row> Recent)> Draft(long channelId, string ask, bool voice = false, bool chime = false)
    {
        var core = Core;
        var memory = core.Memory;
        var recent = memory.Recent(channelId, 12);
        if (recent.Count == 0 || Py.Truthy(recent[^1].Get("is_bot"))) return (null, recent);
        var lines = string.Join("\n", recent.Select(r => Py.F("%s: %s", Py.Truthy(r.Get("is_bot")) ? Identity.Now.Name + " (you)" : r.Str("author_name"), Py.Head(r.Str("text"), 300))));
        var notes = new List<string> { core.Config.NotesOn && Mind.Notes(memory, channelId, 0, "", recent) is { Length: > 0 } n ? n : "", core.Plain ? "" : Vibe.Note(memory, rng: core.Platform.Random, jokes: core.Config.NotesOn) };
        if (chime && !core.Plain) notes.Add(Life.Note(memory, recent[^1].Str("text"), core.Platform.Clock.Time(), core.Platform.Random, force: true));
        var persona = Py.Strip((core.Agent as Agent)?.Persona ?? "");
        var system = string.Join("\n\n", new[] { persona }.Concat(notes.Where(x => x.Length > 0)).Concat([ask]));
        var messages = new List<JsonObject>
        {
            new() { ["role"] = "system", ["content"] = system },
            new() { ["role"] = "user", ["content"] = "Recent chat:\n" + lines + "\n\nYour line, or SKIP:" },
        };
        var gpu = core.Agent.Gpu;
        var clock = core.Platform.Clock;
        JsonObject reply;
        try
        {
            if (gpu != null) await clock.WaitFor(c => gpu.Ensure("llm", ct: c), 60);
            reply = await clock.WaitFor(c => core.Agent.Llm.Chat(messages, temperature: 1.0, maxTokens: 120, ct: c), 90);
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            Out.Print(Py.F("initiative draft failed: %r", err));
            return ("", recent);
        }
        var content = reply["content"] is { } c ? PyJson.ToPlain(c) : null;
        return (Initiative.FirstLine(content), recent);
    }

    static readonly PyRegex skipWord = Py.Re(@"^\W*skip\b", PyReFlags.I);

    public async Task Start(long channelId, double now, bool voice = false, bool chime = false)
    {
        var core = Core;
        var init = Init;
        var kind = voice ? "voice" : chime ? "chime" : "start";
        init.Thaw();
        if (!core.Locks.TryGetValue(channelId, out var gate)) core.Locks[channelId] = gate = new AsyncLock();
        if (gate.Locked)
        {
            init.Skip(kind, channelId, "busy", now);
            return;
        }
        using (await gate.Hold())
        {
            core.Seen = core.Clock();
            var (text, recent) = await Draft(channelId, voice ? Initiative.VoiceStarter : chime ? Initiative.ChimeAsk : Initiative.Starter, voice, chime);
            if (text == null)
            {
                init.Skip(kind, channelId, "last message is hers", now);
                init.Marks["back"][channelId] = now + Initiative.K(init.Knobs(), "backoff");
                return;
            }
            if (text.Length == 0 || skipWord.Match(text) != null)
            {
                init.Mark(kind, channelId, now, "skip");
                return;
            }
            var humans = recent.Where(r => !Py.Truthy(r.Get("is_bot"))).ToList();
            var ctx = new RunContext
            {
                ChannelId = channelId,
                GuildId = core.Config.AllowedGuildId,
                TriggerMessageId = 0,
                TriggerText = humans.Count > 0 ? humans[^1].Str("text") : "",
                ViaVoice = voice,
            };
            var own = core.Memory.Sql.Rows("SELECT text FROM messages WHERE is_bot=1 ORDER BY ts DESC, id DESC LIMIT 10");
            ctx.Avoid = own.Select(r => r.Str("text")).Concat(core.Examples.Select(p => p.You)).Concat(humans.Skip(Math.Max(0, humans.Count - 4)).Select(r => r.Str("text"))).ToList();
            string output;
            try
            {
                Cinder.Core.Tools.CheckSend(core.Memory, channelId, text, ctx.TriggerText, strict: true);
                output = await core.Agent.Tools.Dispatch("send_message", new JsonObject { ["text"] = text }, ctx);
            }
            catch (ValueError err)
            {
                output = Py.F("error: %s", err.PyStr);
            }
            if (output.StartsWith("error", StringComparison.Ordinal) || ctx.Sent.Count == 0)
            {
                Out.Print(Py.F("initiative draft blocked: %s", Py.Head(output, 120)));
                init.Mark(kind, channelId, now, "blocked");
                return;
            }
            init.Mark(kind, channelId, now, "sent");
            init.SawOwn(channelId, now, voice: voice);
            core.Convo.Spoke(channelId, 0);
            core.Decider.MarkSpoke(channelId);
        }
    }

    public Task SpeakFirst(long channelId, double now) => Start(channelId, now, voice: true);
}
