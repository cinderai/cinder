using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed class RpcActivity
{
    public const int TextMax = 128;

    public long Conn { get; set; }
    public string ClientId { get; set; } = "";
    public long Pid { get; set; }
    public string Name { get; set; } = "";
    public string Details { get; set; } = "";
    public string State { get; set; } = "";
    public double? Start { get; set; }
    public double? End { get; set; }
    public string LargeText { get; set; } = "";
    public string SmallText { get; set; } = "";
    public long PartySize { get; set; }
    public long PartyMax { get; set; }
    public double Updated { get; set; }

    static string Text(JsonNode? node)
    {
        var s = node is JsonValue v && v.TryGetValue<string>(out var str) ? str : "";
        s = new string(s.Where(c => !char.IsControl(c) || c == ' ').ToArray()).Trim();
        return s.Length > TextMax ? s[..TextMax] : s;
    }

    static double? Stamp(JsonNode? node)
    {
        if (node is not JsonValue v || !v.TryGetValue<double>(out var d) || d <= 0 || double.IsNaN(d) || double.IsInfinity(d)) return null;
        return d > 1e11 ? d / 1000.0 : d;
    }

    public static RpcActivity? Parse(long conn, string clientId, long pid, JsonNode? node, double now)
    {
        if (node is not JsonObject o) return null;
        var a = new RpcActivity { Conn = conn, ClientId = clientId, Pid = pid, Name = Text(o["name"]), Details = Text(o["details"]), State = Text(o["state"]), Updated = now };
        if (o["timestamps"] is JsonObject t)
        {
            a.Start = Stamp(t["start"]);
            a.End = Stamp(t["end"]);
        }
        if (o["assets"] is JsonObject assets)
        {
            a.LargeText = Text(assets["large_text"]);
            a.SmallText = Text(assets["small_text"]);
        }
        if (o["party"] is JsonObject party && party["size"] is JsonArray size && size.Count == 2)
        {
            a.PartySize = Math.Clamp(Num(size[0]), 0, 1000000);
            a.PartyMax = Math.Clamp(Num(size[1]), 0, 1000000);
        }
        return a;
    }

    static long Num(JsonNode? node) => node is JsonValue v && v.TryGetValue<long>(out var l) ? l : 0;

    public JsonObject ToJson() => new()
    {
        ["conn"] = Conn,
        ["client_id"] = ClientId,
        ["pid"] = Pid,
        ["name"] = Name,
        ["details"] = Details,
        ["state"] = State,
        ["start"] = Start,
        ["end"] = End,
        ["large_text"] = LargeText,
        ["small_text"] = SmallText,
        ["party_size"] = PartySize,
        ["party_max"] = PartyMax,
        ["updated"] = Updated,
    };

    public static RpcActivity FromJson(JsonObject o) => new()
    {
        Conn = Num(o["conn"]),
        ClientId = Text(o["client_id"]),
        Pid = Num(o["pid"]),
        Name = Text(o["name"]),
        Details = Text(o["details"]),
        State = Text(o["state"]),
        Start = Stamp(o["start"]),
        End = Stamp(o["end"]),
        LargeText = Text(o["large_text"]),
        SmallText = Text(o["small_text"]),
        PartySize = Num(o["party_size"]),
        PartyMax = Num(o["party_max"]),
        Updated = o["updated"] is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0,
    };
}

public static class RpcState
{
    public const string DefaultPath = "/srv/cinder/rpc/activity.json";

    public static void Write(string path, double now, long serverPid, string socket, IEnumerable<RpcActivity> activities)
    {
        var doc = new JsonObject
        {
            ["updated"] = now,
            ["server_pid"] = serverPid,
            ["socket"] = socket,
            ["activities"] = new JsonArray(activities.OrderByDescending(a => a.Updated).Select(a => (JsonNode)a.ToJson()).ToArray()),
        };
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, doc.ToJsonString());
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead);
        File.Move(tmp, path, true);
    }

    public static (double Updated, List<RpcActivity> Activities)? Read(string path)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject doc) return null;
            var updated = doc["updated"] is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0;
            var list = new List<RpcActivity>();
            if (doc["activities"] is JsonArray arr)
                foreach (var item in arr)
                    if (item is JsonObject o) list.Add(RpcActivity.FromJson(o));
            return (updated, list);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
