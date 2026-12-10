using Cinder.Core;

namespace Cinder.Tests;

public class VibeTests : IDisposable
{
    readonly Memory memory = new(":memory:");

    public void Dispose() => memory.Dispose();

    [Fact]
    public void Note_has_mood_and_length()
    {
        var text = Vibe.Note(memory, now: 1000.0, rng: new PyRandom(1));
        Assert.True(text.Contains("Your mood right now") && text.Contains("Personality for this reply"));
    }

    [Fact]
    public void Mood_sticks_for_a_while_then_changes()
    {
        var first = Vibe.CurrentMood(memory, 1000.0, new PyRandom(1));
        Assert.Equal(first, Vibe.CurrentMood(memory, 1000.0 + 3600, new PyRandom(2)));
        var moods = Enumerable.Range(1, 29).Select(n => Vibe.CurrentMood(memory, 1000.0 + 3 * 3600 * n, new PyRandom(n))).ToHashSet();
        Assert.True(moods.Count > 2);
    }

    [Fact]
    public void Replies_vary_in_requested_length()
    {
        var rng = new PyRandom(7);
        var seen = Enumerable.Range(0, 200).Select(_ => Vibe.Pick(Vibe.Lengths, rng)).ToHashSet();
        Assert.Equal(Vibe.Lengths.Length, seen.Count);
    }

    [Fact]
    public void Ask_mood_named_and_span()
    {
        Assert.Equal(("hyper", 30), Vibe.AskMood("be hyper for 30 minutes", "soft"));
        Assert.Equal("smug", Vibe.AskMood("get in a smug mood", "soft")!.Value.Name);
        Assert.Null(Vibe.AskMood("tell me a joke"));
    }

    [Fact]
    public void Ask_mood_random_differs_and_until_not_a_mood()
    {
        var (name, minutes) = Vibe.AskMood("change your mood till im tired", "soft", new PyRandom(1))!.Value;
        Assert.True(name != "soft" && minutes == 180);
    }

    [Fact]
    public void Drift_praise_goes_soft_and_holds()
    {
        memory.SetState("mood", "sassy");
        Assert.Equal("soft", Vibe.Drift(memory, "ily thanks", 1000.0, new Rolls([], 0.0)));
        Assert.Null(Vibe.Drift(memory, "shut up", 1100.0, new Rolls([], 0.0)));
    }
}
