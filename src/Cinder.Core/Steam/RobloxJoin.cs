namespace Cinder.Core;

public enum JoinKind { Wait, Decline, Play, Done }

public sealed record JoinStep(JoinKind Kind, string Text, long X, long Y);

public static class RobloxJoin
{
    public const int MaxLooks = 10;
    public const double Gap = 4;

    static readonly string[] Popups =
    [
        "allow chat", "enable chat", "turn on chat", "chat with voice", "voice chat", "enable voice", "verify your age", "age check", "verify age",
        "camera access", "microphone", "parental", "enable microphone", "get verified",
    ];

    static readonly string[] Decline = ["not now", "no thanks", "maybe later", "skip", "decline", "cancel", "dismiss", "later", "don't allow", "deny"];

    static readonly string[] Loading = ["loading", "joining", "connecting", "starting", "please wait", "teleporting", "downloading"];

    static string Low(Row l) => l.Str("text").ToLowerInvariant().Trim();

    public static JoinStep Decide(IReadOnlyList<Row> lines)
    {
        var all = string.Join(" | ", lines.Select(Low));
        if (Popups.Any(all.Contains))
        {
            foreach (var word in Decline)
            {
                var hit = lines.FirstOrDefault(l => Low(l) == word || Low(l).StartsWith(word + " ", StringComparison.Ordinal) && Low(l).Length < 22);
                if (hit != null) return new JoinStep(JoinKind.Decline, hit.Str("text"), hit.Long("x"), hit.Long("y"));
            }
            return new JoinStep(JoinKind.Decline, "Escape", -1, -1);
        }
        if (Loading.Any(w => lines.Any(l => Low(l).StartsWith(w, StringComparison.Ordinal) && Low(l).Length < 40))) return new JoinStep(JoinKind.Wait, "loading", 0, 0);
        var play = lines.FirstOrDefault(l => Low(l) == "play");
        if (play != null) return new JoinStep(JoinKind.Play, "Play", play.Long("x"), play.Long("y"));
        return new JoinStep(JoinKind.Done, "", 0, 0);
    }

    static async Task<bool> Pop(Func<Task<PopupResult>> popup, List<string> log)
    {
        try
        {
            var r = await popup();
            if (r.Attempts > 0) log.Add("popup closer: " + r.Say);
            return r.Closed;
        }
        catch (Exception err) when (err is ValueError or DesktopError)
        {
            return false;
        }
    }

    public static async Task<List<string>> Drive(Func<Task<List<Row>>> look, Func<JoinStep, Task> act, Func<double, Task> sleep, Func<bool> stop, int looks = MaxLooks, Func<Task<PopupResult>>? popup = null)
    {
        var log = new List<string>();
        var quiet = 0;
        var plays = 0;
        if (popup != null && await Pop(popup, log)) await sleep(Gap);
        for (var i = 0; i < looks; i++)
        {
            if (stop()) return [.. log, "stopped"];
            var step = Decide(await look());
            switch (step.Kind)
            {
                case JoinKind.Done:
                    if (popup != null && await Pop(popup, log))
                    {
                        quiet = 0;
                        break;
                    }
                    if (++quiet >= 2) return [.. log, "nothing left to click"];
                    break;
                case JoinKind.Wait:
                    quiet = 0;
                    log.Add("waited for loading");
                    break;
                case JoinKind.Decline:
                    quiet = 0;
                    log.Add("declined a popup with " + step.Text);
                    await act(step);
                    break;
                case JoinKind.Play:
                    quiet = 0;
                    if (++plays > 3) return [.. log, "the Play button keeps showing up, stopping"];
                    log.Add("clicked Play");
                    await act(step);
                    break;
            }
            await sleep(Gap);
        }
        return [.. log, "ran out of looks, check the screen"];
    }
}

public sealed partial class Launchers
{
    public async Task<string> Join(string game)
    {
        if (!Enabled("roblox")) throw new ValueError("roblox is off right now, ned has to turn it on");
        if (SteamGuard.ControlOn) throw new ValueError(RemoteControl.Refusal);
        await Refresh();
        if (OtherKind != "roblox") throw new ValueError("roblox isn't open, use roblox_play first");
        var desktop = steam.Desktop;
        var log = await RobloxJoin.Drive(
            async () =>
            {
                if (await SteamGuard.Blocked() is { } login) throw new ValueError(login);
                return (await desktop.Capture()).Lines;
            },
            async step =>
            {
                if (SteamGuard.ControlOn) throw new ValueError(RemoteControl.Refusal);
                if (step.X < 0) await desktop.Xdo(["key", "Escape"]);
                else await desktop.Press(step.X, step.Y);
            },
            sleep,
            () => SteamGuard.ControlOn,
            popup: () => desktop.ClosePopup());
        var name = Py.Strip(game).Length > 0 ? Py.Strip(game) : Steam.NowPlaying.Length > 0 ? Steam.NowPlaying : "roblox";
        var notes = steam.Notes?.Read(name, "roblox") ?? "";
        return Py.F("join flow: %s.\nnow look at the screen. To play, start game_session with a goal.\nnotes for %s:\n%s", string.Join(", ", log), name, notes.Length > 0 ? notes : "none yet");
    }
}
