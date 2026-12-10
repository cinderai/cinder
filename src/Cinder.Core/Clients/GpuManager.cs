using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed partial class GpuManager : IGpu
{
    public static readonly IReadOnlyDictionary<string, int> SizesMb = new Dictionary<string, int> { ["llm"] = 5500, ["image"] = 7700, ["whisper"] = 1500, ["tts"] = 3000 };

    readonly AsyncLock gate = new();

    public GpuManager(IReadOnlyDictionary<string, IModelService> clients, int budgetMb = 16000, IReadOnlyDictionary<string, int>? sizes = null, IReadOnlyList<string>? pinned = null, int headroomMb = 1000)
    {
        Clients = clients;
        BudgetMb = budgetMb;
        HeadroomMb = headroomMb;
        Sizes = new Dictionary<string, int>(sizes ?? SizesMb);
        Pinned = new HashSet<string>(pinned ?? ["llm"]);
    }

    public IReadOnlyDictionary<string, IModelService> Clients { get; private set; }
    public int BudgetMb { get; set; }
    public int HeadroomMb { get; set; }
    public Dictionary<string, int> Sizes { get; }
    public HashSet<string> Pinned { get; }
    public List<string> Resident { get; } = new();
    public Dictionary<string, int> Leases { get; } = new();
    public Dictionary<string, AsyncLock> Loading { get; } = new();
    public string? Held { get; set; }
    public WarmKeeper? Warmer { get; set; }
    public bool Locked => gate.Locked;
    public bool AnyLoading => Loading.Values.Any(l => l.Locked);

    public int UsedMb() => Resident.Sum(n => Sizes[n]) + Leases.Values.Sum();

    public bool Leased => Leases.Count > 0;

    public async Task Lease(string name, int mb, IReadOnlyList<string> unload, CancellationToken ct = default)
    {
        if (Held != null) throw new ValueError(Held);
        using (await gate.Hold())
        {
            if (Leases.ContainsKey(name)) return;
            if (AnyLoading) throw new ValueError("a model is loading on the gpu, try again in a minute");
            foreach (var n in unload)
            {
                if (!Resident.Contains(n)) continue;
                if (Busy(n)) throw new ValueError(Py.F("%s is busy on the gpu, try again in a minute", n));
                await Drop(n, ct);
            }
            if (UsedMb() + mb > RoomMb()) throw new ValueError(Py.F("not enough gpu memory for a game, %d of %d MB are in use", UsedMb(), RoomMb()));
            Leases[name] = mb;
        }
    }

    public bool Unlease(string name) => Leases.Remove(name);

    public void Touch(string name)
    {
        Resident.Remove(name);
        Resident.Add(name);
    }

    public bool Busy(string name) => Loading.TryGetValue(name, out var l) && l.Locked;

    public string? PickVictim(string keep, bool force = false)
    {
        foreach (var name in Resident)
            if (name != keep && !Pinned.Contains(name) && !Busy(name)) return name;
        if (keep == "image")
            foreach (var name in Resident.AsEnumerable().Reverse())
                if (name != keep && name != "llm" && !Busy(name)) return name;
        if (force)
            foreach (var name in Resident)
                if (name != keep && !Busy(name)) return name;
        return null;
    }

    public int RoomMb() => BudgetMb - HeadroomMb;

    public bool Remote(string name) => Clients.TryGetValue(name, out var c) && c.Remote;

    public async Task<List<string>> Ensure(string name, bool force = false, CancellationToken ct = default)
    {
        if (Remote(name)) return [];
        if (Held != null) throw new RuntimeError(Held);
        if (!Clients.ContainsKey(name)) throw new KeyError(name);
        var evicted = new List<string>();
        using (await gate.Hold())
        {
            if (Resident.Contains(name))
            {
                Touch(name);
                return [];
            }
            while (Resident.Count > 0 && UsedMb() + Sizes[name] > RoomMb())
            {
                var victim = PickVictim(name, force);
                if (victim == null) break;
                await Drop(victim, ct);
                evicted.Add(victim);
            }
            if (Leases.Count > 0 && UsedMb() + Sizes[name] > RoomMb()) throw new RuntimeError(Py.F("a game on her desktop has %d MB of the gpu, %s has to wait until it's closed", Leases.Values.Sum(), name));
            Touch(name);
        }
        try
        {
            if (!Loading.TryGetValue(name, out var loading)) Loading[name] = loading = new AsyncLock();
            using (await loading.Hold()) await Clients[name].Load(ct);
        }
        catch
        {
            using (await gate.Hold()) Resident.Remove(name);
            throw;
        }
        return evicted;
    }

    public async Task Warm(string name, CancellationToken ct = default)
    {
        if (Remote(name)) return;
        if (!Loading.TryGetValue(name, out var loading)) Loading[name] = loading = new AsyncLock();
        using (await loading.Hold()) await Clients[name].Load(ct);
    }

    public async Task Drop(string name, CancellationToken ct = default)
    {
        if (Resident.Contains(name))
        {
            await Clients[name].Unload(ct);
            Resident.Remove(name);
        }
    }

    public async Task Release(string name, CancellationToken ct = default)
    {
        using (await gate.Hold()) await Drop(name, ct);
    }

    public async Task ReleaseAll(CancellationToken ct = default)
    {
        using (await gate.Hold())
            foreach (var name in Resident.ToList()) await Drop(name, ct);
    }

    public JsonObject Status()
    {
        var status = new JsonObject
        {
            ["resident"] = new JsonArray(Resident.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray()),
            ["used_mb"] = UsedMb(),
            ["budget_mb"] = BudgetMb,
            ["headroom_mb"] = HeadroomMb,
        };
        if (Warmer != null) status["warm"] = Warmer.Status();
        if (Clients.Where(kv => kv.Value.Remote).Select(kv => kv.Key).ToList() is { Count: > 0 } remote) status["remote"] = new JsonArray(remote.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray());
        if (Leases.Count > 0) status["leases"] = new JsonObject(Leases.Select(kv => KeyValuePair.Create<string, JsonNode?>(kv.Key, JsonValue.Create(kv.Value))));
        return status;
    }
}
