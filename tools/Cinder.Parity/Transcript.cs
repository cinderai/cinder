using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Parity;

public static class Transcript
{
    public static readonly JsonStyle Style = new(",", ": ", false, true, true, 1);

    public static string Canon(JsonNode node) => PyJson.Dumps(node, Style) + "\n";

    public static JsonNode? Bytes(byte[]? data) => data == null ? null : new JsonObject { ["bytes"] = data.Length, ["sha256"] = Py.Sha256Hex(data) };

    static readonly string[] Shadow = ["_fts", "_fts_data", "_fts_idx", "_fts_docsize", "_fts_config", "_fts_content"];

    public static JsonObject DumpDb(SqlDb db)
    {
        var outp = new JsonObject();
        var tables = db.Rows("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name").Select(r => r.Str("name"));
        foreach (var t in tables)
        {
            if (Shadow.Any(s => t.EndsWith(s, StringComparison.Ordinal))) continue;
            var rows = new JsonArray();
            foreach (var row in db.Rows("SELECT * FROM \"" + t + "\" ORDER BY rowid"))
                rows.Add(new JsonArray(row.Values.Select(v => v is byte[] b ? Bytes(b) : PyJson.FromPlain(v)).ToArray()));
            outp[t] = rows;
        }
        return outp;
    }
}
