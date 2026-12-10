using System.Text.Json.Nodes;

namespace Cinder.Core;

public static partial class Screen
{
    public const int MaxBytes = 8 * 1024 * 1024 - 200 * 1024;
    public const int MinSeconds = 3;
    public const int MaxSeconds = 15;
    public const string Scale = "scale='min(1280,iw)':-2";

    public static int ClampSeconds(object? value)
    {
        long n;
        try
        {
            n = Py.Int(Py.Float(value is JsonNode node ? PyJson.ToPlain(node) : value));
        }
        catch (Exception err) when (err is TypeError or ValueError)
        {
            n = 5;
        }
        return (int)Math.Max(MinSeconds, Math.Min(MaxSeconds, n));
    }

    public static string ScreenCommand(Memory memory, bool isOwner, string mode)
    {
        if (mode == "status") return Py.F("screen sharing is %s", memory.ScreenOn() ? "on" : "off");
        if (!isOwner) return "owner only sorry";
        if (mode != "on" && mode != "off") return "say on, off or status";
        memory.SetScreen(mode == "on");
        return Py.F("screen sharing %s", mode);
    }
}

public class ScreenError(string message) : PyError("ScreenError", message);

public abstract class Grabber : IScreen
{
    public virtual Task<byte[]> Shot(CancellationToken ct = default) => throw new PyError("NotImplementedError", "");

    public virtual Task<byte[]> Clip(int seconds, CancellationToken ct = default) => throw new PyError("NotImplementedError", "");
}

public class X11Grabber : Grabber
{
    readonly Platform platform;

    public X11Grabber(Platform platform, string display = ":2", string xauth = "", string ffmpeg = "ffmpeg")
    {
        this.platform = platform;
        Display = string.IsNullOrEmpty(display) ? ":2" : display;
        Xauth = xauth;
        Ffmpeg = ffmpeg;
    }

    public string Display { get; }
    public string Xauth { get; }
    public string Ffmpeg { get; }

    public Dictionary<string, string> Env()
    {
        var env = new Dictionary<string, string>(platform.Env.Values) { ["DISPLAY"] = Display };
        if (Xauth.Length > 0) env["XAUTHORITY"] = Xauth;
        return env;
    }

    public async Task Run(IReadOnlyList<string> args, double timeout, CancellationToken ct = default)
    {
        ProcessResult done;
        try
        {
            done = await platform.Processes.Run([Ffmpeg, "-y", "-loglevel", "error", .. args], timeout, env: Env(), ct: ct);
        }
        catch (PyTimeoutError)
        {
            throw new ScreenError("ffmpeg timed out");
        }
        if (done.Code != 0) throw new ScreenError(Py.F("ffmpeg failed: %s", Py.Slice(Py.DecodeUtf8Replace(done.Stderr), -200)));
    }

    async Task<byte[]> InTemp(string file, Func<string, Task> grab)
    {
        var folder = Directory.CreateTempSubdirectory("cinder-screen-").FullName;
        try
        {
            var path = Path.Combine(folder, file);
            await grab(path);
            return Read(path);
        }
        finally
        {
            platform.Files.RemoveTree(folder);
        }
    }

    public override Task<byte[]> Shot(CancellationToken ct = default) =>
        InTemp("shot.png", path => Run(["-f", "x11grab", "-i", Display, "-frames:v", "1", "-vf", Screen.Scale, path], 15, ct));

    public override Task<byte[]> Clip(int seconds, CancellationToken ct = default)
    {
        seconds = Screen.ClampSeconds(seconds);
        return InTemp("clip.mp4", path => Run(
            [
                "-f", "x11grab", "-framerate", "15", "-i", Display, "-t", Py.Str(seconds),
                "-vf", Screen.Scale, "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p",
                "-b:v", "3M", "-maxrate", "3M", "-bufsize", "6M", "-movflags", "+faststart",
                "-fs", Py.Str(Screen.MaxBytes), path,
            ],
            seconds + 20, ct));
    }

    public byte[] Read(string path)
    {
        if (!platform.Files.Exists(path)) throw new ScreenError("nothing was captured");
        var data = platform.Files.ReadBytes(path);
        if (data.Length == 0) throw new ScreenError("nothing was captured");
        return data;
    }
}
