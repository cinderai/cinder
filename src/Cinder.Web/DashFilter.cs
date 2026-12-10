using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public partial class Dash
{
    public OutputFilter? FilterSpare { get; set; }

    public OutputFilter Filter()
    {
        if ((Client.Surface as IFilterHost)?.Filter is { } found) return found;
        return FilterSpare ??= new OutputFilter(Data, Platform.Clock.Time, k => Platform.Env.Get(k), log: Platform.Out.Print);
    }

    public Task<Reply> FilterTab(Req req) => Task.FromResult(Answer(Filter().State()));

    public Task<Reply> FilterSet(Req req)
    {
        var data = Body(req);
        Dictionary<string, bool>? toggle = null;
        List<string>? words = null;
        bool? whole = null, ai = null;
        string? model = null;
        if (data.ContainsKey("presets"))
        {
            if (data["presets"] is not JsonObject map) throw new Fail(400, "presets must be an object");
            toggle = new();
            foreach (var (id, node) in map)
            {
                if (node is not JsonValue v || !v.TryGetValue<bool>(out var on)) throw new Fail(400, "each preset must be true or false");
                toggle[id] = on;
            }
        }
        if (data.ContainsKey("custom"))
        {
            if (data["custom"] is not JsonArray list) throw new Fail(400, "custom must be a list");
            words = new();
            foreach (var node in list)
            {
                if (node is not JsonValue v || !v.TryGetValue<string>(out var s)) throw new Fail(400, "custom entries must be text");
                words.Add(s);
            }
        }
        if (data.ContainsKey("whole_word")) whole = Flag(data, "whole_word");
        if (data.ContainsKey("ai_on")) ai = Flag(data, "ai_on");
        if (data.ContainsKey("model")) model = Text(data, "model", 0, 80);
        try
        {
            Filter().Update(toggle, words, whole, ai, model);
        }
        catch (ValueError err)
        {
            throw new Fail(400, err.PyStr);
        }
        Platform.Out.Print("web: output filter settings changed");
        return Task.FromResult(Answer(new JsonObject { ["ok"] = true, ["filter"] = Filter().State() }));
    }
}
