using Cinder.Core;

namespace Cinder.Tests;

public partial class ToolsTests
{
    [Fact]
    public void One_paragraph_and_hardly_any_emoji()
    {
        Assert.Equal("sup", Tools.CleanText("sup \U0001F43E\n\nkeys? \U0001F43E\n\ncool \U0001F43E", () => 0.9));
        Assert.Equal("lol no \U0001F638", Tools.CleanText("lol no \U0001F638", () => 0.1));
        Assert.Equal("lol no", Tools.CleanText("lol no \U0001F638", () => 0.9));
    }
}
