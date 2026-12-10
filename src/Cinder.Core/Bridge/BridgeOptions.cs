using System.Globalization;
using System.Net;

namespace Cinder.Core.Bridge;

public sealed class BridgeOptions
{
    public bool Enabled { get; set; } = true;
    public string Bind { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 8000;
    public string Token { get; set; } = "";
    public int MaxBytes { get; set; } = 128 * 1024;
    public int MaxClients { get; set; } = 8;
    public int MaxActions { get; set; } = 64;
    public double PerSecond { get; set; } = 20;
    public double Burst { get; set; } = 60;
    public int DropLimit { get; set; } = 300;
    public double Cooldown { get; set; } = 20;
    public double Debounce { get; set; } = 2;
    public double ActionTimeout { get; set; } = 20;
    public double Engage { get; set; } = 300;
    public double ForceWait { get; set; } = 300;
    public int ForceRetries { get; set; } = 2;
    public int ContextKeep { get; set; } = 30;
    public int NoteLines { get; set; } = 8;
    public int NoteChars { get; set; } = 1500;
    public bool Say { get; set; }
    public long Channel { get; set; }
    public List<string> Origins { get; set; } = [];
    public string Character { get; set; } = "cinder";
    public string DisplayName { get; set; } = "Cinder";

    public static BridgeOptions From(IReadOnlyDictionary<string, string> env)
    {
        string Get(string key) => env.TryGetValue(key, out var v) ? v.Trim() : "";
        int Int(string key, int fallback) => int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;
        double Num(string key, double fallback) => double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : fallback;
        var o = new BridgeOptions();
        var port = Get("CINDER_BRIDGE_PORT");
        o.Port = Int("CINDER_BRIDGE_PORT", o.Port);
        o.Enabled = Get("CINDER_BRIDGE") is not ("0" or "off" or "false") && !(port.Length > 0 && o.Port == 0);
        if (Get("CINDER_BRIDGE_BIND") is { Length: > 0 } bind) o.Bind = bind;
        o.Token = Get("CINDER_BRIDGE_TOKEN");
        o.MaxBytes = Math.Clamp(Int("CINDER_BRIDGE_MAX_BYTES", o.MaxBytes), 1024, 4 * 1024 * 1024);
        o.MaxClients = Math.Clamp(Int("CINDER_BRIDGE_MAX_CLIENTS", o.MaxClients), 1, 64);
        o.Cooldown = Math.Max(0, Num("CINDER_BRIDGE_COOLDOWN", o.Cooldown));
        o.Say = Get("CINDER_BRIDGE_SAY") is "1" or "on" or "true";
        o.Channel = long.TryParse(Get("CINDER_BRIDGE_CHANNEL"), out var ch) ? ch : 0;
        o.Origins = Get("CINDER_BRIDGE_ORIGINS").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        return o;
    }

    public bool Loopback => IPAddress.TryParse(Bind, out var ip) ? IPAddress.IsLoopback(ip) : Bind == "localhost";

    public string? Problem()
    {
        if (Port is < 1 or > 65535) return "CINDER_BRIDGE_PORT must be 1 to 65535";
        if (!IPAddress.TryParse(Bind, out _) && Bind != "localhost") return "CINDER_BRIDGE_BIND must be an ip address";
        if (!Loopback && Token.Length < 16) return "CINDER_BRIDGE_TOKEN (16+ characters) is required when the bridge listens beyond loopback";
        return null;
    }
}
