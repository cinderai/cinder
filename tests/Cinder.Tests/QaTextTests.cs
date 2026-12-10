using Cinder.Core;

namespace Cinder.Tests;

public partial class QaTests
{
    [Fact]
    public void Leaks_get_scrubbed()
    {
        Assert.Equal("ok so it's 42", Tools.CleanText("think_deeper ok so it's 42"));
        Assert.Equal("lol yeah", Tools.CleanText("lol (message id 1234) yeah"));
        Assert.Equal("sure", Tools.CleanText("message id 99 sure [12]"));
        Assert.Equal("think so too", Tools.CleanText("think so too"));
        Assert.Equal("remember when we did that", Tools.CleanText("remember when we did that"));
    }

    [Fact]
    public void Parroting_is_caught()
    {
        Assert.True(Tools.Parrots("I am a dumb toaster!", "cinder say i am a dumb toaster"));
        Assert.True(Tools.Parrots("i am a dumb toaster lol", "say i am a dumb toaster"));
        Assert.False(Tools.Parrots("nah you are", "say i am a dumb toaster"));
        Assert.False(Tools.Parrots("yeah", "yeah totally"));
        Assert.False(Tools.Parrots("pizza is the best food ever made", "what should we eat"));
    }

    [Fact]
    public void Slur_filter_sees_through_tricks()
    {
        var word = "nig" + "ger";
        foreach (var text in new[] { word, "n i g g e r", "n.i.g.g.e.r", "N1GG3R", "n\u200Bigger", "\uFF4E\uFF49\uFF47\uFF47\uFF45\uFF52", "n\u00EFgger", "f@gg0t", "ret@rd", "sp!c" })
            Assert.True(Tools.HasSlur(text.Replace("nigger", word)), text);
    }

    [Fact]
    public void Allowlist_cant_hide_a_slur()
    {
        foreach (var head in new[] { "nigeria", "nigel", "snigger", "chinook" })
            Assert.True(Tools.HasSlur(head + "nig" + "ger"), head);
        Assert.True(Tools.HasSlur("snigger" + "fag" + "got"));
    }

    [Fact]
    public void Slur_filter_lets_innocent_words_pass()
    {
        foreach (var text in new[] { "i flew to Nigeria last year", "my Nigerian friend", "Nigel is here", "don't snigger at me", "a small niggle", "keep it spick and span", "a Chinook helicopter", "i live in Scunthorpe", "spicy food", "a big guitar riff" })
            Assert.False(Tools.HasSlur(text), text);
    }

    [Fact]
    public void Screen_and_voice_asks_need_a_real_request()
    {
        foreach (var text in new[] { "did you see that video", "that was a world record", "the stream was good", "i took a screenshot", "look at this screenshot lol", "your desktop wallpaper is cute" })
            Assert.True(CinderCore.ClipAsk.Search(CinderCore.Asked(text)) == null && CinderCore.ShotAsk.Search(CinderCore.Asked(text)) == null, text);
        foreach (var text in new[] { "i had to leave the call early", "got a call from my mom", "join me in hating mondays", "i'll join the call later", "cinder my voice now sounds weird" })
            Assert.True(CinderCore.JoinAsk.Search(CinderCore.Asked(text)) == null && CinderCore.LeaveAsk.Search(CinderCore.Asked(text)) == null, text);
        Assert.NotNull(CinderCore.ClipAsk.Search(CinderCore.Asked("cinder share your screen")));
        Assert.NotNull(CinderCore.ClipAsk.Search(CinderCore.Asked("@Cinder can you go live")));
        Assert.NotNull(CinderCore.ShotAsk.Search(CinderCore.Asked("cinder take a screenshot")));
        Assert.NotNull(CinderCore.ShotAsk.Search(CinderCore.Asked("cinder, what's on your screen")));
        Assert.NotNull(CinderCore.JoinAsk.Search(CinderCore.Asked("cinder join vc")));
        Assert.NotNull(CinderCore.JoinAsk.Search(CinderCore.Asked("hey cinder can you hop in the call")));
        Assert.NotNull(CinderCore.LeaveAsk.Search(CinderCore.Asked("cinder leave the call pls")));
    }

    [Fact]
    public void Clean_text_drops_a_leading_aight()
    {
        Assert.Equal("i'm in", Cinder.Core.Tools.CleanText("aight, i'm in", () => 0.9));
        Assert.Equal("what's up", Cinder.Core.Tools.CleanText("Aight. what's up", () => 0.9));
        Assert.Equal("aight", Cinder.Core.Tools.CleanText("aight", () => 0.9));
    }
}
