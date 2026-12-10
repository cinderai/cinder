using System.Text.Json.Nodes;
using Cinder.Core;
using Xunit.Abstractions;

namespace Cinder.Tests;

public class PyReTests(ITestOutputHelper output)
{
    static JsonNode? Span(PyMatch? m) => m == null ? null : PyJson.FromPlain(new object?[] { m.Start(), m.End(), m.Value, m.Groups().ToList() });

    static string Canon(JsonNode? n) => Py.JsonDumps(n);

    [Fact]
    public void Harvested_vectors_match_python()
    {
        var bad = new List<string>();
        var cache = new Dictionary<(string, int), PyRegex>();
        foreach (var node in Vectors.Re)
        {
            var row = (JsonObject)node!;
            var pattern = (string)row["pattern"]!;
            var flags = Vectors.I(row["flags"]);
            var op = (string)row["op"]!;
            var text = (string)row["text"]!;
            JsonNode? got;
            try
            {
            if (!cache.TryGetValue((pattern, flags), out var re)) cache[(pattern, flags)] = re = Py.Re(pattern, (PyReFlags)flags);
            got = op switch
            {
                "search" => Span(re.Search(text)),
                "match" => Span(re.Match(text)),
                "fullmatch" => Span(re.FullMatch(text)),
                "findall" => PyJson.FromPlain(re.FindAll(text)),
                "finditer" => new JsonArray(re.FindIter(text).Select(Span).ToArray()),
                "sub" => JsonValue.Create(re.Sub((string)row["extra"]![0]!, text, Vectors.I(row["extra"]![1]))),
                "split" => PyJson.FromPlain(re.Split(text, Vectors.I(row["extra"]![0]))),
                _ => throw new InvalidOperationException(op),
            };
            }
            catch (Exception e)
            {
                got = JsonValue.Create("crash: " + e.Message);
            }
            var want = row["result"];
            if (Canon(got) != Canon(want)) bad.Add(Py.F("%s %r flags=%d on %r: want %s got %s", op, pattern, flags, Py.Slice(text, 0, 120), Py.Slice(Canon(want), 0, 200), Py.Slice(Canon(got), 0, 200)));
        }
        foreach (var line in bad.Take(40)) output.WriteLine(line);
        Assert.True(bad.Count == 0, bad.Count + " of " + Vectors.Re.Count + " regex vectors differ, first: " + bad.FirstOrDefault());
    }

    [Fact]
    public void Translation_details()
    {
        Assert.NotNull(Py.Re(@"\s").Search("\x1c"));
        Assert.Null(Py.Re(@"\w").Search("́"));
        Assert.NotNull(Py.Re("k", PyReFlags.I).Search("K"));
        Assert.NotNull(Py.Re("s", PyReFlags.I).Search("ſ"));
        Assert.NotNull(Py.Re("i", PyReFlags.I).Search("İ"));
        Assert.Equal("xx", Py.Re(@"a{,2}").Sub("x", "aa"));
        Assert.Null(Py.Re(@"a\Z").Search("a\n"));
        Assert.NotNull(Py.Re(@"a$").Search("a\n"));
        Assert.Equal(3, Py.Re(@"^.{3}$").Search("a\U0001F600b")!.End());
        Assert.Equal("cmd", Py.Re(@"(?P<cmd>c\w+)").Search("a cmd")!.Group("cmd"));
        Assert.Equal(["a", "-", "b"], Py.Re(@"(-)").Split("a-b"));
        Assert.Equal("[x] [y]", Py.Re(@"(\w)").Sub(@"[\1]", "x y"));
        Assert.Equal(2, Py.Re("\U0001F600+").Search("a\U0001F600\U0001F600")!.End() - 1);
        var verbose = Py.Re(@"
            a  b   # comment
          | [ ]c
        ", PyReFlags.X);
        Assert.NotNull(verbose.Search("ab"));
        Assert.NotNull(verbose.Search(" c"));
    }
}
