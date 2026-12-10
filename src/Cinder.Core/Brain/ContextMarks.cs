namespace Cinder.Core;

public sealed class ContextMarks(Memory memory)
{
    public const int PinCap = 8;
    public const double PinSeconds = 48 * 3600;
    public const int PinLine = 280;
    public const int IdsPerCall = 20;
    public const string PinHead = "Pinned messages (you chose to keep these):";

    bool made;

    bool Exists()
    {
        if (made) return true;
        made = memory.Sql.Scalar("SELECT 1 FROM sqlite_master WHERE type='table' AND name='context_marks'") != null;
        return made;
    }

    void Make()
    {
        if (made) return;
        memory.Sql.Exec("CREATE TABLE IF NOT EXISTS context_marks (channel_id INTEGER, message_id INTEGER, mark TEXT, ts REAL, PRIMARY KEY(channel_id, message_id))");
        made = true;
    }

    public static List<long> ParseIds(object? raw)
    {
        var found = new List<long>();
        void Take(object? v)
        {
            switch (v)
            {
                case null: return;
                case long n: found.Add(n); return;
                case int i: found.Add(i); return;
                case double d when d == Math.Floor(d) && Math.Abs(d) < 9e18: found.Add((long)d); return;
                case string s:
                    foreach (var part in s.Split([',', ' ', '[', ']', ';', '"', '\''], StringSplitOptions.RemoveEmptyEntries))
                        if (long.TryParse(part, out var p)) found.Add(p);
                    return;
                case System.Collections.IEnumerable list:
                    foreach (var item in list) Take(item);
                    return;
            }
        }
        Take(raw);
        return found.Distinct().Take(IdsPerCall).ToList();
    }

    public (int Done, int Missing, int Skipped, int Evicted) Mark(long channelId, IEnumerable<long> ids, string mark, long protect = 0)
    {
        var sql = memory.Sql;
        var now = memory.Clock.Time();
        int done = 0, missing = 0, skipped = 0, evicted = 0;
        var marked = new List<long>();
        foreach (var id in ids)
        {
            if (mark == "drop" && id == protect && id != 0)
            {
                skipped++;
                continue;
            }
            if (sql.Scalar("SELECT 1 FROM messages WHERE channel_id=? AND message_id=?", channelId, id) == null)
            {
                missing++;
                continue;
            }
            Make();
            sql.Exec("INSERT OR REPLACE INTO context_marks(channel_id, message_id, mark, ts) VALUES (?,?,?,?)", channelId, id, mark, now);
            marked.Add(id);
            done++;
        }
        if (mark == "keep" && Exists())
        {
            sql.Exec("DELETE FROM context_marks WHERE mark='keep' AND channel_id=? AND ts < ?", channelId, now - PinSeconds);
            var keeps = sql.Rows("SELECT message_id FROM context_marks WHERE mark='keep' AND channel_id=? ORDER BY ts, rowid", channelId);
            for (var i = 0; i < keeps.Count - PinCap; i++)
            {
                var gone = keeps[i].Long("message_id");
                sql.Exec("DELETE FROM context_marks WHERE channel_id=? AND message_id=?", channelId, gone);
                if (marked.Contains(gone)) done--;
                evicted++;
            }
        }
        return (done, missing, skipped, evicted);
    }

    public HashSet<long> Dropped(long channelId)
    {
        if (!Exists()) return [];
        return memory.Sql.Rows("SELECT m.id AS id FROM context_marks c JOIN messages m ON m.channel_id=c.channel_id AND m.message_id=c.message_id WHERE c.channel_id=? AND c.mark='drop'", channelId).Select(r => r.Long("id")).ToHashSet();
    }

    public List<Row> Pins(long channelId)
    {
        if (!Exists()) return [];
        var now = memory.Clock.Time();
        memory.Sql.Exec("DELETE FROM context_marks WHERE mark='keep' AND channel_id=? AND ts < ?", channelId, now - PinSeconds);
        return memory.Sql.Rows("SELECT m.message_id AS message_id, m.author_name AS author_name, m.text AS text FROM context_marks c JOIN messages m ON m.channel_id=c.channel_id AND m.message_id=c.message_id WHERE c.channel_id=? AND c.mark='keep' ORDER BY c.ts, c.rowid", channelId);
    }

    public HashSet<long> PinIds(long channelId) => Pins(channelId).Select(r => r.Long("message_id")).ToHashSet();

    public string PinBlock(long channelId)
    {
        var pins = Pins(channelId);
        if (pins.Count == 0) return "";
        return PinHead + "\n" + string.Join("\n", pins.Select(r => Py.F("[%s] %s: %s", r.Get("message_id"), r.Get("author_name"), Py.Head(string.Join(" ", Py.Split(r.Str("text"))), PinLine))));
    }

    public (long Keep, long Drop) Counts()
    {
        if (!Exists()) return (0, 0);
        var rows = memory.Sql.Rows("SELECT mark, COUNT(*) AS n FROM context_marks GROUP BY mark");
        long Of(string m) => rows.FirstOrDefault(r => r.Str("mark") == m)?.Long("n") ?? 0;
        return (Of("keep"), Of("drop"));
    }
}
