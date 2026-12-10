using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public partial class Dash
{
    public static readonly PyRegex RefNameRe = Py.Re(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$");
    public static readonly Dictionary<string, string> RefKinds = new() { ["png"] = "image/png", ["jpeg"] = "image/jpeg", ["webp"] = "image/webp" };
    public const int UploadLimit = 6 * 1024 * 1024;
    public const string Selfie = "a self portrait, looking at the viewer, upper body, simple background";

    static readonly PyRegex Base64Re = Py.Re(@"^[A-Za-z0-9+/]*={0,2}$");

    public string RefDir => System.IO.Path.Join(Data, "refs");

    public T CallRefs<T>(Func<T> fn)
    {
        try
        {
            return fn();
        }
        catch (Exception err) when (err is ValueError or IOException or UnauthorizedAccessException || err is PyError { PyName: "FileNotFoundError" or "OSError" })
        {
            var text = err is PyError p ? p.PyStr : err.Message;
            text = Py.Head(text, 200);
            throw new Fail(400, text.Length > 0 ? text : "bad image");
        }
    }

    public string RefName(object? value)
    {
        var name = value as string ?? (Py.Truthy(value) ? Py.Str(value) : "");
        if (RefNameRe.Match(name) == null || name.Contains("..")) throw new Fail(400, "bad name");
        if (!Refs.ListRefs(RefDir).Any(r => (string)r["name"]! == name)) throw new Fail(404, "no such reference");
        return name;
    }

    public Row RefState()
    {
        var found = Refs.Settings(RefDir);
        return new Row
        {
            ["refs"] = Refs.ListRefs(RefDir).Select(r => new Row { ["name"] = (string)r["name"]!, ["size"] = (long)r["bytes"]!, ["ts"] = (long)r["mtime"]! }).ToList(),
            ["enabled"] = Py.Truthy(PyJson.ToPlain(found["enabled"])),
            ["scale"] = PyJson.ToPlain(found["scale"]),
            ["max_files"] = (long)Refs.MaxFiles,
            ["max_bytes"] = (long)Refs.MaxBytes,
            ["used"] = (long)Refs.Used,
        };
    }

    Row With(Row row, params (string Key, object? Value)[] extra)
    {
        var copy = row.Copy();
        foreach (var (k, v) in extra) copy[k] = v;
        return copy;
    }

    public Task<Reply> RefsTab(Req req) => Task.FromResult(Answer(RefState()));

    public Task<Reply> RefFile(Req req)
    {
        var name = RefName(req.Match.GetValueOrDefault("name"));
        var blob = CallRefs(() => Refs.ReadRef(name, RefDir));
        var sniffed = WebTools.Sniff(blob);
        if (sniffed == null || !RefKinds.TryGetValue(sniffed, out var kind)) throw new Fail(415, "not a png, jpeg or webp");
        return Task.FromResult(Reply.Bytes(blob, kind).With("Content-Disposition", "inline"));
    }

    public static byte[]? StrictBase64(string text)
    {
        if (Base64Re.Match(text) == null || text.Length % 4 != 0) return null;
        try
        {
            return Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public Task<Reply> RefUpload(Req req)
    {
        var data = Body(req);
        var raw = data.TryGetPropertyValue("data", out var n) ? PyJson.ToPlain(n) : null;
        if (raw is not string text || text.Length == 0) throw new Fail(400, "send a file");
        var parts = Py.Split(text, ",", 1);
        var blob = StrictBase64(parts[^1]) ?? throw new Fail(400, "bad file data");
        if (blob.Length > Refs.MaxBytes) throw new Fail(413, "max 4 MB per picture");
        var sniffed = WebTools.Sniff(blob);
        if (sniffed == null || !RefKinds.ContainsKey(sniffed)) throw new Fail(415, "png, jpeg or webp only");
        var name = CallRefs(() => Refs.SaveRef(blob, RefDir, Platform.Clock, Platform.Secrets));
        Platform.Out.Print(Py.F("web: added reference image %s", name));
        return Task.FromResult(Answer(With(RefState(), ("ok", true), ("name", name))));
    }

    public Task<Reply> RefDelete(Req req)
    {
        var data = Body(req);
        var name = RefName(data.TryGetPropertyValue("name", out var n) ? PyJson.ToPlain(n) : null);
        CallRefs(() => Refs.DeleteRef(name, RefDir));
        Platform.Out.Print(Py.F("web: deleted reference image %s", name));
        return Task.FromResult(Answer(With(RefState(), ("ok", true))));
    }

    public Task<Reply> RefSettings(Req req)
    {
        var data = Body(req);
        bool? enabled = null;
        double? scale = null;
        if (data.ContainsKey("enabled")) enabled = Flag(data, "enabled");
        if (data.ContainsKey("scale"))
        {
            var raw = PyJson.ToPlain(data["scale"]);
            if (raw is not (long or double) || !double.IsFinite(Py.Float(raw)) || !(0 <= Py.Float(raw) && Py.Float(raw) <= 1))
                throw new Fail(400, "scale must be a number from 0 to 1");
            scale = Py.Round(Py.Float(raw), 2);
        }
        if (enabled == null && scale == null) throw new Fail(400, "nothing to change");
        CallRefs(() => Refs.SaveSettings(enabled, scale, RefDir));
        Platform.Out.Print(Py.F("web: reference settings enabled=%s scale=%s", enabled, scale));
        return Task.FromResult(Answer(With(RefState(), ("ok", true))));
    }

    public async Task<Reply> RefTest(Req req)
    {
        var data = Body(req);
        var extra = Text(data, "prompt", 0, 300);
        var image = ToolImage() ?? throw new Fail(503, "no image service");
        var pics = Refs.LoadRefs(RefDir);
        if (pics.Count == 0) throw new Fail(409, "add a reference picture first");
        var found = Refs.Settings(RefDir);
        var scale = Py.Float(PyJson.ToPlain(found["scale"]));
        RateLimits.Hit("image", 5.0);
        if (Client.Gpu != null) await Client.Gpu.Ensure("image");
        var prompt = Selfie + (extra.Length > 0 ? ", " + extra : "");
        var blob = await image.Generate(prompt, selfPortrait: true, refs: pics, refScale: scale);
        if (WebTools.Sniff(blob) == null) throw new Fail(502, "the image service didn't send a picture back");
        SetLastImage(blob);
        var name = Gallery.Add(blob, "ref test: " + prompt, true, "test");
        Platform.Out.Print(Py.F("web: test render with %d references at %.2f", pics.Count, scale));
        return Answer(new Row { ["ok"] = true, ["name"] = name, ["used"] = (long)pics.Count, ["scale"] = scale, ["enabled"] = PyJson.ToPlain(found["enabled"]) });
    }
}
