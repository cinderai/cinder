using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed record HygieneResult(List<string> Stopped, List<string> Left, string Error)
{
    public bool Clean => Error.Length == 0 && Left.Count == 0;
}

public static class ModelHygiene
{
    public static string Norm(string name)
    {
        name = Py.Strip(name);
        return name.EndsWith(":latest", StringComparison.Ordinal) ? name[..^7] : name;
    }

    public static async Task<HygieneResult> Free(Func<Task<List<string>>> loaded, Func<string, Task> stop, IEnumerable<string> keep, Action<string>? say = null, Func<Task>? pause = null, int checks = 3)
    {
        say ??= _ => { };
        var wanted = keep.Where(k => k.Length > 0).Select(Norm).ToHashSet(StringComparer.Ordinal);
        var stopped = new List<string>();
        List<string> now;
        try
        {
            now = await loaded();
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            var why = "can't read what ollama has loaded: " + Py.Head(err.Message, 120);
            say("model hygiene: " + why);
            return new HygieneResult(stopped, [], why);
        }
        foreach (var name in now.Where(n => !wanted.Contains(Norm(n))).Distinct())
        {
            try
            {
                await stop(name);
                stopped.Add(name);
                say("model hygiene: unloaded " + name);
            }
            catch (Exception err) when (err is not OperationCanceledException)
            {
                say(Py.F("model hygiene: couldn't unload %s: %s", name, Py.Head(err.Message, 120)));
            }
        }
        var left = new List<string>();
        for (var i = 0; i < checks; i++)
        {
            try
            {
                left = (await loaded()).Where(n => !wanted.Contains(Norm(n))).ToList();
            }
            catch (Exception err) when (err is not OperationCanceledException)
            {
                var why = "can't verify with ollama ps: " + Py.Head(err.Message, 120);
                say("model hygiene: " + why);
                return new HygieneResult(stopped, left, why);
            }
            if (left.Count == 0) break;
            if (pause != null) await pause();
        }
        say(left.Count == 0
            ? Py.F("model hygiene: ollama now holds only %s", wanted.Count == 0 ? "nothing" : string.Join(", ", wanted))
            : "model hygiene: still loaded after unloading: " + string.Join(", ", left));
        return new HygieneResult(stopped, left, "");
    }

    public static Func<Task<List<string>>> OllamaLoaded(string url) => async () =>
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var text = await http.GetStringAsync(Py.RStrip(url, "/") + "/api/ps");
        var names = new List<string>();
        if (JsonNode.Parse(text) is JsonObject o && o["models"] is JsonArray models)
            foreach (var m in models)
                if (m?["name"]?.GetValue<string>() is { Length: > 0 } n) names.Add(n);
        return names;
    };

    public static Func<string, Task> OllamaStop(string url) => async model =>
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var body = new JsonObject { ["model"] = model, ["keep_alive"] = 0, ["stream"] = false };
        using var content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        using var resp = await http.PostAsync(Py.RStrip(url, "/") + "/api/generate", content);
        resp.EnsureSuccessStatusCode();
    };
}
