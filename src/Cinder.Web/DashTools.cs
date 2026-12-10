using Cinder.Core;

namespace Cinder.Web;

public partial class Dash
{
    public List<Row> Rates()
    {
        var tools = ToolsImpl;
        var now = Tools?.Clock is { } c ? c() : tools != null ? tools.Clock() : Platform.Clock.Time();
        var output = new List<Row>();
        if (tools?.Web is WebTools web)
        {
            var used = web.Calls.Values.Sum(q => q.Count(t => now - t < 60));
            output.Add(new Row { ["name"] = "web lookups this minute", ["value"] = Py.F("%d / %d", used, WebTools.WebPerMinute), ["busy"] = used >= WebTools.WebPerMinute });
        }
        if (tools != null)
        {
            var last = Memory.LastScreen(Config.AllowedGuildId);
            object left = last is { } l && l != 0 ? Max0(Cinder.Core.Tools.ScreenGap - (now - l)) : 0L;
            var busy = Py.Truthy(left);
            output.Add(new Row { ["name"] = "screen capture cooldown", ["value"] = busy ? Py.F("%ds left", left) : "ready", ["busy"] = busy });
            foreach (var (channelId, at) in tools.LastImageAt)
            {
                var gap = Max0(Cinder.Core.Tools.SelfImageGap - (now - at));
                if (Py.Truthy(gap))
                    output.Add(new Row { ["name"] = Py.F("unasked picture in #%s", ChannelName(channelId) ?? "?"), ["value"] = Py.F("%ds left", gap), ["busy"] = true });
            }
        }
        var prof = Profile;
        if (prof != null)
        {
            foreach (var kind in new[] { "status", "bio", "pronouns", "username", "avatar", "banner" })
            {
                var left = WaitOf(prof, kind);
                var busy = Py.Truthy(left);
                output.Add(new Row
                {
                    ["name"] = "profile " + kind,
                    ["value"] = busy ? Py.F("%dm left", Math.Floor(Py.Float(left) / 60) + 1) : "ready",
                    ["busy"] = busy,
                });
            }
            var names = prof.NamesLeft();
            output.Add(new Row { ["name"] = "renames left this hour", ["value"] = Py.Str(names), ["busy"] = names == 0 });
        }
        foreach (var (key, gap) in new[] { ("send", 1.0), ("typing", 2.0), ("speak", 2.0), ("image", 5.0), ("nudge", 5.0), ("ping", 30.0) })
        {
            var left = RateLimits.Left(key, gap);
            output.Add(new Row { ["name"] = "dashboard " + key, ["value"] = left != 0 ? Py.F("%.1fs", left) : "ready", ["busy"] = left != 0 });
        }
        return output;
    }

    static object Max0(double v) => v > 0 ? v : 0L;

    public Task<Reply> ToolsTab(Req req)
    {
        var stats = Board.Tools;
        var handlerNames = ToolsImpl?.Handlers.Keys ?? Enumerable.Empty<string>();
        var names = Py.Sorted(handlerNames.Union(stats.Keys).Distinct());
        var rows = new List<Row>();
        foreach (var name in names)
        {
            var s = stats.GetValueOrDefault(name) ?? new Row();
            var calls = s.Long("calls");
            rows.Add(new Row
            {
                ["name"] = name,
                ["calls"] = calls,
                ["errors"] = s.Long("errors"),
                ["blocked"] = s.Long("blocked"),
                ["last_error"] = s.Get("last_error"),
                ["last_at"] = s.Get("last_at"),
                ["avg_ms"] = calls != 0 ? Py.Round((double)s.Long("ms") / calls) : null,
            });
        }
        var screens = Memory.ScreenEntries(20).Select(r => new Row
        {
            ["ts"] = r.Get("ts"),
            ["kind"] = r.Get("kind"),
            ["who"] = r.Get("user_name"),
            ["channel"] = ChannelName(r.Get("channel_id")),
        }).ToList();
        var desk = new List<Row>();
        try
        {
            foreach (var r in Desktop.RecentActions(Memory, 30))
                desk.Add(new Row
                {
                    ["ts"] = r.Get("ts"),
                    ["tool"] = r.Get("tool"),
                    ["outcome"] = Py.Head(Board.Redact.Invoke(Py.Str(r.Get("outcome"))), 80),
                    ["who"] = Live!.MemberName(r.Long("user_id")) is { Length: > 0 } who ? who : "?",
                });
        }
        catch (Exception err)
        {
            Board.Log("web: desktop log failed: " + WebMod.Repr(err));
        }
        var talk = new List<Row>();
        try
        {
            foreach (var r in Messaging.RecentMessages(Memory, 30))
                talk.Add(new Row
                {
                    ["ts"] = r.Get("ts"),
                    ["kind"] = r.Get("kind"),
                    ["who"] = r.Get("user_name"),
                    ["to"] = r.Get("target_name"),
                    ["ok"] = Py.Truthy(r.Get("ok")),
                    ["why"] = r.Get("why"),
                    ["text"] = Py.Head(Board.Redact.Invoke(Py.Str(r.Get("text"))), 120),
                });
        }
        catch (Exception err)
        {
            Board.Log("web: messaging log failed: " + WebMod.Repr(err));
        }
        return Task.FromResult(Answer(new Row
        {
            ["messaging"] = talk,
            ["desktop"] = desk,
            ["tools"] = rows,
            ["switches"] = SwitchState(Memory),
            ["rates"] = Rates(),
            ["blocked"] = Board.Blocked.ToList(),
            ["screen_log"] = screens,
            ["web_calls"] = Board.WebCalls.ToList(),
            ["commands"] = Commands.Select(c => new Row { ["name"] = c.Name, ["what"] = c.What, ["owner"] = c.Owner }).ToList(),
        }));
    }

    public Task<Reply> CheckSlur(Req req)
    {
        var data = Body(req);
        var text = Text(data, "text", 1, 2000);
        string? reason = null;
        try
        {
            Profiles.CheckText(text);
            if (Cinder.Core.Tools.HasSlur(text)) reason = "can't use that word";
            else if (Cinder.Core.Tools.RolePing.Search(text) != null) reason = "no role pings";
        }
        catch (ValueError err)
        {
            reason = err.PyStr;
        }
        return Task.FromResult(Answer(new Row { ["blocked"] = !string.IsNullOrEmpty(reason), ["reason"] = reason }));
    }

    public Task<Reply> CheckEcho(Req req)
    {
        var data = Body(req);
        var text = Text(data, "text", 1, 2000);
        var against = Text(data, "against", 0, 2000);
        var mine = false;
        var channel = Snowflake(data, "channel", required: false);
        if (channel is { } ch && ch != 0)
            mine = Memory.Recent(ch, 30).Any(r => Py.Truthy(r.Get("is_bot")) && Cinder.Core.Tools.Echoes(text, r.Str("text")));
        return Task.FromResult(Answer(new Row { ["echo"] = against.Length > 0 && Cinder.Core.Tools.Echoes(text, against), ["repeats_herself"] = mine }));
    }
}
