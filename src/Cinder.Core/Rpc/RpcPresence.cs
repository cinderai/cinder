using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed class RpcPresence(Memory memory, Func<IAccount?> account, Func<bool> connected, string statePath, IClock clock, HttpClient http, Func<string>? playing = null, Func<string>? kind = null, Action<string>? log = null)
{
    public const string OnKey = "rpc_on";
    public const double TickSeconds = 15;
    public const double MinGap = 15;
    public const double StaleServer = 45;
    public const double FailTtl = 600;
    public const int NameMax = 128;
    public const string Endpoint = "https://discord.com/api/v10/applications/";

    public sealed record Shown(string Name, string? State, double? Start, string Sig);

    readonly Func<string> game = playing ?? (() => Steam.NowPlaying);
    readonly Func<string> launcher = kind ?? (() => Steam.SteamNow.Length > 0 ? "" : Launchers.OtherKind);
    readonly Dictionary<string, (string? Name, double At)> names = new();
    string? lastSig;
    double lastChange = double.NegativeInfinity;
    string synthGame = "";
    double synthSince;
    CancellationTokenSource? stopping;
    Task? runner;

    public static RpcPresence? Instance { get; set; }

    public bool Active { get; private set; }

    public Shown? Current { get; private set; }

    public bool ServerUp { get; private set; }

    public List<RpcActivity> Raw { get; private set; } = [];

    public static bool On(Memory memory) => memory.GetState(OnKey) != "0";

    public static string Command(Memory memory, bool owner, string mode) => WebTools.SwitchCommand(memory, OnKey, "activity sharing", owner, Py.Lower(Py.Strip(mode)));

    double Stamp(string key) => double.TryParse(memory.GetState(key), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : double.NegativeInfinity;

    public async Task<string?> AppName(string clientId, CancellationToken ct = default)
    {
        var now = clock.Monotonic();
        if (names.TryGetValue(clientId, out var hit) && (hit.Name != null || now - hit.At < FailTtl)) return hit.Name;
        string? found = null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            using var res = await http.GetAsync(Endpoint + clientId + "/rpc", cts.Token);
            if (res.IsSuccessStatusCode && JsonNode.Parse(await res.Content.ReadAsStringAsync(cts.Token)) is JsonObject o && o["name"] is JsonValue v && v.TryGetValue<string>(out var s))
                found = Py.Strip(s);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            log?.Invoke("rpc: couldn't look up app " + clientId + ": " + e.Message);
        }
        if (found is { Length: 0 }) found = null;
        names[clientId] = (found, now);
        return found;
    }

    static string? Clean(string text)
    {
        text = Py.Strip(text);
        if (text.Length == 0) return null;
        try
        {
            text = Mind.CheckText(Profiles.CheckText(text));
            if (text.Contains("://") || text.Contains("www.")) return null;
        }
        catch (ValueError)
        {
            return null;
        }
        return SafetyTerms.Why(text) == null ? Py.Head(text, NameMax) : null;
    }

    public async Task<Shown?> Prepare(RpcActivity a, double now)
    {
        if (a.End is { } end && end < now - 60) return null;
        var raw = await AppName(a.ClientId) ?? a.Name;
        var name = raw.Length == 0 ? a.ClientId : Clean(raw);
        if (name == null) return null;
        var parts = new List<string>();
        if (Clean(a.Details) is { } d) parts.Add(d);
        if (Clean(a.State) is { } s) parts.Add(s);
        var state = string.Join(" · ", parts);
        if (a.PartyMax > 0 && state.Length > 0) state += Py.F(" (%d of %d)", a.PartySize, a.PartyMax);
        if (state.Length > NameMax) state = Py.RStrip(Py.Head(state, NameMax));
        var start = a.Start;
        return new Shown(name, state.Length > 0 ? state : null, start, Py.F("%s|%s|%s", name, state, start?.ToString("F0") ?? ""));
    }

    public Shown? Synth(double now)
    {
        var g = Py.Strip(game());
        if (g.Length == 0)
        {
            synthGame = "";
            return null;
        }
        var k = launcher();
        string name = g;
        string? state = null;
        if (k == "roblox")
        {
            name = "Roblox";
            if (g != "Roblox") state = g;
        }
        else if (g.StartsWith("Minecraft", StringComparison.Ordinal))
        {
            name = "Minecraft";
            var rest = Py.Strip(g["Minecraft".Length..]);
            if (rest.Length > 0) state = rest;
        }
        if (synthGame != g)
        {
            synthGame = g;
            synthSince = now;
        }
        var cleanName = Clean(name);
        if (cleanName == null) return null;
        var cleanState = state == null ? null : Clean(state);
        return new Shown(cleanName, cleanState, synthSince, Py.F("%s|%s|%s", cleanName, cleanState ?? "", synthSince.ToString("F0")));
    }

    public async Task<Shown?> Pick(double now)
    {
        var read = RpcState.Read(statePath);
        ServerUp = read is { } r && now - r.Updated <= StaleServer;
        Raw = ServerUp ? read!.Value.Activities : [];
        if (ServerUp)
            foreach (var a in Raw.OrderByDescending(x => x.Updated))
                if (await Prepare(a, now) is { } shown) return shown;
        return Synth(now);
    }

    async Task Restore(IAccount acct)
    {
        var k = memory.GetState("status_kind");
        var text = memory.GetState("status_text");
        if (!string.IsNullOrEmpty(k) && !string.IsNullOrEmpty(text)) await acct.Presence(k, text);
        else await acct.Presence("none", "");
    }

    public async Task<string?> Tick()
    {
        var acct = account();
        var now = clock.Time();
        var mono = clock.Monotonic();
        if (Dress.IsOn(memory) || now - Stamp(SelfStatus.ManualKey) < SelfStatus.HandHold)
        {
            Drop();
            return null;
        }
        if (!On(memory) || !connected() || acct == null)
        {
            if (Active && acct != null && connected())
            {
                if (mono - lastChange < MinGap) return null;
                try
                {
                    await Restore(acct);
                    lastChange = mono;
                }
                catch (Exception err) when (err is not OperationCanceledException)
                {
                    log?.Invoke("rpc: restoring her status failed: " + Errs.Repr(err));
                    return null;
                }
            }
            Drop();
            return null;
        }
        var shown = await Pick(now);
        Current = shown;
        if (shown == null)
        {
            if (!Active || mono - lastChange < MinGap) return null;
            try
            {
                await Restore(acct);
            }
            catch (Exception err) when (err is not OperationCanceledException)
            {
                log?.Invoke("rpc: restoring her status failed: " + Errs.Repr(err));
                return null;
            }
            lastChange = mono;
            Drop();
            return "";
        }
        if (Active && shown.Sig == lastSig) return null;
        if (mono - lastChange < MinGap) return null;
        try
        {
            await acct.Presence("playing", shown.Name, shown.State, shown.Start);
        }
        catch (Exception err) when (err is not OperationCanceledException)
        {
            log?.Invoke("rpc: setting her activity failed: " + Errs.Repr(err));
            return null;
        }
        lastChange = mono;
        lastSig = shown.Sig;
        Active = true;
        return shown.Name;
    }

    void Drop()
    {
        Active = false;
        lastSig = null;
        Current = null;
    }

    public Row View() => new()
    {
        ["on"] = On(memory),
        ["server_up"] = ServerUp,
        ["active"] = Active,
        ["showing"] = Current == null ? null : new Row { ["name"] = Current.Name, ["state"] = Current.State, ["start"] = Current.Start },
        ["activities"] = Raw.Select(a => new Row { ["app"] = names.TryGetValue(a.ClientId, out var n) && n.Name != null ? n.Name : a.Name.Length > 0 ? a.Name : a.ClientId, ["client_id"] = a.ClientId, ["details"] = a.Details, ["state"] = a.State, ["pid"] = a.Pid, ["age"] = Math.Round(Math.Max(0, clock.Time() - a.Updated)) }).ToList(),
    };

    public void Start()
    {
        if (runner != null && !runner.IsCompleted) return;
        stopping = new CancellationTokenSource();
        var ct = stopping.Token;
        Instance = this;
        runner = Aio.Spawn(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Tick();
                }
                catch (Exception err) when (err is not OperationCanceledException)
                {
                    log?.Invoke("rpc: " + Errs.Repr(err));
                }
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(TickSeconds), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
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
