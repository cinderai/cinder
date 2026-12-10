namespace Cinder.Discord;

public class HttpError : PyError
{
    public HttpError(int status, string reason, int code, string text) : this("HTTPException", status, reason, code, text)
    {
    }

    protected HttpError(string pyName, int status, string reason, int code, string text) : base(pyName, Shape(status, reason, code, text))
    {
        Status = status;
        Code = code;
    }

    public int Status { get; }
    public int Code { get; }

    static string Shape(int status, string reason, int code, string text) =>
        text.Length > 0 ? Py.F("%d %s (error code: %d): %s", status, reason, code, text) : Py.F("%d %s (error code: %d)", status, reason, code);
}

public class Forbidden(int status, string reason, int code, string text) : HttpError("Forbidden", status, reason, code, text);

public class NotFound(int status, string reason, int code, string text) : HttpError("NotFound", status, reason, code, text);

public sealed class Overwrite
{
    public static readonly Dictionary<string, ulong> Bits = new()
    {
        ["add_reactions"] = (ulong)ChannelPermission.AddReactions,
        ["view_channel"] = (ulong)ChannelPermission.ViewChannel,
        ["send_messages"] = (ulong)ChannelPermission.SendMessages,
        ["manage_messages"] = (ulong)ChannelPermission.ManageMessages,
        ["read_message_history"] = (ulong)ChannelPermission.ReadMessageHistory,
        ["speak"] = (ulong)ChannelPermission.Speak,
        ["create_public_threads"] = (ulong)ChannelPermission.CreatePublicThreads,
        ["create_private_threads"] = (ulong)ChannelPermission.CreatePrivateThreads,
        ["send_messages_in_threads"] = (ulong)ChannelPermission.SendMessagesInThreads,
    };

    public Overwrite(ulong allow = 0, ulong deny = 0)
    {
        Allow = allow;
        Deny = deny;
    }

    public ulong Allow { get; private set; }
    public ulong Deny { get; private set; }

    public static Overwrite Of(params (string Perm, bool? Value)[] perms)
    {
        var o = new Overwrite();
        foreach (var (p, v) in perms) o[p] = v;
        return o;
    }

    public bool? this[string perm]
    {
        get
        {
            var bit = Bits[perm];
            if ((Allow & bit) != 0) return true;
            if ((Deny & bit) != 0) return false;
            return null;
        }
        set
        {
            var bit = Bits[perm];
            Allow &= ~bit;
            Deny &= ~bit;
            if (value == true) Allow |= bit;
            else if (value == false) Deny |= bit;
        }
    }

    public bool IsEmpty() => Allow == 0 && Deny == 0;

    public Overwrite Copy() => new(Allow, Deny);
}

public sealed record MentionRules(bool Users = true, bool Roles = true, bool Everyone = true, bool RepliedUser = true)
{
    public static readonly MentionRules Nobody = new(false, false, false, false);
}

public sealed record Upload(byte[] Data, string Filename, bool Spoiler);

public sealed record Out(string? View = null, double? DeleteAfter = null, MentionRules? Allowed = null, long? ReplyTo = null, Upload? File = null);

public sealed record Perms(bool ViewChannel = true, bool SendMessages = false, bool Connect = false, bool Speak = false, bool ReadMessageHistory = false, bool SendMessagesInThreads = false);

public sealed record Old(long AuthorId, string AuthorName, string CleanContent, double CreatedAt, bool Attachments);

public sealed record VoiceState(long? ChannelId, bool SelfMute, bool Mute, bool SelfDeaf, bool Deaf, bool Streaming = false, bool Video = false);

public interface ITarget
{
    long Id { get; }
}

public interface IRank : ITarget
{
    string Name { get; }

    IReadOnlyList<IMember> Members { get; }
}

public interface IMember : ITarget
{
    string Name { get; }

    string DisplayName { get; }

    string? GlobalName { get; }

    string? Nick { get; }

    bool Bot { get; }

    IReadOnlyList<IRank> Roles { get; }

    IServer? Guild { get; }

    VoiceState? Voice { get; }

    Task Send(string text, string? view = null);

    Task AddRoles(IRank role, string? reason = null);

    Task RemoveRoles(IRank role, string? reason = null);

    Task SetNick(string? nick) => throw new NotSupportedException();

    Task<long> SendDm(string? text, Upload? file = null, MentionRules? allowed = null) => throw new NotSupportedException();

    Task<long> OpenDm() => throw new NotSupportedException();
}

public interface IPost
{
    long Id { get; }

    Task Pin();

    Task Delete();

    Task Edit(string content, Upload? file = null);

    Task AddReaction(string emoji);
}

public interface IChan
{
    long Id { get; }

    string Name { get; }

    int Position { get; }

    ChannelType? Type { get; }

    bool AgeRestricted { get; }

    IChan? Parent { get; }

    IServer? Guild { get; }

    IReadOnlyList<IMember> Members { get; }

    Overwrite OverwritesFor(ITarget target);

    Task SetPermissions(ITarget target, Overwrite? overwrite, string? reason = null);

    bool CanManageRoles(IMember member);

    Task<IPost> Send(string? text, Out? how = null);

    Task<IPost> FetchMessage(long id);

    Task Edit(int position, string? reason = null);

    Task Delete(string? reason = null);

    Task<IAsyncDisposable> Typing();

    Perms PermissionsFor(IMember member) => new();

    Task<IReadOnlyList<Old>> History(int limit) => Task.FromResult<IReadOnlyList<Old>>([]);
}

public interface IServer
{
    long Id { get; }

    string Name { get; }

    IRank DefaultRole { get; }

    IReadOnlyList<IRank> Roles { get; }

    IMember Me { get; }

    IReadOnlyList<IChan> TextChannels { get; }

    IReadOnlyList<IChan> VoiceChannels { get; }

    IReadOnlyList<IMember> Members { get; }

    int? MemberCount { get; }

    IMember? Owner { get; }

    double? CreatedAt { get; }

    int PremiumTier { get; }

    string? IconUrl(int size);

    IMember? GetMember(long id);

    IChan? GetChannel(long id);

    IRank? GetRole(long id);

    Task<IChan> CreateTextChannel(string name, IReadOnlyList<(ITarget Target, Overwrite Overwrite)> overwrites, int position, string? reason = null);

    Task<IRank> CreateRole(string name, string? reason = null);

    IChan? AfkChannel => null;

    IReadOnlyList<IChan> Channels => TextChannels.Concat(VoiceChannels).ToList();

    IReadOnlyList<IChan> Threads => [];

    IChan? GetChannelOrThread(long id) => GetChannel(id);
}

public interface IInter
{
    long UserId { get; }

    IMember? User { get; }

    long ChannelId { get; }

    long? GuildId { get; }

    IServer? Guild { get; }

    Task SendMessage(string text, bool ephemeral = false);

    Task Defer(bool ephemeral = false);

    Task Followup(string? text, bool ephemeral = false, Upload? file = null);

    Task EditMessage(string content);
}

public interface IDmSide
{
    Config Config { get; }

    Memory? Memory { get; }

    Platform Platform { get; }

    Messaging? Messaging { get; }

    IMessageHandler Core { get; }

    IServer? GetGuild(long id);

    Task<bool> IsOwner(long userId);

    Task<string> Standing(long userId);

    Task<string> DmVerdict(long userId);
}

public interface IClientSide
{
    Config Config { get; }

    Memory? Memory { get; }

    IVoice? Voice { get; }

    Platform Platform { get; }

    long? SelfId { get; }

    long OwnerCache { get; }

    long NextVoiceId();

    IChan? GetChannel(long id);

    Task<IChan> FetchChannel(long id);

    IServer? GetGuild(long id);

    Task<bool> IsOwner(long userId);

    Task EditAvatar(byte[] data);
}

public sealed record Reaction(long? GuildId, long UserId, long MessageId, long ChannelId, string Emoji, long? EmojiId = null, long? MessageAuthorId = null);

public sealed record Said(long Id, long ChannelId, long? GuildId, long AuthorId, string AuthorName, bool AuthorBot, string CleanContent, bool MentionsMe, bool RepliedToMe, bool RepliedOther = false, bool Files = false, long ReplyToId = 0, IReadOnlyList<Attach>? Attached = null, Quoted? Quote = null);
