namespace Cinder.Core;

public sealed class VoiceQueue
{
    public int Cap { get; set; } = 2;
    public double MaxAge { get; set; } = Voice.StaleAfter;
    public double Close { get; set; } = 8;
    public List<VoiceTurn> Items { get; } = new();

    public int Count => Items.Count;

    public bool Add(VoiceTurn turn, List<(VoiceTurn Turn, string Why)> dropped)
    {
        var same = Items.FindLast(t => t.User == turn.User && t.Name == turn.Name);
        if (same != null)
        {
            same.Text = Py.Strip(same.Text + " " + turn.Text);
            same.Seq = Math.Max(same.Seq, turn.Seq);
            same.Heard = Math.Max(same.Heard, turn.Heard);
            same.Merged++;
            return false;
        }
        Items.Add(turn);
        while (Items.Count > Cap)
        {
            dropped.Add((Items[0], "too many waiting"));
            Items.RemoveAt(0);
        }
        return true;
    }

    public VoiceTurn? Take(double now, List<(VoiceTurn Turn, string Why)> dropped)
    {
        foreach (var old in Items.Where(t => now - t.Heard > MaxAge).ToList())
        {
            Items.Remove(old);
            dropped.Add((old, Py.F("older than %ds", (long)MaxAge)));
        }
        if (Items.Count == 0) return null;
        var turn = Items[0];
        Items.RemoveAt(0);
        foreach (var other in Items.Where(o => o.User != turn.User && Math.Abs(o.Heard - turn.Heard) <= Close))
        {
            other.Brief = true;
            turn.Brief = true;
        }
        return turn;
    }

    public void Clear() => Items.Clear();
}
