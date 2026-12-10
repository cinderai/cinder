namespace Cinder.Discord;

public sealed class DiscordSurface(IClientSide client) : ISurface, IFilterHost
{
    public OutputFilter? Filter { get; set; }

    public IClientSide Client { get; } = client;
    public Dictionary<long, IAsyncDisposable> Typing { get; } = new();

    public async Task<IChan> Channel(long channelId) => Client.GetChannel(channelId) ?? await Client.FetchChannel(channelId);

    async Task Guard(long channelId, string text, bool voice)
    {
        if (Filter is not { } f || f.Exempt(text)) return;
        var verdict = await f.Check(text);
        if (verdict == null) return;
        await f.Block(channelId, verdict, text, voice, w => voice ? SayRaw(channelId, w) : SendRaw(channelId, w));
        throw new FilteredException(verdict.Category);
    }

    public async Task<long> Send(long channelId, string text, long? replyTo = null)
    {
        await Guard(channelId, text, false);
        return await SendRaw(channelId, text, replyTo);
    }

    async Task<long> SendRaw(long channelId, string text, long? replyTo = null)
    {
        var channel = await Channel(channelId);
        await StopTyping(channelId);
        IPost? first = null;
        var plain = Voice.Plain(text);
        text = plain.Length > 0 ? plain : text;
        var guild = channel.Guild;
        if (guild != null) text = Mentions.Resolve(text, guild.Members.Select(m => new MemberNames(m.Id, m.DisplayName, m.Name, m.GlobalName, m.Bot)).ToList());
        var allowed = new MentionRules(Users: true, Roles: false, Everyone: false, RepliedUser: true);
        foreach (var part in Bot.Chunks(text))
        {
            IPost sent;
            if (first == null && replyTo is { } r && r != 0)
                sent = await channel.Send(part, new Out(Allowed: allowed, ReplyTo: r));
            else
                sent = await channel.Send(part, new Out(Allowed: allowed));
            first ??= sent;
        }
        if (first == null) throw new PyError("AttributeError", "'NoneType' object has no attribute 'id'");
        return first.Id;
    }

    public async Task<long> OpenDm(long userId)
    {
        var member = Client.GetGuild(Client.Config.AllowedGuildId)?.GetMember(userId);
        return member == null ? 0 : await member.OpenDm();
    }

    public async Task<long> Say(long channelId, string text)
    {
        await Guard(channelId, text, true);
        return await SayRaw(channelId, text);
    }

    async Task<long> SayRaw(long channelId, string text)
    {
        var voice = Client.Voice!;
        if (!voice.Connected) return await SendRaw(channelId, text);
        _ = Aio.Spawn(() => SayAloud(voice, text));
        return Client.NextVoiceId();
    }

    public async Task SayAloud(IVoice voice, string text)
    {
        try
        {
            await voice.Speak(text);
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            Client.Platform.Out.Print(Py.F("speaking failed: %r", err));
        }
    }

    public async Task<bool> RestrictedChannel(long channelId)
    {
        try
        {
            return Bot.AgeOk(await Channel(channelId));
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            return false;
        }
    }

    public async Task<string> Standing(long userId)
    {
        if (await Client.IsOwner(userId)) return "owner";
        var guild = Client.GetGuild(Client.Config.AllowedGuildId);
        var member = guild?.GetMember(userId);
        if (member == null) return "";
        var role = guild!.Roles.FirstOrDefault(r => r.Name == Gate.RoleName);
        return role == null || member.Roles.Contains(role) ? "crew" : "";
    }

    public async Task<long?> SendStatus(long channelId, string text)
    {
        var channel = await Channel(channelId);
        var sent = await channel.Send(text, new Out(Allowed: MentionRules.Nobody));
        return sent.Id;
    }

    public async Task EditStatus(long channelId, long messageId, string text)
    {
        var channel = await Channel(channelId);
        var message = await channel.FetchMessage(messageId);
        await message.Edit(text);
    }

    public async Task<long> SendImage(long channelId, byte[] data, string filename, long? replace = null)
    {
        var channel = await Channel(channelId);
        string? text = null;
        await StopTyping(channelId);
        var file = new Upload(data, filename, filename.StartsWith("SPOILER_", StringComparison.Ordinal));
        if (replace != null)
        {
            var message = await channel.FetchMessage(replace.Value);
            await message.Edit(text ?? "", file);
            return message.Id;
        }
        var sent = await channel.Send(text, new Out(File: file));
        return sent.Id;
    }

    public async Task React(long channelId, long messageId, string emoji)
    {
        var channel = await Channel(channelId);
        var message = await channel.FetchMessage(messageId);
        await message.AddReaction(emoji);
    }

    public async Task StartTyping(long channelId)
    {
        if (Typing.ContainsKey(channelId)) return;
        var channel = await Channel(channelId);
        var ctx = await channel.Typing();
        Typing[channelId] = ctx;
    }

    public async Task StopTyping(long channelId)
    {
        if (Typing.Remove(channelId, out var ctx)) await ctx.DisposeAsync();
    }

    public Task<long?> VoiceChannelOf(long userId)
    {
        var guild = Client.GetGuild(Client.Config.AllowedGuildId);
        var member = guild?.GetMember(userId);
        if (member != null && member.Voice is { ChannelId: { } id }) return Task.FromResult<long?>(id);
        return Task.FromResult<long?>(null);
    }

    public async Task SetAvatar(byte[] data)
    {
        await Client.EditAvatar(data);
    }
}
