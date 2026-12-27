namespace Cinder.Core;

public sealed record Guest(string Name, bool Cam = false, bool Stream = false, bool Muted = false, bool Deaf = false);

public sealed record Room(string Channel, IReadOnlyList<Guest> Mates);

public static class Situation
{
    public const int Cap = 600;
    public const int FastRows = 5;
    public const double FastSecs = 60;
    public const double PartnerSecs = 600;
    public const double SpokeSecs = 30;
    public const int MateCap = 8;

    public static Func<Room?>? Where { get; set; }
    public static Func<IReadOnlyList<string>>? Busy { get; set; }
    public static Func<string?>? Share { get; set; }

    static readonly PyRegex blanks = Py.Re(@"\s+");

    public static string Flat(string text) => Py.Strip(blanks.Sub(" ", text));

    static T? Safe<T>(Func<T>? get)
    {
        try
        {
            return get == null ? default : get();
        }
        catch (Exception err) when (!Errs.Cancel(err))
        {
            return default;
        }
    }

    public static string Mark(Guest m)
    {
        var tags = new List<string>();
        if (m.Stream) tags.Add("streaming");
        if (m.Cam) tags.Add("camera on");
        if (m.Deaf) tags.Add("deafened");
        else if (m.Muted) tags.Add("muted");
        return tags.Count == 0 ? m.Name : Py.F("%s (%s)", m.Name, string.Join(", ", tags));
    }

    public static string Describe(Room place)
    {
        var shown = place.Mates.Take(MateCap).Select(Mark).ToList();
        var more = place.Mates.Count - shown.Count;
        var who = shown.Count == 0 ? "nobody else" : string.Join(", ", shown) + (more > 0 ? Py.F(" and %d more", more) : "");
        return Py.F("you're in voice channel %s with %s", place.Channel, who);
    }

    public static List<string> Partners(IReadOnlyList<Row> recent, double now)
    {
        var names = new List<string>();
        foreach (var r in recent.Where(r => r.Bool("is_bot") && now - r.Dbl("ts") <= PartnerSecs))
        {
            var to = r.Long("reply_to");
            if (to == 0) continue;
            var target = recent.FirstOrDefault(x => !x.Bool("is_bot") && x.Long("message_id") == to);
            if (target != null && !names.Contains(target.Str("author_name"))) names.Add(target.Str("author_name"));
        }
        return names.Take(3).ToList();
    }

    public static int Rate(IReadOnlyList<Row> recent, double now) =>
        recent.Count(r => !r.Bool("is_bot") && now - r.Dbl("ts") <= FastSecs);

    public static string Late(double now, bool owner)
    {
        if (!owner) return "";
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds((long)now), CinderCore.Zone);
        return local.Hour is >= 1 and <= 5 ? Py.F("it's %s for %s, really late", Py.LStrip(local.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture), "0"), Identity.Now.Owner) : "";
    }

    public static string Line(Incoming msg, IReadOnlyList<Row> recent, double now, bool owner, Room? place, IReadOnlyList<string> busy, string? share)
    {
        var parts = new List<string>();
        if (place != null) parts.Add(Describe(place));
        if (msg.ViaVoice && place != null)
        {
            var before = recent.Where(r => !r.Bool("is_bot") && r.Str("author_name") != msg.AuthorName && now - r.Dbl("ts") <= SpokeSecs).Select(r => (Name: r.Str("author_name"), Ago: now - r.Dbl("ts"))).LastOrDefault();
            parts.Add(before.Name != null ? Py.F("speaking now: %s, before that %s %s ago", msg.AuthorName, before.Name, Aware.Secs(before.Ago)) : Py.F("speaking now: %s", msg.AuthorName));
        }
        if (!string.IsNullOrEmpty(share)) parts.Add(share!);
        if (busy.Count > 0) parts.Add("busy: " + string.Join(", ", busy));
        if (!msg.ViaVoice && !msg.Dm)
        {
            var fast = Rate(recent, now);
            if (fast >= FastRows) parts.Add(Py.F("chat is moving fast, about %d messages a minute", fast));
            var with = Partners(recent, now);
            if (with.Count > 0)
            {
                var topic = Aware.Topic(recent, 2);
                parts.Add("you've been talking with " + string.Join(", ", with) + (topic.Count > 0 ? ", lately about " + string.Join(", ", topic) : ""));
            }
        }
        if (Late(now, owner) is { Length: > 0 } late) parts.Add(late);
        if (parts.Count == 0) return "";
        var line = "Situation: " + Flat(string.Join(" | ", parts));
        if (line.Length <= Cap) return line;
        var cut = line[..Cap];
        var at = cut.LastIndexOf(" | ", StringComparison.Ordinal);
        return at > 12 ? cut[..at] : cut;
    }

    public static IReadOnlyList<string> Reasons() => Safe(Busy) ?? [];

    public static string BusyNote(IReadOnlyList<string> busy) =>
        busy.Count == 0 ? "" : Py.F("You're busy right now (%s), so an answer can take a while. If you can't answer right away, say so in one short line, like \"give me a sec, i'm making pictures\", instead of going quiet. Don't make a big deal of it.", string.Join(", ", busy));

    public static List<string> Notes(Incoming msg, IReadOnlyList<Row> recent, double now, bool owner)
    {
        var notes = new List<string>();
        var place = Safe(Where);
        var busy = Reasons();
        var line = Line(msg, recent, now, owner, place, busy, Safe(Share));
        if (line.Length > 0) notes.Add(line);
        if (BusyNote(busy) is { Length: > 0 } b) notes.Add(b);
        return notes;
    }
}
