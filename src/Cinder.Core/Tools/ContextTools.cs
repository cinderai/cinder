namespace Cinder.Core;

public partial class Tools
{
    public string Curate(RunContext ctx, object? raw, string mark)
    {
        var ids = ContextMarks.ParseIds(raw);
        if (ids.Count == 0) return "no message ids given, nothing changed";
        var (done, missing, skipped, evicted) = Memory.Marks.Mark(ctx.ChannelId, ids, mark, ctx.TriggerMessageId);
        var parts = new List<string> { Py.F("%s %d", mark == "keep" ? "kept" : "dropped", done) };
        if (missing > 0) parts.Add(Py.F("%d id%s wasn't in this channel", missing, missing == 1 ? "" : "s"));
        if (skipped > 0) parts.Add("left the message you're answering alone");
        if (evicted > 0) parts.Add(Py.F("only %d can stay pinned, the oldest %s unpinned", ContextMarks.PinCap, evicted == 1 ? "one was" : "ones were"));
        return string.Join(", ", parts);
    }
}
