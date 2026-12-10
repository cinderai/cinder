using Cinder.Core;
using Xunit;

namespace Cinder.Tests;

public class ConfigPrintTests
{
    [Fact]
    public void Printing_the_config_never_shows_a_key()
    {
        var config = new Config { DiscordToken = "tok-secret-1", DeepseekApiKey = "key-secret-2", WebKey = "web-secret-3" };
        var text = config.ToString();
        Assert.DoesNotContain("secret", text);
    }
}
