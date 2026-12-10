using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public sealed class PfpSync(Memory memory, string token, IProcessRunner processes, IFileSystem files, Func<bool> connected, string dest, HttpMessageHandler? handler = null, Action<string>? log = null)
{
    public const string HashKey = "pfp_hash";
    public const double TickSeconds = 120;
    public const int MaxBytes = 8 * 1024 * 1024;
    static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47];

    readonly HttpClient http = new(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(30) };
    CancellationTokenSource? stopping;
    Task? runner;

    public static string DefaultPath() => Environment.GetEnvironmentVariable("PFP_PATH") is { Length: > 0 } p ? p : "/srv/cinder/home/cinder/pfp.png";

    public async Task<bool> Tick()
    {
        if (token.Length == 0 || !connected()) return false;
        var request = new HttpRequestMessage(HttpMethod.Get, "https://discord.com/api/v10/users/@me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bot", token);
        using var reply = await http.SendAsync(request);
        if (!reply.IsSuccessStatusCode) return false;
        var me = JsonNode.Parse(await reply.Content.ReadAsStringAsync()) as JsonObject;
        var id = me?["id"]?.GetValue<string>() ?? "";
        var hash = me?["avatar"]?.GetValue<string>() ?? "";
        if (id.Length == 0 || hash.Length == 0 || hash.Any(c => !char.IsLetterOrDigit(c) && c != '_')) return false;
        if (memory.GetState(HashKey) == hash) return false;
        var data = await http.GetByteArrayAsync(Py.F("https://cdn.discordapp.com/avatars/%s/%s.png?size=1024", id, hash));
        if (data.Length < 100 || data.Length > MaxBytes || !data.Take(4).SequenceEqual(Png)) return false;
        var temp = Path.Join(Path.GetTempPath(), "pfp" + Guid.NewGuid().ToString("N")[..8] + ".png");
        try
        {
            files.WriteBytes(temp, data);
            var done = await processes.Run(["sudo", "-n", "install", "-o", "cinder", "-g", "cinder", "-m", "644", temp, dest], 30);
            if (done.Code != 0)
            {
                log?.Invoke("pfp: couldn't put her avatar in her home folder (sudo install exited " + done.Code + ")");
                return false;
            }
        }
        finally
        {
            if (files.Exists(temp)) files.Delete(temp);
        }
        memory.SetState(HashKey, hash);
        log?.Invoke("pfp: her avatar is in her home folder as pfp.png");
        return true;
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
                }
                catch (Exception err) when (err is not OperationCanceledException)
                {
                    log?.Invoke("pfp: " + Errs.Repr(err));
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
    }
}
