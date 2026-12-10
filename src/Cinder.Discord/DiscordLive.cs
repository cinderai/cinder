using System.Text.Json.Nodes;

namespace Cinder.Discord;

public sealed record SelfUser(long Id, string Name, string? GlobalName, string? Avatar);

public interface ILiveSide : IClientSide
{
    SelfUser? User { get; }

    Gate? Gate { get; }

    Task<string?> BannerUrl(long userId, int size);

    Task<string?> AppDescription();
}

public sealed partial class DiscordLive : ILive
{
    public DiscordLive(ILiveSide client, Config config, Func<double>? clock = null)
    {
        Client = client;
        Config = config;
        Clock = clock ?? client.Platform.Clock.Monotonic;
    }

    public ILiveSide Client { get; }
    public Config Config { get; }
    public Func<double> Clock { get; }
    public Dictionary<string, (double At, object? Value)> Held { get; } = new();

    public IServer? Guild()
    {
        var gid = Config.AllowedGuildId;
        return gid != 0 ? Client.GetGuild(gid) : null;
    }

    public IReadOnlyList<ChannelInfo> TextChannels()
    {
        var guild = Guild();
        return (guild?.TextChannels ?? []).Select(c => new ChannelInfo(Py.Str(c.Id), c.Name, "text")).ToList();
    }

    public IReadOnlyList<ChannelInfo> VoiceChannels()
    {
        var guild = Guild();
        return (guild?.VoiceChannels ?? []).Select(c => new ChannelInfo(Py.Str(c.Id), c.Name, "voice", c.Members.Where(m => !m.Bot).Select(m => m.DisplayName).ToList())).ToList();
    }

    public IReadOnlyList<JsonObject> VoicePeople(long channelId)
    {
        var channel = channelId != 0 ? Client.GetChannel(channelId) : null;
        var outList = new List<JsonObject>();
        foreach (var m in channel?.Members ?? [])
        {
            if (m.Bot) continue;
            var state = m.Voice;
            outList.Add(new JsonObject
            {
                ["name"] = m.DisplayName,
                ["muted"] = state != null && (state.SelfMute || state.Mute),
                ["deaf"] = state != null && (state.SelfDeaf || state.Deaf),
            });
        }
        return outList;
    }

    public IReadOnlyList<JsonObject> Members(string query = "", int limit = 10)
    {
        var guild = Guild();
        query = Py.Strip(Py.Lower(query));
        var outList = new List<JsonObject>();
        foreach (var m in guild?.Members ?? [])
        {
            if (m.Bot) continue;
            var names = new[] { m.DisplayName, m.Name, m.GlobalName }.Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).ToList();
            if (query.Length > 0 && !names.Any(n => Py.Lower(n).StartsWith(query, StringComparison.Ordinal))) continue;
            outList.Add(new JsonObject { ["id"] = Py.Str(m.Id), ["name"] = m.DisplayName });
            if (outList.Count >= limit) break;
        }
        return outList;
    }

    public string? MemberName(long userId)
    {
        var guild = Guild();
        return guild?.GetMember(userId)?.DisplayName;
    }

    public async Task Typing(long channelId, double seconds = 8)
    {
        var channel = Client.GetChannel(channelId) ?? await Client.FetchChannel(channelId);

        async Task Hold()
        {
            try
            {
                var ctx = await channel.Typing();
                await using (ctx)
                {
                    await Client.Platform.Clock.Sleep(seconds);
                }
            }
            catch (Exception err) when (err is not OperationCanceledException)
            {
                Client.Platform.Out.Print(Py.F("web: typing failed: %r", err));
            }
        }

        _ = Aio.Spawn(Hold);
    }

    public async Task<T> Cached<T>(string key, Func<Task<T>> fetch, double ttl = 60)
    {
        if (Held.TryGetValue(key, out var hit) && Clock() - hit.At < ttl) return (T)hit.Value!;
        var value = await fetch();
        Held[key] = (Clock(), value);
        return value;
    }

    public void Forget() => Held.Clear();

    public Task<string?> MyNick() => Task.FromResult(Guild()?.Me.Nick);

    public async Task<bool> SetMyNick(string? nick)
    {
        var me = Guild()?.Me;
        if (me == null) return false;
        try
        {
            await me.SetNick(nick);
            return true;
        }
        catch (Forbidden err)
        {
            Client.Platform.Out.Print(Py.F("training: discord won't let her change her nickname: %s", err.PyStr));
            return false;
        }
    }

    public async Task<JsonObject> Profile()
    {
        var user = Client.User;
        if (user == null) return new JsonObject();

        async Task<string?> FetchBanner()
        {
            try
            {
                return await Client.BannerUrl(user.Id, 600);
            }
            catch (Exception err) when (err is not OperationCanceledException)
            {
                return null;
            }
        }

        async Task<string?> FetchApp()
        {
            try
            {
                return await Client.AppDescription();
            }
            catch (Exception err) when (err is not OperationCanceledException)
            {
                return null;
            }
        }

        var banner = await Cached("user", FetchBanner);
        var bio = await Cached("app", FetchApp);
        return new JsonObject
        {
            ["id"] = Py.Str(user.Id),
            ["username"] = user.Name,
            ["global_name"] = user.GlobalName,
            ["avatar"] = user.Avatar,
            ["banner"] = banner,
            ["bio"] = bio,
        };
    }

    public JsonObject? GuildInfo()
    {
        var guild = Guild();
        if (guild == null) return null;
        var members = guild.Members;
        return new JsonObject
        {
            ["name"] = guild.Name,
            ["id"] = Py.Str(guild.Id),
            ["members"] = guild.MemberCount,
            ["humans"] = members.Count(m => !m.Bot),
            ["bots"] = members.Count(m => m.Bot),
            ["text_channels"] = guild.TextChannels.Count,
            ["voice_channels"] = guild.VoiceChannels.Count,
            ["roles"] = guild.Roles.Count,
            ["boost_tier"] = guild.PremiumTier,
            ["created"] = guild.CreatedAt,
            ["owner"] = guild.Owner?.DisplayName,
            ["icon"] = guild.IconUrl(128),
        };
    }

    public async Task<int> PingNow()
    {
        var guild = Guild() ?? throw new ValueError("not in the server");
        var sent = await Client.Gate!.PingUnverified(guild);
        Client.Gate.MarkPinged();
        return sent;
    }

    public async Task<string> RunSetup(bool undo = false)
    {
        var guild = Guild() ?? throw new ValueError("not in the server");
        var gate = Client.Gate!;
        if (gate.OwnerId == 0) gate.OwnerId = Client.OwnerCache != 0 ? Client.OwnerCache : Config.OwnerId;
        return undo ? await gate.Undo(guild) : await gate.Setup(guild);
    }
}

public sealed class GateView(Gate gate, Func<IServer?> guild) : IGateView
{
    public bool Enabled() => gate.Enabled();

    public bool PingsOn() => gate.PingsOn();

    public void SetPings(bool on) => gate.SetPings(on);

    public bool HasGuild() => guild() != null;

    public long? GuildId() => guild()?.Id;

    public long? CrewId() => guild() is { } g ? gate.CrewRole(g)?.Id : null;

    public (int Crew, int Unverified)? Counts()
    {
        var g = guild();
        if (g == null) return null;
        var role = gate.CrewRole(g);
        if (role == null) return null;
        return (role.Members.Count, gate.Unverified(g, role).Count);
    }
}
