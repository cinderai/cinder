using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Tests;

public static class Vectors
{
    static readonly Lazy<JsonObject> py = new(() => Load("py.json"));
    static readonly Lazy<JsonArray> re = new(() => (JsonArray)PyJson.Loads(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "vectors", "re.json")))!);

    static JsonObject Load(string name) => (JsonObject)PyJson.Loads(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "vectors", name)))!;

    public static JsonObject Py => py.Value;

    public static JsonArray Re => re.Value;

    public static object? Plain(JsonNode? n) => PyJson.ToPlain(n);

    public static int I(JsonNode? n) => (int)Cinder.Core.Py.Int(PyJson.ToPlain(n));

    public static long L(JsonNode? n) => Cinder.Core.Py.Int(PyJson.ToPlain(n));

    public static double D(JsonNode? n) => Cinder.Core.Py.Float(PyJson.ToPlain(n));
}
