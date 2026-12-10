using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed class SelfStatus(Memory memory, Profile profile, Func<bool> connected, Func<string>? game = null, IRandom? rng = null, Action<string>? log = null, Func<bool>? hold = null)
{
    public static readonly PyRegex Trigger = Py.Re(@"\b(activity|wyd|what(?:'?s|\s+are|\s+r|\s+is)?\s+(?:you|u|ya|cinder)\s+(?:up\s+to|doing|playing|watching))\b", PyReFlags.I);
    public const string OnKey = "self_status_on";
    public const string ManualKey = "status_manual_ts";
    const string AutoKey = "status_auto_ts";
    const string SigKey = "status_auto_sig";
    public const double Every = 1200;
    public const double HandHold = 1800;
    public const double TickSeconds = 60;
    public const int LineMax = 60;

    readonly Func<string> playing = game ?? (() => Steam.NowPlaying);
    CancellationTokenSource? stopping;
    Task? runner;

    public static bool On(Memory memory) => memory.GetState(OnKey) != "0";

    public static string Command(Memory memory, bool owner, string mode) => WebTools.SwitchCommand(memory, OnKey, "auto status", owner, Py.Lower(Py.Strip(mode)));

    double Stamp(string key) => double.TryParse(memory.GetState(key), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : double.NegativeInfinity;

    public async Task<string?> Tick()
    {
        if (!On(memory) || Dress.IsOn(memory) || !connected() || profile.Account == null || hold?.Invoke() == true) return null;
        var now = profile.Now();
        if (now - Stamp(ManualKey) < HandHold || now - Stamp(AutoKey) < Every) return null;
        var r = rng ?? Rng.Global;
        var state = Life.Refresh(Life.Load(memory, now, r), now, r);
        Life.Save(memory, state);
        var g = playing();
        var part = Life.Daypart(now).Name;
        var activity = state["activity"] is { } a ? Py.Str(PyJson.ToPlain(a)) : "";
        var show = (JsonObject)state["show"]!;
        var life = (JsonObject)state["game"]!;
        var sig = g.Length > 0 ? "steam|" + g : Py.F("%s|%s|%d|%d", activity, part, Life.L(show["ep"]), Life.L(life["level"]));
        if (sig == memory.GetState(SigKey)) return null;
        var line = Line(sig, g, activity, part, state);
        try
        {
            await profile.Account.Presence("custom", line);
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            log?.Invoke("self status: changing her status failed: " + Errs.Repr(err));
            return null;
        }
        memory.SetState("status_kind", "custom");
        memory.SetState("status_text", line);
        memory.SetState(AutoKey, Py.Str(now));
        memory.SetState(SigKey, sig);
        return line;
    }

    static int Seed(string text)
    {
        uint h = 2166136261;
        foreach (var c in text) h = (h ^ c) * 16777619;
        return (int)(h & 0x7fffffff);
    }

    public static string Line(string sig, string gameName, string activity, string part, JsonObject state)
    {
        var pick = new Random(Seed(sig));
        string T(params string[] options) => options[pick.Next(options.Length)];
        var show = (JsonObject)state["show"]!;
        var life = (JsonObject)state["game"]!;
        var snack = Py.Str(PyJson.ToPlain(state["snack"]![0]));
        var rival = Py.Str(PyJson.ToPlain(state["rival"]![0]));
        var ep = Life.L(show["ep"]).ToString();
        var eps = Life.L(show["eps"]).ToString();
        var level = Life.L(life["level"]).ToString();
        string line;
        if (gameName.Length > 0)
        {
            var name = Py.Len(gameName) > 34 ? Py.RStrip(Py.Head(gameName, 34)) : gameName;
            line = T("playing " + name, name + " rn", "stuck in " + name + " again", name + " time");
        }
        else if (part == "late night" && pick.Next(3) == 0) line = T("sleepy", "up way too late", "so sleepy", "should be asleep");
        else
            line = activity switch
            {
                "show" => T("rewatching ep " + ep, "ep " + ep + " of " + eps + " rn", "one more episode", "on ep " + ep + " again"),
                "game" => T("stuck on level " + level + " again", "level " + level + ", send help", "playing a game, level " + level, "so close to level " + (Life.L(life["level"]) + 1)),
                "draw" => T("doodling cats", "drawing too many legs", "doodle time"),
                "nap" => T("napping in a sunbeam", "nap time, do not disturb", "sleeping in the sun"),
                "hungry" => T("hungry for " + snack, "thinking about " + snack, "want " + snack + " rn"),
                "annoyed" => T("annoyed", "grumpy at my desk", "not in the mood"),
                "read" => T("reading a webcomic", "one more chapter", "binge reading"),
                "bored" => T("bored", "so bored", "scrolling nothing"),
                "rival" => T("plotting revenge on " + rival, "watching for " + rival, "revenge plans"),
                _ => T("chilling", "just vibing", "doing cat things"),
            };
        line = Py.Lower(line);
        if (Py.Len(line) > LineMax) line = Py.RStrip(Py.Head(line, LineMax));
        try
        {
            return Profiles.CheckText(line);
        }
        catch (ValueError)
        {
            return "chilling";
        }
    }

    public void Start()
    {
        if (runner != null && !runner.IsCompleted) return;
        stopping = new CancellationTokenSource();
        var ct = stopping.Token;
        runner = Aio.Spawn(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Tick();
                    await Task.Delay(TimeSpan.FromSeconds(TickSeconds), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception err)
                {
                    log?.Invoke("self status: " + Errs.Repr(err));
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(TickSeconds), ct);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        });
    }

    public async Task Stop()
    {
        stopping?.Cancel();
        if (runner != null)
        {
            try
            {
                await runner;
            }
            catch (OperationCanceledException)
            {
            }
        }
        runner = null;
    }
}
