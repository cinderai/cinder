namespace Cinder.Discord;

public sealed class DiscordDirectory(IClientSide client, long? guildId = null) : IDirectory
{
    public static readonly IReadOnlyDictionary<ChannelType, string> Kinds = new Dictionary<ChannelType, string>
    {
        [ChannelType.Text] = "text",
        [ChannelType.News] = "text",
        [ChannelType.Voice] = "voice",
        [ChannelType.Stage] = "voice",
        [ChannelType.PublicThread] = "thread",
        [ChannelType.PrivateThread] = "thread",
        [ChannelType.NewsThread] = "thread",
    };

    public IClientSide Client => client;
    public long? GuildIdSet => guildId;

    public IServer? Guild()
    {
        var gid = guildId is { } g && g != 0 ? g : client.Config.AllowedGuildId;
        return gid != 0 ? client.GetGuild(gid) : null;
    }

    public List<Person> Members()
    {
        var guild = Guild();
        if (guild == null) return [];
        var output = new List<Person>();
        foreach (var m in guild.Members)
        {
            var names = new[] { m.DisplayName, m.Name, m.GlobalName }.Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).ToList();
            output.Add(new Person(m.Id, m.DisplayName, names, m.Bot));
        }
        return output;
    }

    public List<Place> Channels()
    {
        var guild = Guild();
        if (guild == null) return [];
        var output = new List<Place>();
        foreach (var c in guild.Channels.Concat(guild.Threads))
        {
            if (c.Type is not { } t || !Kinds.TryGetValue(t, out var kind)) continue;
            if (client.Config.Channels.Mode(c.Id) == ChannelMode.Off) continue;
            output.Add(new Place(c.Id, c.Name, kind));
        }
        return output;
    }

    public IChan? Channel(long channelId)
    {
        var guild = Guild();
        return guild?.GetChannelOrThread(channelId);
    }

    public bool Can(long channelId, long? userId, string what)
    {
        var guild = Guild();
        var channel = Channel(channelId);
        if (guild == null || channel == null) return false;
        var who = userId == null ? guild.Me : guild.GetMember(userId.Value);
        if (who == null) return false;
        var perms = channel.PermissionsFor(who);
        if (!perms.ViewChannel) return false;
        var mode = client.Config.Channels.Mode(channelId);
        if (mode == ChannelMode.Off || mode == ChannelMode.Silent && what != "read") return false;
        if (what == "read") return perms.ReadMessageHistory;
        var thread = channel.Type is ChannelType.PublicThread or ChannelType.PrivateThread or ChannelType.NewsThread;
        return thread ? perms.SendMessagesInThreads : perms.SendMessages;
    }

    public async Task<List<ChatLine>> History(long channelId, int limit)
    {
        var channel = Channel(channelId);
        if (channel == null) return [];
        var me = client.SelfId ?? 0;
        var output = new List<ChatLine>();
        foreach (var m in await channel.History(limit))
            output.Add(new ChatLine(m.AuthorName, m.CleanContent, m.CreatedAt, m.AuthorId == me, m.Attachments));
        output.Reverse();
        return output;
    }

    public IMember Target(long userId)
    {
        var guild = Guild();
        var member = guild?.GetMember(userId);
        if (member == null) throw new ValueError("not in the server");
        return member;
    }

    public async Task<long> Dm(long userId, string text)
    {
        var member = Target(userId);
        try
        {
            return await member.SendDm(text, allowed: MentionRules.Nobody);
        }
        catch (Forbidden)
        {
            throw new ValueError("their dms are closed");
        }
        catch (HttpError)
        {
            throw new ValueError("discord wouldn't deliver it");
        }
    }

    public async Task<long> DmImage(long userId, byte[] data, string filename)
    {
        var member = Target(userId);
        try
        {
            return await member.SendDm(null, file: new Upload(data, filename, false));
        }
        catch (Forbidden)
        {
            throw new ValueError("their dms are closed");
        }
        catch (HttpError)
        {
            throw new ValueError("discord wouldn't deliver it");
        }
    }
}
