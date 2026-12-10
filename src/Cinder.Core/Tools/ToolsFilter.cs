namespace Cinder.Core;

public partial class Tools
{
    public OutputFilter? Filter { get; set; }

    async Task<string?> FilterGate(RunContext ctx, string text)
    {
        if (Filter is not { } f || f.Exempt(text)) return null;
        var verdict = await f.Check(text);
        if (verdict == null) return null;
        ctx.Blocked += 1;
        if (verdict.Soft && !ctx.FilterNudged)
        {
            ctx.FilterNudged = true;
            f.Record(ctx.ChannelId, verdict, text, "nudged", ctx.ViaVoice);
            throw new ValueError(Py.F("the output filter caught that line (%s). say it a different way, or stay quiet", verdict.Category));
        }
        var voice = ctx.ViaVoice;
        var id = await f.Block(ctx.ChannelId, verdict, text, voice, w => voice ? Surface!.Say(ctx.ChannelId, w) : Surface!.Send(ctx.ChannelId, w), ctx.FilterHits == 0);
        ctx.FilterHits += 1;
        if (id is { } sent) LogOwn(ctx, OutputFilter.Word, sent);
        return OutputFilter.Told(verdict.Category);
    }
}
