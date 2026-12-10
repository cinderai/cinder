using Cinder.Core;

namespace Cinder.Tests;

public partial class VoiceTests
{
    [Fact]
    public void Urgent()
    {
        Assert.True(Voice.Urgent("hey Cinder what"));
        Assert.True(Voice.Urgent("wait wait"));
        Assert.False(Voice.Urgent("i like waiting rooms"));
        Assert.False(Voice.Urgent("nice weather"));
    }

    [Fact]
    public void Speakable()
    {
        Func<long, string?> names = id => id == 5 ? "Mia" : null;
        Assert.Equal("hi Mia look link!", Voice.Speakable("**hi** <@5> look https://x.com/a \U0001F600!!!!", names));
        Assert.Equal("hey code no", Voice.Speakable("hey <@!9> `code` ~~no~~", names));
        Assert.Equal("", Voice.Speakable("\U0001F600\U0001F525 <:pog:123>"));
        Assert.Equal("quote head", Voice.Speakable("> quote\n# head"));
    }

    [Fact]
    public void Addressed()
    {
        Assert.True(Voice.Addressed("hey sinder you there", 999));
        Assert.True(Voice.Addressed("what time is it", 10));
        Assert.False(Voice.Addressed("what time is it", 13));
    }

    [Fact]
    public void Tags_stay_out_of_chat_and_turn_into_spoken_tags()
    {
        Assert.Equal("lmao no way.", Voice.Plain("lmao no [laugh] way [Giggle]."));
        Assert.Equal("[laugh] ok [laugh] fine", Voice.Speakable("*laughs* ok haha fine"));
        Assert.Equal("[giggle] [laugh] wow", Voice.Speakable("hehe [laugh][laugh] [sigh] [gasp] wow"));
        Assert.Equal("[laugh]", Voice.Speakable("[laugh]"));
    }

    [Fact]
    public void Sentences_send_a_short_first_part()
    {
        Assert.Equal(["Yeah. I think so.", "It was fine. Anyway."], Voice.Sentences("Yeah. I think so. It was fine. Anyway."));
        Assert.Equal(["No way that happened, really?", "Ok."], Voice.Sentences("No way that happened, really? Ok."));
        var longText = "Okay listen to me. " + string.Concat(Enumerable.Repeat("word ", 60)) + "end. More stuff here.";
        Assert.Equal(3, Voice.Sentences(longText).Count);
    }
}
