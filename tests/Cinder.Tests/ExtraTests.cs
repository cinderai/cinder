using Cinder.Core;

namespace Cinder.Tests;

public partial class ExtraTests
{
    static long Talk(Memory m, long uid, string name, string text, long channel = 10) => m.LogMessage(channel, uid, name, text);

    [Fact]
    public void Log_recent_and_search()
    {
        using var m = new Memory(":memory:");
        Talk(m, 7, "mia", "pizza night was great");
        Talk(m, 8, "joe", "anyone up for games");
        Talk(m, 7, "mia", "pizza again?", channel: 11);
        Assert.Equal(["pizza night was great", "anyone up for games"], m.Recent(10).Select(r => r.Str("text")));
        Assert.Equal(2, m.Search("pizza").Count);
        Assert.Single(m.Search("pizza", channelId: 10));
        Assert.Empty(m.Search("pizza", channelId: 10, excludeIds: [1]));
        Assert.Empty(m.Search("!!!"));
    }

    [Fact]
    public void Env_file_quotes_and_comments()
    {
        var env = Path.GetTempFileName();
        try
        {
            File.WriteAllText(env, "# hi\nLOCAL_MODEL = \"m:1\"\nOWNER_ID='42'\nBAD LINE\nOLLAMA_URL=http://x:1///\nPING_HOURS=-1\n");
            var c = Config.Load(env, new Dictionary<string, string> { ["WEB_PORT"] = "nope" });
            Assert.Equal(("m:1", 42L, "http://x:1", 2.0, 8088), (c.LocalModel, c.OwnerId, c.OllamaUrl, c.PingHours, c.WebPort));
        }
        finally
        {
            File.Delete(env);
        }
    }
}
