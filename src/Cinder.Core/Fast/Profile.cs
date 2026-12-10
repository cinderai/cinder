using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public sealed class ActionDef
{
    public string Do { get; set; } = "";
    public string Key { get; set; } = "";
    public double[] HoldMs { get; set; } = [60, 110];
    public double[] EveryMs { get; set; } = [40, 70];
    public double[] Move { get; set; } = [0, 0];
    public string Aim { get; set; } = "";
    public double Gain { get; set; } = 0.5;
    public double MaxPx { get; set; } = 90;
    public double Deadzone { get; set; } = 0.04;
    public double PxPerUnit { get; set; } = 500;
    public string Button { get; set; } = "left";
    public string Mode { get; set; } = "";
}

public sealed class RuleDef
{
    public List<string> When { get; set; } = [];
    public List<ActionDef> Do { get; set; } = [];
    public double CooldownMs { get; set; }
    public string Mode { get; set; } = "";
}

public sealed class GameProfile
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Notes { get; set; } = "";
    public string Title { get; set; } = "";
    public double Hz { get; set; } = 30;
    public double MaxActionsPerSec { get; set; } = 14;
    public double StaleMs { get; set; } = 700;
    public int CaptureFps { get; set; } = 30;
    public double[] ReactMs { get; set; } = [30, 110];
    public string StartMode { get; set; } = "play";
    public Dictionary<string, string> Keys { get; set; } = [];
    public Dictionary<string, TriggerDef> Triggers { get; set; } = [];
    public Dictionary<string, bool> Intents { get; set; } = [];
    public Dictionary<string, List<RuleDef>> Modes { get; set; } = [];

    [JsonIgnore]
    public string Dir { get; set; } = "";

    public string KeyFor(string name) => Keys.TryGetValue(name, out var k) ? k : name;
}

public static class GameProfiles
{
    static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    static readonly HashSet<string> Do = ["hold", "tap", "repeat", "mouse", "aim", "mouse_hold", "click", "mode"];
    static readonly HashSet<string> Types = ["color", "bright", "motion", "template", "bar", "blob"];
    static readonly Regex Name = new(@"^[a-z][a-z0-9_]{0,30}$", RegexOptions.Compiled);

    public static GameProfile Parse(string json, string dir = "")
    {
        var p = JsonSerializer.Deserialize<GameProfile>(json, Opts) ?? throw new ValueError("empty profile");
        p.Dir = dir;
        return p;
    }

    public static string Serialize(GameProfile p) => JsonSerializer.Serialize(p, Opts);

    public static GameProfile Load(string path, Func<string, bool>? chatKey = null)
    {
        GameProfile p;
        try
        {
            p = Parse(File.ReadAllText(path), Path.GetDirectoryName(Path.GetFullPath(path)) ?? "");
        }
        catch (JsonException err)
        {
            throw new ValueError("bad profile json: " + err.Message);
        }
        LoadTemplates(p);
        var errors = Validate(p, chatKey);
        if (errors.Count > 0) throw new ValueError(string.Join("; ", errors.Take(6)));
        return p;
    }

    public static void LoadTemplates(GameProfile p)
    {
        foreach (var (name, t) in p.Triggers)
        {
            if (t.Type != "template" || t.Template.Length == 0 || t.Bitmap != null) continue;
            var path = Path.Combine(p.Dir, t.Template);
            if (!File.Exists(path)) throw new ValueError($"trigger {name}: template file {t.Template} not found");
            using var bmp = SkiaSharp.SKBitmap.Decode(path) ?? throw new ValueError($"trigger {name}: template isn't an image");
            if (bmp.Width > 64 || bmp.Height > 64) throw new ValueError($"trigger {name}: template is bigger than 64x64");
            var data = new byte[bmp.Width * bmp.Height * 3];
            for (var y = 0; y < bmp.Height; y++)
                for (var x = 0; x < bmp.Width; x++)
                {
                    var c = bmp.GetPixel(x, y);
                    var i = (y * bmp.Width + x) * 3;
                    data[i] = c.Red;
                    data[i + 1] = c.Green;
                    data[i + 2] = c.Blue;
                }
            t.Bitmap = new Tpl(bmp.Width, bmp.Height, data);
        }
    }

    public static List<string> Validate(GameProfile p, Func<string, bool>? chatKey = null)
    {
        var e = new List<string>();
        if (!Name.IsMatch(p.Name)) e.Add("name must be lowercase letters, digits, _");
        if (p.Title.Length == 0) e.Add("title (window title regex) is required so keys never go to another window");
        else
        {
            try
            {
                _ = new Regex(p.Title, RegexOptions.IgnoreCase);
            }
            catch (ArgumentException)
            {
                e.Add("title isn't a valid regex");
            }
        }
        if (p.Hz < 5 || p.Hz > 60) e.Add("hz must be 5 to 60");
        if (p.MaxActionsPerSec < 1 || p.MaxActionsPerSec > 30) e.Add("max_actions_per_sec must be 1 to 30");
        if (p.CaptureFps < 5 || p.CaptureFps > 30) e.Add("capture_fps must be 5 to 30");
        if (p.StaleMs < 100 || p.StaleMs > 5000) e.Add("stale_ms must be 100 to 5000");
        if (!Range(p.ReactMs, 0, 500)) e.Add("react_ms must be [min,max] within 0..500");
        if (!p.Modes.ContainsKey(p.StartMode)) e.Add($"start_mode {p.StartMode} isn't in modes");
        foreach (var (k, v) in p.Keys)
        {
            if (!Name.IsMatch(k)) e.Add($"key name {k} must be lowercase letters, digits, _");
            KeyOk(v, $"key {k}", e, chatKey);
        }
        foreach (var (n, t) in p.Triggers)
        {
            if (!Name.IsMatch(n)) e.Add($"trigger name {n} must be lowercase letters, digits, _");
            if (!Types.Contains(t.Type)) e.Add($"trigger {n}: type {t.Type} unknown");
            if (!t.Area.Valid || t.Roi.Length != 4) e.Add($"trigger {n}: roi must be [x0,y0,x1,y1] inside 0..1");
            if (t.Lo.Length != 3 || t.Hi.Length != 3 || t.Lo.Concat(t.Hi).Any(v => v < 0 || v > 255) || t.Lo.Zip(t.Hi).Any(z => z.First > z.Second)) e.Add($"trigger {n}: lo and hi need 3 values 0..255, lo <= hi");
            if (t.Min < 0 || t.Min > 1 || t.Max < t.Min || t.Max > 1) e.Add($"trigger {n}: min/max must be 0..1");
            if (t.Type == "template" && t.Template.Length == 0 && t.Bitmap == null) e.Add($"trigger {n}: template needs a file");
            if (t.Type == "bar" && t.Dir is not ("left" or "right" or "up" or "down")) e.Add($"trigger {n}: dir is left, right, up or down");
            if (t.Type == "bar" && t.Above == null && t.Below == null) e.Add($"trigger {n}: bar needs above or below");
            if (t.Type == "bright" && t.Above == null && t.Below == null) e.Add($"trigger {n}: bright needs above or below");
        }
        foreach (var (mode, rules) in p.Modes)
        {
            if (!Name.IsMatch(mode)) e.Add($"mode name {mode} must be lowercase letters, digits, _");
            for (var i = 0; i < rules.Count; i++)
            {
                var r = rules[i];
                var at = $"{mode}[{i}]";
                if (r.CooldownMs < 0 || r.CooldownMs > 60000) e.Add($"{at}: cooldown_ms 0..60000");
                foreach (var w in r.When)
                {
                    var n = w.TrimStart('!');
                    if (!p.Triggers.ContainsKey(n) && !p.Intents.ContainsKey(n)) e.Add($"{at}: when {w} isn't a trigger or intent");
                }
                if (r.Mode.Length > 0 && !p.Modes.ContainsKey(r.Mode)) e.Add($"{at}: mode {r.Mode} doesn't exist");
                if (r.Do.Count == 0 && r.Mode.Length == 0) e.Add($"{at}: does nothing");
                foreach (var a in r.Do) Action(p, a, at, e, chatKey);
            }
        }
        return e;
    }

    static void Action(GameProfile p, ActionDef a, string at, List<string> e, Func<string, bool>? chatKey)
    {
        if (!Do.Contains(a.Do))
        {
            e.Add($"{at}: do {a.Do} unknown");
            return;
        }
        if (a.Do is "hold" or "tap" or "repeat") KeyOk(p.KeyFor(a.Key), $"{at} key {a.Key}", e, chatKey);
        if (a.Do == "aim")
        {
            if (!p.Triggers.TryGetValue(a.Aim, out var t)) e.Add($"{at}: aim {a.Aim} isn't a trigger");
            else if (t.Type != "blob") e.Add($"{at}: aim needs a blob trigger");
        }
        if (a.Do is "tap" or "click" && !Range(a.HoldMs, 10, 2000)) e.Add($"{at}: hold_ms must be [min,max] 10..2000");
        if (a.Do is "repeat" or "mouse" or "aim" && !Range(a.EveryMs, 15, 5000)) e.Add($"{at}: every_ms must be [min,max] 15..5000");
        if (a.Do == "mouse" && (a.Move.Length != 2 || a.Move.Any(m => Math.Abs(m) > 400))) e.Add($"{at}: move is [dx,dy] within 400");
        if (a.Do == "aim" && (a.MaxPx < 1 || a.MaxPx > 300 || a.Gain <= 0 || a.Gain > 2)) e.Add($"{at}: max_px 1..300, gain 0..2");
        if (a.Do is "mouse_hold" or "click" && a.Button is not ("left" or "right" or "middle")) e.Add($"{at}: button is left, right or middle");
        if (a.Do == "mode" && !p.Modes.ContainsKey(a.Mode)) e.Add($"{at}: mode {a.Mode} doesn't exist");
    }

    static bool Range(double[] r, double lo, double hi) => r.Length == 2 && r[0] >= lo && r[1] <= hi && r[0] <= r[1];

    public static void KeyOk(string key, string at, List<string> e, Func<string, bool>? chatKey)
    {
        try
        {
            var checkedKey = Desktop.CheckCombo(key);
            if (checkedKey.Contains('+')) e.Add($"{at}: combos aren't allowed in game profiles");
            if (chatKey?.Invoke(checkedKey) == true) e.Add($"{at}: chat key");
        }
        catch (ValueError err)
        {
            e.Add($"{at}: {err.PyStr}");
        }
    }
}
