using Cinder.Core;
using Xunit;

namespace Cinder.Tests;

public class ActiveModelTests
{
    [Fact]
    public void Client_switches_model_and_ignores_empty()
    {
        var chat = new OllamaClient("http://x", "base:8b");
        chat.UseModel("cinder-2026-12-06-170843");
        Assert.Equal("cinder-2026-12-06-170843", chat.Model);
        chat.UseModel("");
        Assert.Equal("cinder-2026-12-06-170843", chat.Model);
    }

    [Fact]
    public void Newest_promoted_model_wins_over_the_base()
    {
        var dir = Path.Join(Path.GetTempPath(), "am" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var state = new TrainState(dir);
            Assert.Equal("base:8b", state.Active("base:8b"));
            state.Promote("cinder-a");
            state.Promote("cinder-b");
            Assert.Equal("cinder-b", new TrainState(dir).Active("base:8b"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
