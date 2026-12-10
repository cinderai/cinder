using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cinder.Core.Bridge;

public static class SchemaCheck
{
    public const int MaxSchemaChars = 8000;
    public const int MaxDepth = 10;

    public static JsonObject? Normalize(JsonNode? schema)
    {
        if (schema == null) return Empty();
        if (schema is not JsonObject obj) return null;
        if (obj.Count == 0) return Empty();
        if (obj["type"] is not JsonValue t || !t.TryGetValue<string>(out var type) || type != "object") return null;
        if (obj.ToJsonString().Length > MaxSchemaChars || Depth(obj) > MaxDepth) return null;
        var copy = (JsonObject)obj.DeepClone();
        if (copy["properties"] is not JsonObject) copy["properties"] = new JsonObject();
        if (copy["required"] is not JsonArray) copy["required"] = new JsonArray();
        return copy;
    }

    public static bool HasFields(JsonObject schema) => schema["properties"] is JsonObject { Count: > 0 } || schema["additionalProperties"] is JsonObject;

    static JsonObject Empty() => new() { ["type"] = "object", ["properties"] = new JsonObject(), ["required"] = new JsonArray() };

    static int Depth(JsonNode? node) => node switch
    {
        JsonObject o => 1 + (o.Count == 0 ? 0 : o.Max(kv => Depth(kv.Value))),
        JsonArray a => 1 + (a.Count == 0 ? 0 : a.Max(Depth)),
        _ => 0,
    };

    public static string? Check(JsonObject schema, JsonNode? value) => Walk(schema, value, "arguments", 0);

    static string Kind(JsonNode? v) => v switch
    {
        null => "null",
        JsonObject => "object",
        JsonArray => "array",
        JsonValue x => x.GetValueKind() switch
        {
            JsonValueKind.String => "string",
            JsonValueKind.Number => "number",
            JsonValueKind.True or JsonValueKind.False => "boolean",
            _ => "null",
        },
        _ => "null",
    };

    static double? Number(JsonNode? v) =>
        v is JsonValue x && x.GetValueKind() == JsonValueKind.Number && double.TryParse(x.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;

    static bool Fits(string want, JsonNode? v)
    {
        var have = Kind(v);
        return want switch
        {
            "integer" => have == "number" && Number(v) is { } d && Math.Floor(d) == d,
            "number" => have == "number",
            _ => have == want,
        };
    }

    static string? Walk(JsonNode? schemaNode, JsonNode? v, string at, int depth)
    {
        if (depth > MaxDepth || schemaNode is not JsonObject s) return null;
        var types = s["type"] switch
        {
            JsonValue t when t.TryGetValue<string>(out var one) => [one],
            JsonArray many => many.Select(x => x is JsonValue j && j.TryGetValue<string>(out var n) ? n : "").Where(n => n.Length > 0).ToList(),
            _ => new List<string>(),
        };
        if (types.Count > 0 && !types.Any(t => Fits(t, v)))
            return at + " must be " + string.Join(" or ", types) + ", not " + Kind(v);
        if (s["enum"] is JsonArray options && !options.Any(o => JsonNode.DeepEquals(o, v)))
            return at + " must be one of " + Shorten(string.Join(", ", options.Select(o => o?.ToJsonString() ?? "null")), 300);
        if (s.ContainsKey("const") && !JsonNode.DeepEquals(s["const"], v))
            return at + " must be " + (s["const"]?.ToJsonString() ?? "null");
        if (Number(v) is { } d)
        {
            if (Number(s["minimum"]) is { } min && d < min) return at + " must be at least " + Fmt(min);
            if (Number(s["maximum"]) is { } max && d > max) return at + " must be at most " + Fmt(max);
            if (Number(s["exclusiveMinimum"]) is { } emin && d <= emin) return at + " must be more than " + Fmt(emin);
            if (Number(s["exclusiveMaximum"]) is { } emax && d >= emax) return at + " must be less than " + Fmt(emax);
        }
        if (v is JsonValue sv && sv.TryGetValue<string>(out var text))
        {
            var len = new System.Globalization.StringInfo(text).LengthInTextElements;
            if (Number(s["minLength"]) is { } minl && len < minl) return at + " must be at least " + Fmt(minl) + " characters";
            if (Number(s["maxLength"]) is { } maxl && len > maxl) return at + " must be at most " + Fmt(maxl) + " characters";
        }
        if (v is JsonArray arr)
        {
            if (Number(s["minItems"]) is { } mini && arr.Count < mini) return at + " needs at least " + Fmt(mini) + " items";
            if (Number(s["maxItems"]) is { } maxi && arr.Count > maxi) return at + " can have at most " + Fmt(maxi) + " items";
            if (s["uniqueItems"] is JsonValue u && u.GetValueKind() == JsonValueKind.True)
                for (var i = 0; i < arr.Count; i++)
                    for (var j = i + 1; j < arr.Count; j++)
                        if (JsonNode.DeepEquals(arr[i], arr[j])) return at + " can't repeat items";
            if (s["items"] is JsonObject items)
                for (var i = 0; i < arr.Count; i++)
                    if (Walk(items, arr[i], at + "[" + i + "]", depth + 1) is { } bad) return bad;
        }
        if (v is JsonObject obj)
        {
            var props = s["properties"] as JsonObject ?? new JsonObject();
            if (s["required"] is JsonArray req)
                foreach (var r in req)
                    if (r is JsonValue rv && rv.TryGetValue<string>(out var key) && !obj.ContainsKey(key)) return at + " is missing " + key;
            foreach (var (key, val) in obj)
            {
                var path = at == "arguments" ? key : at + "." + key;
                if (props[key] is JsonObject inner)
                {
                    if (Walk(inner, val, path, depth + 1) is { } bad) return bad;
                }
                else if (s["additionalProperties"] is JsonValue ap && ap.GetValueKind() == JsonValueKind.False)
                    return path + " isn't allowed" + (props.Count > 0 ? ", use only " + string.Join(", ", props.Select(p => p.Key)) : ", this action takes no arguments");
                else if (s["additionalProperties"] is JsonObject extra && Walk(extra, val, path, depth + 1) is { } bad) return bad;
            }
        }
        return null;
    }

    static string Fmt(double d) => d.ToString(System.Globalization.CultureInfo.InvariantCulture);

    static string Shorten(string text, int max) => text.Length <= max ? text : text[..max] + "...";
}
