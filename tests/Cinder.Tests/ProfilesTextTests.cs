using Cinder.Core;

namespace Cinder.Tests;

public partial class ProfilesTests
{
    [Fact]
    public void Profile_text_must_be_clean_static()
    {
        foreach (var bad in new[] { "watching penis", "sexy cat", "nsfw girl" })
            Assert.Throws<ValueError>(() => Profiles.CheckText(bad));
        Assert.Equal("playing minecraft", Profiles.CheckText("playing minecraft"));
    }
}
