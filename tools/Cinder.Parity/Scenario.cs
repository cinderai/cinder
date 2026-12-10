using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Parity;

public sealed class Scenario
{
    public required JsonObject Meta { get; init; }
    public required List<JsonObject> Lines { get; init; }

    public string Name => (string?)Meta["name"] ?? "";
    public long Seed => Py.Int(PyJson.ToPlain(Meta["seed"] ?? JsonValue.Create(1L)));
    public double Start => Meta["start"] is { } s ? Py.Float(PyJson.ToPlain(s)) : 1767225600.0;
    public double Mono => Meta["mono"] is { } m ? Py.Float(PyJson.ToPlain(m)) : 1000.0;
    public long SelfId => Meta["self_id"] is { } s ? Py.Int(PyJson.ToPlain(s)) : 99;
    public string Persona => (string?)Meta["persona"] ?? "persona";
    public JsonObject ConfigJson => Meta["config"] as JsonObject ?? new JsonObject();

    public static Scenario Load(string path)
    {
        var lines = new List<JsonObject>();
        foreach (var raw in File.ReadAllLines(path))
        {
            if (Py.Strip(raw).Length == 0) continue;
            lines.Add((JsonObject)PyJson.Loads(raw)!);
        }
        var meta = lines.FirstOrDefault(l => (string?)l["kind"] == "meta") ?? throw new InvalidOperationException("scenario has no meta line");
        return new Scenario { Meta = meta, Lines = lines.Where(l => !ReferenceEquals(l, meta)).ToList() };
    }

    public Config BuildConfig()
    {
        var c = new Config();
        foreach (var (key, node) in ConfigJson)
        {
            var prop = typeof(Config).GetProperty(Rig.Pascal(key)) ?? throw new InvalidOperationException("unknown config field " + key);
            var value = PyJson.ToPlain(node);
            object? typed = prop.PropertyType == typeof(long) ? Py.Int(value)
                : prop.PropertyType == typeof(int) ? (int)Py.Int(value)
                : prop.PropertyType == typeof(double) ? Py.Float(value)
                : Py.Str(value);
            prop.SetValue(c, typed);
        }
        return c;
    }
}
