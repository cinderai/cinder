using System.Numerics;
using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Tests;

public class PyTests
{
    static JsonObject R => (JsonObject)Vectors.Py["random"]!;

    [Fact]
    public void Random_matches_cpython()
    {
        var r = new PyRandom(12345);
        Assert.Equal(R["random"]!.AsArray().Select(x => Vectors.D(x)).ToArray(), Enumerable.Range(0, 5).Select(_ => r.Random()).ToArray());
        r = new PyRandom(12345);
        foreach (var pair in R["bits"]!.AsArray())
            Assert.Equal(BigInteger.Parse((string)pair![1]!), r.GetRandBitsBig(Vectors.I(pair[0])));
        r = new PyRandom(7);
        foreach (var pair in R["randrange"]!.AsArray())
            Assert.Equal(Vectors.L(pair![1]), r.RandBelow(Vectors.L(pair[0])));
        r = new PyRandom(99);
        var ten = Enumerable.Range(0, 10).ToList();
        Assert.Equal(R["choice"]!.AsArray().Select(x => Vectors.I(x)), Enumerable.Range(0, 8).Select(_ => r.Choice(ten)));
        r = new PyRandom(99);
        var x = Enumerable.Range(0, 20).ToList();
        r.Shuffle(x);
        Assert.Equal(R["shuffle"]!.AsArray().Select(v => Vectors.I(v)), x);
        Assert.Equal(R["sample_small"]!.AsArray().Select(v => Vectors.I(v)), new PyRandom(5).Sample(Enumerable.Range(0, 20).ToList(), 5));
        Assert.Equal(R["sample_big"]!.AsArray().Select(v => Vectors.I(v)), new PyRandom(5).Sample(Enumerable.Range(0, 100).ToList(), 10));
        Assert.Equal(R["sample_k8"]!.AsArray().Select(v => Vectors.I(v)), new PyRandom(5).Sample(Enumerable.Range(0, 200).ToList(), 8));
        r = new PyRandom(3);
        Assert.Equal(R["randint"]!.AsArray().Select(v => Vectors.L(v)), Enumerable.Range(0, 10).Select(_ => r.RandInt(1, 6)));
        r = new PyRandom(3);
        Assert.Equal(R["uniform"]!.AsArray().Select(v => Vectors.D(v)), Enumerable.Range(0, 3).Select(_ => r.Uniform(0.5, 2.0)));
        r = new PyRandom(0);
        Assert.Equal(R["seed0"]!.AsArray().Select(v => Vectors.D(v)), Enumerable.Range(0, 2).Select(_ => r.Random()));
        r = new PyRandom((1L << 40) + 3);
        Assert.Equal(R["seedbig"]!.AsArray().Select(v => Vectors.D(v)), Enumerable.Range(0, 2).Select(_ => r.Random()));
        Assert.Equal((string)R["tokens"]!, Py.Hex(new PyRandom(11).TokenBytes(16)));
    }

    [Fact]
    public void Floats_format_like_python()
    {
        foreach (var row in Vectors.Py["floats"]!.AsArray())
        {
            var x = Vectors.D(row!["x"]);
            Assert.Equal((string)row["repr"]!, Py.FloatRepr(x));
            Assert.Equal(Vectors.D(row["round2"]), Py.Round(x, 2));
            Assert.Equal(Vectors.D(row["r1"]), Py.Round(x, 1));
            Assert.Equal(Vectors.L(row["round0"]), Py.Round(x));
            Assert.Equal((string)row["f2"]!, Py.F("%.2f", x));
            Assert.Equal((string)row["f1"]!, Py.F("%.1f", x));
            Assert.Equal((string)row["s"]!, Py.F("%s", x));
            if (row["d"] is { } d) Assert.Equal((string)d!, Py.F("%d", x));
        }
    }

    [Fact]
    public void Percent_format_like_python()
    {
        foreach (var row in Vectors.Py["format"]!.AsArray())
        {
            var args = row![1]!.AsArray().Select(Vectors.Plain).ToArray();
            Assert.Equal((string)row[2]!, Py.F((string)row[0]!, args));
        }
    }

    [Fact]
    public void Strings_like_python()
    {
        foreach (var row in Vectors.Py["strings"]!.AsArray())
        {
            var s = (string)row!["s"]!;
            Assert.Equal((string)row["lower"]!, Py.Lower(s));
            Assert.Equal((string)row["upper"]!, Py.Upper(s));
            Assert.Equal((string)row["strip"]!, Py.Strip(s));
            Assert.Equal(row["split"]!.AsArray().Select(v => (string)v!), Py.Split(s));
            Assert.Equal(row["lines"]!.AsArray().Select(v => (string)v!), Py.SplitLines(s));
            Assert.Equal(Vectors.I(row["len"]), Py.Len(s));
            Assert.Equal((bool)row["isspace"]!, Py.IsSpaceStr(s));
        }
    }

    [Fact]
    public void Json_like_python()
    {
        foreach (var row in Vectors.Py["json_dumps"]!.AsArray())
        {
            var value = row![0];
            var want = (string)row[1]!;
            var style = value is JsonValue ? JsonStyle.Utf8 : JsonStyle.Default;
            Assert.Equal(want, Py.JsonDumps(value, style));
        }
        foreach (var row in Vectors.Py["json_loads"]!.AsArray())
        {
            var text = (string)row![0]!;
            var kind = (string)row[1]!;
            var want = (string)row[2]!;
            if (kind == "ok") Assert.Equal(want, Py.JsonDumps(Py.JsonLoads(text)));
            else Assert.Equal(want, Assert.Throws<JsonDecodeError>(() => Py.JsonLoads(text)).Message);
        }
    }

    [Fact]
    public void Constants_survive_retyping()
    {
        var c = (JsonObject)Vectors.Py["constants"]!;
        Assert.Equal((string)c["safety_hidden"]!, string.Concat(SafetyTerms.Hidden.Keys.Select(k => Py.Chr(k))));
        Assert.Equal((string)c["safety_lookalike_from"]!, string.Concat(SafetyTerms.Lookalike.Keys.Select(k => Py.Chr(k))));
        Assert.Equal((string)c["safety_lookalike_to"]!, string.Concat(SafetyTerms.Lookalike.Values));
        Assert.Equal(c["minor_words"]!.AsArray().Select(v => (string)v!), SafetyTerms.MinorWords);
        Assert.Equal(c["minor_ages"]!.AsArray().Select(v => (string)v!), SafetyTerms.MinorAges);
        Assert.Equal(c["real_words"]!.AsArray().Select(v => (string)v!), SafetyTerms.RealWords);
        Assert.Equal(c["strong"]!.AsArray().Select(v => (string)v!), SafetyTerms.Strong);
        Assert.Equal((string)c["db_schema"]!, Db.Schema);
        Assert.Equal((string)c["db_fact_indexes"]!, Db.FactIndexes);
    }

    [Fact]
    public void Int_and_float_parse_like_python()
    {
        Assert.Equal(12, Py.Int("  12 "));
        Assert.Equal(10, Py.Int("1_0"));
        Assert.Equal(-3, Py.Int(-3.9));
        Assert.Equal(1000.0, Py.Float(" 1e3 "));
        Assert.True(double.IsPositiveInfinity(Py.Float("inf")));
        Assert.Equal("invalid literal for int() with base 10: 'abc'", Assert.Throws<ValueError>(() => Py.Int("abc")).Message);
        Assert.Equal("int() argument must be a string, a bytes-like object or a real number, not 'NoneType'", Assert.Throws<TypeError>(() => Py.Int(null)).Message);
        Assert.Equal("could not convert string to float: 'x'", Assert.Throws<ValueError>(() => Py.Float("x")).Message);
        Assert.Equal("ValueError('x')", new ValueError("x").PyRepr);
        Assert.Equal("TimeoutError()", new PyTimeoutError().PyRepr);
    }

    [Fact]
    public void Code_points_not_utf16()
    {
        var s = "a\U0001F600b";
        Assert.Equal(3, Py.Len(s));
        Assert.Equal("a\U0001F600", Py.Slice(s, 0, 2));
        Assert.Equal("b", Py.Slice(s, -1));
        Assert.Equal(2, Py.Find(s, "b"));
    }
}
