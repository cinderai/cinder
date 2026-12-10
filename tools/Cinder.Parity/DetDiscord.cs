using System.Text.Json.Nodes;
using Cinder.Core;
using Cinder.Discord;

namespace Cinder.Parity;

public sealed class DetRole(long id, string name) : IRank
{
    public long Id { get; } = id;
    public string Name { get; } = name;
    public IReadOnlyList<IMember> Members => [];
}

public sealed class DetGuild(long id, IReadOnlyList<IRank> roles) : IServer
{
    public long Id { get; } = id;
    public IReadOnlyList<IRank> Roles { get; } = roles;
    public string Name => throw Missing("name");
    public IRank DefaultRole => throw Missing("default_role");
    public IMember Me => throw Missing("me");
    public IReadOnlyList<IChan> TextChannels => throw Missing("text_channels");
    public IReadOnlyList<IChan> VoiceChannels => throw Missing("voice_channels");
    public IReadOnlyList<IMember> Members => throw Missing("members");
    public int? MemberCount => throw Missing("member_count");
    public IMember? Owner => throw Missing("owner");
    public double? CreatedAt => throw Missing("created_at");
    public int PremiumTier => throw Missing("premium_tier");

    static PyError Missing(string name) => new("AttributeError", Py.F("'Guild' object has no attribute '%s'", name));

    public string? IconUrl(int size) => throw Missing("icon");

    public IMember? GetMember(long id) => throw Missing("get_member");

    public IChan? GetChannel(long id) => throw Missing("get_channel");

    public IRank? GetRole(long id) => throw Missing("get_role");

    public Task<IChan> CreateTextChannel(string name, IReadOnlyList<(ITarget Target, Overwrite Overwrite)> overwrites, int position, string? reason = null) => throw Missing("create_text_channel");

    public Task<IRank> CreateRole(string name, string? reason = null) => throw Missing("create_role");
}

public sealed class DetMember(Rig rig, DetGuild guild, long id, string name, bool bot, bool hasRole, string dm) : IMember
{
    readonly List<IRank> roles = hasRole ? guild.Roles.Where(r => r.Name == "Cinder crew").ToList() : [];

    public long Id { get; } = id;
    public string Name { get; } = name;
    public string DisplayName { get; } = name;
    public string? GlobalName => null;
    public string? Nick => null;
    public bool Bot { get; } = bot;
    public IReadOnlyList<IRank> Roles => roles;
    public IServer? Guild => guild;
    public VoiceState? Voice => null;

    public Task Send(string text, string? view = null)
    {
        rig.Note(new JsonObject { ["dm"] = Id, ["text"] = text, ["view"] = view, ["ok"] = dm == "open" });
        if (dm == "closed") throw new Forbidden(403, "Forbidden", 0, "Cannot send messages to this user");
        if (dm == "error") throw new HttpError(500, "Server Error", 0, "boom");
        return Task.CompletedTask;
    }

    public Task AddRoles(IRank role, string? reason = null)
    {
        rig.Note(new JsonObject { ["add_role"] = Id, ["role"] = role.Name, ["reason"] = reason });
        roles.Add(role);
        return Task.CompletedTask;
    }

    public Task RemoveRoles(IRank role, string? reason = null) => throw new PyError("AttributeError", "'Member' object has no attribute 'remove_roles'");
}
