using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Tests;

public class HtmlTextTests
{
    static readonly Lazy<JsonObject> data = new(() => (JsonObject)PyJson.Loads(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "vectors", "html.json")))!);

    [Fact]
    public void Html_text_matches_python()
    {
        var bad = new List<string>();
        foreach (var node in (JsonArray)data.Value["html_text"]!)
        {
            var doc = (string)node![0]!;
            var want = ((string)node[1]![0]!, (string)node[1]![1]!);
            var got = WebTools.HtmlText(doc);
            if (got != want) bad.Add(Py.F("%r -> %r want %r", doc, got.ToString(), want.ToString()));
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad.Take(10)));
    }

    [Fact]
    public void Unescape_matches_python()
    {
        var bad = new List<string>();
        foreach (var node in (JsonArray)data.Value["unescape"]!)
        {
            var s = (string)node![0]!;
            var want = (string)node[1]!;
            var got = PyHtml.Unescape(s);
            if (got != want) bad.Add(Py.F("%r -> %r want %r", s, got, want));
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad.Take(10)));
    }
}
