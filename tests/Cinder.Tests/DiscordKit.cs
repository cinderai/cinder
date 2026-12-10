using ChannelType = Discord.ChannelType;
using Cinder.Core;
using Cinder.Discord;

namespace Cinder.Tests;

public sealed class FakeRole(long id, string name) : IRank
{
    public long Id { get; } = id;
    public string Name { get; } = name;
    public List<IMember> Holders { get; } = new();
    public IReadOnlyList<IMember> Members => Holders;
}

public sealed class FakePost(long id, Func<Task> pin) : IPost
{
    public long Id { get; } = id;
    public List<(string Content, Upload? File)> Edits { get; } = new();
    public List<string> Reactions { get; } = new();

    public Task Pin() => pin();

    public Task Delete() => Task.CompletedTask;

    public Task Edit(string content, Upload? file = null)
    {
        Edits.Add((content, file));
        return Task.CompletedTask;
    }

    public Task AddReaction(string emoji)
    {
        Reactions.Add(emoji);
        return Task.CompletedTask;
    }
}

public sealed class FakeChan : IChan
{
    public FakeChan(long id, string name, bool canManage = true)
    {
        Id = id;
        Name = name;
        CanManage = canManage;
    }

    public FakeChan(ChannelType kind, bool ageRestricted = false, FakeChan? parent = null, bool guild = true) : this(77, "chan")
    {
        Type = kind;
        AgeRestricted = ageRestricted;
        Parent = parent;
        Guild = guild ? new FakeGuild([], []) : null;
    }

    public long Id { get; }
    public string Name { get; }
    public bool CanManage { get; }
    public Dictionary<long, Overwrite> Overwrites { get; set; } = new();
    public List<string?> Sent { get; } = new();
    public List<(string? Content, string Filename, byte[] Data)> Files { get; } = new();
    public Dictionary<long, IPost> Messages { get; } = new();
    public int Position { get; set; } = 3;
    public bool Deleted { get; set; }
    public List<int> Pinned { get; } = new();
    public List<double?> Lifetimes { get; } = new();
    public List<Out?> Hows { get; } = new();
    public Exception? FailSend { get; set; }
    public ChannelType? Type { get; set; }
    public bool AgeRestricted { get; set; }
    public IChan? Parent { get; set; }
    public IServer? Guild { get; set; }
    public List<IMember> People { get; } = new();
    public IReadOnlyList<IMember> Members => People;
    public int Typings { get; set; }
    public Perms Perms { get; set; } = new(true, true, true, true, true, true);
    public Func<IMember, Perms>? PermsFor { get; set; }
    public List<Old> Lines { get; set; } = new();

    public Perms PermissionsFor(IMember member) => PermsFor != null ? PermsFor(member) : Perms;

    public Task<IReadOnlyList<Old>> History(int limit) => Task.FromResult<IReadOnlyList<Old>>(Lines.Take(limit).ToList());

    public Overwrite OverwritesFor(ITarget target) => Overwrites.TryGetValue(target.Id, out var found) ? found.Copy() : new Overwrite();

    public Task SetPermissions(ITarget target, Overwrite? overwrite, string? reason = null)
    {
        if (overwrite == null) Overwrites.Remove(target.Id);
        else Overwrites[target.Id] = overwrite;
        return Task.CompletedTask;
    }

    public bool CanManageRoles(IMember member) => CanManage;

    public Task<IPost> Send(string? text, Out? how = null)
    {
        if (FailSend != null) throw FailSend;
        if (how?.File is { } f) Files.Add((text, f.Filename, f.Data));
        Sent.Add(text);
        Lifetimes.Add(how?.DeleteAfter);
        Hows.Add(how);
        var count = Sent.Count;
        IPost message = new FakePost(900 + count, () =>
        {
            Pinned.Add(count);
            return Task.CompletedTask;
        });
        Messages[message.Id] = message;
        return Task.FromResult(message);
    }

    public Task<IPost> FetchMessage(long id) => Task.FromResult(Messages[id]);

    public Task Edit(int position, string? reason = null)
    {
        Position = position;
        return Task.CompletedTask;
    }

    public Task Delete(string? reason = null)
    {
        Deleted = true;
        return Task.CompletedTask;
    }

    public Task<IAsyncDisposable> Typing()
    {
        Typings++;
        return Task.FromResult<IAsyncDisposable>(new Done());
    }

    sealed class Done : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class FakeMember(long id, string name = "x", Exception? dmError = null, bool bot = false) : IMember
{
    public long Id { get; } = id;
    public string Name { get; set; } = name;
    public string DisplayName { get; set; } = name;
    public string? GlobalName { get; set; }
    public string? Nick { get; set; }
    public bool Bot { get; } = bot;
    public List<IRank> RoleList { get; set; } = new();
    public IReadOnlyList<IRank> Roles => RoleList;
    public List<(string Text, string? View)> Dms { get; } = new();
    public Exception? DmError { get; } = dmError;
    public IServer? Guild { get; set; }
    public VoiceState? Voice { get; set; }
    public List<(string? Text, Upload? File, MentionRules? Allowed)> Sent { get; } = new();
    public Exception? Fail { get; set; }

    public Task<long> SendDm(string? text, Upload? file = null, MentionRules? allowed = null)
    {
        if (Fail != null) throw Fail;
        Sent.Add((text, file, allowed));
        return Task.FromResult(77L);
    }

    public Task Send(string text, string? view = null)
    {
        if (DmError != null) throw DmError;
        Dms.Add((text, view));
        return Task.CompletedTask;
    }

    public Task AddRoles(IRank role, string? reason = null)
    {
        RoleList.Add(role);
        return Task.CompletedTask;
    }

    public Task RemoveRoles(IRank role, string? reason = null)
    {
        RoleList.Remove(role);
        return Task.CompletedTask;
    }
}

public sealed class FakeGuild : IServer
{
    public FakeGuild(List<FakeChan> text, List<FakeChan> voice)
    {
        Text = text;
        Voice = voice;
        DefaultRole = new FakeRole(1, "@everyone");
        RoleList = [DefaultRole];
        var me = new FakeMember(99, "cinder");
        var owner = new FakeMember(5, "ned");
        Me = me;
        Owner = owner;
        ById[99] = me;
        ById[5] = owner;
        me.Guild = this;
        owner.Guild = this;
    }

    public long Id { get; set; } = 1;
    public string Name { get; set; } = "guild";
    public List<FakeChan> Text { get; }
    public List<FakeChan> Voice { get; }
    public IRank DefaultRole { get; }
    public List<IRank> RoleList { get; }
    public IReadOnlyList<IRank> Roles => RoleList;
    public IMember Me { get; }
    public IMember? Owner { get; }
    public OrderedDictionary<long, IMember> ById { get; } = new();
    public IReadOnlyList<IChan> TextChannels => Text;
    public IReadOnlyList<IChan> VoiceChannels => Voice;
    public IChan? Afk { get; set; }
    public IChan? AfkChannel => Afk;
    public List<IChan>? AllChannels { get; set; }
    public List<IChan> ThreadList { get; set; } = new();
    public IReadOnlyList<IChan> Channels => AllChannels ?? Text.Concat(Voice).Cast<IChan>().ToList();
    public IReadOnlyList<IChan> Threads => ThreadList;

    public IChan? GetChannelOrThread(long id) => Channels.Concat(ThreadList).FirstOrDefault(c => c.Id == id);
    public IReadOnlyList<IMember> Members => ById.Values.ToList();
    public int? MemberCount => ById.Count;
    public double? CreatedAt => null;
    public int PremiumTier => 0;

    public string? IconUrl(int size) => null;

    public Task<IChan> CreateTextChannel(string name, IReadOnlyList<(ITarget Target, Overwrite Overwrite)> overwrites, int position, string? reason = null)
    {
        var channel = new FakeChan(300 + Text.Count, name) { Position = position, Overwrites = overwrites.ToDictionary(p => p.Target.Id, p => p.Overwrite) };
        Text.Add(channel);
        return Task.FromResult<IChan>(channel);
    }

    public Task<IRank> CreateRole(string name, string? reason = null)
    {
        IRank role = new FakeRole(500 + RoleList.Count, name);
        RoleList.Add(role);
        return Task.FromResult(role);
    }

    public IMember? GetMember(long id) => ById.TryGetValue(id, out var m) ? m : null;

    public IChan? GetChannel(long id) => Text.Concat(Voice).FirstOrDefault(c => c.Id == id);

    public IRank? GetRole(long id) => RoleList.FirstOrDefault(r => r.Id == id);

    public FakeMember Join(FakeMember member)
    {
        member.Guild = this;
        ById[member.Id] = member;
        return member;
    }
}

public sealed class FakeSide : ILiveSide
{
    public Config Config { get; set; } = new();
    public Memory? Memory { get; set; }
    public IVoice? Voice { get; set; }
    public Platform Platform { get; set; } = ToolKit.Platform();
    public long? SelfId { get; set; }
    public long OwnerCache { get; set; }
    public long Ids { get; set; } = 1L << 60;
    public Func<long, IChan?> Channels { get; set; } = _ => null;
    public Func<long, IServer?> Guilds { get; set; } = _ => null;
    public Func<long, Task<bool>>? Owner { get; set; }
    public Func<byte[], Task>? Avatar { get; set; }
    public SelfUser? User { get; set; }
    public Gate? Gate { get; set; }

    public long NextVoiceId() => Ids++;

    public IChan? GetChannel(long id) => Channels(id);

    public Func<long, Task<IChan>>? Fetch { get; set; }

    public Task<IChan> FetchChannel(long id) => Fetch != null ? Fetch(id) : throw new NotSupportedException();

    public IServer? GetGuild(long id) => Guilds(id);

    public Task<bool> IsOwner(long userId) => Owner != null ? Owner(userId) : throw new NotSupportedException();

    public Task EditAvatar(byte[] data) => Avatar != null ? Avatar(data) : throw new PyError("TypeError", "'NoneType' object is not callable");

    public Task<string?> BannerUrl(long userId, int size) => Task.FromResult<string?>(null);

    public Task<string?> AppDescription() => Task.FromResult<string?>(null);
}

public static class DiscordKit
{
    public static Forbidden Forbidden() => new(403, "no", 0, "cannot dm");
}
