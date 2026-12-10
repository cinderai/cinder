namespace Cinder.Core;

public sealed record Trimmed(List<Row> Rows, string Digest, int Removed);

public sealed class ContextBudget(int tokens, Func<string, int>? estimate = null)
{
    public const double Threshold = 0.7;
    public const int KeepTail = 6;
    public const string NoteStart = "context: ~";
    public const string PressureHint = "your context is about {0}% full, drop_messages the junk or keep_messages what matters; older chatter is being summarized";

    readonly Func<string, int> est = estimate ?? Chars;

    public int Tokens { get; } = Math.Max(1, tokens);

    public static int Chars(string text) => (int)Math.Ceiling(text.Length / 3.6);

    public int Estimate(string text) => est(text);

    public int Percent(int used) => (int)Math.Round(100.0 * used / Tokens);

    public bool Over(int used) => used >= Tokens * Threshold;

    public string Note(int used, int? before = null)
    {
        var line = Py.F("context: ~%d of %d tokens used (%d%%), limit %d", used, Tokens, Percent(used), Tokens);
        return before is { } b && Over(b) ? line + ". " + string.Format(PressureHint, Percent(b)) : line;
    }

    static string Key(Row r) => Py.Lower(new string(r.Str("text").Where(char.IsLetterOrDigit).ToArray()));

    static int Cost(ContextBudget b, Row r) => b.est(Py.Head(r.Str("text"), Aware.LineCap)) + 6;

    public Trimmed Trim(IReadOnlyList<Row> rows, ISet<long> protectedIds, int fixedTokens)
    {
        var gone = new HashSet<int>();
        var target = (int)(Tokens * Threshold);
        var total = fixedTokens + rows.Sum(r => Cost(this, r));
        bool Safe(int i) => i < rows.Count - KeepTail && !protectedIds.Contains(rows[i].Long("message_id"));
        void Take(int i)
        {
            if (gone.Add(i)) total -= Cost(this, rows[i]);
        }

        var seen = new Dictionary<(long, string), int>();
        for (var i = rows.Count - 1; i >= 0 && total > target; i--)
        {
            var r = rows[i];
            var own = Py.Truthy(r.Get("is_bot"));
            var chatter = own && (Tools.Stage.Search(r.Str("text")) != null || Tools.ToolTalk.Search(r.Str("text")) != null);
            var key = (r.Long("author_id"), Key(r));
            var dupe = key.Item2.Length > 0 && seen.ContainsKey(key);
            seen.TryAdd(key, i);
            if ((chatter || dupe) && Safe(i)) Take(i);
        }
        for (var i = 0; i < rows.Count && total > target; i++)
        {
            if (gone.Contains(i) || !Safe(i)) continue;
            var t = Py.Strip(rows[i].Str("text"));
            if (t.Length < 3 || !t.Any(char.IsLetterOrDigit)) Take(i);
        }
        var older = new List<Row>();
        for (var i = 0; i < rows.Count && total > target; i++)
        {
            if (gone.Contains(i) || !Safe(i)) continue;
            older.Add(rows[i]);
            Take(i);
        }
        var kept = rows.Where((_, i) => !gone.Contains(i)).ToList();
        if (older.Count == 0) return new Trimmed(kept, "", gone.Count);
        var who = older.Select(r => Py.Truthy(r.Get("is_bot")) ? "you" : r.Str("author_name")).Distinct().Take(4).ToList();
        var topic = Aware.Topic(older, 2);
        var digest = Py.F("%d earlier messages%s%s, not shown", older.Count, who.Count > 0 ? " between " + string.Join(" and ", who) : "", topic.Count > 0 ? " about " + string.Join(", ", topic) : "");
        return new Trimmed(kept, digest, gone.Count);
    }
}
