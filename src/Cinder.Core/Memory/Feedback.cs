using System.Text.Json.Nodes;

namespace Cinder.Core;

public static partial class Feedback
{
    public static readonly HashSet<string> Good = ["\U0001F44D", "❤", "\U0001F602", "\U0001F525", "✅", "\U0001F4AF", "\U0001F923", "\U0001F639", "⭐"];
    public static readonly HashSet<string> Bad = ["\U0001F44E", "❌", "\U0001F92E", "\U0001F62C", "\U0001F644", "\U0001F480", "\U0001F6AB", "\U0001F610"];
    public const double Friend = 0.5;
    public const int CutSet = 160;
    public const int Back = 4;
    public const int Week = 7 * 86400;
    public const string Liked = "Replies your friends liked, do more of this kind of thing (the vibe, never copy them word for word):";
    public const string Disliked = "Replies they disliked, don't do this:";
    public const string How = "react \U0001F44D or \U0001F44E on my messages (❤️ \U0001F602 \U0001F525 \U0001F4AF count as good, \U0001F480 \U0001F644 \U0001F62C as bad). ned's reactions always count, yours count once you ran /cinder optin";

    public const string Schema = """

CREATE TABLE IF NOT EXISTS feedback (
    id INTEGER PRIMARY KEY,
    message_id INTEGER NOT NULL,
    channel_id INTEGER NOT NULL,
    rater_id INTEGER NOT NULL,
    rating INTEGER NOT NULL,
    weight REAL NOT NULL,
    emoji TEXT NOT NULL,
    ts REAL NOT NULL,
    reply TEXT NOT NULL,
    ask TEXT NOT NULL DEFAULT '',
    ask_id INTEGER NOT NULL DEFAULT 0,
    snap TEXT NOT NULL DEFAULT '[]',
    clean INTEGER NOT NULL DEFAULT 0,
    UNIQUE(message_id, rater_id)
);
CREATE INDEX IF NOT EXISTS feedback_ts ON feedback(ts);

""";

    static readonly PyRegex Modifiers = Py.Re("[️\U0001F3FB-\U0001F3FF]");
    static readonly PyRegex NotWord = Py.Re(@"[^a-z0-9]+");
    static readonly PyRegex Spaces = Py.Re(@"\s+");

    public static void Ensure(Memory memory)
    {
        if (memory.FeedbackReady) return;
        memory.Sql.Script(Schema);
        memory.Sql.Commit();
        memory.FeedbackReady = true;
    }

    static string Plain(object? text) => Py.Truthy(text) ? Py.Str(text) : "";

    public static string PlainEmoji(object? emoji) => Modifiers.Sub("", Plain(emoji));

    public static int RatingOf(object? emoji)
    {
        var e = PlainEmoji(emoji);
        return Good.Contains(e) ? 1 : Bad.Contains(e) ? -1 : 0;
    }

    public static bool Unsafe(object? text)
    {
        var t = Plain(text);
        if (t.Length == 0) return false;
        return Tools.HasSlur(t) || Mind.Private(t) || Tools.Spicy.Search(t) != null || Tools.AdultAsk.Search(t) != null || Py.Truthy(SafetyTerms.Minor(t));
    }

    public static Func<object?, string> Hider(Memory memory, IReadOnlySet<long> allow)
    {
        var names = new List<string>();
        foreach (var (uid, n) in memory.Authors())
            if (!allow.Contains(uid) && Py.Len(n) >= 3 && !names.Contains(n)) names.Add(n);
        var others = Py.Sorted(names, n => Py.Len(n), true);
        return text => TrainExport.Hide(Plain(text), others);
    }

    public static (string Reply, List<Row> Turns) Snapshot(Memory memory, Row row, IReadOnlySet<long> allow)
    {
        var hide = Hider(memory, allow);
        var before = memory.Sql.Rows(
            "SELECT * FROM messages WHERE channel_id=? AND (ts<? OR (ts=? AND id<?)) ORDER BY ts DESC, id DESC LIMIT ?",
            row.Get("channel_id"), row.Get("ts"), row.Get("ts"), row.Get("id"), Back);
        var turns = new List<Row>();
        for (var i = before.Count - 1; i >= 0; i--)
        {
            var r = before[i];
            if (r.Bool("is_bot"))
                turns.Add(Turn(0, Identity.Now.Name, hide(r.Get("text")), 1));
            else if (allow.Contains(r.Long("author_id")))
                turns.Add(Turn(r.Long("author_id"), r.Str("author_name"), hide(r.Get("text")), 0));
            else
                turns.Add(Turn(0, "someone", "someone", 0));
        }
        return (hide(row.Get("text")), turns);
    }

    static Row Turn(long id, string who, string text, long bot) => new() { ["id"] = id, ["who"] = who, ["text"] = text, ["bot"] = bot };

    public static (string Ask, long AskId) LastAsk(IReadOnlyList<Row> turns)
    {
        for (var i = turns.Count - 1; i >= 0; i--)
        {
            var t = turns[i];
            if (t.Bool("bot")) continue;
            if (!t.Bool("id") || Unsafe(t.Get("text")) || Mind.Injected(t.Str("text"))) return ("", 0);
            return (t.Str("text"), t.Long("id"));
        }
        return ("", 0);
    }

    public static long? React(Memory memory, long messageId, long channelId, long raterId, string emoji, bool added, long ownerId = 0, long? selfId = null, long? authorId = null, double? now = null)
    {
        Ensure(memory);
        if (selfId != null && raterId == selfId) return null;
        if (authorId != null && selfId != null && authorId != selfId) return null;
        var rating = RatingOf(emoji);
        if (rating == 0) return null;
        var e = PlainEmoji(emoji);
        if (!added)
        {
            var cur = memory.Sql.Exec("DELETE FROM feedback WHERE message_id=? AND rater_id=? AND emoji=?", messageId, raterId, e);
            memory.Sql.Commit();
            return cur.RowCount != 0 ? 0 : null;
        }
        var owner = ownerId != 0 && raterId == ownerId;
        if (!owner && !memory.IsOptedIn(raterId)) return null;
        var row = memory.Sql.Row("SELECT * FROM messages WHERE message_id=? AND is_bot=1 ORDER BY id LIMIT 1", messageId);
        if (row == null) return null;
        var allow = memory.OptedInIds();
        if (ownerId != 0) allow.Add(ownerId);
        var (reply, turns) = Snapshot(memory, row, allow);
        var (ask, askId) = LastAsk(turns);
        memory.Sql.Exec(
            "INSERT INTO feedback(message_id, channel_id, rater_id, rating, weight, emoji, ts, reply, ask, ask_id, snap, clean) " +
            "VALUES (?,?,?,?,?,?,?,?,?,?,?,?) ON CONFLICT(message_id, rater_id) DO UPDATE SET rating=excluded.rating, " +
            "weight=excluded.weight, emoji=excluded.emoji, ts=excluded.ts",
            messageId, channelId != 0 ? channelId : row.Get("channel_id"), raterId, (long)rating, owner ? 1.0 : Friend, e,
            now ?? memory.Clock.Time(), reply, ask, askId, Py.JsonDumps(turns, JsonStyle.Utf8), Unsafe(reply) ? 0L : 1L);
        memory.Sql.Commit();
        return rating;
    }

    public static (string Where, List<object?> Args) Counted(Memory memory)
    {
        var opted = Py.Sorted(memory.OptedInIds(), x => x);
        if (opted.Count == 0) return ("weight>=1", []);
        return (Py.F("(weight>=1 OR rater_id IN (%s))", string.Join(",", Enumerable.Repeat("?", opted.Count))), opted.Cast<object?>().ToList());
    }

    public static Dictionary<long, (double Score, bool Clean)> Scores(Memory memory)
    {
        Ensure(memory);
        var (where, args) = Counted(memory);
        var rows = memory.Sql.Rows(Py.F("SELECT message_id, SUM(rating*weight) AS s, MIN(clean) AS c FROM feedback WHERE %s GROUP BY message_id", where), args.ToArray());
        var output = new Dictionary<long, (double, bool)>();
        foreach (var r in rows) output[r.Long("message_id")] = (r.Dbl("s"), r.Bool("c"));
        return output;
    }

    public static string Squash(object? text) => NotWord.Sub("", Py.Lower(Py.Str(text)));

    public static string Cut(object? text)
    {
        var t = Py.Strip(Spaces.Sub(" ", Plain(text)));
        return Py.Len(t) <= CutSet ? t : Py.RStrip(Py.Head(t, CutSet - 3)) + "...";
    }

    public static List<Row> Pick(IReadOnlyList<Row> rows, string text, int n, IRandom rng)
    {
        var mine = Db.Tokens(text);
        var seen = new HashSet<string>();
        var output = new List<Row>();

        void Take(Row r)
        {
            var key = Squash(r.Get("reply"));
            if (key.Length > 0 && !seen.Contains(key) && output.Count < n)
            {
                seen.Add(key);
                output.Add(r);
            }
        }

        if (mine.Count > 0)
        {
            var ranked = new List<(double Overlap, double T, Row R)>();
            foreach (var r in rows)
            {
                var theirs = Db.Tokens(r.Str("ask") + " " + r.Str("reply"));
                double overlap = theirs.Count > 0 ? (double)mine.Count(theirs.Contains) / mine.Union(theirs).Count() : 0;
                if (overlap > 0) ranked.Add((overlap, r.Dbl("t"), r));
            }
            var order = Py.Sorted(ranked, x => (x.Overlap, x.T), true, Comparer<(double, double)>.Create((a, b) =>
            {
                var c = a.Item1.CompareTo(b.Item1);
                return c != 0 ? c : a.Item2.CompareTo(b.Item2);
            }));
            foreach (var x in order) Take(x.R);
        }
        var rest = rows.Take(30).Where(r => !seen.Contains(Squash(r.Get("reply")))).ToList();
        rng.Shuffle(rest);
        foreach (var r in rest) Take(r);
        return output;
    }

    public static string Lines(IEnumerable<Row> rows)
    {
        var output = new List<string>();
        foreach (var r in rows)
        {
            if (Py.Truthy(r.Get("ask")))
                output.Add(Py.F("them: %s\nyou: %s", Cut(r.Get("ask")), Cut(r.Get("reply"))));
            else
                output.Add(Py.F("you: %s", Cut(r.Get("reply"))));
        }
        return string.Join("\n", output);
    }

    public static List<string> Note(Memory memory, string? text, IRandom? rng = null, IOutput? output = null)
    {
        var r = rng ?? Rng.Global;
        List<Row> liked, disliked;
        try
        {
            Ensure(memory);
            var (where, args) = Counted(memory);
            var rows = memory.Sql.Rows(
                "SELECT message_id, SUM(rating*weight) AS s, MAX(ts) AS t, reply, ask FROM feedback " +
                Py.F("WHERE clean=1 AND %s GROUP BY message_id ORDER BY t DESC LIMIT 200", where), args.ToArray());
            liked = Pick(rows.Where(x => x.Dbl("s") > 0).ToList(), text ?? "", 3, r);
            disliked = Pick(rows.Where(x => x.Dbl("s") < 0).ToList(), text ?? "", 2, r);
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            (output ?? ConsoleOutput.Instance).Print(Py.F("feedback note failed: %r", err));
            return [];
        }
        var outList = new List<string>();
        if (liked.Count > 0) outList.Add(Liked + "\n" + Lines(liked));
        if (disliked.Count > 0) outList.Add(Disliked + "\n" + Lines(disliked));
        return outList;
    }

    public static JsonObject Stats(Memory memory, double? since = null, double? now = null)
    {
        Ensure(memory);
        var at = now ?? memory.Clock.Time();
        var (where, args) = Counted(memory);
        var all = new List<object?> { at - Week, since is { } s && s != 0 ? (object)s : 0L };
        all.AddRange(args);
        var row = memory.Sql.Row(
            "SELECT COALESCE(SUM(rating>0),0) AS liked, COALESCE(SUM(rating<0),0) AS disliked, COALESCE(SUM(ts>=?),0) AS week, " +
            Py.F("COALESCE(SUM(ts>?),0) AS new FROM feedback WHERE %s", where), all.ToArray())!;
        var output = new JsonObject();
        foreach (var k in new[] { "liked", "disliked", "week", "new" }) output[k] = row.Long(k);
        return output;
    }

    public static List<JsonObject> Recent(Memory memory, int limit = 20)
    {
        Ensure(memory);
        var (where, args) = Counted(memory);
        args.Add((long)limit);
        var rows = memory.Sql.Rows(Py.F("SELECT * FROM feedback WHERE %s ORDER BY ts DESC, id DESC LIMIT ?", where), args.ToArray());
        return rows.Select(r => new JsonObject
        {
            ["id"] = r.Long("id"),
            ["message_id"] = Py.Str(r.Get("message_id")),
            ["rating"] = r.Long("rating"),
            ["weight"] = r.Dbl("weight"),
            ["ts"] = r.Dbl("ts"),
            ["rater"] = r.Dbl("weight") >= 1 ? "owner" : memory.NameOf(r.Get("rater_id")) is { Length: > 0 } name ? name : "friend",
            ["ask"] = Cut(r.Get("ask")),
            ["reply"] = Cut(r.Get("reply")),
        }).ToList();
    }

    public static int Remove(Memory memory, long fid)
    {
        Ensure(memory);
        var cur = memory.Sql.Exec("DELETE FROM feedback WHERE id=?", fid);
        memory.Sql.Commit();
        return cur.RowCount;
    }

    public static int Forget(Memory memory, long userId)
    {
        Ensure(memory);
        var found = new List<string>();
        foreach (var r in memory.Sql.Rows("SELECT DISTINCT author_name FROM messages WHERE author_id=? AND is_bot=0", userId))
        {
            var n = r.Str("author_name");
            if (Py.Len(n) >= 3 && !found.Contains(n)) found.Add(n);
        }
        var names = Py.Sorted(found, n => Py.Len(n), true);
        var gone = memory.Sql.Exec("DELETE FROM feedback WHERE rater_id=?", userId).RowCount;
        foreach (var r in memory.Sql.Rows("SELECT id, reply, ask, ask_id, snap FROM feedback"))
        {
            var snap = r.Get("snap") is string s && s.Length > 0 ? s : "[]";
            var turns = new List<object?>();
            foreach (var t in PyJson.Loads(snap) as JsonArray ?? [])
            {
                var plain = PyJson.ToPlain(t) as Row ?? new Row();
                if (plain.Get("id") is long id && id == userId)
                    turns.Add(Turn(0, "someone", "someone", 0));
                else
                {
                    var copy = plain.Copy();
                    copy["text"] = TrainExport.Hide(Py.Str(plain["text"]), names);
                    turns.Add(copy);
                }
            }
            var (ask, askId) = r.Long("ask_id") != userId ? (r.Str("ask"), r.Long("ask_id")) : ("", 0L);
            memory.Sql.Exec("UPDATE feedback SET reply=?, ask=?, ask_id=?, snap=? WHERE id=?",
                TrainExport.Hide(r.Str("reply"), names), TrainExport.Hide(ask, names), askId, Py.JsonDumps(turns, JsonStyle.Utf8), r.Long("id"));
        }
        memory.Sql.Commit();
        return gone;
    }

    public static string Summary(Memory memory, double? now = null)
    {
        var s = Stats(memory, now: now);
        return Py.F("liked: %d, disliked: %d, this week: %d\n%s", (long)s["liked"]!, (long)s["disliked"]!, (long)s["week"]!, How);
    }

    public static string StatusLine(string dbPath, double since = 0)
    {
        if (!File.Exists(dbPath) && !Directory.Exists(dbPath)) return "feedback: no database yet";
        using var memory = new Memory(dbPath);
        var s = Stats(memory, since: since);
        return Py.F("feedback: %d liked, %d disliked, %d new since the last run", (long)s["liked"]!, (long)s["disliked"]!, (long)s["new"]!);
    }
}
