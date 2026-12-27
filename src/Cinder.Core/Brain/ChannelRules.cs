namespace Cinder.Core;

public enum ChannelMode
{
    Normal,
    Chat,
    Mention,
    Silent,
    Off,
}

public sealed class ChannelRules
{
    static readonly (string Key, ChannelMode Mode)[] lists =
    [
        ("CHANNELS_OFF", ChannelMode.Off),
        ("CHANNELS_SILENT", ChannelMode.Silent),
        ("CHANNELS_MENTION", ChannelMode.Mention),
        ("CHANNELS_CHAT", ChannelMode.Chat),
    ];

    readonly Dictionary<long, ChannelMode> named = [];

    public IReadOnlySet<long> Only { get; init; } = new HashSet<long>();
    public ChannelMode Default { get; init; }
    public Func<long, IEnumerable<long>> Above { get; set; } = _ => [];

    public static HashSet<long> Ids(IReadOnlyDictionary<string, string> env, string key) =>
        Rule.Items(env.GetValueOrDefault(key) ?? "").Select(x => long.TryParse(x, out var id) ? id : 0).Where(id => id > 0).ToHashSet();

    public static ChannelRules From(IReadOnlyDictionary<string, string> env)
    {
        var rules = new ChannelRules
        {
            Only = Ids(env, "CHANNELS_ONLY"),
            Default = Enum.TryParse<ChannelMode>(env.GetValueOrDefault("CHANNELS_DEFAULT"), true, out var mode) ? mode : ChannelMode.Normal,
        };
        foreach (var (key, listed) in lists)
            foreach (var id in Ids(env, key)) rules.named.TryAdd(id, listed);
        return rules;
    }

    public static IEnumerable<string> Problems(IReadOnlyDictionary<string, string> env) =>
        lists.SelectMany(l => Ids(env, l.Key).Select(id => (Id: id, l.Key))).GroupBy(x => x.Id).Where(g => g.Count() > 1)
            .Select(g => Py.F("%s is in both %s, pick one", g.Key, string.Join(" and ", g.Select(x => x.Key))));

    public ChannelMode Mode(long channelId)
    {
        if (Only.Count == 0 && named.Count == 0) return Default;
        var chain = Above(channelId).Prepend(channelId).ToList();
        if (Only.Count > 0 && !chain.Any(Only.Contains)) return ChannelMode.Off;
        foreach (var id in chain)
            if (named.TryGetValue(id, out var mode)) return mode;
        return Default;
    }

    public bool NoCalls(long channelId) => Above(channelId).Prepend(channelId).Where(named.ContainsKey).Select(id => named[id]).FirstOrDefault() == ChannelMode.Off;

    public string Told()
    {
        var parts = new List<string>();
        if (Only.Count > 0) parts.Add(Py.F("only %d of them", Only.Count));
        parts.AddRange(named.GroupBy(kv => kv.Value).OrderBy(g => g.Key).Select(g => Py.F("%d %s", g.Count(), g.Key.ToString().ToLowerInvariant())));
        if (Default != ChannelMode.Normal) parts.Add("the rest " + Default.ToString().ToLowerInvariant());
        return parts.Count > 0 ? string.Join(", ", parts) : "everywhere she can see";
    }
}
