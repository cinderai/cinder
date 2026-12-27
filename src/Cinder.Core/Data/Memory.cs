namespace Cinder.Core;

public static class Db
{
    public const string Schema = """

CREATE TABLE IF NOT EXISTS messages (
    id INTEGER PRIMARY KEY,
    message_id INTEGER,
    channel_id INTEGER NOT NULL,
    author_id INTEGER NOT NULL,
    author_name TEXT NOT NULL,
    text TEXT NOT NULL,
    ts REAL NOT NULL,
    is_bot INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS messages_channel_ts ON messages(channel_id, ts);
CREATE VIRTUAL TABLE IF NOT EXISTS messages_fts USING fts5(text, content='messages', content_rowid='id');
CREATE TRIGGER IF NOT EXISTS messages_ai AFTER INSERT ON messages BEGIN
    INSERT INTO messages_fts(rowid, text) VALUES (new.id, new.text);
END;
CREATE TRIGGER IF NOT EXISTS messages_ad AFTER DELETE ON messages BEGIN
    INSERT INTO messages_fts(messages_fts, rowid, text) VALUES ('delete', old.id, old.text);
END;
CREATE TABLE IF NOT EXISTS facts (
    id INTEGER PRIMARY KEY,
    text TEXT NOT NULL,
    ts REAL NOT NULL
);
CREATE VIRTUAL TABLE IF NOT EXISTS facts_fts USING fts5(text, content='facts', content_rowid='id');
CREATE TRIGGER IF NOT EXISTS facts_ai AFTER INSERT ON facts BEGIN
    INSERT INTO facts_fts(rowid, text) VALUES (new.id, new.text);
END;
CREATE TRIGGER IF NOT EXISTS facts_ad AFTER DELETE ON facts BEGIN
    INSERT INTO facts_fts(facts_fts, rowid, text) VALUES ('delete', old.id, old.text);
END;
CREATE TABLE IF NOT EXISTS summaries (
    channel_id INTEGER PRIMARY KEY,
    text TEXT NOT NULL,
    upto_message_id INTEGER NOT NULL DEFAULT 0,
    ts REAL NOT NULL
);
CREATE TABLE IF NOT EXISTS memory_log (
    id INTEGER PRIMARY KEY,
    ts REAL NOT NULL,
    op TEXT NOT NULL,
    text TEXT NOT NULL,
    source TEXT NOT NULL,
    about TEXT
);
CREATE TABLE IF NOT EXISTS consent (
    user_id INTEGER PRIMARY KEY,
    opted_in INTEGER NOT NULL DEFAULT 0,
    ts REAL NOT NULL
);
CREATE TABLE IF NOT EXISTS gate_changes (
    channel_id INTEGER NOT NULL,
    target_id INTEGER NOT NULL,
    perm TEXT NOT NULL,
    before TEXT NOT NULL,
    PRIMARY KEY (channel_id, target_id, perm)
);
CREATE TABLE IF NOT EXISTS screen_log (
    id INTEGER PRIMARY KEY,
    guild_id INTEGER NOT NULL,
    channel_id INTEGER NOT NULL,
    user_id INTEGER NOT NULL,
    user_name TEXT NOT NULL,
    kind TEXT NOT NULL,
    ts REAL NOT NULL
);
CREATE TABLE IF NOT EXISTS gate_state (
    key TEXT PRIMARY KEY,
    value TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS web_audit (
    id INTEGER PRIMARY KEY,
    ts REAL NOT NULL,
    action TEXT NOT NULL,
    ok INTEGER NOT NULL
);

""";

    public static readonly (string Name, string Kind)[] FactColumns =
    [
        ("about", "TEXT NOT NULL DEFAULT 'server'"),
        ("kind", "TEXT NOT NULL DEFAULT 'fact'"),
        ("weight", "INTEGER NOT NULL DEFAULT 3"),
        ("last_used", "REAL"),
        ("created", "REAL"),
        ("source_message_id", "INTEGER"),
    ];

    public const string FactIndexes = """

CREATE INDEX IF NOT EXISTS facts_about ON facts(about, weight);
CREATE TRIGGER IF NOT EXISTS facts_text_au AFTER UPDATE OF text ON facts BEGIN
    INSERT INTO facts_fts(facts_fts, rowid, text) VALUES ('delete', old.id, old.text);
    INSERT INTO facts_fts(rowid, text) VALUES (new.id, new.text);
END;

""";

    public static readonly string[] Kinds = ["preference", "fact", "event", "relationship", "joke", "rule"];
    public static int PerAbout { get; set; } = (int)Py.ParseFloat(System.Environment.GetEnvironmentVariable("MEMORY_PER_PERSON") is { Length: > 0 } v ? v : "60");
    public const double MergeAt = 0.75;
    public const int LogKeep = 5000;
    public const int FactMax = 500;
    public const int SummaryMax = 600;

    public static readonly HashSet<string> Filler = ["a", "an", "the", "that", "this", "is", "are", "was", "about", "and", "of", "to", "for", "my", "his", "her", "their", "fact", "facts", "thing", "stuff"];

    static readonly PyRegex WordRe = Py.Re(@"\w+");
    static readonly PyRegex SelfLead = Py.Re(@"\s*(my|i|i'm|im)\b", PyReFlags.I);
    static readonly PyRegex LikeEscape = Py.Re(@"([%_\\])");

    public static string FtsQuery(string text)
    {
        var words = WordRe.FindAllStrings(Py.Lower(text)).Take(12);
        return string.Join(" OR ", words.Select(w => "\"" + w + "\""));
    }

    public static HashSet<string> Tokens(object? text) =>
        WordRe.FindAllStrings(Py.Lower(Py.Str(text))).Where(w => Py.Len(w) > 1 && !Filler.Contains(w)).ToHashSet();

    public static bool Close(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count < 3 || b.Count < 3) return false;
        var (small, big) = a.Count <= b.Count ? (a, b) : (b, a);
        var inter = a.Count(b.Contains);
        var union = a.Count + b.Count - inter;
        return (double)inter / union >= MergeAt || (small.IsSubsetOf(big) && small.Count >= 3 && (double)small.Count / big.Count >= 0.6);
    }

    public static string GuessAbout(string text) => SelfLead.Match(text) != null ? "self" : "server";

    public const string DmChannels = "SELECT CAST(substr(key, 6) AS INTEGER) FROM gate_state WHERE key LIKE 'dmch:%'";

    public static string AllQuery(string text, bool prefix = false)
    {
        var words = WordRe.FindAllStrings(Py.Lower(text)).Where(w => Py.Len(w) > 1 && !Filler.Contains(w)).Take(12);
        return string.Join(" AND ", words.Select(w => prefix ? "\"" + w + "\"*" : "\"" + w + "\""));
    }

    internal static string LikePattern(string query) => "%" + LikeEscape.Sub(@"\\\1", query) + "%";

    internal static PyRegex NameRe(string name) => Py.Re("(?<!\\w)" + Py.ReEscape(name) + "(?!\\w)", PyReFlags.I);
}

public sealed class Memory : IDisposable
{
    public Memory(string path, IClock? clock = null, IRandom? random = null, Func<long>? sqlRandom = null)
    {
        if (path != ":memory:")
        {
            var parent = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        }
        Clock = clock ?? SystemClock.Instance;
        Random = random ?? Rng.Global;
        Sql = new SqlDb(path, sqlRandom);
        Sql.Script(Db.Schema);
        Migrate();
        Sql.Commit();
    }

    public SqlDb Sql { get; }
    public IClock Clock { get; }
    public IRandom Random { get; }
    public Row? LastDeleted { get; private set; }
    public bool FeedbackReady { get; set; }
    UsageStore? usage;
    ContextMarks? marks;
    public ContextMarks Marks => marks ??= new ContextMarks(this);
    public UsageStore Usage => usage ??= new UsageStore(this);

    double Now() => Clock.Time();

    public void Migrate()
    {
        var have = Sql.Rows("PRAGMA table_info(facts)").Select(r => r.Str("name")).ToHashSet();
        foreach (var (name, kind) in Db.FactColumns)
            if (!have.Contains(name)) Sql.Exec("ALTER TABLE facts ADD COLUMN " + name + " " + kind);
        Sql.Exec("UPDATE facts SET created=ts WHERE created IS NULL");
        if (!Sql.Rows("PRAGMA table_info(memory_log)").Select(r => r.Str("name")).Contains("about"))
            Sql.Exec("ALTER TABLE memory_log ADD COLUMN about TEXT");
        Sql.Exec("DROP TRIGGER IF EXISTS facts_au");
        Sql.Script(Db.FactIndexes);
    }

    public long LogMessage(long channelId, long authorId, string authorName, string text, long? messageId = null, double? ts = null, bool isBot = false)
    {
        var res = Sql.Exec(
            "INSERT INTO messages(message_id, channel_id, author_id, author_name, text, ts, is_bot) VALUES (?,?,?,?,?,?,?)",
            messageId, channelId, authorId, authorName, text, ts ?? Now(), isBot ? 1L : 0L);
        return res.LastRowId;
    }

    public int BackfillPage(long channelId, IReadOnlyList<BackMsg> rows, string stateKey, string stateValue)
    {
        var added = 0;
        Sql.Transaction(() =>
        {
            var next = Math.Min(-1L, Py.Int(Sql.Scalar("SELECT COALESCE(MIN(id), 0) FROM messages")) - 1);
            foreach (var m in rows)
            {
                var res = Sql.Exec(
                    "INSERT INTO messages(id, message_id, channel_id, author_id, author_name, text, ts, is_bot) SELECT ?,?,?,?,?,?,?,? WHERE NOT EXISTS (SELECT 1 FROM messages WHERE message_id=?)",
                    next, m.Id, channelId, m.AuthorId, m.AuthorName, m.Text, m.Ts, m.IsBot ? 1L : 0L, m.Id);
                if (res.RowCount > 0)
                {
                    added++;
                    next--;
                }
            }
            SetState(stateKey, stateValue);
        });
        return added;
    }

    readonly Dictionary<long, long> replies = new();
    readonly Queue<long> replyOrder = new();

    public void NoteReply(long messageId, long replyTo)
    {
        if (messageId == 0 || replyTo == 0) return;
        lock (replies)
        {
            if (replies.TryAdd(messageId, replyTo)) replyOrder.Enqueue(messageId);
            while (replyOrder.Count > 2000) replies.Remove(replyOrder.Dequeue());
        }
    }

    readonly Dictionary<long, string> quotes = new();
    readonly Queue<long> quoteOrder = new();

    public void NoteQuote(long messageId, string name)
    {
        if (messageId == 0 || name.Length == 0) return;
        lock (replies)
            if (quotes.TryAdd(messageId, name)) quoteOrder.Enqueue(messageId);
            else quotes[messageId] = name;
        lock (replies)
            while (quoteOrder.Count > 500) quotes.Remove(quoteOrder.Dequeue());
    }

    public string? QuoteName(long messageId)
    {
        lock (replies) return quotes.TryGetValue(messageId, out var n) ? n : null;
    }

    public List<Row> Recent(long channelId, int limit = 15)
    {
        var rows = Sql.Rows("SELECT * FROM messages WHERE channel_id=? ORDER BY ts DESC, id DESC LIMIT ?", channelId, limit);
        rows.Reverse();
        lock (replies)
            if (replies.Count > 0)
                foreach (var r in rows)
                    if (r.Get("message_id") is long m && replies.TryGetValue(m, out var to)) r["reply_to"] = to;
        return rows;
    }

    public List<Row> Search(string query, long? channelId = null, int limit = 5, IReadOnlyList<long>? excludeIds = null)
    {
        var match = Db.FtsQuery(query);
        if (match.Length == 0) return new();
        var sql = "SELECT m.* FROM messages_fts f JOIN messages m ON m.id = f.rowid WHERE messages_fts MATCH ?";
        var args = new List<object?> { match };
        if (channelId != null)
        {
            sql += " AND m.channel_id = ?";
            args.Add(channelId);
        }
        if (excludeIds is { Count: > 0 })
        {
            sql += " AND m.id NOT IN (" + string.Join(",", excludeIds.Select(_ => "?")) + ")";
            args.AddRange(excludeIds.Cast<object?>());
        }
        sql += " ORDER BY rank LIMIT ?";
        args.Add(limit);
        return Sql.Rows(sql, args.ToArray());
    }

    public long AddFact(object? text, object? about = null, string? kind = "fact", object? weight = null, long? sourceMessageId = null, List<long>? merged = null)
    {
        var t = Py.Strip(Py.Slice(Py.Strip(Py.Str(text)), 0, Db.FactMax));
        if (t.Length == 0) throw new ValueError("empty fact");
        var who = about is null || (about is string s0 && s0.Length == 0) ? Db.GuessAbout(t) : Py.Strip(Py.Str(about));
        var k = kind != null && Db.Kinds.Contains(kind) ? kind : "fact";
        var w = Math.Max(1, Math.Min(5, Py.Int(weight ?? 3L)));
        var now = Now();
        var dupe = Sql.Row("SELECT id, weight FROM facts WHERE text=? AND about=?", t, who);
        if (dupe == null)
        {
            var mine = Db.Tokens(t);
            foreach (var row in Sql.Rows("SELECT id, text, weight FROM facts WHERE about=? ORDER BY ts DESC LIMIT 400", who))
            {
                if (Db.Close(mine, Db.Tokens(row.Str("text"))))
                {
                    dupe = row;
                    Sql.Exec("UPDATE facts SET text=? WHERE id=?", t, row.Long("id"));
                    break;
                }
            }
        }
        if (dupe != null)
        {
            Sql.Exec("UPDATE facts SET weight=?, ts=? WHERE id=?", Math.Max(w, dupe.Long("weight")), now, dupe.Long("id"));
            merged?.Add(dupe.Long("id"));
            return dupe.Long("id");
        }
        var res = Sql.Exec(
            "INSERT INTO facts(text, ts, about, kind, weight, created, source_message_id) VALUES (?,?,?,?,?,?,?)",
            t, now, who, k, w, now, sourceMessageId);
        TrimAbout(who);
        return res.LastRowId;
    }

    public void TrimAbout(string about)
    {
        if (about is "self" or "server") return;
        Sql.Exec(
            "DELETE FROM facts WHERE id IN (SELECT id FROM facts WHERE about=? " +
            "ORDER BY weight DESC, COALESCE(last_used, created, ts) DESC, id DESC LIMIT -1 OFFSET ?)",
            about, Db.PerAbout);
    }

    public Row? GetFact(long factId) => Sql.Row("SELECT * FROM facts WHERE id=?", factId);

    public List<Row> FactsAbout(object about, int limit = 20) =>
        Sql.Rows("SELECT * FROM facts WHERE about=? ORDER BY weight DESC, COALESCE(last_used, created, ts) DESC, id DESC LIMIT ?", Py.Str(about), limit);

    public List<Row> TopFacts(IEnumerable<object> abouts, int limit = 20)
    {
        var list = abouts.Select(Py.Str).ToList();
        if (list.Count == 0) return new();
        var args = list.Cast<object?>().ToList();
        args.Add(limit);
        return Sql.Rows(
            "SELECT * FROM facts WHERE about IN (" + string.Join(",", list.Select(_ => "?")) + ") ORDER BY weight DESC, COALESCE(last_used, created, ts) DESC, id DESC LIMIT ?",
            args.ToArray());
    }

    public void MarkUsed(IEnumerable<long> ids, double? ts = null)
    {
        var list = ids.ToList();
        if (list.Count == 0) return;
        var args = new List<object?> { ts is { } t && t != 0 ? t : Now() };
        args.AddRange(list.Cast<object?>());
        Sql.Exec("UPDATE facts SET last_used=? WHERE id IN (" + string.Join(",", list.Select(_ => "?")) + ")", args.ToArray());
    }

    public Dictionary<string, long> FactCounts() =>
        Sql.Rows("SELECT about, COUNT(*) AS n FROM facts GROUP BY about").ToDictionary(r => r.Str("about"), r => r.Long("n"));

    public string? NameOf(object? userId)
    {
        var id = Py.TryInt(userId);
        if (id == null) return null;
        var row = Sql.Row("SELECT author_name FROM messages WHERE author_id=? AND is_bot=0 ORDER BY id DESC LIMIT 1", id.Value);
        return row?.Str("author_name");
    }

    public long? IdOf(object? name)
    {
        var n = Py.Lower(Py.LStrip(Py.Strip(Py.Truthy(name) ? Py.Str(name) : ""), "@"));
        if (n.Length == 0) return null;
        var row = Sql.Row("SELECT author_id FROM messages WHERE lower(author_name)=? AND is_bot=0 ORDER BY id DESC LIMIT 1", n);
        return row?.Long("author_id");
    }

    public List<(long Id, string Name)> Authors() =>
        Sql.Rows("SELECT author_id, author_name FROM messages WHERE is_bot=0 GROUP BY author_id, author_name").Select(r => (r.Long("author_id"), r.Str("author_name"))).ToList();

    public void LogMemory(string op, object? text, string source, double? ts = null, object? about = null)
    {
        Sql.Exec("INSERT INTO memory_log(ts, op, text, source, about) VALUES (?,?,?,?,?)",
            ts is { } t && t != 0 ? t : Now(), op, Py.Slice(Py.Str(text), 0, 200), source, about == null ? null : Py.Str(about));
        Sql.Exec("DELETE FROM memory_log WHERE id <= (SELECT MAX(id) FROM memory_log) - ?", Db.LogKeep);
    }

    public List<Row> MemoryLog(int limit = 100) => Sql.Rows("SELECT ts, op, text, source FROM memory_log ORDER BY id DESC LIMIT ?", limit);

    public Row? Summary(long channelId) => Sql.Row("SELECT * FROM summaries WHERE channel_id=?", channelId);

    public List<Row> Summaries() => Sql.Rows("SELECT * FROM summaries ORDER BY ts DESC");

    public void SetSummary(long channelId, object? text, object upto, double? ts = null)
    {
        Sql.Exec(
            "INSERT INTO summaries(channel_id, text, upto_message_id, ts) VALUES (?,?,?,?) " +
            "ON CONFLICT(channel_id) DO UPDATE SET text=excluded.text, upto_message_id=excluded.upto_message_id, ts=excluded.ts",
            channelId, Py.Slice(Py.Str(text), 0, Db.SummaryMax), Py.Int(upto), ts is { } t && t != 0 ? t : Now());
    }

    public int ClearSummary(long channelId) => Sql.Exec("DELETE FROM summaries WHERE channel_id=?", channelId).RowCount;

    public List<Row> SearchFacts(string query, int limit = 5)
    {
        var match = Db.FtsQuery(query);
        if (match.Length == 0) return new();
        return Sql.Rows("SELECT f.* FROM facts_fts x JOIN facts f ON f.id = x.rowid WHERE facts_fts MATCH ? ORDER BY rank LIMIT ?", match, limit);
    }

    public List<Row> LatestFacts(int limit = 5) => Sql.Rows("SELECT * FROM facts ORDER BY ts DESC, id DESC LIMIT ?", limit);

    public long Count(string table) => (long)Sql.Scalar("SELECT COUNT(*) FROM " + table)!;

    public string DeleteFacts(string query)
    {
        if (Db.AllQuery(query).Length == 0) return "";
        Row? row = null;
        foreach (var prefix in new[] { false, true })
        {
            row = Sql.Row("SELECT f.* FROM facts_fts x JOIN facts f ON f.id = x.rowid WHERE facts_fts MATCH ? ORDER BY rank LIMIT 1", Db.AllQuery(query, prefix));
            if (row != null) break;
        }
        if (row == null) return "";
        Sql.Exec("DELETE FROM facts WHERE id=?", row.Long("id"));
        LastDeleted = row;
        return row.Str("text");
    }

    public List<Row> ListFacts(string query = "", int limit = 500, object? about = null, string? kind = null, object? weight = null)
    {
        var sql = "SELECT * FROM facts WHERE 1=1";
        var args = new List<object?>();
        if (query.Length > 0)
        {
            sql += " AND text LIKE ? ESCAPE '\\'";
            args.Add(Db.LikePattern(query));
        }
        if (about != null)
        {
            var abouts = about is string s ? [s] : about is System.Collections.IEnumerable e ? e.Cast<object?>().Select(Py.Str).ToList() : [Py.Str(about)];
            sql += abouts.Count > 0 ? " AND about IN (" + string.Join(",", abouts.Select(_ => "?")) + ")" : " AND 0";
            args.AddRange(abouts);
        }
        if (!string.IsNullOrEmpty(kind))
        {
            sql += " AND kind=?";
            args.Add(kind);
        }
        if (Py.Truthy(weight))
        {
            sql += " AND weight>=?";
            args.Add(Py.Int(weight));
        }
        args.Add(limit);
        return Sql.Rows(sql + " ORDER BY ts DESC, id DESC LIMIT ?", args.ToArray());
    }

    public int UpdateFact(long factId, string text, string? kind = null, object? weight = null, object? about = null)
    {
        var t = Py.Strip(Py.Slice(Py.Strip(text), 0, Db.FactMax));
        if (t.Length == 0) throw new ValueError("empty fact");
        var res = Sql.Exec("UPDATE facts SET text=?, ts=? WHERE id=?", t, Now(), factId);
        if (res.RowCount > 0)
        {
            if (kind != null && Db.Kinds.Contains(kind)) Sql.Exec("UPDATE facts SET kind=? WHERE id=?", kind, factId);
            if (weight != null) Sql.Exec("UPDATE facts SET weight=? WHERE id=?", Math.Max(1, Math.Min(5, Py.Int(weight))), factId);
            if (about != null && !(about is string a && a.Length == 0)) Sql.Exec("UPDATE facts SET about=? WHERE id=?", Py.Str(about), factId);
        }
        return res.RowCount;
    }

    public int DeleteFact(long factId) => Sql.Exec("DELETE FROM facts WHERE id=?", factId).RowCount;

    public void Audit(string action, bool ok, double? ts = null)
    {
        Sql.Exec("INSERT INTO web_audit(ts, action, ok) VALUES (?,?,?)", ts ?? Now(), action, ok ? 1L : 0L);
        Sql.Exec("DELETE FROM web_audit WHERE id <= (SELECT MAX(id) FROM web_audit) - 2000");
    }

    public List<Row> AuditRows(int limit = 100) => Sql.Rows("SELECT ts, action, ok FROM web_audit ORDER BY id DESC LIMIT ?", limit);

    public void WipeFacts()
    {
        Sql.Exec("DELETE FROM facts");
        Sql.Exec("DELETE FROM summaries");
        Sql.Exec("DELETE FROM memory_log");
        Sql.Exec("DELETE FROM gate_state WHERE key LIKE 'reflect_%'");
    }

    public void SetOptin(long userId, bool value)
    {
        Sql.Exec(
            "INSERT INTO consent(user_id, opted_in, ts) VALUES (?,?,?) " +
            "ON CONFLICT(user_id) DO UPDATE SET opted_in=excluded.opted_in, ts=excluded.ts",
            userId, value ? 1L : 0L, Now());
    }

    public bool IsOptedIn(long userId) => Sql.Row("SELECT opted_in FROM consent WHERE user_id=?", userId) is { } r && r.Bool("opted_in");

    public HashSet<long> OptedInIds() => Sql.Rows("SELECT user_id FROM consent WHERE opted_in=1").Select(r => r.Long("user_id")).ToHashSet();

    public void MarkDmChannel(long channelId) => SetState(Py.F("dmch:%d", channelId), "1");

    public bool HasAnswered(long userId) => Sql.Row("SELECT 1 FROM consent WHERE user_id=?", userId) != null;

    public int DropOld(double before) => Sql.Exec("DELETE FROM messages WHERE ts < ?", before).RowCount;

    public int ForgetUser(long userId)
    {
        var names = Sql.Rows("SELECT DISTINCT author_name FROM messages WHERE author_id=? AND is_bot=0", userId).Select(r => r.Str("author_name")).Distinct().ToList();
        var channels = Sql.Rows("SELECT DISTINCT channel_id FROM messages WHERE author_id=? AND is_bot=0", userId).Select(r => r.Long("channel_id")).ToHashSet();
        var count = Sql.Exec("DELETE FROM messages WHERE author_id=? AND is_bot=0", userId).RowCount;
        var facts = Sql.Exec("DELETE FROM facts WHERE about=?", Py.Str(userId)).RowCount;
        var long3 = names.Where(n => Py.Len(n) >= 3).ToList();
        foreach (var name in long3)
        {
            var re = Db.NameRe(name);
            foreach (var row in Sql.Rows("SELECT id, text FROM facts"))
                if (re.Search(row.Str("text")) != null) facts += Sql.Exec("DELETE FROM facts WHERE id=?", row.Long("id")).RowCount;
        }
        Sql.Exec("DELETE FROM memory_log WHERE about=?", Py.Str(userId));
        foreach (var name in long3)
        {
            var re = Db.NameRe(name);
            foreach (var row in Sql.Rows("SELECT id, text FROM memory_log"))
                if (re.Search(row.Str("text")) != null) Sql.Exec("DELETE FROM memory_log WHERE id=?", row.Long("id"));
        }
        foreach (var row in Sql.Rows("SELECT channel_id, text FROM summaries"))
            if (channels.Contains(row.Long("channel_id")) || long3.Any(n => Db.NameRe(n).Search(row.Str("text")) != null))
                Sql.Exec("DELETE FROM summaries WHERE channel_id=?", row.Long("channel_id"));
        SetOptin(userId, false);
        LogMemory("forget", Py.F("forgot a user: %d facts", facts), "user");
        return count;
    }

    public void NoteGateChange(long channelId, long targetId, string perm, string before) =>
        Sql.Exec("INSERT OR IGNORE INTO gate_changes(channel_id, target_id, perm, before) VALUES (?,?,?,?)", channelId, targetId, perm, before);

    public List<Row> GateChanges() => Sql.Rows("SELECT * FROM gate_changes ORDER BY channel_id, target_id, perm");

    public void ClearGateChanges() => Sql.Exec("DELETE FROM gate_changes");

    public void SetState(string key, object? value) =>
        Sql.Exec("INSERT INTO gate_state(key, value) VALUES (?,?) ON CONFLICT(key) DO UPDATE SET value=excluded.value", key, Py.Str(value));

    public string? GetState(string key) => Sql.Row("SELECT value FROM gate_state WHERE key=?", key)?.Str("value");

    public List<string> StateKeys(string prefix) => Sql.Rows("SELECT key FROM gate_state WHERE key LIKE ?", prefix + "%").Select(r => r.Str("key")).ToList();

    public void DropState(string key) => Sql.Exec("DELETE FROM gate_state WHERE key=?", key);

    public bool ScreenOn() => GetState("screen_on") == "1";

    public void SetScreen(bool value) => SetState("screen_on", value ? "1" : "0");

    public void LogScreen(long guildId, long channelId, long userId, string userName, string kind, double? ts = null) =>
        Sql.Exec("INSERT INTO screen_log(guild_id, channel_id, user_id, user_name, kind, ts) VALUES (?,?,?,?,?,?)", guildId, channelId, userId, userName, kind, ts ?? Now());

    public double? LastScreen(long guildId) => Sql.Row("SELECT MAX(ts) AS ts FROM screen_log WHERE guild_id=?", guildId)?.NDbl("ts");

    public List<Row> ScreenEntries(int limit = 20) => Sql.Rows("SELECT * FROM screen_log ORDER BY ts DESC, id DESC LIMIT ?", limit);

    public List<Row> AllMessages() => Sql.Rows("SELECT * FROM messages WHERE channel_id NOT IN (" + Db.DmChannels + ") ORDER BY channel_id, ts, id");

    public List<string> StyleSamples(IEnumerable<long> allow, int limit = 24, int pool = 1200)
    {
        var ids = allow.ToList();
        var marks = ids.Count > 0 ? string.Join(",", ids.Select(_ => "?")) : "NULL";
        var args = ids.Cast<object?>().ToList();
        args.Add(pool);
        var rows = Sql.Rows("SELECT text FROM messages WHERE is_bot=0 AND author_id IN (" + marks + ") AND length(text) BETWEEN 4 AND 110 AND channel_id NOT IN (" + Db.DmChannels + ") ORDER BY id DESC LIMIT ?", args.ToArray());
        var seen = new HashSet<string>();
        var picks = new List<string>();
        foreach (var row in rows)
        {
            var text = Py.Strip(row.Str("text"));
            var low = Py.Lower(text);
            if (seen.Contains(low) || low.Contains("http") || text.Contains("<@") || text.StartsWith('/') || text.StartsWith('!') || text.StartsWith('?') || low.StartsWith("cinder", StringComparison.Ordinal))
                continue;
            seen.Add(low);
            picks.Add(text);
        }
        Random.Shuffle(picks);
        picks = Py.Sorted(picks, t => Py.Len(t) < 20 || Py.Split(t).Count < 4);
        return picks.Take(limit).ToList();
    }

    public int PurgeBadOwn() => Sql.Exec(
        "DELETE FROM messages WHERE is_bot=1 AND (lower(text) LIKE 'react with%' OR lower(text) LIKE '%message id%' OR lower(text) LIKE '%let me try again%' OR lower(text) LIKE '%let me check that again%' OR lower(text) LIKE '%reaction:%' OR lower(text) LIKE '%reacts with%' OR length(trim(text)) <= 8)").RowCount;

    public void Dispose() => Sql.Dispose();
}
