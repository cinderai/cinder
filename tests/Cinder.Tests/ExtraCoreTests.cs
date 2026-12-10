using Cinder.Core;

namespace Cinder.Tests;

public partial class ExtraTests
{
    [Fact]
    public void Train_score_sums_like_python()
    {
        var s = TrainGate.Score(["a b c a b c a b c", "x y z", "one two three four one two three four", ""]);
        Assert.Equal("{\"refusal\": 0.0, \"repeat\": 0.2261904761904762, \"empty\": 1}", Py.JsonDumps(s));
    }

    [Fact]
    public void Avatar_envelope_and_guess_match_python()
    {
        var env = Avatar.Envelope(AvatarTests.Wav([AvatarTests.Silence(0.05, 16000, 1), AvatarTests.Tone(0.3, 16000, 9000, 300, 1)], 16000, 1));
        Assert.Equal("[0.0, 0.0, 0.438, 0.803, 0.931, 0.976, 0.992, 0.997, 0.999, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0]", Py.JsonDumps(env));
        Assert.Equal("[0.104, 0.27, 0.51, 0.565, 0.524, 0.331, 0.012, 0.408, 0.728, 0.851, 0.715, 0.34, 0.167, 0.649, 0.95, 0.967, 0.692, 0.212, 0.319, 0.735, 0.0, 0.0, 0.0, 0.046, 0.352, 0.596, 0.633, 0.484, 0.253, 0.064, 0.422, 0.7, 0.789, 0.632, 0.255, 0.237, 0.69, 0.954, 0.935, 0.63]", Py.JsonDumps(Avatar.Guess(12, 3)));
    }
}
