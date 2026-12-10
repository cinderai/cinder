using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Cinder.Core;
using Microsoft.AspNetCore.Http;

namespace Cinder.Web;

public sealed class VideoSocket(Activity act, VideoBus bus, EventLoop? loop = null)
{
    public const string Path = ActivityRoutes.Prefix + "/api/stream";
    public const int Refresh = 4401;
    public const int Refused = 4403;
    public const int Busy = 4429;
    public const int Gone = 4000;
    public const int PerPerson = 3;
    public const int FirstBytes = 4096;

    readonly Dictionary<string, int> open = new();

    public static Func<HttpContext, Task<bool>>? Chain(params Func<HttpContext, Task<bool>>?[] hooks)
    {
        var live = hooks.Where(h => h != null).ToArray();
        if (live.Length == 0) return null;
        return async http =>
        {
            foreach (var h in live)
                if (await h!(http)) return true;
            return false;
        };
    }

    Task<T> OnLoop<T>(Func<T> work) => loop == null ? Task.FromResult(work()) : loop.Invoke(() => Task.FromResult(work()));

    static async Task Say(WebSocket ws, string text, CancellationToken ct)
    {
        await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, ct);
    }

    static async Task Shut(WebSocket ws, int code, string why)
    {
        try
        {
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
                await ws.CloseOutputAsync((WebSocketCloseStatus)code, why, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception e) when (e is WebSocketException or TimeoutException or ObjectDisposedException)
        {
        }
    }

    static async Task<string?> First(WebSocket ws, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buf = new byte[1024];
        while (true)
        {
            var got = await ws.ReceiveAsync(buf, ct);
            if (got.MessageType != WebSocketMessageType.Text) return null;
            ms.Write(buf, 0, got.Count);
            if (ms.Length > FirstBytes) return null;
            if (got.EndOfMessage) break;
        }
        try
        {
            return JsonNode.Parse(ms.ToArray()) is JsonObject o && o["token"] is JsonValue v && v.TryGetValue<string>(out var t) ? t : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    public async Task<bool> Handle(HttpContext http)
    {
        if (http.Request.Path.Value != Path) return false;
        http.Response.Headers["Cache-Control"] = "no-store";
        if (!http.WebSockets.IsWebSocketRequest)
        {
            http.Response.StatusCode = 426;
            return true;
        }
        using var ws = await http.WebSockets.AcceptWebSocketAsync();
        var abort = http.RequestAborted;
        Claims? claims = null;
        try
        {
            string? token;
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(abort))
            {
                wait.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    token = await First(ws, wait.Token);
                }
                catch (OperationCanceledException)
                {
                    token = null;
                }
            }
            if (token == null)
            {
                await Shut(ws, Refresh, "log in first");
                return true;
            }
            try
            {
                claims = await OnLoop(() =>
                {
                    var c = act.Check("Bearer " + token);
                    act.Touch(c);
                    act.Hit("stream:" + c.Uid, 12, 60, "too many connects");
                    return c;
                });
            }
            catch (ActivityError err)
            {
                await Shut(ws, err.Status == 401 ? Refresh : err.Status == 429 ? Busy : Refused, err.Message);
                return true;
            }
            lock (open)
            {
                if (open.GetValueOrDefault(claims.Uid) >= PerPerson) claims = null;
                else open[claims.Uid] = open.GetValueOrDefault(claims.Uid) + 1;
            }
            if (claims == null)
            {
                await Shut(ws, Busy, "too many open streams");
                return true;
            }
            var sub = bus.Join();
            if (sub == null)
            {
                await Shut(ws, Busy, "full right now");
                return true;
            }
            try
            {
                await Pump(ws, claims, sub, abort);
            }
            finally
            {
                bus.Leave(sub);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
        finally
        {
            if (claims != null)
                lock (open)
                {
                    var left = open.GetValueOrDefault(claims.Uid, 1) - 1;
                    if (left > 0) open[claims.Uid] = left;
                    else open.Remove(claims.Uid);
                }
        }
        return true;
    }

    async Task Pump(WebSocket ws, Claims claims, VSub sub, CancellationToken abort)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(abort);
        using var sendStop = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var code = Gone;
        var send = Task.Run(async () =>
        {
            await foreach (var m in sub.Q.Reader.ReadAllAsync(sendStop.Token))
                await ws.SendAsync(m.Data, m.Binary ? WebSocketMessageType.Binary : WebSocketMessageType.Text, true, sendStop.Token);
        });
        var recv = Task.Run(async () =>
        {
            var buf = new byte[256];
            while (!stop.Token.IsCancellationRequested)
            {
                var got = await ws.ReceiveAsync(buf, stop.Token);
                if (got.MessageType == WebSocketMessageType.Close) return;
            }
        });
        var watch = Task.Run(async () =>
        {
            while (!stop.Token.IsCancellationRequested)
            {
                await Task.Delay(1000, stop.Token);
                if (!await OnLoop(() => act.StillGood(claims)))
                {
                    code = Refresh;
                    return;
                }
            }
        });
        await Task.WhenAny(send, recv, watch);
        sendStop.Cancel();
        try
        {
            await send;
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
        await Shut(ws, code, "bye");
        try
        {
            await recv.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException or TimeoutException)
        {
        }
        stop.Cancel();
        try
        {
            await watch;
        }
        catch (OperationCanceledException)
        {
        }
    }
}
