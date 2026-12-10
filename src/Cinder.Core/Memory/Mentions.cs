namespace Cinder.Core;

public sealed record MemberNames(long Id, string DisplayName, string Name, string? GlobalName, bool Bot);

public static partial class Mentions
{
    public static readonly PyRegex Token = Py.Re(@"(?<![<\w])@([A-Za-z0-9_.\-']{2,32})");

    public static Dictionary<string, long> BuildLookup(IEnumerable<MemberNames> members)
    {
        var lookup = new Dictionary<string, long>();
        foreach (var m in members)
        {
            if (m.Bot) continue;
            foreach (var name in new[] { m.DisplayName, m.Name, m.GlobalName })
            {
                if (string.IsNullOrEmpty(name)) continue;
                var low = Py.Lower(name);
                lookup.TryAdd(low, m.Id);
                lookup.TryAdd(Py.Split(low)[0], m.Id);
            }
        }
        return lookup;
    }

    public static string Resolve(string text, IEnumerable<MemberNames> members)
    {
        var lookup = BuildLookup(members);
        return Token.Sub(hit => lookup.TryGetValue(Py.Lower(hit.Group(1)!), out var found) && found != 0 ? Py.F("<@%d>", found) : hit.Group(0)!, text);
    }
}
