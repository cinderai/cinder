using Cinder.Core;

namespace Cinder.Tests;

public partial class MentionsTests
{
    static MemberNames Member(long id, string name, string? display = null, bool bot = false) => new(id, display ?? name, name, null, bot);

    static readonly MemberNames[] Members = [Member(1, "nedusername", "ned"), Member(2, "knot"), Member(3, "quillpen", "Quill Pen"), Member(9, "helper", bot: true)];

    [Fact]
    public void Names_become_mentions() => Assert.Equal("<@1> yo and <@2> hi", Mentions.Resolve("@ned yo and @Knot hi", Members));

    [Fact]
    public void First_word_and_username_match() => Assert.Equal("<@3> lol <@1>", Mentions.Resolve("@quill lol @nedusername", Members));

    [Fact]
    public void Unknown_bots_and_existing_mentions_stay() =>
        Assert.Equal("@nobody @helper <@1> a@b.com", Mentions.Resolve("@nobody @helper <@1> a@b.com", Members));
}
