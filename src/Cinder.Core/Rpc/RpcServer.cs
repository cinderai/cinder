using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed class RpcServer(string dir, string statePath, IClock clock, Func<long, bool>? alive = null, Action<string>? log = null, int? only = null)
{
    public const int MaxConnections = 32;
    public const double HandshakeSeconds = 10;
    public const double CheckSeconds = 5;
    public const double Heartbeat = 15;

    readonly object gate = new();
    readonly Dictionary<long, RpcActivity> activities = new();
    readonly Dictionary<long, (Socket Socket, long Peer)> live = new();
    readonly Func<long, bool> isAlive = alive ?? (pid => Directory.Exists("/proc/" + pid));
    long nextConn;
    bool dirty = true;
    double wrote = double.NegativeInfinity;

    public string? SocketPath { get; private set; }

    public IReadOnlyList<RpcActivity> Snapshot()
    {
        lock (gate) return activities.Values.OrderByDescending(a => a.Updated).ToList();
    }

    public int Connections
    {
        get
        {
            lock (gate) return live.Count;
        }
    }

    public Socket? Bind()
    {
        var slots = only is { } n ? [n] : Enumerable.Range(0, 10).ToArray();
        foreach (var i in slots)
        {
            var path = Path.Combine(dir, "discord-ipc-" + i);
            if (File.Exists(path))
            {
                if (Probe(path)) continue;
                File.Delete(path);
            }
            var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                s.Bind(new UnixDomainSocketEndPoint(path));
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                s.Listen(16);
                SocketPath = path;
                return s;
            }
            catch (SocketException)
            {
                s.Dispose();
            }
        }
        return null;
    }

    static bool Probe(string path)
    {
        using var c = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified) { SendTimeout = 500 };
        try
        {
            c.Connect(new UnixDomainSocketEndPoint(path));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    public async Task Run(Socket listener, CancellationToken ct)
    {
        var writer = Task.Run(() => Writer(ct), CancellationToken.None);
        var watcher = Task.Run(() => Watch(ct), CancellationToken.None);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                Socket client;
                try
                {
                    client = await listener.AcceptAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                _ = Task.Run(() => Serve(client, ct), CancellationToken.None);
            }
        }
        finally
        {
            listener.Dispose();
            try
            {
                if (SocketPath != null) File.Delete(SocketPath);
            }
            catch (IOException)
            {
            }
            await Task.WhenAll(writer, watcher);
            lock (gate)
            {
                foreach (var c in live.Values) c.Socket.Dispose();
                activities.Clear();
            }
            Flush();
        }
    }

    public void Flush()
    {
        List<RpcActivity> list;
        lock (gate)
        {
            list = activities.Values.ToList();
            dirty = false;
        }
        wrote = clock.Monotonic();
        try
        {
            RpcState.Write(statePath, clock.Time(), Environment.ProcessId, SocketPath ?? "", list);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            lock (gate) dirty = true;
            log?.Invoke("rpc: couldn't write " + statePath + ": " + e.Message);
        }
    }

    async Task Writer(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            bool need;
            lock (gate) need = dirty;
            if (need || clock.Monotonic() - wrote >= Heartbeat) Flush();
            try
            {
                await clock.Sleep(1, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    async Task Watch(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await clock.Sleep(CheckSeconds, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            CheckPids();
        }
    }

    public void CheckPids()
    {
        List<(long Id, Socket Socket)> dead;
        lock (gate) dead = live.Where(c => c.Value.Peer > 0 && !isAlive(c.Value.Peer)).Select(c => (c.Key, c.Value.Socket)).ToList();
        foreach (var (id, socket) in dead)
        {
            Drop(id);
            try
            {
                socket.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    void Drop(long id)
    {
        lock (gate)
        {
            live.Remove(id);
            if (activities.Remove(id)) dirty = true;
        }
    }

    static long PeerPid(Socket s)
    {
        try
        {
            var buf = new byte[12];
            s.GetRawSocketOption(1, 17, buf);
            return BitConverter.ToInt32(buf, 0);
        }
        catch (Exception e) when (e is SocketException or PlatformNotSupportedException)
        {
            return 0;
        }
    }

    async Task Serve(Socket socket, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref nextConn);
        bool full;
        lock (gate)
        {
            full = live.Count >= MaxConnections;
            if (!full) live[id] = (socket, PeerPid(socket));
        }
        if (full)
        {
            socket.Dispose();
            return;
        }
        var stream = new NetworkStream(socket, true);
        try
        {
            string clientId;
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(HandshakeSeconds));
                if (await RpcFrame.Read(stream, cts.Token) is not { Op: RpcOp.Handshake } first) return;
                var hello = JsonNode.Parse(first.Json) as JsonObject;
                var version = hello?["v"] is JsonValue vv && vv.TryGetValue<long>(out var v) ? v : 0;
                clientId = hello?["client_id"] is JsonValue cv && cv.TryGetValue<string>(out var c) ? c : "";
                if (version != 1 || clientId.Length == 0 || clientId.Length > 32 || !clientId.All(char.IsAsciiDigit))
                {
                    await Send(stream, RpcOp.Close, new JsonObject { ["code"] = 4000, ["message"] = version != 1 ? "Invalid Version" : "Invalid Client ID" }, ct);
                    return;
                }
            }
            await Send(stream, RpcOp.Frame, Ready(), ct);
            while (!ct.IsCancellationRequested)
            {
                if (await RpcFrame.Read(stream, ct) is not { } frame) return;
                switch (frame.Op)
                {
                    case RpcOp.Ping:
                        await stream.WriteAsync(RpcFrame.Encode(RpcOp.Pong, frame.Json), ct);
                        break;
                    case RpcOp.Pong:
                        break;
                    case RpcOp.Frame:
                        await Command(stream, id, clientId, frame.Json, ct);
                        break;
                    default:
                        return;
                }
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or ObjectDisposedException or SocketException or OperationCanceledException)
        {
        }
        finally
        {
            Drop(id);
            await stream.DisposeAsync();
        }
    }

    static JsonObject Ready() => new()
    {
        ["cmd"] = "DISPATCH",
        ["evt"] = "READY",
        ["data"] = new JsonObject
        {
            ["v"] = 1,
            ["config"] = new JsonObject { ["cdn_host"] = "cdn.discordapp.com", ["api_endpoint"] = "//discord.com/api", ["environment"] = "production" },
            ["user"] = new JsonObject { ["id"] = "1", ["username"] = "cinder", ["discriminator"] = "0", ["global_name"] = "cinder", ["avatar"] = null, ["bot"] = false, ["flags"] = 0, ["premium_type"] = 0 },
        },
        ["nonce"] = null,
    };

    static Task Send(Stream stream, int op, JsonNode node, CancellationToken ct) => stream.WriteAsync(RpcFrame.Encode(op, node), ct).AsTask();

    async Task Command(Stream stream, long id, string clientId, string json, CancellationToken ct)
    {
        if (JsonNode.Parse(json) is not JsonObject msg) return;
        var cmd = msg["cmd"] is JsonValue cv && cv.TryGetValue<string>(out var c) ? c : "";
        var nonce = msg["nonce"]?.DeepClone();
        var args = msg["args"] as JsonObject;
        JsonObject Reply(JsonNode? data, string? evt = null) => new() { ["cmd"] = cmd, ["data"] = data, ["evt"] = evt, ["nonce"] = nonce };
        switch (cmd)
        {
            case "SET_ACTIVITY":
            {
                var pid = args?["pid"] is JsonValue pv && pv.TryGetValue<long>(out var p) ? p : 0;
                var node = args?["activity"];
                var activity = RpcActivity.Parse(id, clientId, pid, node, clock.Time());
                lock (gate)
                {
                    if (activity == null) activities.Remove(id);
                    else activities[id] = activity;
                    dirty = true;
                }
                JsonNode? echo = null;
                if (node is JsonObject o)
                {
                    echo = o.DeepClone();
                    echo["name"] = "";
                    echo["application_id"] = clientId;
                    echo["type"] = 0;
                }
                await Send(stream, RpcOp.Frame, Reply(echo), ct);
                break;
            }
            case "SUBSCRIBE":
            case "UNSUBSCRIBE":
                await Send(stream, RpcOp.Frame, Reply(new JsonObject { ["evt"] = args?["evt"]?.DeepClone() }), ct);
                break;
            case "DEEP_LINK":
                await Send(stream, RpcOp.Frame, Reply(null), ct);
                break;
            case "CONNECTIONS_CALLBACK":
            case "INVITE_BROWSER":
            case "GUILD_TEMPLATE_BROWSER":
                await Send(stream, RpcOp.Frame, Reply(new JsonObject { ["code"] = 1000 }, "ERROR"), ct);
                break;
            default:
                await Send(stream, RpcOp.Frame, Reply(new JsonObject { ["code"] = 4000, ["message"] = "not supported here" }, "ERROR"), ct);
                break;
        }
    }
}
