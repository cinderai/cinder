using System.Text.Json.Nodes;
using global::Discord.Net;

namespace Cinder.Discord;

public sealed class Net
{
    readonly CinderClient client;
    readonly DiscordSocketClient socket;

    public Net(CinderClient client)
    {
        this.client = client;
        socket = client.Socket;
    }

    static string Phrase(System.Net.HttpStatusCode code) => new HttpResponseMessage(code).ReasonPhrase ?? code.ToString();

    public static Exception Map(HttpException e)
    {
        var status = (int)e.HttpCode;
        var code = (int)(e.DiscordCode ?? 0);
        var text = e.Reason ?? "";
        var reason = Phrase(e.HttpCode);
        return status switch
        {
            403 => new Forbidden(status, reason, code, text),
            404 => new NotFound(status, reason, code, text),
            _ => new HttpError(status, reason, code, text),
        };
    }

    public static async Task Call(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (HttpException e)
        {
            throw Map(e);
        }
    }

    public static async Task<T> Call<T>(Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        catch (HttpException e)
        {
            throw Map(e);
        }
    }

    public Platform Platform => client.Platform;

    public IServer? Guild(long id) => socket.GetGuild((ulong)id) is { } g ? new SocketServer(g, this) : null;

    public IChan? Channel(long id) => (socket.GetChannel((ulong)id) ?? Rounded(id)) is { } c ? Wrap(c) : null;

    SocketGuildChannel? Rounded(long id)
    {
        var all = socket.Guilds.SelectMany(g => g.Channels).ToList();
        return Snowflake.Match(all.Select(c => (long)c.Id), id) is { } real ? all.First(c => (long)c.Id == real) : null;
    }

    public async Task<IChan> FetchChannel(long id)
    {
        var c = await Call(() => socket.Rest.GetChannelAsync((ulong)id));
        if (c == null) throw new NotFound(404, "Not Found", 10003, "Unknown Channel");
        return Wrap(c);
    }

    public IChan Wrap(IChannel c) => new NetChan(c, this);

    public IMember Wrap(IUser u) => new NetMember(u, this);

    public async Task<long> OwnerId()
    {
        var info = await Call(() => socket.GetApplicationInfoAsync());
        return (long)info.Owner.Id;
    }

    public async Task EditUser(string field, object value)
    {
        await Call(() => socket.CurrentUser.ModifyAsync(p =>
        {
            switch (field)
            {
                case "avatar": p.Avatar = new Image(new MemoryStream((byte[])value)); break;
                case "banner": p.Banner = new Image(new MemoryStream((byte[])value)); break;
                case "username": p.Username = (string)value; break;
                default: throw new TypeError(Py.F("edit() got an unexpected keyword argument '%s'", field));
            }
        }));
    }

    public async Task EditBio(string text)
    {
        await Call(() => socket.Rest.ModifyCurrentBotApplicationAsync(p => p.Description = text));
    }

    public async Task Presence(string kind, string text, string? state = null, double? start = null)
    {
        if (kind == "none")
        {
            await Call(() => socket.SetActivityAsync(null));
            return;
        }
        IActivity activity = kind switch
        {
            "custom" => new CustomStatusGame(text),
            "playing" => new Game(text, ActivityType.Playing),
            "streaming" => new Game(text, ActivityType.Streaming),
            "listening" => new Game(text, ActivityType.Listening),
            "watching" => new Game(text, ActivityType.Watching),
            "competing" => new Game(text, ActivityType.Competing),
            _ => throw new PyError("AttributeError", Py.F("type object 'ActivityType' has no attribute '%s'", kind)),
        };
        await Call(() => socket.SetActivityAsync(activity));
        if (kind == "playing" && (state != null || start != null)) await RichPresence.Send(socket, text, state, start);
    }

    public async Task<string?> AppDescription()
    {
        var info = await socket.GetApplicationInfoAsync();
        return info.Description;
    }

    public async Task<string?> BannerUrl(long userId, int size)
    {
        var user = await socket.Rest.GetUserAsync((ulong)userId);
        return user?.GetBannerUrl(ImageFormat.Auto, (ushort)size);
    }

    public async Task Sync(long guildId, JsonArray tree, JsonArray? play = null)
    {
        var built = new List<SlashCommandProperties> { Slash(tree) };
        if (play != null) built.Add(Slash(play));
        await Call(() => socket.Rest.BulkOverwriteGuildCommands(built.ToArray(), (ulong)guildId));
    }

    static SlashCommandProperties Slash(JsonArray tree)
    {
        var group = (JsonObject)tree[0]!;
        var builder = new SlashCommandBuilder().WithName((string)group["name"]!).WithDescription((string)group["description"]!)
            .WithContextTypes(InteractionContextType.Guild);
        foreach (var sub in (JsonArray)group["options"]!)
        {
            var s = new SlashCommandOptionBuilder().WithName((string)sub!["name"]!).WithDescription((string)sub["description"]!).WithType(ApplicationCommandOptionType.SubCommand);
            foreach (var opt in (JsonArray)sub["options"]!)
            {
                var o = new SlashCommandOptionBuilder().WithName((string)opt!["name"]!).WithDescription((string)opt["description"]!)
                    .WithType((ApplicationCommandOptionType)(int)opt["type"]!).WithRequired((bool)opt["required"]!);
                if (opt["choices"] is JsonArray choices)
                    foreach (var ch in choices) o.AddChoice((string)ch!["name"]!, (string)ch["value"]!);
                s.AddOption(o);
            }
            builder.AddOption(s);
        }
        return builder.Build();
    }

    public async Task Start(string token)
    {
        var done = new TaskCompletionSource();
        var loop = client.Loop;
        Task Hop(Func<Task> work) => Detach(loop, work, Console.Error);
        var verify = new VerifyButton(client.Gate);
        var consent = new ConsentButtons(client.Gate);
        var synced = false;
        var wasUp = false;
        socket.Disconnected += err => GiveUp(err, wasUp, done, client.Platform.Out);
        socket.Ready += () => Hop(async () =>
        {
            wasUp = true;
            if (!synced)
            {
                synced = true;
                try
                {
                    await client.SetupHook();
                }
                catch (Exception err)
                {
                    Console.WriteLine("command sync failed: " + err.Message);
                }
            }
            await client.OnReady();
        });
        socket.MessageReceived += m => m is SocketUserMessage um ? Hop(() => client.OnMessage(Said(um))) : Task.CompletedTask;
        socket.ReactionAdded += (msg, ch, r) => Hop(() => client.OnRawReactionAdd(Reaction(msg, ch, r)));
        socket.ReactionRemoved += (msg, ch, r) => Hop(() => client.OnRawReactionRemove(Reaction(msg, ch, r)));
        socket.UserJoined += u => Hop(() => client.OnMemberJoin(new NetMember(u, this)));
        socket.UserVoiceStateUpdated += (u, before, after) => u is SocketGuildUser g
            ? Hop(() => client.OnVoiceStateUpdate(new NetMember(g, this), before.VoiceChannel is { } b ? (long)b.Id : null, after.VoiceChannel is { } a ? (long)a.Id : null))
            : Task.CompletedTask;
        socket.SlashCommandExecuted += cmd => Hop(async () =>
        {
            if (cmd.Data.Name != Bot.GroupName && cmd.Data.Name != Bot.PlayName) return;
            var sub = cmd.Data.Options.FirstOrDefault();
            if (sub == null) return;
            var args = new Dictionary<string, object?>();
            foreach (var o in sub.Options) args[o.Name] = o.Value;
            await Quiet(() => client.Command(new NetInter(cmd, this), sub.Name, args));
        });
        socket.ButtonExecuted += b => Hop(() => b.Data.CustomId switch
        {
            VerifyButton.Id => Quiet(() => verify.Press(new NetInter(b, this))),
            ConsentButtons.YesId => Quiet(() => consent.Yes(new NetInter(b, this))),
            ConsentButtons.NoId => Quiet(() => consent.No(new NetInter(b, this))),
            _ => Task.CompletedTask,
        });
        socket.LoggedOut += () =>
        {
            done.TrySetResult();
            return Task.CompletedTask;
        };
        await socket.LoginAsync(TokenType.Bot, token);
        await socket.StartAsync();
        await done.Task;
    }

    public static string? Refused(Exception? err)
    {
        for (; err != null; err = err.InnerException)
        {
            if (err is global::Discord.Net.HttpException { HttpCode: System.Net.HttpStatusCode.Unauthorized } or global::Discord.Net.WebSocketClosedException { CloseCode: 4004 })
                return "Discord doesn't accept DISCORD_TOKEN. Make a new one at https://discord.com/developers/applications (your app, Bot, Reset Token), put it in cinder.env and start her again. The steps are in docs/CONFIG.md";
            if (err is global::Discord.Net.WebSocketClosedException { CloseCode: 4014 })
                return "Discord won't let her in because two switches are off. Go to https://discord.com/developers/applications (your app, Bot), turn on Server Members Intent and Message Content Intent, save, and start her again. The steps are in docs/CONFIG.md";
        }
        return null;
    }

    public static Task GiveUp(Exception? err, bool wasUp, TaskCompletionSource done, IOutput output)
    {
        if (Refused(err) is not { } why) return Task.CompletedTask;
        if (wasUp) output.Print("still trying to reconnect. " + why);
        else done.TrySetException(new LoginRefused(why));
        return Task.CompletedTask;
    }

    public static Task Detach(EventLoop? loop, Func<Task> work, TextWriter errors)
    {
        var running = loop == null ? Task.Run(work) : loop.Invoke(work);
        running.ContinueWith(t => errors.WriteLine("Ignoring exception in event handler: " + t.Exception!.InnerException), TaskContinuationOptions.OnlyOnFaulted);
        return Task.CompletedTask;
    }

    static async Task Quiet(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception)
        {
        }
    }

    public async Task Close()
    {
        await socket.StopAsync();
        await socket.LogoutAsync();
    }

    Said Said(SocketUserMessage m)
    {
        var guild = (m.Channel as SocketGuildChannel)?.Guild;
        var server = guild != null ? new SocketServer(guild, this) : null;
        var selfId = socket.CurrentUser?.Id;
        var replied = m.ReferencedMessage is { } r && selfId != null && r.Author.Id == selfId;
        var mentions = m.MentionedUsers.Select(u => (IMember)new NetMember(u, this)).ToList();
        var roles = m.MentionedRoles.Select(r => (IRank)new NetRank(r, this)).ToList();
        return new Said((long)m.Id, (long)m.Channel.Id, guild != null ? (long)guild.Id : null, (long)m.Author.Id, DisplayName(m.Author), m.Author.IsBot,
            Bot.CleanContent(m.Content, server, mentions, roles), selfId != null && m.MentionedUsers.Any(u => u.Id == selfId), replied,
            m.ReferencedMessage != null && !replied, m.Attachments.Count > 0, m.ReferencedMessage != null ? (long)m.ReferencedMessage.Id : 0,
            Attached(m.Attachments), Quote(m.ReferencedMessage, server, selfId));
    }

    public static IReadOnlyList<Attach> Attached(IEnumerable<IAttachment> files) =>
        files.Select(a => new Attach((long)a.Id, a.Filename ?? "", a.ContentType ?? "", a.Size, a.Url ?? "", a.Width ?? 0, a.Height ?? 0)).ToList();

    Quoted? Quote(IUserMessage? r, SocketServer? server, ulong? selfId)
    {
        if (r == null) return null;
        var text = Bot.CleanContent(r.Content, server, [], []);
        return new Quoted((long)r.Id, (long)r.Author.Id, DisplayName(r.Author), text, Attached(r.Attachments), selfId != null && r.Author.Id == selfId);
    }

    static Reaction Reaction(Cacheable<IUserMessage, ulong> msg, Cacheable<IMessageChannel, ulong> ch, SocketReaction r)
    {
        var guild = (r.Channel as SocketGuildChannel)?.Guild?.Id ?? (ch.HasValue ? (ch.Value as IGuildChannel)?.GuildId : null);
        long? emojiId = r.Emote is Emote e ? (long)e.Id : null;
        long? author = msg.HasValue ? (long)msg.Value.Author.Id : null;
        return new Reaction(guild is { } g ? (long)g : null, (long)r.UserId, (long)r.MessageId, (long)ch.Id, r.Emote.Name, emojiId, author);
    }

    public static string DisplayName(IUser u) => u is IGuildUser g ? (g.Nickname ?? g.GlobalName ?? g.Username) : (u.GlobalName ?? u.Username);
}

sealed class SocketServer(SocketGuild guild, Net net) : IServer
{
    public long Id => (long)guild.Id;
    public string Name => guild.Name;
    public IRank DefaultRole => new NetRank(guild.EveryoneRole, net);
    public IReadOnlyList<IRank> Roles => guild.Roles.OrderBy(r => r.Position).ThenBy(r => r.Id).Select(r => (IRank)new NetRank(r, net)).ToList();
    public IMember Me => new NetMember(guild.CurrentUser, net);

    public IReadOnlyList<IChan> TextChannels => guild.Channels.Where(c => c.GetChannelType() is ChannelType.Text or ChannelType.News)
        .OrderBy(c => c.Position).ThenBy(c => c.Id).Select(c => (IChan)new NetChan(c, net)).ToList();

    public IReadOnlyList<IChan> VoiceChannels => guild.Channels.Where(c => c.GetChannelType() == ChannelType.Voice)
        .OrderBy(c => c.Position).ThenBy(c => c.Id).Select(c => (IChan)new NetChan(c, net)).ToList();

    public IReadOnlyList<IMember> Members => guild.Users.Select(u => (IMember)new NetMember(u, net)).ToList();

    public IChan? AfkChannel => guild.AFKChannel is { } a ? new NetChan(a, net) : null;

    public IReadOnlyList<IChan> Channels => guild.Channels.Where(c => c is not SocketThreadChannel).OrderBy(c => c.Position).ThenBy(c => c.Id).Select(c => (IChan)new NetChan(c, net)).ToList();

    public IReadOnlyList<IChan> Threads => guild.ThreadChannels.OrderBy(c => c.Id).Select(c => (IChan)new NetChan(c, net)).ToList();

    public IChan? GetChannelOrThread(long id) => guild.GetChannel((ulong)id) is { } c ? new NetChan(c, net) : null;
    public int? MemberCount => guild.MemberCount;
    public IMember? Owner => guild.Owner is { } o ? new NetMember(o, net) : null;
    public double? CreatedAt => guild.CreatedAt.ToUnixTimeMilliseconds() / 1000.0;
    public int PremiumTier => (int)guild.PremiumTier;

    public string? IconUrl(int size) => guild.IconId == null ? null : CDN.GetGuildIconUrl(guild.Id, guild.IconId, (ushort)size, ImageFormat.Auto);

    public IMember? GetMember(long id) => guild.GetUser((ulong)id) is { } u ? new NetMember(u, net) : null;

    public IChan? GetChannel(long id) => guild.GetChannel((ulong)id) is { } c ? new NetChan(c, net) : null;

    public IRank? GetRole(long id) => guild.GetRole((ulong)id) is { } r ? new NetRank(r, net) : null;

    public async Task<IChan> CreateTextChannel(string name, IReadOnlyList<(ITarget Target, Overwrite Overwrite)> overwrites, int position, string? reason = null)
    {
        var list = overwrites.Select(p => new global::Discord.Overwrite((ulong)p.Target.Id, p.Target is IRank ? PermissionTarget.Role : PermissionTarget.User,
            new OverwritePermissions(p.Overwrite.Allow, p.Overwrite.Deny))).ToList();
        var made = await Net.Call(() => guild.CreateTextChannelAsync(name, p =>
        {
            p.PermissionOverwrites = list;
            p.Position = position;
        }, new RequestOptions { AuditLogReason = reason }));
        return new NetChan(made, net);
    }

    public async Task<IRank> CreateRole(string name, string? reason = null)
    {
        var role = await Net.Call(() => guild.CreateRoleAsync(name, options: new RequestOptions { AuditLogReason = reason }));
        return new NetRank(role, net);
    }

    public override bool Equals(object? obj) => obj is SocketServer s && s.Id == Id;
    public override int GetHashCode() => Id.GetHashCode();
}

sealed class NetRank(IRole role, Net net) : IRank
{
    public IRole Role => role;
    public long Id => (long)role.Id;
    public string Name => role.Name;
    public IReadOnlyList<IMember> Members => role is SocketRole s ? s.Members.Select(m => (IMember)new NetMember(m, net)).ToList() : [];

    public override bool Equals(object? obj) => obj is ITarget t && obj is IRank && t.Id == Id;
    public override int GetHashCode() => Id.GetHashCode();
}

sealed class NetMember(IUser user, Net net) : IMember
{
    public IUser User => user;
    public long Id => (long)user.Id;
    public string Name => user.Username;
    public string DisplayName => Net.DisplayName(user);
    public string? GlobalName => user.GlobalName;
    public string? Nick => (user as IGuildUser)?.Nickname;
    public bool Bot => user.IsBot;

    public IReadOnlyList<IRank> Roles => user is SocketGuildUser g ? g.Roles.Where(r => !r.IsEveryone).OrderBy(r => r.Position).ThenBy(r => r.Id).Select(r => (IRank)new NetRank(r, net)).ToList() : [];

    public IServer? Guild => user is SocketGuildUser g ? new SocketServer(g.Guild, net) : null;

    public VoiceState? Voice => user is SocketGuildUser { VoiceState: { } v } ? new VoiceState(v.VoiceChannel is { } c ? (long)c.Id : null, v.IsSelfMuted, v.IsMuted, v.IsSelfDeafened, v.IsDeafened, v.IsStreaming, v.IsVideoing) : null;

    public async Task SetNick(string? nick)
    {
        if (user is not IGuildUser guild) throw new NotSupportedException();
        await Net.Call(() => guild.ModifyAsync(p => p.Nickname = nick));
    }

    public async Task Send(string text, string? view = null)
    {
        await Net.Call(() => user.SendMessageAsync(text, components: NetChan.Buttons(view)));
    }

    public async Task<long> OpenDm() => (long)(await Net.Call(() => user.CreateDMChannelAsync())).Id;

    public async Task<long> SendDm(string? text, Upload? file = null, MentionRules? allowed = null)
    {
        var rules = allowed == null ? null : new AllowedMentions(AllowedMentionTypes.None) { MentionRepliedUser = allowed.RepliedUser };
        IUserMessage sent;
        if (file != null) sent = await Net.Call(async () => await (await user.CreateDMChannelAsync()).SendFileAsync(new FileAttachment(new MemoryStream(file.Data), file.Filename, isSpoiler: file.Spoiler), text, allowedMentions: rules));
        else sent = await Net.Call(() => user.SendMessageAsync(text, allowedMentions: rules));
        return (long)sent.Id;
    }

    public Task AddRoles(IRank role, string? reason = null) =>
        Net.Call(() => ((IGuildUser)user).AddRoleAsync((ulong)role.Id, new RequestOptions { AuditLogReason = reason }));

    public Task RemoveRoles(IRank role, string? reason = null) =>
        Net.Call(() => ((IGuildUser)user).RemoveRoleAsync((ulong)role.Id, new RequestOptions { AuditLogReason = reason }));

    public override bool Equals(object? obj) => obj is IMember m && m.Id == Id;
    public override int GetHashCode() => Id.GetHashCode();
}

sealed class NetPost(IUserMessage message, Net net) : IPost
{
    public long Id => (long)message.Id;

    public Task Pin() => Net.Call(() => message.PinAsync());

    public Task Delete() => Net.Call(() => message.DeleteAsync());

    public Task Edit(string content, Upload? file = null) => Net.Call(() => message.ModifyAsync(p =>
    {
        p.Content = content;
        if (file != null) p.Attachments = new List<FileAttachment> { new(new MemoryStream(file.Data), file.Filename, isSpoiler: file.Spoiler) };
    }));

    public Task AddReaction(string emoji) => Net.Call(() => message.AddReactionAsync(Emote.TryParse(emoji, out var e) ? e : new Emoji(emoji)));

    public async Task DeleteLater(double seconds)
    {
        await net.Platform.Clock.Sleep(seconds);
        try
        {
            await message.DeleteAsync();
        }
        catch (HttpException)
        {
        }
    }
}

sealed class NetChan(IChannel channel, Net net) : IChan
{
    public IChannel Channel => channel;
    public long Id => (long)channel.Id;
    public string Name => channel.Name;
    public int Position => (channel as IGuildChannel)?.Position ?? 0;
    public ChannelType? Type => channel.GetChannelType();
    public bool AgeRestricted => channel is ITextChannel t && t.IsNsfw;

    public IChan? Parent => channel switch
    {
        SocketThreadChannel t => t.ParentChannel is { } p ? new NetChan(p, net) : null,
        IThreadChannel t => net.Channel((long)t.CategoryId.GetValueOrDefault()),
        _ => null,
    };

    public IServer? Guild => channel is SocketGuildChannel g ? new SocketServer(g.Guild, net) : channel is IGuildChannel ig && net.Guild((long)ig.GuildId) is { } s ? s : null;

    public IReadOnlyList<IMember> Members => channel switch
    {
        SocketVoiceChannel v => v.ConnectedUsers.Select(u => (IMember)new NetMember(u, net)).ToList(),
        SocketGuildChannel g => g.Users.Select(u => (IMember)new NetMember(u, net)).ToList(),
        _ => [],
    };

    IGuildChannel Guilded => (IGuildChannel)channel;

    static IUserMessage Posted(IUserMessage m) => m;

    public Overwrite OverwritesFor(ITarget target)
    {
        var found = target is IRank ? Guilded.PermissionOverwrites.FirstOrDefault(o => o.TargetType == PermissionTarget.Role && o.TargetId == (ulong)target.Id)
            : Guilded.PermissionOverwrites.FirstOrDefault(o => o.TargetType == PermissionTarget.User && o.TargetId == (ulong)target.Id);
        return found.TargetId == 0 ? new Overwrite() : new Overwrite(found.Permissions.AllowValue, found.Permissions.DenyValue);
    }

    public async Task SetPermissions(ITarget target, Overwrite? overwrite, string? reason = null)
    {
        var options = new RequestOptions { AuditLogReason = reason };
        var perms = overwrite == null ? (OverwritePermissions?)null : new OverwritePermissions(overwrite.Allow, overwrite.Deny);
        if (target is NetRank r)
        {
            if (perms is { } p) await Net.Call(() => Guilded.AddPermissionOverwriteAsync(r.Role, p, options));
            else await Net.Call(() => Guilded.RemovePermissionOverwriteAsync(r.Role, options));
        }
        else if (target is NetMember m)
        {
            if (perms is { } p) await Net.Call(() => Guilded.AddPermissionOverwriteAsync(m.User, p, options));
            else await Net.Call(() => Guilded.RemovePermissionOverwriteAsync(m.User, options));
        }
    }

    public Perms PermissionsFor(IMember member)
    {
        var place = channel is SocketThreadChannel { ParentChannel: { } parent } ? parent : channel as IGuildChannel;
        if (place == null || member is not NetMember { User: IGuildUser g }) return new Perms(false);
        var p = g.GetPermissions(place);
        return new Perms(p.ViewChannel, p.SendMessages, p.Connect, p.Speak, p.ReadMessageHistory, p.SendMessagesInThreads);
    }

    public async Task<IReadOnlyList<Old>> History(int limit)
    {
        if (channel is not IMessageChannel target) return [];
        var found = await Net.Call(async () => (await target.GetMessagesAsync(limit).FlattenAsync()).ToList());
        return found.Select(m => new Old((long)m.Author.Id, Net.DisplayName(m.Author), m is IUserMessage um ? Bot.CleanContent(um.Content, Guild, Mentioned(um), Roles(um)) : m.Content,
            m.CreatedAt.ToUnixTimeMilliseconds() / 1000.0, m.Attachments.Count > 0)).ToList();
    }

    IReadOnlyList<IMember> Mentioned(IUserMessage m) => m.MentionedUserIds.Select(id => Guild?.GetMember((long)id)).Where(x => x != null).Select(x => x!).ToList();

    IReadOnlyList<IRank> Roles(IUserMessage m) => m.MentionedRoleIds.Select(id => Guild?.GetRole((long)id)).Where(x => x != null).Select(x => x!).ToList();

    public bool CanManageRoles(IMember member) => member is NetMember { User: IGuildUser g } && g.GetPermissions(Guilded).ManageRoles;

    public static MessageComponent? Buttons(string? view) => view switch
    {
        "VerifyView" => new ComponentBuilder().WithButton(VerifyButton.Label, VerifyButton.Id, ButtonStyle.Success).Build(),
        "ConsentView" => new ComponentBuilder().WithButton(ConsentButtons.YesLabel, ConsentButtons.YesId, ButtonStyle.Success)
            .WithButton(ConsentButtons.NoLabel, ConsentButtons.NoId, ButtonStyle.Secondary).Build(),
        _ => null,
    };

    static AllowedMentions? Rules(MentionRules? m)
    {
        if (m == null) return null;
        var types = AllowedMentionTypes.None;
        if (m.Users) types |= AllowedMentionTypes.Users;
        if (m.Roles) types |= AllowedMentionTypes.Roles;
        if (m.Everyone) types |= AllowedMentionTypes.Everyone;
        return new AllowedMentions(types) { MentionRepliedUser = m.RepliedUser };
    }

    public async Task<IPost> Send(string? text, Out? how = null)
    {
        how ??= new Out();
        var target = (IMessageChannel)channel;
        var reference = how.ReplyTo is { } r ? new MessageReference((ulong)r, channel.Id, failIfNotExists: false) : null;
        IUserMessage sent;
        if (how.File is { } f)
            sent = await Net.Call(() => target.SendFileAsync(new FileAttachment(new MemoryStream(f.Data), f.Filename, isSpoiler: f.Spoiler), text,
                allowedMentions: Rules(how.Allowed), messageReference: reference, components: Buttons(how.View)));
        else
            sent = await Net.Call(() => target.SendMessageAsync(text, allowedMentions: Rules(how.Allowed), messageReference: reference, components: Buttons(how.View)));
        var post = new NetPost(Posted(sent), net);
        if (how.DeleteAfter is { } d) _ = post.DeleteLater(d);
        return post;
    }

    public async Task<IPost> FetchMessage(long id)
    {
        var m = await Net.Call(() => ((IMessageChannel)channel).GetMessageAsync((ulong)id));
        if (m is not IUserMessage um) throw new NotFound(404, "Not Found", 10008, "Unknown Message");
        return new NetPost(um, net);
    }

    public Task Edit(int position, string? reason = null) =>
        Net.Call(() => Guilded.ModifyAsync(p => p.Position = position, new RequestOptions { AuditLogReason = reason }));

    public Task Delete(string? reason = null) => Net.Call(() => channel is IGuildChannel g ? g.DeleteAsync(new RequestOptions { AuditLogReason = reason }) : Task.CompletedTask);

    public Task<IAsyncDisposable> Typing()
    {
        var state = ((IMessageChannel)channel).EnterTypingState();
        return Task.FromResult<IAsyncDisposable>(new Typer(state));
    }

    sealed class Typer(IDisposable state) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            state.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    public override bool Equals(object? obj) => obj is IChan c && c.Id == Id;
    public override int GetHashCode() => Id.GetHashCode();
}

sealed class NetInter(SocketInteraction inter, Net net) : IInter
{
    public long UserId => (long)inter.User.Id;
    public IMember? User => new NetMember(inter.User, net);
    public long ChannelId => (long)(inter.ChannelId ?? 0);
    public long? GuildId => inter.GuildId is { } g ? (long)g : null;
    public IServer? Guild => inter.GuildId is { } g ? net.Guild((long)g) : null;

    public Task SendMessage(string text, bool ephemeral = false) => Net.Call(() => inter.RespondAsync(Identity.Now.Fill(text), ephemeral: ephemeral));

    public Task Defer(bool ephemeral = false) => Net.Call(() => inter.DeferAsync(ephemeral));

    public async Task Followup(string? text, bool ephemeral = false, Upload? file = null)
    {
        text = text == null ? null : Identity.Now.Fill(text);
        if (file != null) await Net.Call(() => inter.FollowupWithFileAsync(new FileAttachment(new MemoryStream(file.Data), file.Filename, isSpoiler: file.Spoiler), text, ephemeral: ephemeral));
        else await Net.Call(() => inter.FollowupAsync(text, ephemeral: ephemeral));
    }

    public Task EditMessage(string content) => Net.Call(() => ((SocketMessageComponent)inter).UpdateAsync(p =>
    {
        p.Content = content;
        p.Components = new ComponentBuilder().Build();
    }));
}

public sealed class LoginRefused(string why) : Exception(why);
