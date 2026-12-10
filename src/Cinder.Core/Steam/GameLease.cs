namespace Cinder.Core;

public sealed class GameLease(GpuManager gpu, Platform platform, string maintenance, Func<string?>? blocked = null, Func<double>? clock = null, int mb = GameLease.DefaultMb)
{
    public const string Slot = "game";
    public const int DefaultMb = 5000;
    public const double Grace = 240;
    public static readonly string[] Unload = ["image", "whisper", "vision"];

    public bool Held => gpu.Leases.ContainsKey(Slot);
    public double Since { get; private set; }
    public int Mb => mb;

    public async Task Take()
    {
        if (Held) return;
        if (platform.Files.Exists(maintenance)) throw new ValueError("she is being retrained right now, no games until it's done");
        if (blocked?.Invoke() is { } why) throw new ValueError(why);
        await gpu.Lease(Slot, mb, Unload);
        Since = (clock ?? platform.Clock.Time)();
    }

    public bool Give()
    {
        var gave = gpu.Unlease(Slot);
        if (gave) WarmKeeper.Current?.Kick("game ended");
        return gave;
    }

    public bool Expired() => Held && (clock ?? platform.Clock.Time)() - Since >= Grace;
}
