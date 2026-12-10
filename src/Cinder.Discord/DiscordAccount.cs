namespace Cinder.Discord;

public sealed partial class DiscordAccount(CinderClient client) : IAccount
{
    public CinderClient Client { get; } = client;

    public Task Presence(string kind, string text) => Client.Net.Presence(kind, text);

    public Task Presence(string kind, string text, string? state, double? start) => Client.Net.Presence(kind, text, state, start);

    public Task Edit(string field, byte[] data) => Client.Net.EditUser(field, data);

    public Task Bio(string text) => Client.Net.EditBio(text);

    public Task Username(string name) => Client.Net.EditUser("username", name);

    public IReadOnlyList<string> Names() => Found(Client.GetGuild(Client.Config.AllowedGuildId), Client.SelfId);

    public static IReadOnlyList<string> Found(IServer? guild, long? selfId)
    {
        var found = new List<string>();
        foreach (var member in guild?.Members ?? [])
        {
            if (member.Id == selfId) continue;
            foreach (var n in new[] { member.Name, member.GlobalName, member.Nick })
                if (!string.IsNullOrEmpty(n) && !found.Contains(n)) found.Add(n);
        }
        return found;
    }
}
