namespace Cinder.Discord;

public sealed class BackfillSource(CinderClient client) : IBackfillSource
{
    SocketGuild? Guild => client.Socket.GetGuild((ulong)client.Config.AllowedGuildId);

    public async Task<IReadOnlyList<BackChan>> Channels()
    {
        var guild = Guild ?? throw new InvalidOperationException("guild not ready");
        var me = guild.CurrentUser;
        var found = new List<BackChan>();
        foreach (var c in guild.Channels.OrderBy(c => c.Position).ThenBy(c => c.Id))
        {
            if (c is SocketThreadChannel || c is not (SocketTextChannel or SocketNewsChannel)) continue;
            var p = me.GetPermissions(c);
            if (!p.ViewChannel || !p.ReadMessageHistory) continue;
            found.Add(new BackChan((long)c.Id, c.Name));
        }
        var seen = found.Select(f => f.Id).ToHashSet();
        foreach (var t in guild.ThreadChannels.OrderBy(t => t.Id))
        {
            if (seen.Contains((long)t.Id)) continue;
            if (t.ParentChannel is { } parent)
            {
                var p = me.GetPermissions(parent);
                if (!p.ViewChannel || !p.ReadMessageHistory) continue;
            }
            found.Add(new BackChan((long)t.Id, t.Name));
            seen.Add((long)t.Id);
        }
        foreach (var c in guild.Channels.OfType<SocketTextChannel>().ToList())
        {
            if (c is SocketThreadChannel or SocketVoiceChannel) continue;
            var p = me.GetPermissions(c);
            if (!p.ViewChannel || !p.ReadMessageHistory) continue;
            try
            {
                foreach (var t in await c.GetPublicArchivedThreadsAsync(100, null, null))
                    if (seen.Add((long)t.Id)) found.Add(new BackChan((long)t.Id, t.Name));
            }
            catch (Exception err) when (err is global::Discord.Net.HttpException or InvalidOperationException or NotSupportedException)
            {
            }
        }
        return found.Where(c => client.Config.Channels.Mode(c.Id) != ChannelMode.Off).ToList();
    }

    public async Task<IReadOnlyList<BackMsg>> Page(long channelId, long? before, int limit)
    {
        var guild = Guild ?? throw new InvalidOperationException("guild not ready");
        var channel = guild.GetChannel((ulong)channelId) as IMessageChannel ?? throw new BackDenied("channel gone");
        IEnumerable<IMessage> got;
        try
        {
            got = before is { } b
                ? await channel.GetMessagesAsync((ulong)b, Direction.Before, limit).FlattenAsync()
                : await channel.GetMessagesAsync(limit).FlattenAsync();
        }
        catch (global::Discord.Net.HttpException e) when (e.HttpCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound)
        {
            throw new BackDenied(e.HttpCode.ToString());
        }
        var rows = new List<BackMsg>();
        var names = new Dictionary<ulong, string>();
        foreach (var m in got.OrderByDescending(m => m.Id))
        {
            var text = "";
            if (m.Type is MessageType.Default or MessageType.Reply && m is IUserMessage um)
            {
                var mentioned = um.MentionedUserIds.Select(id => guild.GetUser(id)).Where(u => u != null).Select(u => (IMember)new NetMember(u, client.Net)).ToList();
                var roles = um.MentionedRoleIds.Select(id => guild.GetRole(id)).Where(r => r != null).Select(r => (IRank)new NetRank(r, client.Net)).ToList();
                text = Bot.CleanContent(um.Content, new SocketServer(guild, client.Net), mentioned, roles);
            }
            if (client.Config.UsersBlocked.Contains((long)m.Author.Id) || client.Config.ChatKeepDays > 0 && m.CreatedAt < DateTimeOffset.UtcNow.AddDays(-client.Config.ChatKeepDays)) text = "";
            if (!names.TryGetValue(m.Author.Id, out var name))
                names[m.Author.Id] = name = Net.DisplayName(guild.GetUser(m.Author.Id) as IUser ?? m.Author);
            rows.Add(new BackMsg((long)m.Id, (long)m.Author.Id, name, text, m.CreatedAt.ToUnixTimeMilliseconds() / 1000.0, m.Author.IsBot || m.Author.IsWebhook));
        }
        return rows;
    }

    public string? Busy()
    {
        if (client.Voice.Connected) return "voice call active";
        return null;
    }
}
