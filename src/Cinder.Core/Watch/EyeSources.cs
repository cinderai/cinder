namespace Cinder.Core;

public interface IEyeSource
{
    string Name { get; }

    bool Screen => false;

    Task<byte[]> Grab(CancellationToken ct = default);
}

public sealed class EyeScreenSource(IScreen screen, string name = "desktop") : IEyeSource
{
    public string Name => name;

    public bool Screen => true;

    public Task<byte[]> Grab(CancellationToken ct = default) => screen.Shot(ct);
}

public sealed class EyeCommandSource(Platform platform, string name, string input, bool device, string ffmpeg = "ffmpeg") : IEyeSource
{
    public string Name => name;

    public async Task<byte[]> Grab(CancellationToken ct = default)
    {
        var args = new List<string> { ffmpeg, "-y", "-loglevel", "error" };
        if (device) args.AddRange(["-f", "video4linux2"]);
        else args.AddRange(["-rw_timeout", "8000000"]);
        args.AddRange(["-i", input, "-frames:v", "1", "-vf", Screen.Scale, "-f", "image2pipe", "-vcodec", "mjpeg", "-"]);
        var done = await platform.Processes.Run(args, 12, ct: ct);
        if (done.Code != 0 || done.Stdout.Length == 0) throw new ScreenError("source gave no frame");
        return done.Stdout;
    }
}

public static class EyeSources
{
    public const int MaxSources = 4;

    public static List<IEyeSource> Parse(string spec, IScreen? desktop, Platform platform)
    {
        var found = new List<IEyeSource>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in (string.IsNullOrWhiteSpace(spec) ? "desktop" : spec).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (found.Count >= MaxSources) break;
            IEyeSource? one = null;
            if (raw == "desktop") one = desktop == null ? null : new EyeScreenSource(desktop);
            else if (raw.StartsWith("cam:", StringComparison.Ordinal) && raw.Length > 4)
            {
                var path = raw[4..];
                if (path.StartsWith("/dev/", StringComparison.Ordinal) && !path.Contains("..", StringComparison.Ordinal)) one = new EyeCommandSource(platform, "cam:" + path, path, true);
                else if (IsSnapshot(path)) one = new EyeCommandSource(platform, "cam:" + Label(path), path, false);
            }
            if (one != null && seen.Add(one.Name)) found.Add(one);
        }
        if (found.Count == 0 && desktop != null) found.Add(new EyeScreenSource(desktop));
        return found;
    }

    public static bool IsSnapshot(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "rtsp" && u.Host.Length > 0 && u.UserInfo.Length == 0;

    public static string Label(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host + u.AbsolutePath : "url";
}
