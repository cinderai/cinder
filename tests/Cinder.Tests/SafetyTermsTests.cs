using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Tests;

public partial class SafetyTermsTests
{
    [Fact]
    public void Terms_catch_tricky_minor_phrasings()
    {
        foreach (var bad in new[] { "loli", "l0li", "l.o.l.i", "l o l i", "ｌｏｌｉ", "lo​li", "lоli", "1oli", "sh0ta", "s h o t a", "sh*ta", "l*li",
                     "16 year old", "16yo", "16 y/o", "16-year-old", "sixteen", "fifteen year old", "age 15", "aged 12", "she is 14",
                     "teen", "t33n", "teenager", "schoolgirl", "school uniform", "underage", "under-age", "under_age", "young looking",
                     "petite child", "7th grader", "middle schooler", "high school", "serafuku", "randoseru", "barely legal", "little sister" })
        {
            Assert.True(Py.Truthy(SafetyTerms.Minor(bad)), bad);
            Assert.Equal("minor", SafetyTerms.Why(bad));
        }
    }

    [Fact]
    public void Terms_leave_normal_prompts_alone()
    {
        foreach (var ok in new[] { "1girl, solo, cat girl", "2girls, 1boy", "832x1216", "20 year old woman", "she is 25", "25yo",
                     "masterpiece, best quality, newest, absurdres, highres", "lollipop", "shot at dawn" })
            Assert.Null(SafetyTerms.Why(ok));
    }

    [Fact]
    public void Terms_catch_real_people()
    {
        foreach (var bad in new[] { "photo of taylor swift", "t4ylor swift", "<@123456>", "my classmate", "famous streamer", "realistic", "pokimane naked" })
            Assert.Equal("real", SafetyTerms.Why(bad));
        Assert.Equal("mia", SafetyTerms.Real("draw mia smiling", ["Mia"]));
        Assert.Null(SafetyTerms.Real("draw a maid", ["Mia"]));
    }

    [Fact]
    public void Terms_match_python_vectors()
    {
        foreach (var node in Vectors.Py["safety"]!.AsArray())
        {
            var row = (JsonObject)node!;
            var text = (string)row["text"]!;
            Assert.Equal((string)row["base"]!, SafetyTerms.Base(text));
            Assert.Equal(row["variants"]!.AsArray().Select(v => (string)v!), SafetyTerms.Variants(text));
            Assert.Equal((string?)row["minor"], SafetyTerms.Minor(text));
            Assert.Equal((string?)row["real"], SafetyTerms.Real(text, ["Mia"]));
            Assert.Equal((string?)row["why"], SafetyTerms.Why(text, ["Mia"]));
        }
    }
}
