using Cinder.Core;

namespace Cinder.Tests;

public partial class DesktopTests
{
    [Fact]
    public void Screenshot_defaults_to_her_display()
    {
        var config = Config.Load("/nonexistent", new Dictionary<string, string>());
        Assert.True(config.ScreenDisplay == ":2" && config.DesktopDisplay == ":2");
        config = Config.Load("/nonexistent", new Dictionary<string, string> { ["DESKTOP_DISPLAY"] = ":5" });
        Assert.Equal(":5", config.ScreenDisplay);
        config = Config.Load("/nonexistent", new Dictionary<string, string> { ["DESKTOP_DISPLAY"] = ":5", ["SCREEN_DISPLAY"] = ":0" });
        Assert.Equal((":0", ":5"), (config.ScreenDisplay, config.DesktopDisplay));
    }
}
