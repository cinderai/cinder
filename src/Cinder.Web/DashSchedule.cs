using System.Globalization;
using Cinder.Core;

namespace Cinder.Web;

public partial class Dash
{
    public const string AutoKey = "train_auto";
    public const string HoursKey = "train_window_hours";
    public const string LastKey = "train_auto_last";
    public const string FailKey = "train_auto_fail";
    public const int DaysShown = 28;
    public const string MinHoursKey = "train_min_hours";
    public const string MinMessagesKey = "train_min_messages";

    public string? MaintenancePath { get; set; }
    public double SchedEvery { get; set; } = 300;
    public double VoiceEvery { get; set; } = 60;
    public Task? Scheduler { get; set; }
    public string SchedWhy { get; set; } = "not checked yet";

    public Dress MakeDress() => new(Memory, Live, Profile?.Account, Platform.Files, MaintenancePath ?? CinderCore.MaintenanceFile, s => Board.Log(s));

    long Bounded(string key, string env, long fallback, long low, long high)
    {
        foreach (var text in new[] { Memory.GetState(key), Platform.Env.Get(env, "") })
            if (long.TryParse(Py.Strip(text ?? ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= low && n <= high) return n;
        return fallback;
    }

    public long MinHours() => Bounded(MinHoursKey, "TRAIN_MIN_HOURS", TrainPlan.DefaultHours, 1, 720);

    public long MinMessages() => Bounded(MinMessagesKey, "TRAIN_MIN_MESSAGES", TrainPlan.DefaultMessages, 100, 1000000);

    public const double LearnedWeeks = 0.4;

    public TrainWindow DefaultWindow()
    {
        var parts = Platform.Env.Get("TRAIN_DEFAULT_WINDOW", "").Split('-');
        if (parts.Length == 2 && int.TryParse(Py.Strip(parts[0]), out var a) && int.TryParse(Py.Strip(parts[1]), out var b) && a is >= 0 and <= 23 && b is >= 0 and <= 24 && a != b % 24)
            return new TrainWindow(a, ((b % 24) - a + 24) % 24, Enumerable.Repeat(true, 7).ToArray());
        return new TrainWindow(3, 5, Enumerable.Repeat(true, 7).ToArray());
    }

    public TrainWindow QuietWindow(Rhythm rhythm) => rhythm.Weeks >= LearnedWeeks ? rhythm.Pick(TrainPlan.WindowHours(Memory), true) ?? DefaultWindow() : DefaultWindow();

    public Rhythm Learned(out DateTime now)
    {
        var usage = Memory.Usage;
        now = usage.Local(Clock());
        return Rhythm.Learn(usage.Rows(UsageStore.Keep, Clock()), now);
    }

    public async Task SchedLoop(CancellationToken ct)
    {
        var since = 0.0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Platform.Clock.Sleep(VoiceEvery, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try
            {
                CountVoice();
                since += VoiceEvery;
                if (since >= SchedEvery)
                {
                    since = 0;
                    await SchedTick();
                }
            }
            catch (Exception err) when (err is not OperationCanceledException)
            {
                Board.Log("training: schedule check failed: " + WebMod.Repr(err));
            }
        }
    }

    public void CountVoice()
    {
        if (Voice is not { Connected: true } voice || Live == null) return;
        if (Live.VoicePeople(voice.ChannelId ?? 0).Count > 0) Memory.Usage.Add(Use.VoiceMin, at: Clock());
    }

    public double? LastTalk()
    {
        var at = Memory.Sql.Scalar("SELECT MAX(ts) FROM messages WHERE is_bot=0");
        return at is null or DBNull ? null : Clock() - Convert.ToDouble(at);
    }

    public bool VoiceBusy() => Voice is { Connected: true } voice && Live != null && Live.VoicePeople(voice.ChannelId ?? 0).Count > 0;

    public (PlanIn Plan, TrainWindow? Window) Plan(bool sched = false)
    {
        var rhythm = Learned(out var now);
        var window = QuietWindow(rhythm);
        var open = Rhythm.Elapsed(window, now) != null;
        var calm = rhythm.Weeks < LearnedWeeks || rhythm.Profile()[now.Hour] <= rhythm.Median();
        var last = Memory.GetState(LastKey) is { } l && double.TryParse(l, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? Clock() - v : (double?)null;
        var state = TrainState();
        var since = Py.Truthy(state.Get("last_ts")) ? Py.Float(state.Get("last_ts")) : 0;
        var (_, count) = TrainGate.EnoughNew(Memory, since, 0);
        var need = (int)MinMessages();
        var path = MaintenancePath ?? CinderCore.MaintenanceFile;
        var foreign = Platform.Files.Exists(path) && !MakeDress().Active;
        var plan = new PlanIn(TrainPlan.AutoOn(Memory), BusyTraining(), open, foreign, last, LastTalk(), VoiceBusy(), count, need, MinHours(), Gpu?.Leased == true || Steam.Playing || SteamGuard.ControlOn || ScreenShare.Stage is { HerOn: true }, window.Label().Replace("every day ", ""), calm, now.ToString("HH:mm", CultureInfo.InvariantCulture), sched);
        return (plan, window);
    }

    public async Task<bool> SchedTick()
    {
        try
        {
            await WatchTick();
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            Board.Log("training: watch check failed: " + WebMod.Repr(err));
        }
        var usage = Memory.Usage;
        var at = TrainAt.Read(Memory);
        var nightly = at != null && IsNightly(at);
        var giveUp = nightly ? usage.Stamp(usage.Local(at!.At).Date.AddHours(6)) - at.At : TrainAt.GiveUp;
        if (at != null && TrainAt.Expired(at, Clock(), giveUp))
        {
            Board.Log(Py.F("training: scheduled start at %s gave up after %g hours of waiting", TrainAt.Text(usage, at), giveUp / 3600));
            if (nightly) await NightlyGaveUp();
            TrainAt.Roll(Memory, usage, at, Clock());
            at = null;
        }
        var sched = at != null && TrainAt.Due(at, Clock());
        var (plan, _) = Plan(sched);
        var (go, why) = TrainPlan.Decide(plan);
        SchedWhy = why;
        if (!go) return false;
        Memory.SetState(LastKey, Clock().ToString("R", CultureInfo.InvariantCulture));
        try
        {
            await StartRun(false, nightly && sched);
        }
        catch (Fail err)
        {
            Memory.SetState(FailKey, Clock().ToString("R", CultureInfo.InvariantCulture));
            if (err.PyStr.Contains("someone showed up")) Memory.DropState(LastKey);
            SchedWhy = err.PyStr;
            Board.Log("training: auto run didn't start: " + err.PyStr);
            return false;
        }
        SchedWhy = "running";
        if (sched && at != null) TrainAt.Roll(Memory, usage, at, Clock());
        Board.Log(sched ? "training: scheduled retrain started" : "training: auto retrain started");
        return true;
    }

    static string OutcomeOf(string action) => action["/training/".Length..] switch
    {
        "finished" => "promoted",
        "rejected-by-the-eval-gate" => "rejected",
        "cancelled" => "aborted",
        "skipped" or "nothing-to-train-on" or "another-run-holds-the-lock" => "skipped",
        _ => "failed",
    };

    public Task<Reply> TrainActivity(Req req)
    {
        var rhythm = Learned(out var now);
        var usage = Memory.Usage;
        var hours = TrainPlan.WindowHours(Memory);
        var quiet = rhythm.Learned || rhythm.Weeks > 0 ? rhythm.Pick(hours, true) : null;
        var minHours = MinHours();
        var busy = rhythm.Weeks > 0 ? rhythm.Pick(hours, false) : null;
        var rows = usage.Rows(DaysShown, Clock());
        var daily = Rhythm.Daily(rows, now, DaysShown);
        var today = DateOnly.FromDateTime(now);
        var runs = new List<Row>();
        double? lastRun = null;
        foreach (var r in Memory.AuditRows(2000))
        {
            var action = r.Str("action");
            if (!action.StartsWith("/training/", StringComparison.Ordinal)) continue;
            var ts = Py.Float(r.Get("ts"));
            if (lastRun == null || ts > lastRun) lastRun = ts;
            var age = today.DayNumber - DateOnly.FromDateTime(usage.Local(ts)).DayNumber;
            if (age < 0 || age >= DaysShown) continue;
            runs.Add(new Row { ["ts"] = ts, ["day"] = (long)(DaysShown - 1 - age), ["outcome"] = OutcomeOf(action) });
        }
        var auto = TrainPlan.AutoOn(Memory);
        double? next = null;
        var after = Memory.GetState(LastKey) is { } l && double.TryParse(l, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? usage.Local(v + minHours * 3600) : now;
        if (Rhythm.NextInside(QuietWindow(rhythm), now, after) is { } at) next = usage.Stamp(at);
        var heat = new List<object?>();
        for (var d = 0; d < 7; d++) heat.Add(Enumerable.Range(0, 24).Select(h => (object?)Math.Round(rhythm.Scores[d * 24 + h], 2)).ToList());
        var plan = Plan(TrainAt.Read(Memory) is { } due && TrainAt.Due(due, Clock()));
        double? eligible = plan.Plan.NewMessages >= plan.Plan.Need ? next : null;
        var nextText = next is { } n ? usage.Local(n).ToString("ddd HH:mm", CultureInfo.InvariantCulture) : null;
        var summary = quiet == null
            ? "still learning, no busy-hour data yet"
            : Py.F("learned from %s weeks, best training window %s (%s)%s, next auto run: %s, last run: %s", rhythm.Weeks.ToString("0.#", CultureInfo.InvariantCulture), quiet.Label(), usage.Zone.Id,
                rhythm.Learned ? "" : ", still learning", auto ? nextText ?? "none soon" : "auto is off", lastRun is { } lr ? usage.Local(lr).ToString("ddd MMM d HH:mm", CultureInfo.InvariantCulture) : "never");
        return Task.FromResult(Answer(new Row
        {
            ["tz"] = usage.Zone.Id,
            ["now"] = new Row { ["dow"] = (long)Rhythm.DayIndex(now), ["hour"] = (long)now.Hour, ["text"] = now.ToString("ddd HH:mm", CultureInfo.InvariantCulture) },
            ["weeks"] = rhythm.Weeks,
            ["learning"] = rhythm.Weeks < LearnedWeeks,
            ["heat"] = heat,
            ["profile"] = rhythm.Profile().Select(x => (object?)Math.Round(x, 2)).ToList(),
            ["quiet"] = Shape(quiet),
            ["busy"] = Shape(busy),
            ["daily"] = daily.Select(x => (object?)(long)x).ToList(),
            ["from"] = today.AddDays(1 - DaysShown).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["runs"] = runs,
            ["auto"] = auto,
            ["window_hours"] = (long)hours,
            ["next_run"] = next,
            ["next_text"] = nextText,
            ["last_run"] = lastRun,
            ["why"] = SchedWhy,
            ["next_eligible"] = eligible,
            ["next_eligible_text"] = eligible is { } el ? usage.Local(el).ToString("ddd HH:mm", CultureInfo.InvariantCulture) : null,
            ["next_reason"] = TrainPlan.NextReason(plan.Plan),
            ["train_at"] = AtInfo()["train_at"],
            ["train_at_daily"] = AtInfo()["train_at_daily"],
            ["next_start_text"] = AtInfo()["next_start_text"],
            ["hours_since"] = plan.Plan.SinceLast is { } hs ? Math.Round(hs / 3600, 1) : null,
            ["hours_needed"] = minHours,
            ["new_messages"] = (long)plan.Plan.NewMessages,
            ["messages_needed"] = (long)plan.Plan.Need,
            ["min_hours"] = minHours,
            ["min_messages"] = (long)plan.Plan.Need,
            ["summary"] = summary,
            ["dressed"] = MakeDress().Active,
            ["plan"] = TrainPlan.Decide(plan.Plan).Why,
        }));
    }

    public Row AtInfo()
    {
        var at = TrainAt.Read(Memory);
        if (at == null) return new Row { ["train_at"] = null, ["train_at_daily"] = false, ["next_start_text"] = null };
        var text = TrainAt.Text(Memory.Usage, at);
        if (TrainAt.Due(at, Clock())) text += ", waiting: " + SchedWhy;
        return new Row { ["train_at"] = at.At, ["train_at_daily"] = at.Daily, ["next_start_text"] = text };
    }

    static Row? Shape(TrainWindow? w) => w == null ? null : new Row { ["start"] = (long)w.Start, ["hours"] = (long)w.Hours, ["days"] = w.Days.Select(d => (object?)d).ToList(), ["label"] = w.Label() };

    static long? Whole(System.Text.Json.Nodes.JsonObject data, string key, long low, long high)
    {
        if (data[key] == null) return null;
        long n;
        try
        {
            n = Py.Int(PyJson.ToPlain(data[key]));
        }
        catch (Exception e) when (e is TypeError or ValueError)
        {
            throw new Fail(400, key + " must be a number");
        }
        if (n < low || n > high) throw new Fail(400, Py.F("%s has to be %d to %d", key, low, high));
        return n;
    }

    public Task<Reply> TrainSettingsSet(Req req)
    {
        var data = Body(req);
        if (data["auto"] != null)
        {
            if (data["auto"] is not System.Text.Json.Nodes.JsonValue v || !v.TryGetValue<bool>(out var on)) throw new Fail(400, "auto must be true or false");
            Memory.SetState(AutoKey, on ? "1" : "0");
        }
        ApplyAt(data);
        ApplyNightly(data);
        var hours = Whole(data, "hours", 1, 12);
        var minHours = Whole(data, "min_hours", 1, 720);
        var minMessages = Whole(data, "min_messages", 100, 1000000);
        if (hours is { } h) Memory.SetState(HoursKey, h);
        if (minHours is { } mh) Memory.SetState(MinHoursKey, mh);
        if (minMessages is { } mm) Memory.SetState(MinMessagesKey, mm);
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["auto"] = TrainPlan.AutoOn(Memory), ["window_hours"] = (long)TrainPlan.WindowHours(Memory), ["min_hours"] = MinHours(), ["min_messages"] = MinMessages(), ["train_at"] = AtInfo()["train_at"], ["train_at_daily"] = AtInfo()["train_at_daily"], ["next_start_text"] = AtInfo()["next_start_text"], ["nightly"] = NightlyOn() }));
    }

    void ApplyAt(System.Text.Json.Nodes.JsonObject data)
    {
        var usage = Memory.Usage;
        var current = TrainAt.Read(Memory);
        bool? daily = null;
        if (data["daily"] != null)
        {
            if (data["daily"] is not System.Text.Json.Nodes.JsonValue dv || !dv.TryGetValue<bool>(out var d)) throw new Fail(400, "daily must be true or false");
            daily = d;
        }
        if (data.ContainsKey("at"))
        {
            if (data["at"] == null)
            {
                TrainAt.Clear(Memory);
                return;
            }
            if (data["at"] is not System.Text.Json.Nodes.JsonValue av || !av.TryGetValue<string>(out var text)) throw new Fail(400, "at must be a time like 01:00 or null");
            try
            {
                var (when, time) = TrainAt.Parse(usage, text, Clock());
                TrainAt.Write(Memory, new AtState(when, daily ?? false, time));
            }
            catch (ArgumentException e)
            {
                throw new Fail(400, e.Message);
            }
            return;
        }
        if (daily is { } flag)
        {
            if (current == null) throw new Fail(400, "daily needs a time, send at too");
            TrainAt.Write(Memory, current with { Daily = flag });
        }
    }
}
