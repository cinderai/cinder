using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Tests;

public class AudioVectorTests
{
    static JsonArray Cases() => (JsonArray)PyJson.Loads(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "vectors", "audio.json")))!;

    static string Sha(byte[] b) => Py.Sha256Hex(b);

    [Fact]
    public void Audioop_matches_python()
    {
        var n = 0;
        foreach (var c in Cases().Cast<JsonObject>())
        {
            var data = Convert.FromHexString((string)c["data"]!);
            var at = Py.F("case %d len %d", n++, data.Length);
            Assert.True(Vectors.L(c["rms"]) == Audio.Rms(data, 2), at + " rms");
            Assert.True(Vectors.L(c["max"]) == Audio.MaxAbs(data, 2), at + " max");
            if (data.Length % 4 != 0) continue;
            var mono = Audio.ToMono(data, 2, 0.5, 0.5);
            Assert.True((string)c["mono"]! == Sha(mono), at + " mono");
            Assert.True((string)c["lr"]! == Sha(Audio.ToMono(data, 2, 0.7, 0.4)), at + " lr");
            var (rate, state) = Audio.RateCv(mono, 2, 1, 48000, 16000, null);
            Assert.True(Vectors.L(c["ratecv_len"]) == rate.Length, at + " ratecv len");
            Assert.True((string)c["ratecv"]! == Sha(rate), at + " ratecv");
            var want = (JsonArray)c["state"]!;
            Assert.True(Vectors.L(want[0]) == state.D, at + " state d");
            Assert.True(Vectors.L(want[1]![0]![0]) == state.Samples[0][0] && Vectors.L(want[1]![0]![1]) == state.Samples[0][1], at + " state samples");
            Assert.True((string)c["ratecv2"]! == Sha(Audio.RateCv(data, 2, 2, 48000, 22050, null).Data), at + " ratecv2");
            Assert.True((string)c["mul"]! == Sha(Audio.Mul(data, 2, Vectors.D(c["factor"]))), at + " mul");
            Assert.True((string)c["wav"]! == Sha(Voice.ToWav(data)), at + " wav");
        }
    }
}
