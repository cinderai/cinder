using Cinder.Core;

namespace Cinder.Tests;

public class VoiceAskTests
{
    [Theory]
    [InlineData("Why is it lying?", true)]
    [InlineData("how do i fix this", true)]
    [InlineData("is that even real", true)]
    [InlineData("It's called Gemini, you nitwit.", false)]
    [InlineData("I looked it up on Google", false)]
    public void Questions_are_spotted(string text, bool yes) => Assert.Equal(yes, VoiceManager.AskedQuestion(text));
}
