namespace Cinder.Core;

public sealed class FastKit
{
    public required Perception Perception { get; init; }
    public required string ProfilesDir { get; init; }
    public required Func<Frame?> Latest { get; init; }

    static int Env(string name, int fallback) => int.TryParse(Environment.GetEnvironmentVariable(name), out var v) && v > 0 ? v : fallback;

    public static FastKit Make(Platform platform, Desktop desktop, Func<byte[], string, CancellationToken, Task<string>> describe, string dataDir)
    {
        var width = Math.Clamp(Env("CAPTURE_W", 640), 320, 1280) / 2 * 2;
        var height = width * 9 / 16 / 2 * 2;
        var fps = Math.Clamp(Env("CAPTURE_FPS", 15), 1, 30);
        var buffer = new FrameBuffer(platform.Clock.Monotonic, fps) { Blocker = () => SteamGuard.IsOpen };
        var feed = new FrameFeed(buffer, f => new FfmpegSource(desktop.Runner, width, height, f), platform.Clock, SteamGuard.Blocked, 20, fps);
        var vision = new VisionQueue(describe, platform.Clock);
        var env = desktop.Runner.Env();
        async Task<byte[]> Grab(Roi roi)
        {
            if (SteamGuard.IsOpen) throw new DesktopError("capture is paused");
            var (sw, sh) = await desktop.ScreenSize();
            var x = (int)(roi.X0 * sw);
            var y = (int)(roi.Y0 * sh);
            var w = Math.Max(16, (int)((roi.X1 - roi.X0) * sw) / 2 * 2);
            var h = Math.Max(16, (int)((roi.Y1 - roi.Y0) * sh) / 2 * 2);
            var done = await platform.Processes.Run(["ffmpeg", "-loglevel", "error", "-f", "x11grab", "-draw_mouse", "0", "-video_size", $"{w}x{h}", "-i", $"{desktop.Runner.Display}+{x},{y}", "-frames:v", "1", "-f", "image2pipe", "-vcodec", "png", "pipe:1"], 10, env: env);
            if (done.Code != 0 || done.Stdout.Length == 0) throw new DesktopError("region grab failed");
            return done.Stdout;
        }
        async Task<string> Tsv(byte[] png)
        {
            var done = await platform.Processes.Run(["tesseract", "stdin", "stdout", "--psm", "6", "tsv"], 20, stdin: png);
            return done.Code == 0 ? Py.DecodeUtf8Replace(done.Stdout) : "";
        }
        var ocr = new Ocr(Grab, Tsv, platform.Clock);
        var opts = new PerceptionOptions { StaleS = Env("FRAME_STALE_MS", 1500) / 1000.0, Edge = Env("VISION_EDGE", 704) };
        var perception = new Perception(feed, vision, ocr, async () => (await desktop.WindowList()).Select(w => w.Str("title")).Where(t => t.Length > 0 && t != "Desktop" && !t.StartsWith("xfce4-")).ToList(), desktop.Focused, platform.Clock, opts);
        var folder = Environment.GetEnvironmentVariable("GAME_PROFILES") is { Length: > 0 } custom ? custom : Path.Join(dataDir, "game_profiles");
        return new FastKit { Perception = perception, ProfilesDir = folder, Latest = () => buffer.Latest() };
    }
}
