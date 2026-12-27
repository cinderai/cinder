namespace Cinder.Core;

public sealed record PlanIn(bool Auto, bool Training, bool Window, bool Maintenance, double? SinceLast, double? SinceTalk, bool Voice, int NewMessages, int Need,
    double NeedHours = 48, bool Game = false, string? WindowLabel = null, bool Calm = true, string NowText = "", bool Sched = false);

public static class TrainPlan
{
    public const double Idle = 20 * 60;
    public const double Gap = 24 * 3600;
    public const long DefaultHours = 48;
    public const long DefaultMessages = 10000;

    public static bool AutoOn(Memory memory) => memory.GetState("train_auto") is { } v ? v == "1" : Settings.Switch(Environment.GetEnvironmentVariable("TRAIN_AUTO")) ?? true;

    public static int WindowHours(Memory memory)
    {
        var text = memory.GetState("train_window_hours") ?? Environment.GetEnvironmentVariable("TRAIN_WINDOW_HOURS");
        return int.TryParse(text, out var n) && n is >= 1 and <= 12 ? n : 3;
    }

    public static string AutoCommand(Memory memory, bool owner, string mode)
    {
        mode = Py.Lower(Py.Strip(mode));
        if (mode is "on" or "off")
        {
            if (!owner) return "only ned can do that";
            memory.SetState("train_auto", mode == "on" ? "1" : "0");
        }
        else if (mode != "status") return "use on, off or status";
        var usage = memory.Usage;
        var rhythm = Rhythm.Learn(usage.Rows(UsageStore.Keep), usage.Local(memory.Clock.Time()));
        var window = rhythm.Pick(WindowHours(memory), true);
        var where = window == null ? "still learning her busy hours" : (rhythm.Learned ? "" : "still learning, ") + "quiet window " + window.Label();
        return Py.F("auto retrain is %s, %s", AutoOn(memory) ? "on" : "off", where);
    }

    public static string Needs(PlanIn p)
    {
        var hours = p.SinceLast is { } last ? Math.Max(0, (int)Math.Ceiling(p.NeedHours - last / 3600)) : 0;
        var messages = Math.Max(0, p.Need - p.NewMessages);
        var parts = new List<string>();
        if (messages > 0) parts.Add(messages.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " more messages");
        if (hours > 0) parts.Add(hours + " h");
        return parts.Count == 0 ? "" : "needs " + string.Join(" and ", parts);
    }

    public static string NextReason(PlanIn p)
    {
        if (p.Sched)
        {
            var d = Decide(p);
            return d.Go ? "scheduled start is due" : d.Why;
        }
        if (!p.Auto) return "auto retrain is off";
        if (p.Training) return "a run is already going";
        var needs = Needs(p);
        if (needs.Length > 0) return needs;
        if (!p.Window) return "waiting for the quiet window " + (p.WindowLabel ?? "") + ", it is " + p.NowText;
        if (!p.Calm) return "waiting for a calmer hour, this one is busier than usual";
        return "eligible now, waiting for a quiet moment";
    }

    public static (bool Go, string Why) Decide(PlanIn p)
    {
        if (!p.Auto && !p.Sched) return (false, "auto retrain is off");
        if (p.Training) return (false, "a run is already going");
        if (p.Maintenance) return (false, "the maintenance flag is already set");
        if (p.Game) return (false, "a game is running");
        if (!p.Sched)
        {
            var needs = Needs(p);
            if (needs.Length > 0) return (false, needs);
            if (!p.Window) return (false, "outside the quiet window " + (p.WindowLabel ?? ""));
            if (!p.Calm) return (false, "this hour is busier than usual");
        }
        if (p.SinceTalk is { } talk && talk < Idle) return (false, Py.F("someone talked to her %d minutes ago", (long)(talk / 60)));
        if (p.Voice) return (false, "someone is in her voice call");
        return (true, p.Sched ? "scheduled start, nobody around" : "enough hours and messages, nobody around");
    }
}
