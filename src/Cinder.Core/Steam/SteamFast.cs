using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public sealed partial class Steam
{
    static readonly Regex ProfileName = new(@"^[a-z0-9_]{1,30}$", RegexOptions.Compiled);

    public IReadOnlyList<string> ProfileNames()
    {
        if (Fast == null || !Directory.Exists(Fast.ProfilesDir)) return [];
        return Directory.GetFiles(Fast.ProfilesDir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Where(n => ProfileName.IsMatch(n)).Order().ToList();
    }

    async Task<GameProfile> FastProfile(string name)
    {
        if (!ProfileName.IsMatch(name)) throw new ValueError("profile names are lowercase letters, digits and _");
        var path = Path.Join(Fast!.ProfilesDir, name + ".json");
        if (!File.Exists(path)) throw new ValueError(Py.F("no profile called %s, there is: %s", name, string.Join(", ", ProfileNames())));
        var prof = GameProfiles.Load(path, Launchers.Chatty);
        var focus = await Desktop.Focused();
        if (!Regex.IsMatch(focus, prof.Title, RegexOptions.IgnoreCase)) throw new ValueError(Py.F("the %s profile wants a window like \"%s\" in front, but I see \"%s\"", prof.Name, prof.Title, Desktop.Short(focus, 40)));
        return prof;
    }

    Action StartFast(GameSession session, GameProfile prof, GameDeps deps)
    {
        var fast = Fast!;
        var feed = fast.Perception.Feed;
        feed.SetFps(prof.CaptureFps);
        var lease = feed.Acquire();
        var focus = new FocusWatch(Desktop.Focused, FastClock ?? platform.Clock);
        var input = NewInput?.Invoke() ?? new XdoInput(Desktop.Runner, Launchers.Chatty);
        var buffer = fast.Perception.Feed.Buffer;
        var runner = new ReflexRunner(prof, () =>
        {
            var f = buffer.Latest();
            return new ReflexView(f, buffer.Prior(), f == null ? 0 : buffer.AgeOf(f));
        }, focus.Latest, input, FastRandom);
        Reflex = runner;
        session.Step = 3.5;
        session.OnCancel = why => runner.Stop(why);
        var cts = new CancellationTokenSource();
        _ = Aio.Spawn(() => focus.Run(cts.Token));
        _ = Aio.Spawn(() => runner.Run(FastClock ?? platform.Clock, cts.Token));
        var rules = Director.Rules(prof);
        var baseReason = deps.Reason;
        deps.Reason = async () =>
        {
            if (runner.Stopped) return "the reflex runner stopped: " + runner.StopReason;
            return await baseReason();
        };
        deps.Think = async (goal, scene) =>
        {
            for (var waited = 0; waited < 15 && Agent.Active > 0; waited++) await sleep(2);
            if (Decide == null) return "{}";
            var messages = new List<JsonObject>
            {
                new() { ["role"] = "system", ["content"] = rules },
                new() { ["role"] = "user", ["content"] = Py.F("goal: %s\n%s\n%s", goal, Director.State(runner), scene) },
            };
            var reply = await Decide(messages);
            if (Director.Parse(reply) is { } d) Director.Apply(runner, d);
            return reply;
        };
        deps.Act = _ => Task.CompletedTask;
        return () =>
        {
            runner.Stop("session ended");
            cts.Cancel();
            lease.Dispose();
            feed.SetFps(feed.DefaultFps);
            (input as IDisposable)?.Dispose();
            if (ReferenceEquals(Reflex, runner)) Reflex = null;
        };
    }
}
