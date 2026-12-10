using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public sealed class Gallery
{
    public static readonly PyRegex NameRe = Py.Re(@"^\d{13}-[0-9a-f]{8}\.(png|jpg|gif|webp)$");
    public static readonly Dictionary<string, string> Types = new() { ["png"] = "image/png", ["jpg"] = "image/jpeg", ["gif"] = "image/gif", ["webp"] = "image/webp" };

    public Gallery(string folder, int keep = 30, long cap = 80 * 1024 * 1024, Func<double>? clock = null, ISecrets? secrets = null)
    {
        Folder = folder;
        Keep = keep;
        Cap = cap;
        Clock = clock ?? SystemClock.Instance.Time;
        Secrets = secrets ?? new SystemSecrets();
    }

    public string Folder { get; }
    public int Keep { get; set; }
    public long Cap { get; set; }
    public Func<double> Clock { get; set; }
    public ISecrets Secrets { get; }

    string P(string name) => System.IO.Path.Join(Folder, name);

    public string Add(byte[] data, string prompt = "", bool mine = false, string source = "gallery")
    {
        var sniffed = WebTools.Sniff(data);
        var kind = sniffed == "jpeg" ? "jpg" : sniffed;
        if (kind == null) throw new ValueError("not an image");
        Directory.CreateDirectory(Folder);
        var name = Py.F("%013d-%s.%s", (long)Math.Floor(Clock() * 1000), Secrets.TokenHex(4), kind);
        File.WriteAllBytes(P(name), data);
        var meta = new Row { ["prompt"] = Py.Head(prompt, 500), ["mine"] = mine, ["source"] = source };
        File.WriteAllText(P(name + ".json"), Py.JsonDumps(meta));
        Trim();
        return name;
    }

    public Row Meta(string name)
    {
        try
        {
            var loaded = PyJson.ToPlain(PyJson.Loads(File.ReadAllText(P(name + ".json"), new System.Text.UTF8Encoding(false, true))));
            return loaded is IEnumerable<KeyValuePair<string, object?>> map ? new Row(map) : new Row { ["__not_dict__"] = loaded };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PyError or System.Text.DecoderFallbackException)
        {
            return new Row();
        }
    }

    public void Drop(string name)
    {
        foreach (var p in new[] { P(name), P(name + ".json") })
            if (File.Exists(p)) File.Delete(p);
    }

    public List<string> Names()
    {
        if (!Directory.Exists(Folder)) return [];
        return Py.Sorted(Directory.EnumerateFileSystemEntries(Folder).Select(f => System.IO.Path.GetFileName(f)!).Where(f => NameRe.Match(f) != null), reverse: true);
    }

    public void Trim()
    {
        long total = 0;
        var i = 0;
        foreach (var name in Names())
        {
            total += new FileInfo(P(name)).Length;
            if (i >= Keep || total > Cap) Drop(name);
            i++;
        }
    }

    public List<Row> List()
    {
        Trim();
        var output = new List<Row>();
        foreach (var name in Names())
        {
            var meta = Meta(name);
            output.Add(new Row
            {
                ["name"] = name,
                ["ts"] = Py.ParseInt(name[..13]) / 1000.0,
                ["prompt"] = meta.TryGetValue("prompt", out var p) ? p : "",
                ["mine"] = Py.Truthy(meta.Get("mine")),
                ["bytes"] = new FileInfo(P(name)).Length,
                ["source"] = Py.Truthy(meta.Get("source")) ? meta.Get("source") : "gallery",
            });
        }
        return output;
    }

    public (byte[] Data, string Type) Read(object? name)
    {
        var n = Py.Str(name ?? "");
        if (NameRe.Match(n) == null) throw new Fail(404, "no such image");
        if (!File.Exists(P(n))) throw new Fail(404, "no such image");
        return (File.ReadAllBytes(P(n)), Types[Py.RSplit(n, ".", 1)[1]]);
    }
}

public partial class Dash
{
    static readonly PyRegex NegativeLine = Py.Re(@"^NEGATIVE\s*=\s*", PyReFlags.M);
    static readonly PyRegex Literal = Py.Re(@"\s*(?:""((?:[^""\\\n]|\\.)*)""|'((?:[^'\\\n]|\\.)*)')");

    public static string? ReadNegative(string path)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        var m = NegativeLine.Search(text);
        if (m == null) return null;
        var pos = m.End();
        var paren = false;
        while (pos < text.Length && text[pos] is ' ' or '\t') pos++;
        if (pos < text.Length && text[pos] == '(')
        {
            paren = true;
            pos++;
        }
        var sb = new System.Text.StringBuilder();
        var any = false;
        while (true)
        {
            while (pos < text.Length && (text[pos] is ' ' or '\t' || (paren && text[pos] is '\n' or '\r'))) pos++;
            var lit = Literal.Match(text, pos);
            if (lit == null) break;
            var body = lit.Group(1) ?? lit.Group(2) ?? "";
            sb.Append(body.Replace("\\\"", "\"").Replace("\\'", "'").Replace("\\n", "\n").Replace("\\\\", "\\"));
            any = true;
            pos = lit.End();
        }
        while (pos < text.Length && text[pos] is ' ' or '\t' or '\n' or '\r') pos++;
        if (paren && (pos >= text.Length || text[pos] != ')')) return null;
        return any ? sb.ToString() : null;
    }

    public IImageClient? ToolImage() => ToolsImpl?.Image;

    public void SetLastImage(byte[] blob)
    {
        if (ToolsImpl != null) ToolsImpl.LastImage = blob;
    }

    object WaitOf(Profile prof, string kind)
    {
        if (prof.LastChange(kind) is not { } last) return 0L;
        var v = Profiles.Gap(kind) - (prof.Now() - last);
        return v > 0 ? v : 0L;
    }

    public async Task<Reply> ProfileTab(Req req)
    {
        var prof = Profile;
        object? live;
        try
        {
            live = await Live!.Profile();
        }
        catch (Exception err)
        {
            live = new Row { ["error"] = Py.Head(Board.Redact.Invoke(ErrText(err)), 200) };
        }
        var memory = Memory;
        var kinds = new[] { "status", "bio", "pronouns", "username", "avatar", "banner" };
        var waits = new Row();
        if (prof != null) foreach (var k in kinds) waits[k] = WaitOf(prof, k);
        return Answer(new Row
        {
            ["live"] = live,
            ["status"] = new Row { ["kind"] = memory.GetState("status_kind"), ["text"] = memory.GetState("status_text") },
            ["bio"] = memory.GetState("bio"),
            ["pronouns"] = memory.GetState("pronouns"),
            ["self_edit"] = memory.GetState("profile_on") != "0",
            ["history"] = prof != null ? prof.History(50) : new List<Row>(),
            ["waits"] = waits,
            ["names_left"] = prof?.NamesLeft(),
            ["names_per_hour"] = (long)Profiles.NamesPerHour,
            ["kinds"] = Profiles.StatusKinds.ToList(),
            ["max"] = new Row { ["status"] = (long)Profiles.StatusMax, ["bio"] = (long)Profiles.BioMax, ["pronouns"] = (long)Profiles.PronounsMax, ["username"] = 32L },
        });
    }

    public async Task<Reply> ProfileRun(JsonObject data, Func<RunContext, Task<string?>> call)
    {
        if (Profile == null) throw new Fail(503, "profile tools aren't wired up");
        var force = Flag(data, "force");
        string output;
        try
        {
            output = Py.Str(await call(Ctx(force: force)));
        }
        catch (Exception err) when (err is ValueError or WebError)
        {
            throw new Fail(400, ((PyError)err).PyStr);
        }
        if (!output.StartsWith("done", StringComparison.Ordinal)) throw new Fail(409, output);
        Live?.Forget();
        Platform.Out.Print("web: profile " + output);
        return Answer(new Row { ["ok"] = true, ["said"] = output });
    }

    public Task<Reply> ProfileStatus(Req req)
    {
        var data = Body(req);
        var kind = Get(data, "kind", "custom");
        if (kind is not string k || !Profiles.StatusKinds.Contains(k)) throw new Fail(400, "kind must be one of " + string.Join(", ", Profiles.StatusKinds));
        var text = Text(data, "text", 1, 128);
        return ProfileRun(data, ctx => Profile!.SetStatus(ctx, text, k));
    }

    public Task<Reply> ProfileBio(Req req)
    {
        var data = Body(req);
        var text = Text(data, "text", 1, 400);
        return ProfileRun(data, ctx => Profile!.SetBio(ctx, text));
    }

    public Task<Reply> ProfilePronouns(Req req)
    {
        var data = Body(req);
        var text = Text(data, "text", 1, 40);
        return ProfileRun(data, ctx => Profile!.SetPronouns(ctx, text));
    }

    public Task<Reply> ProfileUsername(Req req)
    {
        var data = Body(req);
        var name = Text(data, "text", 2, 32);
        return ProfileRun(data, ctx => Profile!.SetUsername(ctx, name));
    }

    public Task<Reply> ProfilePicture(Req req)
    {
        var data = Body(req);
        var kind = Get(data, "kind");
        if (kind is not ("avatar" or "banner")) throw new Fail(400, "kind must be avatar or banner");
        var k = (string)kind;
        if (Py.Truthy(Get(data, "url")))
        {
            var url = Text(data, "url", 8, 2000);
            return ProfileRun(data, ctx => Profile!.Picture(ctx, url, k));
        }
        var raw = Get(data, "data");
        if (raw is not string s || s.Length == 0) throw new Fail(400, "send a file or a url");
        var blob = StrictBase64(Py.Split(s, ",", 1)[^1]) ?? throw new Fail(400, "bad file data");
        return ProfileRun(data, ctx => Profile!.SetPicture(ctx, k, blob));
    }

    public void KeepImage(byte[] data, string prompt = "", bool mine = false) => Gallery.Add(data, prompt, mine, "discord");

    public string ReadFile(string name)
    {
        try
        {
            return File.ReadAllText(System.IO.Path.Join(Root, Files[name]));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    public Task<Reply> ImagesTab(Req req) => Task.FromResult(Answer(new Row
    {
        ["gallery"] = Gallery.List(),
        ["look"] = ReadFile("look"),
        ["negative"] = ReadNegative(System.IO.Path.Join(Root, "services", "image_server.py")),
        ["channels"] = ChannelRows(Live!.TextChannels()),
    }));

    public Task<Reply> GalleryFile(Req req)
    {
        var name = req.Match.GetValueOrDefault("name");
        var (blob, kind) = Gallery.Read(name);
        return Task.FromResult(Reply.Bytes(blob, kind));
    }

    public async Task<Reply> ImageMake(Req req)
    {
        var data = Body(req);
        var prompt = Text(data, "prompt", 1, 500);
        var mine = Flag(data, "mine");
        var image = ToolImage() ?? throw new Fail(503, "no image service");
        RateLimits.Hit("image", 5.0);
        image.Warm = "sfw";
        if (Gpu != null) await Gpu.Ensure("image");
        var blob = await image.Generate(prompt, selfPortrait: mine);
        SetLastImage(blob);
        var name = Gallery.Add(blob, prompt, mine);
        return Answer(new Row { ["ok"] = true, ["name"] = name });
    }

    public async Task<Reply> ImagePost(Req req)
    {
        var data = Body(req);
        var (blob, _) = Gallery.Read(Get(data, "name"));
        var channel = PickChannel(data, "text", "voice");
        RateLimits.Hit("send", 1.0);
        var ext = Py.RSplit(Py.Str(Get(data, "name")), ".", 1)[1];
        long sent;
        try
        {
            var surface = Client.Surface ?? throw new PyError("AttributeError", "'NoneType' object has no attribute 'send_image'");
            sent = await surface.SendImage(channel, blob, "image." + ext);
        }
        catch (ValueError err)
        {
            throw new Fail(400, err.PyStr);
        }
        return Answer(new Row { ["ok"] = true, ["id"] = WebMod.Sid(sent) });
    }

    public Task<Reply> ImageUse(Req req)
    {
        var data = Body(req);
        var (blob, _) = Gallery.Read(Get(data, "name"));
        var kind = Get(data, "kind");
        if (kind is not ("avatar" or "banner")) throw new Fail(400, "kind must be avatar or banner");
        return ProfileRun(data, ctx => Profile!.SetPicture(ctx, (string)kind, blob));
    }
}
