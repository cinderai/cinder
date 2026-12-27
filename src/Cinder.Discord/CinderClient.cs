using System.Text.Json.Nodes;

namespace Cinder.Discord;

public sealed partial class CinderClient : ILiveSide, IBot, IDriveSide, IDmSide
{
    long voiceIds = 1L << 60;
    Task? pingLoop;
    Task? talkLoop;

    public CinderClient(Config config, Memory memory, Tools tools, IGpu gpu, IVoice voice, Func<ISurface, IMessageHandler> makeCore, Platform platform, EventLoop? loop = null)
    {
        Config = config;
        Memory = memory;
        Tools = tools;
        Gpu = gpu;
        Voice = voice;
        Platform = platform;
        Loop = loop;
        Socket = new DiscordSocketClient(new DiscordSocketConfig
        {
            GatewayIntents = Bot.Intents,
            AlwaysDownloadUsers = true,
            MessageCacheSize = 1000,
            LogLevel = platform.Env.Get("VOICE_DEBUG") == "1" ? LogSeverity.Debug : LogSeverity.Critical,
        });
        VoiceConnect.DebugLogging(Socket, platform.Env);
        Net = new Net(this);
        Surface = new DiscordSurface(this);
        Core = makeCore(Surface);
        OwnerCache = config.OwnerId;
        config.Channels.Above = Above;
        Gate = new Gate(memory, config, platform);
        Drive = new Drive(this);
        voice.Connector = VoiceConnect.DiscordConnector(this);
        if (voice is VoiceManager manager)
        {
            manager.Finder = id => VoiceConnect.FindVoice(Socket, id) is { } c ? (long)c.Id : null;
            manager.OwnerId = config.OwnerId;
            manager.Others = VoiceNames;
        }
        Cinder.Core.Voice.Members = VoiceShown;
        Situation.Where = VoiceRoom;
        voice.SetListener(Heard);
        voice.Namer = MemberName;
        voice.Crowd = VoiceHumans;
        if (tools.Profile is Profile profile) profile.Account = new DiscordAccount(this);
        if (tools.MessagingGroup is Messaging mess) mess.Directory = new DiscordDirectory(this, config.AllowedGuildId);
    }

    public Config Config { get; }
    public Memory Memory { get; }
    public Tools Tools { get; }
    public IGpu Gpu { get; }
    public IVoice Voice { get; }
    public Platform Platform { get; }
    public EventLoop? Loop { get; }
    public DiscordSocketClient Socket { get; }
    public Net Net { get; }
    public DiscordSurface Surface { get; }
    public IMessageHandler Core { get; }
    public Gate Gate { get; }
    public Drive Drive { get; }
    public long OwnerCache { get; set; }
    public IReflector? Reflector { get; set; }
    public ILive? Live { get; set; }
    public Task? Closing { get; set; }
    Backfill? backfill;
    public Backfill Backfill => backfill ??= new Backfill(Memory, new BackfillSource(this), t => Platform.Out.Print(t), (s, ct) => Platform.Clock.Sleep(s, ct), Platform.Clock.Time);
    Backfill? IBot.Backfill => Backfill;

    Memory? IClientSide.Memory => Memory;
    IVoice? IClientSide.Voice => Voice;
    IToolbox? IBot.Tools => Tools;
    IVoice? IBot.Voice => Voice;
    ITtsClient? IBot.Tts => Voice.Tts;
    IMessageHandler? IBot.Core => Core;
    IGpu? IBot.Gpu => Gpu;
    long IBot.OwnerId => OwnerCache;
    CinderCore IDriveSide.Core => (CinderCore)Core;
    IVoiceControl IDriveSide.Voice => Voice;
    Gate? ILiveSide.Gate => Gate;
    IGateView? IBot.Gate => new GateView(Gate, () => GetGuild(Config.AllowedGuildId));
    ISurface? IBot.Surface => Surface;
    string? IBot.UserText => Socket.CurrentUser != null ? UserText() : null;
    double? IBot.Latency => Latency;
    Func<long, string?>? IBot.MemberName => MemberName;
    GuildView? IBot.Guild => GetGuild(Config.AllowedGuildId) is { } g ? new GuildView(g.Id, g.Name, g.MemberCount) : null;
    string? IBot.ChannelName(long channelId) => channelId != 0 ? GetChannel(channelId)?.Name : null;

    public SelfUser? User => Socket.CurrentUser is { } u ? new SelfUser((long)u.Id, u.Username, u.GlobalName, u.GetDisplayAvatarUrl(ImageFormat.Auto, 256)) : null;

    public Task<string?> BannerUrl(long userId, int size) => Net.BannerUrl(userId, size);

    public Task<string?> AppDescription() => Net.AppDescription();

    public long? SelfId => Socket.CurrentUser is { } u ? (long)u.Id : null;
    public bool IsReady => Socket.ConnectionState == ConnectionState.Connected && Socket.CurrentUser != null;
    public bool IsClosed { get; private set; }
    public double Latency => Socket.Latency / 1000.0;

    public string UserText()
    {
        var u = Socket.CurrentUser;
        if (u == null) return "None";
        return u.Discriminator is "0" or "0000" or "" ? u.Username : u.Username + "#" + u.Discriminator;
    }

    public long NextVoiceId() => voiceIds++;

    public IChan? GetChannel(long id) => Net.Channel(id);

    IEnumerable<long> Above(long id)
    {
        IChannel? channel = Socket.GetChannel((ulong)id);
        if (channel is SocketThreadChannel { ParentChannel: { } parent })
        {
            yield return (long)parent.Id;
            channel = parent;
        }
        if (channel is INestedChannel { CategoryId: { } category }) yield return (long)category;
    }

    public Task<IChan> FetchChannel(long id) => Net.FetchChannel(id);

    public IServer? GetGuild(long id) => Net.Guild(id);

    public Task EditAvatar(byte[] data) => Net.EditUser("avatar", data);

    public static bool DaveAvailable()
    {
        try
        {
            return global::Discord.LibDave.Dave.CheckAvailability();
        }
        catch (Exception)
        {
            return false;
        }
    }

    public string? MemberName(long userId)
    {
        var guild = GetGuild(Config.AllowedGuildId);
        var member = guild?.GetMember(userId);
        return member?.DisplayName;
    }

    public async Task Close()
    {
        await VoiceConnect.ShutdownVoice(Voice, Platform);
        IsClosed = true;
        await Net.Close();
    }

    public int VoiceHumans()
    {
        var channel = Voice.ChannelId is { } id && id != 0 ? GetChannel(id) : null;
        return channel == null ? 0 : channel.Members.Count(m => !m.Bot);
    }

    public IReadOnlyCollection<string> VoiceShown()
    {
        var channel = Voice.ChannelId is { } id && id != 0 ? GetChannel(id) : null;
        return channel == null ? [] : channel.Members.Where(m => !m.Bot).Select(m => m.DisplayName).Distinct().ToList();
    }

    public Room? VoiceRoom()
    {
        var channel = Voice.ChannelId is { } id && id != 0 && Voice.Connected ? GetChannel(id) : null;
        if (channel == null) return null;
        var mates = channel.Members.Where(m => !m.Bot).Select(m => m.Voice is { } v ? new Guest(m.DisplayName, v.Video, v.Streaming, v.SelfMute || v.Mute, v.SelfDeaf || v.Deaf) : new Guest(m.DisplayName)).ToList();
        return new Room(channel.Name ?? "voice", mates);
    }

    public IReadOnlyCollection<string> VoiceNames()
    {
        var channel = Voice.ChannelId is { } id && id != 0 ? GetChannel(id) : null;
        return channel == null ? [] : channel.Members.Where(m => !m.Bot).SelectMany(m => new[] { m.DisplayName, m.Name }).Distinct().ToList();
    }

    public async Task Heard(long userId, string name, string text, bool directed = false, bool small = false, bool quiet = false)
    {
        await Core.OnMessage(new Incoming(
            Id: NextVoiceId(),
            ChannelId: Voice.ChannelId ?? 0,
            GuildId: Config.AllowedGuildId,
            AuthorId: userId,
            AuthorName: name,
            Text: text,
            Mentioned: directed,
            ViaVoice: true,
            SmallCall: small,
            ListenOnly: quiet,
            Called: directed));
    }

    public async Task SetupHook()
    {
        await Net.Sync(Config.AllowedGuildId, Bot.Tree(), Bot.PlayTree());
    }

    public async Task OnReady()
    {
        Tools.SelfId = SelfId ?? 0;
        Platform.Out.Print(Py.F("cinder is up as %s", UserText()));
        try
        {
            await VoiceConnect.DropStaleVoice(Socket.GetGuild((ulong)Config.AllowedGuildId), Voice);
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            Platform.Out.Print(Py.F("voice: dropping stale voice failed: %r", err));
        }
        if (pingLoop == null || pingLoop.IsCompleted) pingLoop = PingLoop();
        if (talkLoop == null || talkLoop.IsCompleted) talkLoop = TalkLoop();
        _ = Backfill.Resume();
        try
        {
            await new Dress(Memory, Live, (Tools.Profile as Profile)?.Account, Platform.Files, CinderCore.MaintenanceFile, s => Platform.Out.Print(s)).Restore();
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            Platform.Out.Print(Py.F("putting her name back after training failed: %r", err));
        }
        if (Tools.Profile is Profile profile)
        {
            try
            {
                if (Config.StatusText.Length > 0 && profile.Account != null) await profile.Account.Presence(Config.StatusKind, Config.StatusText);
                else await profile.Restore();
            }
            catch (Exception err) when (err is not OperationCanceledException)
            {
                Platform.Out.Print(Py.F("putting my status back failed: %r", err));
            }
        }
    }

    async Task PingLoop()
    {
        await Task.Yield();
        while (!IsClosed)
        {
            await PingTick();
            Trim();
            await Platform.Clock.Sleep(300);
        }
    }

    double trimmed = double.NegativeInfinity;

    void Trim()
    {
        var now = Platform.Clock.Time();
        if (Config.ChatKeepDays == 0 || now - trimmed < 3600) return;
        trimmed = now;
        var count = Memory.DropOld(now - Config.ChatKeepDays * 86400.0);
        if (count > 0) Platform.Out.Print(Py.F("deleted %d messages older than %d days", count, Config.ChatKeepDays));
    }

    async Task TalkLoop()
    {
        await Task.Yield();
        while (!IsClosed)
        {
            await Drive.Tick();
            await Platform.Clock.Sleep(Initiative.Tick);
        }
    }

    public async Task PingTick()
    {
        var guild = GetGuild(Config.AllowedGuildId);
        if (guild == null) return;
        if (!Gate.PingDue(Config.PingHours)) return;
        try
        {
            await Gate.PingUnverified(guild);
            Gate.MarkPinged();
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            Platform.Out.Print(Py.F("ping round failed: %r", err));
        }
    }

    public async Task OnMessage(Said message)
    {
        if (await Private(SelfId, message, m => OnDmMessage(this, m, text => SendTo(m.ChannelId, text)))) return;
        var incoming = new Incoming(
            Id: message.Id,
            ChannelId: message.ChannelId,
            GuildId: message.GuildId ?? 0,
            AuthorId: message.AuthorId,
            AuthorName: message.AuthorName,
            Text: message.CleanContent,
            Mentioned: message.MentionsMe,
            RepliedToMe: message.RepliedToMe,
            FromBot: message.AuthorBot,
            RepliedOther: message.RepliedOther,
            ReplyToId: message.ReplyToId,
            Files: message.Attached,
            Reply: message.Quote);
        try
        {
            await Core.OnMessage(incoming);
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            Platform.Out.Print(Py.F("message handling failed: %r", err));
        }
    }

    public async Task OnVoiceStateUpdate(IMember member, long? before, long? after)
    {
        if (member.Guild?.Id != Config.AllowedGuildId) return;
        try
        {
            await Drive.Moved(member, before, after);
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            Platform.Out.Print(Py.F("voice state handling failed: %r", err));
        }
    }

    public static async Task<bool> Private(long? selfId, Said message, Func<Said, Task> onDm)
    {
        if (message.AuthorId == selfId) return true;
        if (message.GuildId != null) return false;
        if (!message.AuthorBot) await onDm(message);
        return true;
    }

    async Task SendTo(long channelId, string text) => await (GetChannel(channelId) ?? await FetchChannel(channelId)).Send(text);

    Messaging? IDmSide.Messaging => Tools.MessagingGroup as Messaging;

    Task<string> IDmSide.Standing(long userId) => Surface.Standing(userId);

    public Task<string> DmVerdict(long userId) => Verdict(this, userId);

    public static async Task OnDmMessage(IDmSide self, Said message, Func<string, Task> reply)
    {
        if (self.Config.DmMode == "off" || self.Config.UsersBlocked.Contains(message.AuthorId)) return;
        var mess = self.Messaging;
        if (mess != null)
        {
            bool? handled;
            try
            {
                handled = await mess.OnDm(message.AuthorId, message.AuthorName, message.CleanContent, message.Files);
            }
            catch (Exception err) when (err is not OperationCanceledException)
            {
                self.Platform.Out.Print(Py.F("dm relay failed: %r", err));
                handled = null;
            }
            if (handled != null) return;
        }
        try
        {
            var verdict = await self.DmVerdict(message.AuthorId);
            if (verdict == "pointer") await DmPointer(self, message, reply);
            else if (verdict == "chat")
                await self.Core.OnMessage(new Incoming(
                    Id: message.Id,
                    ChannelId: message.ChannelId,
                    GuildId: 0,
                    AuthorId: message.AuthorId,
                    AuthorName: message.AuthorName,
                    Text: message.CleanContent,
                    Mentioned: true,
                    Dm: true,
                    Files: message.Attached,
                    Reply: message.Quote));
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            self.Platform.Out.Print(Py.F("dm handling failed: %r", err));
        }
    }

    public static async Task<string> Verdict(IDmSide self, long userId)
    {
        if (await self.IsOwner(userId)) return "chat";
        if (self.Config.DmMode == "owner") return "";
        var guild = self.GetGuild(self.Config.AllowedGuildId);
        if (guild == null || guild.GetMember(userId) == null) return "";
        if (!self.Memory!.HasAnswered(userId)) return "pointer";
        return await self.Standing(userId) == "crew" ? "chat" : "";
    }

    public static async Task DmPointer(IDmSide self, Said message, Func<string, Task> reply)
    {
        var key = Py.F("dmhint:%d", message.AuthorId);
        var now = self.Platform.Clock.Time();
        var last = self.Memory!.GetState(key);
        if (!string.IsNullOrEmpty(last) && now - Py.ParseFloat(last) < Bot.Day) return;
        self.Memory.SetState(key, now);
        await reply(Identity.Now.Fill(Bot.DmPointer));
    }

    public Task OnRawReactionAdd(Reaction payload) => Rated(this, payload, true);

    public Task OnRawReactionRemove(Reaction payload) => Rated(this, payload, false);

    public static async Task Rated(IClientSide self, Reaction payload, bool added)
    {
        if (payload.GuildId != self.Config.AllowedGuildId || self.SelfId == null || payload.UserId == self.SelfId || self.Config.UsersBlocked.Contains(payload.UserId)) return;
        if (payload.EmojiId is { } e && e != 0) return;
        try
        {
            await self.IsOwner(payload.UserId);
            Feedback.React(self.Memory!, payload.MessageId, payload.ChannelId, payload.UserId, payload.Emoji, added,
                ownerId: self.OwnerCache, selfId: self.SelfId, authorId: payload.MessageAuthorId);
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            self.Platform.Out.Print(Py.F("reaction feedback failed: %r", err));
        }
    }

    public async Task OnMemberJoin(IMember member)
    {
        if (member.Guild?.Id != Config.AllowedGuildId) return;
        try
        {
            await Gate.OnJoin(member);
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            Platform.Out.Print(Py.F("join gate failed: %r", err));
        }
    }

    public async Task<bool> IsOwner(long userId)
    {
        if (OwnerCache == 0) OwnerCache = await Net.OwnerId();
        return userId == OwnerCache;
    }

    async Task<bool> OwnerOnly(IInter inter)
    {
        if (await IsOwner(inter.UserId)) return true;
        await inter.SendMessage("owner only sorry", ephemeral: true);
        return false;
    }

    async Task<bool> Helper(IInter inter) => Config.AdminIds.Contains(inter.UserId) || await OwnerOnly(inter);

    static string Mode(IReadOnlyDictionary<string, object?> args) => (string)args["mode"]!;

    static string? Who(IReadOnlyDictionary<string, object?> args) => args.GetValueOrDefault("member") switch
    {
        global::Discord.IUser u => Py.Str(u.Id) + "@discord",
        null => null,
        var o => Py.Str(o) + "@discord",
    };

    public async Task Command(IInter inter, string name, IReadOnlyDictionary<string, object?> args)
    {
        switch (name)
        {
            case "say":
            {
                if (!await Helper(inter)) return;
                var text = (string)args["text"]!;
                await inter.SendMessage("sent", ephemeral: true);
                var sentId = await Surface.Send(inter.ChannelId, text);
                Memory.LogMessage(inter.ChannelId, SelfId ?? 0, Config.BotName, text, messageId: sentId, isBot: true);
                return;
            }
            case "image":
            {
                if (!await Helper(inter)) return;
                var prompt = (string)args["prompt"]!;
                await inter.Defer();
                byte[] data;
                try
                {
                    await Gpu.Ensure("image");
                    data = await Tools.Image!.Generate(prompt);
                }
                catch (Exception err) when (err is not OperationCanceledException)
                {
                    await inter.Followup(Py.F("image broke: %s", err is PyError p ? p.PyStr : err.Message));
                    return;
                }
                Tools.LastImage = data;
                Tools.KeepImage(data, prompt);
                await inter.Followup(null, file: new Upload(data, "image.png", false));
                return;
            }
            case "join":
            {
                if (!await Helper(inter)) return;
                var target = await Surface.VoiceChannelOf(inter.UserId);
                if (target == null)
                {
                    await inter.SendMessage("you're not in voice", ephemeral: true);
                    return;
                }
                try
                {
                    await Voice.JoinVc(target.Value);
                }
                catch (Exception err) when (err is not OperationCanceledException)
                {
                    await inter.SendMessage(Py.F("couldn't join: %s", Said(err)), ephemeral: true);
                    return;
                }
                await inter.SendMessage("joined", ephemeral: true);
                return;
            }
            case "leave":
            {
                if (!await Helper(inter)) return;
                try
                {
                    await Voice.LeaveVc("/cinder leave");
                }
                catch (Exception err) when (err is not OperationCanceledException)
                {
                    await inter.SendMessage(Py.F("couldn't leave: %s", Said(err)), ephemeral: true);
                    return;
                }
                await inter.SendMessage("left", ephemeral: true);
                return;
            }
            case "status":
            {
                if (args.GetValueOrDefault("auto") is string auto)
                {
                    await inter.SendMessage(SelfStatus.Command(Memory, await IsOwner(inter.UserId), auto), ephemeral: true);
                    return;
                }
                var gpu = Gpu.Status();
                var resident = string.Join(", ", (gpu["resident"] as JsonArray ?? new JsonArray()).Select(n => (string)n!));
                string[] lines =
                [
                    Py.F("model: %s", Config.ChatModel),
                    Py.F("messages logged: %d", Memory.Count("messages")),
                    Py.F("facts: %d", Memory.Count("facts")),
                    Py.F("gpu: %s (%d/%d MB)", resident.Length > 0 ? resident : "nothing loaded", PyJson.ToPlain(gpu["used_mb"]), PyJson.ToPlain(gpu["budget_mb"])),
                    Py.F("voice: %s", Voice.Connected ? "connected" : "off"),
                ];
                await inter.SendMessage(string.Join("\n", lines), ephemeral: true);
                return;
            }
            case "forget":
            {
                Feedback.Forget(Memory, inter.UserId);
                var count = Memory.ForgetUser(inter.UserId);
                await inter.SendMessage(Py.F("deleted %d of your messages and opted you out", count), ephemeral: true);
                return;
            }
            case "optin":
                Memory.SetOptin(inter.UserId, true);
                await inter.SendMessage("you're in. /cinder forget undoes it", ephemeral: true);
                return;
            case "optout":
            {
                Feedback.Forget(Memory, inter.UserId);
                var count = Memory.ForgetUser(inter.UserId);
                await inter.SendMessage(Py.F("you're out, and %d of your stored messages are gone", count), ephemeral: true);
                return;
            }
            case "feedback":
                await inter.SendMessage(Feedback.Summary(Memory), ephemeral: true);
                return;
            case "setup":
            {
                if (!await OwnerOnly(inter)) return;
                if (inter.GuildId != Config.AllowedGuildId)
                {
                    await inter.SendMessage("wrong server", ephemeral: true);
                    return;
                }
                await inter.Defer(ephemeral: true);
                Gate.OwnerId = inter.UserId;
                var undo = args.TryGetValue("undo", out var u) && u is true;
                var text = undo ? await Gate.Undo(inter.Guild!) : await Gate.Setup(inter.Guild!);
                await inter.Followup(Py.Head(text, 1900), ephemeral: true);
                return;
            }
            case "pings":
            {
                if (!await Helper(inter)) return;
                var mode = Mode(args);
                Gate.SetPings(mode == "on");
                await inter.SendMessage(Py.F("reminder pings %s", mode), ephemeral: true);
                return;
            }
            case "screen":
                await inter.SendMessage(Screen.ScreenCommand(Memory, await IsOwner(inter.UserId), Mode(args)), ephemeral: true);
                return;
            case "desktop":
                await inter.SendMessage(Desktop.DesktopCommand(Memory, await IsOwner(inter.UserId), Mode(args)), ephemeral: true);
                return;
            case "shell":
                await inter.SendMessage(Shell.ShellCommand(Memory, await IsOwner(inter.UserId), Mode(args)), ephemeral: true);
                return;
            case "web":
                await inter.SendMessage(WebTools.WebCommand(Memory, await IsOwner(inter.UserId), Mode(args)), ephemeral: true);
                return;
            case "profile":
                await inter.SendMessage(Profiles.ProfileCommand(Memory, await IsOwner(inter.UserId), Mode(args)), ephemeral: true);
                return;
            case "talk":
            {
                var text = Initiative.TalkCommand(((CinderCore)Core).Initiative, await IsOwner(inter.UserId), Mode(args));
                await inter.SendMessage(text, ephemeral: true);
                return;
            }
            case "watch":
                await inter.SendMessage(Sharing.WatchCommand(await IsOwner(inter.UserId), Mode(args), Who(args)), ephemeral: true);
                return;
            case "activity":
                await inter.SendMessage(ScreenShare.Command(ScreenShare.Stage, await IsOwner(inter.UserId), Mode(args)), ephemeral: true);
                return;
            case "game":
            {
                var owner = await IsOwner(inter.UserId);
                await inter.Defer(ephemeral: true);
                var launchers = Launchers.Instance;
                var text = launchers == null ? "launchers aren't set up here" : await launchers.Command(owner, (string)args["launcher"]!, (string)args["action"]!, args.GetValueOrDefault("target") as string ?? "", args.GetValueOrDefault("value") as string ?? "");
                await inter.Followup(Py.Head(text, 1900), ephemeral: true);
                return;
            }
            case "control":
            {
                var owner = await IsOwner(inter.UserId);
                await inter.Defer(ephemeral: true);
                var control = RemoteControl.Instance;
                var text = control == null ? "remote control isn't set up here" : await control.Command(owner, (string)args["action"]!);
                await inter.Followup(Py.Head(text, 1900), ephemeral: true);
                return;
            }
            case "steam":
            {
                var owner = await IsOwner(inter.UserId);
                var action = (string)args["action"]!;
                var appid = args.GetValueOrDefault("appid") is { } n ? Convert.ToInt64(n) : 0;
                var value = args.GetValueOrDefault("value") as string ?? "";
                await inter.Defer(ephemeral: true);
                var steam = Steam.Instance;
                var text = steam == null ? "steam isn't set up here" : await steam.Command(owner, action, appid, action == "session" ? Py.Str(appid) : value);
                await inter.Followup(Py.Head(text, 1900), ephemeral: true);
                return;
            }
            case "messaging":
            {
                var text = Messaging.MessagingCommand(Memory, await IsOwner(inter.UserId), Mode(args));
                await inter.SendMessage(text, ephemeral: true);
                return;
            }
            case "dms":
            {
                var text = Messaging.DmsCommand(Memory, await IsOwner(inter.UserId), Mode(args));
                await inter.SendMessage(text, ephemeral: true);
                return;
            }
            case "nodm":
                await inter.SendMessage(Messaging.NodmCommand(Memory, inter.UserId, Mode(args)), ephemeral: true);
                return;
            case "rpc":
                await inter.SendMessage(RpcPresence.Command(Memory, await IsOwner(inter.UserId), Mode(args)), ephemeral: true);
                return;
            case "train":
                await inter.SendMessage(TrainPlan.AutoCommand(Memory, await IsOwner(inter.UserId), Mode(args).Replace("auto", "").Trim()), ephemeral: true);
                return;
            case "wipe":
                if (!await OwnerOnly(inter)) return;
                Memory.WipeFacts();
                await inter.SendMessage("facts wiped", ephemeral: true);
                return;
            case "unload":
                if (!await OwnerOnly(inter)) return;
                await inter.Defer(ephemeral: true);
                await Gpu.ReleaseAll();
                await inter.Followup("unloaded", ephemeral: true);
                return;
        }
    }

    static string Said(Exception err) => err is PyError p ? p.PyStr : err.Message;

    public async Task Start(string token)
    {
        await Net.Start(token);
    }
}
