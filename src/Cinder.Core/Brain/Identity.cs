namespace Cinder.Core;

public sealed class Identity
{
    public const string Stock = "Cinder";
    public const string StockOwner = "ned";

    static readonly PyRegex stockName = Py.Re(@"(?<![/\w.@-])cinder\b(?!\.\w| Browser)", PyReFlags.I);
    static readonly PyRegex stockOwner = Py.Re(@"(?<![/\w.@-])ned\b");
    static readonly PyRegex heardStock = Py.Re(@"\b(?:cinder|sinder|synder|snyder|cindr|cinda|sinda|sindar|sindr|zinder|cyndr|cindar|cender|cindo|cinde|cimder|cinderr|cindir|cynder|sindir)(?:'?s)?\b", PyReFlags.I);

    readonly PyRegex? called;
    readonly PyRegex? address;
    readonly PyRegex? tail;
    readonly PyRegex? lead;

    public static Identity Now { get; set; } = new();

    public string Name { get; }
    public string Owner { get; }
    public bool Renamed { get; }
    public TimeZoneInfo? Zone { get; }

    public Identity(string name = Stock, string owner = StockOwner, IReadOnlyList<string>? aliases = null, TimeZoneInfo? zone = null)
    {
        Name = name;
        Owner = owner;
        Zone = zone;
        Renamed = name != Stock;
        var names = (aliases ?? []).Concat(Renamed ? [name] : []).Distinct().OrderByDescending(n => n.Length).ToList();
        if (names.Count == 0) return;
        var any = "(?:" + string.Join("|", names.Select(Py.ReEscape)) + ")";
        called = Py.Re(@"(?<!\w)" + any + @"(?!\w)", PyReFlags.I);
        address = Py.Re(@"^\W*(?:(?:hey|hi|yo|ok|okay|oi)\W+)?@?" + any + @"(?!\w)[\s,:;!.\-]*", PyReFlags.I);
        tail = Py.Re(@"[\s,]+" + any + @"\W*$", PyReFlags.I);
        lead = Py.Re(@"^(\s*(?:\[\d+\]\s*)?)" + any + @"\s*:\s*", PyReFlags.I);
    }

    public static Identity From(IReadOnlyDictionary<string, string> env)
    {
        string Get(string key, string fallback) => Py.Strip(env.GetValueOrDefault(key) ?? "") is { Length: > 0 } v ? v : fallback;
        TimeZoneInfo? zone = null;
        if (Get("BOT_TIMEZONE", "") is { Length: > 0 } id) TimeZoneInfo.TryFindSystemTimeZoneById(id, out zone);
        return new Identity(Get("BOT_NAME", Stock), Get("OWNER_NAME", StockOwner), Rule.Items(Get("BOT_ALIASES", "")), zone);
    }

    public static string Names(IReadOnlyDictionary<string, string> env)
    {
        var name = Py.Strip(env.GetValueOrDefault("BOT_NAME") ?? "");
        return string.Join(",", Rule.Items(env.GetValueOrDefault("BOT_ALIASES") ?? "").Prepend(name.Length > 0 ? name : Stock));
    }

    public string Hear(string? text)
    {
        text ??= "";
        if (called == null) return text;
        if (Renamed) text = heardStock.Sub(_ => "someone", text);
        return called.Sub(_ => "cinder", text);
    }

    public string Fill(string text)
    {
        if (Renamed) text = stockName.Sub(_ => Name, text);
        return Owner == StockOwner ? text : stockOwner.Sub(_ => Owner, text);
    }

    public string Unaddress(string text) => address == null ? text : tail!.Sub("", address.Sub("", text, 1), 1);

    public string Unlead(string text) => lead == null ? text : lead.Sub(m => m.Group(1) ?? "", text, 1);
}
