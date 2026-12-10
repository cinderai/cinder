using System.Text.Json.Nodes;
using Cinder.Core;
using SkiaSharp;

namespace Cinder.Web;

public static class ActivityDev
{
    sealed class Members : IActivityAuth
    {
        public bool Ready => false;

        public Task<string> Exchange(string code) => throw new ActivityError(503, "dev mode only takes mock logins");

        public Task<(string Id, string Name)> Me(string access) => throw new ActivityError(503, "dev mode only takes mock logins");

        public Task<string?> Member(string uid) => Task.FromResult(uid == "666" ? null : "tester " + uid);
    }

    static int n;

    static Task<byte[]> Frame()
    {
        n++;
        using var bmp = new SKBitmap(640, 360);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(new SKColor(24, 26, 32));
            using var box = new SKPaint { Color = new SKColor(230, 120, 60) };
            var x = 40 + n * 23 % 520;
            canvas.DrawRect(x, 140, 80, 80, box);
            using var font = new SKFont { Size = 20 };
            using var ink = new SKPaint { Color = new SKColor(230, 230, 240) };
            canvas.DrawText("fake desktop " + DateTime.Now.ToString("HH:mm:ss"), 20, 36, font, ink);
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Jpeg, 70);
        return Task.FromResult(data.ToArray());
    }

    static async Task Talk(Platform platform, CancellationToken ct)
    {
        string[] lines = ["hey chat, can you see me", "this is the dev stage, nothing real here", "[giggle] okay that's enough testing"];
        for (var i = 0; !ct.IsCancellationRequested; i++)
        {
            await platform.Clock.Sleep(6, ct);
            var text = lines[i % lines.Length];
            var size = Avatar.PlainLen(text);
            Avatar.Bus.Spoke(text);
            Avatar.Bus.Publish(new JsonObject
            {
                ["type"] = "speak",
                ["text_len"] = size,
                ["emotion"] = Avatar.Feel(text).Face,
                ["env"] = PyJson.FromPlain(Avatar.Guess(size)),
                ["start_ms"] = Avatar.NowMs() + 200,
            });
        }
    }

    public static async Task Run(Platform platform, EventLoop loop, int port, string folder)
    {
        var memory = new Memory(":memory:", platform.Clock, platform.Random);
        memory.SetState(Stage.OwnerKey, "1");
        memory.SetState(Stage.LiveKey, "1");
        memory.SetState("mood", "curious");
        var env = new Dictionary<string, string> { ["ACTIVITY_DEV"] = "1" };
        IReadOnlyList<string> windows = ["mousepad.Mousepad cinder notes.txt - Mousepad"];
        var stage = new Stage(memory, Frame, () => Task.FromResult(windows), platform.Clock.Monotonic, env: env);
        var config = new Config { DiscordClientId = "0" };
        var act = new Activity(memory, config, platform, stage: stage, auth: new Members(), doing: () => Task.FromResult("testing the dev stage"), env: env);
        var app = new Router();
        ActivityRoutes.Mount(app, act, () => folder, platform);
        var server = await Kestrel.Start(app, "127.0.0.1", port, loop);
        platform.Out.Print(Py.F("activity dev stage on http://127.0.0.1:%d/activity/?mock=1 (selftest: /activity/selftest?mock=1)", port));
        await Talk(platform, CancellationToken.None);
        await server.DisposeAsync();
    }
}
