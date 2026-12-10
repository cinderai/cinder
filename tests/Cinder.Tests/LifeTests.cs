using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Tests;

public class LifeTests : IDisposable
{
    readonly Memory memory = new(":memory:");

    public void Dispose() => memory.Dispose();

    static double At(int day, int hour) => new DateTimeOffset(new DateTime(2026, 12, 1, hour, 0, 0, DateTimeKind.Local).AddDays(day)).ToUnixTimeSeconds();

    static IEnumerable<string> None() => [];

    sealed class Fixed(double value, IRandom inner) : IRandom
    {
        public double Random() => value;
        public long RandBelow(long n) => inner.RandBelow(n);
        public long RandRange(long start, long stop) => inner.RandRange(start, stop);
        public long RandInt(long a, long b) => inner.RandInt(a, b);
        public double Uniform(double a, double b) => a + (b - a) * Random();
        public T Choice<T>(IReadOnlyList<T> seq) => inner.Choice(seq);
        public void Shuffle<T>(IList<T> x) => inner.Shuffle(x);
        public List<T> Sample<T>(IReadOnlyList<T> population, int k) => inner.Sample(population, k);
        public ulong GetRandBits(int k) => inner.GetRandBits(k);
    }

    [Fact]
    public void Asked_detection()
    {
        foreach (var text in new[] { "what are you up to", "wyd", "how are you", "hru cinder", "how's your day" })
            Assert.NotNull(Life.Asked.Search(text));
        Assert.Null(Life.Asked.Search("did you see the game last night"));
    }

    [Fact]
    public void Note_has_specifics_when_asked()
    {
        var output = Life.Note(memory, "what are you doing?", At(0, 20), new PyRandom(1), None);
        Assert.True(output.Contains("specifics") && output.Contains("just replying"));
        Assert.True(output.Split("\n- ").Length - 1 >= 3);
    }

    [Fact]
    public void No_note_when_idle_and_dice_miss()
    {
        Assert.Equal("", Life.Note(memory, "pizza is good", At(0, 12), new Fixed(0.99, new PyRandom(0)), None));
    }

    [Fact]
    public void Random_bit_can_fire()
    {
        var output = Life.Note(memory, "pizza is good", At(0, 12), new Fixed(0.0, new PyRandom(3)), None);
        Assert.Contains("running bit", output);
    }

    [Fact]
    public void State_persists_and_stays_consistent()
    {
        Life.Note(memory, "wyd", At(0, 20), new PyRandom(1), None);
        var first = Life.Load(memory, At(0, 20), new PyRandom(0));
        Life.Note(memory, "wyd", At(0, 20) + 60, new PyRandom(99), None);
        var second = Life.Load(memory, At(0, 20), new PyRandom(0));
        Assert.True(JsonNode.DeepEquals(first["show"], second["show"]) && JsonNode.DeepEquals(first["game"], second["game"]) && JsonNode.DeepEquals(first["rival"], second["rival"]));
    }

    [Fact]
    public void Told_memory_is_repeated()
    {
        Life.Note(memory, "wyd", At(0, 20), new PyRandom(1), None);
        var output = Life.Note(memory, "how are you", At(0, 20) + 600, new PyRandom(2), None);
        Assert.Contains("already told people", output);
    }

    [Fact]
    public void Activity_changes_over_hours()
    {
        var seen = new HashSet<string>();
        for (var n = 0; n < 12; n++)
        {
            var state = Life.Refresh(Life.Load(memory, At(0, 8), new PyRandom(n)), At(0, 8) + n * 5 * 3600, new PyRandom(n));
            seen.Add((string)state["activity"]!);
        }
        Assert.True(seen.Count > 2);
    }

    [Fact]
    public void Daypart_rhythm()
    {
        Assert.Equal("late night", Life.Daypart(At(0, 2)).Name);
        Assert.Equal("evening", Life.Daypart(At(0, 20)).Name);
        Assert.Contains("sleepy", Life.Daypart(At(0, 3)).Text);
        Assert.Contains("hyper", Life.Daypart(At(0, 19)).Text);
    }

    static (string, long, string) Start(JsonObject state) => ((string)state["show"]!["title"]!, Life.L(state["game"]!["level"]), (string)state["game"]!["title"]!);

    [Fact]
    public void Progress_over_days()
    {
        var rng = new PyRandom(5);
        var state = Life.Fresh(At(0, 10), rng);
        var start = Start(state);
        Life.AdvanceDays(state, At(40, 10), rng);
        Assert.NotEqual(start, Start(state));
        Assert.NotEmpty((JsonArray)state["events"]!);
        Assert.True(Life.L(state["show"]!["done"]) + Life.L(state["game"]!["done"]) >= 1 || Life.L(state["game"]!["level"]) > start.Item2);
    }

    [Fact]
    public void No_progress_within_a_day()
    {
        var rng = new PyRandom(5);
        var state = Life.Fresh(At(0, 10), rng);
        var before = (Life.L(state["show"]!["ep"]), Life.L(state["game"]!["level"]));
        Life.AdvanceDays(state, At(0, 22), rng);
        Assert.Equal(before, (Life.L(state["show"]!["ep"]), Life.L(state["game"]!["level"])));
    }

    [Fact]
    public void Desktop_overrides_activity()
    {
        var output = Life.Note(memory, "wyd", At(0, 12), new PyRandom(1), () => ["steam", "bash"]);
        Assert.Contains("playing something on her own desktop", output);
    }

    [Fact]
    public void Desktop_failure_is_ignored()
    {
        IEnumerable<string> Boom() => throw new PyError("OSError", "no ps");
        Assert.Equal("", Life.DesktopActivity(Boom));
        Assert.Contains("Right now you're", Life.Note(memory, "wyd", At(0, 12), new PyRandom(1), Boom));
    }

    [Fact]
    public void On_mind_opener()
    {
        Assert.StartsWith("On your mind: ", Life.OnMind(memory, At(0, 15), new PyRandom(2), None));
    }

    [Theory]
    [InlineData("im just replying a lot")]
    [InlineData("nothing much, you?")]
    [InlineData("just vibing")]
    [InlineData("just chatting lol")]
    [InlineData("doing my thing")]
    [InlineData("Just Replying")]
    public void Dull_answers_blocked(string text)
    {
        var err = Assert.Throws<ValueError>(() => Tools.CheckSend(memory, 1, text));
        Assert.Contains("dull stock answer", err.PyStr);
    }

    [Fact]
    public void Dull_error_carries_a_specific()
    {
        var err = Assert.Throws<ValueError>(() => Tools.CheckSend(memory, 1, "nothing much"));
        Assert.Contains("say something specific like", err.PyStr);
    }

    [Fact]
    public void Real_answers_pass()
    {
        Tools.CheckSend(memory, 1, "stuck on a boss again, send help and tuna");
        Tools.CheckSend(memory, 1, "i replied to your message earlier");
    }
}
