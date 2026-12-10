using Cinder.Core;

namespace Cinder.Tests;

public partial class DashTests
{
    [Fact]
    public void Config_web()
    {
        var env = Path.GetTempFileName();
        try
        {
            File.WriteAllText(env, "");
            var c = Config.Load(env, new Dictionary<string, string>());
            Assert.Equal(("", 8088, "127.0.0.1", "/cinder"), (c.WebKey, c.WebPort, c.WebBind, c.BasePath));
            c = Config.Load(env, new Dictionary<string, string> { ["WEB_KEY"] = "s", ["WEB_PORT"] = "9000", ["WEB_BIND"] = "0.0.0.0", ["BASE_PATH"] = "" });
            Assert.Equal(("s", 9000, "0.0.0.0", ""), (c.WebKey, c.WebPort, c.WebBind, c.BasePath));
        }
        finally
        {
            File.Delete(env);
        }
    }
}
