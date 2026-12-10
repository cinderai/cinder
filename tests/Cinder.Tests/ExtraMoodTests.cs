using Cinder.Core;

namespace Cinder.Tests;

public partial class ExtraTests
{
    [Theory]
    [InlineData("be hyper for 999999999999999999 hours", 240)]
    [InlineData("be hyper for 99999999999999999999 minutes", 240)]
    [InlineData("be hyper for 0 min", 5)]
    [InlineData("be hyper for 0000000000000000000000000300 hours", 240)]
    [InlineData("be hyper for 153722867280912931 hours", 240)]
    public void Ask_mood_huge_spans_clamp_like_python(string text, int minutes) =>
        Assert.Equal(("hyper", minutes), Vibe.AskMood(text, "soft"));
}
