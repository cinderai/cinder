using System.Text.Json.Nodes;

namespace Cinder.Core;

public partial class Tools
{
    public static readonly HashSet<string> Core = ["start_typing", "think", "send_message", "reply_to"];
    public static readonly HashSet<string> ChatOnly = ["start_typing", "think", "send_message", "reply_to", "react"];

    static IEnumerable<string> Starting(params string[] heads) => All.Select(NameOf).Where(n => heads.Any(h => n.StartsWith(h, StringComparison.Ordinal)));

    static readonly Lazy<IReadOnlyDictionary<string, string[]>> groups = new(() => new Dictionary<string, string[]>
    {
        ["web"] = ["web_search", "fetch_page", "image_search", "post_web_image", "send_image_to"],
        ["pictures"] = ["generate_image", "set_avatar"],
        ["voice"] = ["join_voice", "leave_voice", "set_voice"],
        ["memory"] = ["remember", "forget_fact", "recall"],
        ["shell"] = ["run_command"],
        ["desktop"] = [.. Starting("desktop_", "paint_"), "screenshot", "screen_clip", "stage_screen"],
        ["games"] = [.. Starting("steam_", "launcher_", "roblox_", "minecraft_", "game_")],
        ["messaging"] = ["find_user", "find_channel", "read_channel", "send_message_to", "dm_user", "send_image_to"],
        ["profile"] = ["set_status", "set_bio", "set_avatar", "set_avatar_from_url", "set_banner_from_url", "set_username", "set_pronouns"],
        ["avatar"] = AvatarTools,
        ["watch"] = ["watch_screen"],
        ["moods"] = ["set_mood"],
        ["helper"] = ["think_deeper"],
        ["reactions"] = ["react"],
        ["context"] = ["keep_messages", "drop_messages"],
    });

    public static IReadOnlyDictionary<string, string[]> Groups => groups.Value;

    public static bool Known(string name) => Groups.ContainsKey(name) || All.Any(s => NameOf(s) == name);

    static IEnumerable<string> Expand(IEnumerable<string> names) => names.SelectMany(n => Groups.TryGetValue(n, out var group) ? group : [n]);

    public static HashSet<string> Without(IReadOnlyCollection<string> off, IReadOnlyCollection<string> only)
    {
        var gone = Expand(off).ToHashSet();
        if (only.Count > 0) gone.UnionWith(All.Select(NameOf).Except(Expand(only)));
        gone.ExceptWith(Core);
        return gone;
    }

    readonly HashSet<string> off = [];

    public void TurnOff(IEnumerable<string> names)
    {
        off.UnionWith(names);
        Hide(off);
    }

    public string Shorter(string text)
    {
        if (Rules.ReplyMaxChars == 0 || Py.Len(text) <= Rules.ReplyMaxChars) return text;
        var head = Py.Head(text, Rules.ReplyMaxChars);
        var stop = Math.Max(head.LastIndexOf(". ", StringComparison.Ordinal), Math.Max(head.LastIndexOfAny(['!', '?']), head.LastIndexOf('\n'))) + 1;
        if (stop < head.Length / 2) stop = head.LastIndexOf(' ');
        return Py.RStrip(stop < head.Length / 2 ? head : head[..stop]);
    }

    public bool Allows(string name) => !off.Contains(name);

    public JsonArray Kept(JsonArray offered) => off.Count == 0 ? offered : new JsonArray(offered.Where(s => Allows(NameOf(s))).Select(s => s!.DeepClone()).ToArray());
}
