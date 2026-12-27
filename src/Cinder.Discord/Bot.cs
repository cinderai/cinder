using System.Text.Json.Nodes;

namespace Cinder.Discord;

public static partial class Bot
{
    public const int Day = 86400;
    public const string DmPointer = "hey, i only chat in dms once you are verified in the server. hit the Verify button there and answer the quick question, then message me again.";
    public static readonly HashSet<ChannelType> PlainText = [ChannelType.Text, ChannelType.News];
    public static readonly HashSet<ChannelType> Threads = [ChannelType.PublicThread, ChannelType.PrivateThread, ChannelType.NewsThread];

    public static IEnumerable<string> Chunks(string text, int size = 2000)
    {
        text = Py.Strip(text);
        while (Py.Len(text) > size)
        {
            var head = Py.Slice(text, 0, size);
            var cut = Py.RFind(head, "\n");
            if (cut < size / 2) cut = Py.RFind(head, " ");
            if (cut < size / 2) cut = size;
            yield return Py.RStrip(Py.Slice(text, 0, cut));
            text = Py.LStrip(Py.Slice(text, cut));
        }
        if (text.Length > 0) yield return text;
    }

    public static bool AgeOk(IChan? channel)
    {
        if (channel == null || channel.Guild == null) return false;
        if (channel.Type is { } t && Threads.Contains(t))
        {
            channel = channel.Parent;
            if (channel == null) return false;
        }
        return channel.Type is { } k && PlainText.Contains(k) && channel.AgeRestricted;
    }

    static readonly PyRegex mentionRe = Py.Re(@"<(@[!&]?|#)([0-9]{15,20})>");
    static readonly PyRegex escapeRe = Py.Re(@"@(everyone|here|[!&]?[0-9]{17,20})");

    public static string EscapeMentions(string text) => escapeRe.Sub("@​\\1", text);

    public static string CleanContent(string content, IServer? guild, IReadOnlyList<IMember> mentions, IReadOnlyList<IRank> roleMentions)
    {
        string Member(long id)
        {
            var m = guild?.GetMember(id) ?? mentions.FirstOrDefault(x => x.Id == id);
            return m != null ? "@" + m.DisplayName : "@deleted-user";
        }

        string Role(long id)
        {
            if (guild == null) return "@deleted-role";
            var r = guild.GetRole(id) ?? roleMentions.FirstOrDefault(x => x.Id == id);
            return r != null ? "@" + r.Name : "@deleted-role";
        }

        string Channel(long id)
        {
            if (guild == null) return "#deleted-channel";
            var c = guild.GetChannel(id);
            return c != null ? "#" + c.Name : "#deleted-channel";
        }

        var result = mentionRe.Sub(hit =>
        {
            var id = Py.ParseInt(hit.Group(2)!);
            return hit.Group(1) switch
            {
                "@" or "@!" => Member(id),
                "#" => Channel(id),
                _ => Role(id),
            };
        }, content);
        return EscapeMentions(result);
    }

    public sealed record Option(string Name, string Description, int Type, bool Required, IReadOnlyList<string>? Choices = null);

    public sealed record Command(string Name, string Description, IReadOnlyList<Option> Options);

    public const string GroupName = "cinder";
    public const string GroupDescription = "cinder stuff";
    const string Blank = "…";

    static Command Switch(string name, string description) => new(name, description, [new Option("mode", Blank, 3, true, ["on", "off", "status"])]);

    public static readonly IReadOnlyList<Command> Commands =
    [
        new("say", "make cinder say something", [new Option("text", Blank, 3, true)]),
        new("image", "have cinder draw something", [new Option("prompt", Blank, 3, true)]),
        new("join", "join your voice channel", []),
        new("leave", "leave voice", []),
        new("status", "show how cinder is doing, or set her self-chosen status: auto on, off or status (owner)", [new Option("auto", "her automatic status line", 3, false, ["on", "off", "status"])]),
        new("forget", "delete your messages and opt out", []),
        new("optin", "let cinder learn from your messages", []),
        new("optout", "stop cinder learning from your messages", []),
        new("feedback", "how my reactions feedback works and the counts", []),
        new("setup", "lock chat behind the crew role and post Verify", [new Option("undo", "remove what setup changed", 5, false)]),
        new("pings", "reminder pings on or off", [new Option("mode", Blank, 3, true, ["on", "off"])]),
        Switch("screen", "screen sharing on, off or status"),
        Switch("desktop", "let cinder use her computer: on, off or status"),
        Switch("shell", "let cinder run commands on her computer: on, off or status"),
        Switch("web", "web search and pictures on, off or status"),
        Switch("profile", "let cinder change her own profile: on, off or status"),
        new("talk", "her talking on her own: on, off, status, quiet, normal or chatty", [new Option("mode", Blank, 3, true, ["status", "on", "off", "quiet", "normal", "chatty"])]),
        new("watch", "her watching shared screens and cameras: on, off, open, closed, stop, block or status", [new Option("mode", Blank, 3, true, ["status", "on", "off", "open", "closed", "stop", "block", "unblock"]), new Option("member", "who to block or unblock", 6, false)]),
        new("activity", "the Cinder Activity and her screen in it: on, off, screen on, screen off or status", [new Option("mode", Blank, 3, true, ["status", "on", "off", "screen on", "screen off"])]),
        Switch("messaging", "her messaging channels and people: on, off or status"),
        Switch("dms", "her sending dms when asked: on, off or status"),
        Switch("nodm", "stop her from dming you: off means no dms, on means she may"),
        new("wipe", "wipe everything cinder remembers", []),
        new("unload", "free all gpu models", []),
    ];

    public const string PlayName = "cinderplay";
    public const string PlayDescription = "cinder's games and remote control";

    public static readonly IReadOnlyList<Command> PlayCommands =
    [
        new("steam", "her steam games (owner only)", [new Option("action", Blank, 3, true, ["status", "on", "off", "install", "launch", "stop", "uninstall", "session", "allow", "deny", "unlist", "adult", "multiplayer", "others", "policy", "kill"]), new Option("appid", "the store appid, or minutes for session", 4, false), new Option("value", "on or off for adult, multiplayer and others", 3, false)]),
        new("game", "her roblox and minecraft: servers, packs, joining (owner only)", [new Option("launcher", Blank, 3, true, ["roblox", "minecraft"]), new Option("action", Blank, 3, true, ["status", "on", "off", "launch", "stop", "install", "login", "chat", "approve", "revoke", "policy", "join", "servers", "packs", "server-add", "server-del", "server-public", "pack-add", "pack-del", "link", "unlink", "install-pack", "pack-done", "ports"]), new Option("target", "experience id, server name, pack name or singleplayer", 3, false), new Option("value", "name or address for approve, pack source, pack name or on or off", 3, false)]),
        new("control", "owner remote control of her screen: status, on, off or end", [new Option("action", Blank, 3, true, ["status", "on", "off", "end"])]),
        new("rpc", "share what her desktop apps are doing as her discord activity: on, off or status (owner only)", [new Option("mode", Blank, 3, true, ["on", "off", "status"])]),
        new("train", "retrain automatically in her quietest hours: auto on, auto off or auto status", [new Option("mode", Blank, 3, true, ["auto status", "auto on", "auto off"])]),
    ];

    public static JsonArray Tree() => Build(GroupName, GroupDescription, Commands);

    public static JsonArray PlayTree() => Build(PlayName, PlayDescription, PlayCommands);

    static JsonArray Build(string groupName, string groupDescription, IReadOnlyList<Command> commands)
    {
        var subs = new JsonArray();
        foreach (var c in commands)
        {
            var opts = new JsonArray();
            foreach (var o in c.Options)
            {
                var j = new JsonObject();
                if (o.Choices != null) j["choices"] = new JsonArray(o.Choices.Select(x => (JsonNode)new JsonObject { ["name"] = x, ["value"] = x }).ToArray());
                j["description"] = o.Description;
                j["name"] = o.Name;
                j["required"] = o.Required;
                j["type"] = o.Type;
                opts.Add(j);
            }
            subs.Add(new JsonObject { ["description"] = Py.Head(Identity.Now.Fill(c.Description), 100), ["name"] = c.Name, ["options"] = opts, ["type"] = 1 });
        }
        return new JsonArray(new JsonObject
        {
            ["contexts"] = null,
            ["default_member_permissions"] = null,
            ["description"] = Py.Head(Identity.Now.Fill(groupDescription), 100),
            ["dm_permission"] = false,
            ["integration_types"] = null,
            ["name"] = groupName,
            ["nsfw"] = false,
            ["options"] = subs,
            ["type"] = 1,
        });
    }

    public const GatewayIntents Intents = (GatewayIntents)53608191;
}
