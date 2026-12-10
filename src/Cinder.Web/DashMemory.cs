using System.Text.Json.Nodes;
using Cinder.Core;

namespace Cinder.Web;

public partial class Dash
{
    public Row MemoryInfo(Memory memory)
    {
        long size = 0;
        var path = Config.DbPath ?? "";
        foreach (var p in new[] { path, path + "-wal" })
        {
            try
            {
                if (File.Exists(p)) size += new FileInfo(p).Length;
            }
            catch (IOException)
            {
            }
        }
        return new Row { ["facts"] = memory.Count("facts"), ["messages"] = memory.Count("messages"), ["db_bytes"] = size };
    }

    public Task<Reply> ClearNotes(Req req)
    {
        var data = Body(req);
        var memory = Memory;
        var token = data.TryGetPropertyValue("confirm", out var n) ? PyJson.ToPlain(n) : null;
        var held = Confirm;
        Confirm = null;
        if (!Py.Truthy(token))
        {
            Confirm = (Platform.Secrets.TokenUrlSafe(16), Clock() + 60);
            return Task.FromResult(Answer(new Row { ["confirm"] = Confirm.Value.Token, ["facts"] = memory.Count("facts") }));
        }
        if (held == null || held.Value.Until < Clock() || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Py.Utf8(Py.Str(token)), Py.Utf8(held.Value.Token)))
            return Task.FromResult(Answer(new Row { ["error"] = "confirm expired, try again" }, 409));
        var count = memory.Count("facts");
        memory.WipeFacts();
        Platform.Out.Print(Py.F("web: cleared %d notes", count));
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["cleared"] = count }));
    }

    public Row AboutNames(Memory memory)
    {
        var output = new Row();
        foreach (var about in memory.FactCounts().Keys)
        {
            if (about is "self" or "server")
            {
                output[about] = about;
                continue;
            }
            string? name;
            try
            {
                name = Live?.MemberName(Py.Int(about));
            }
            catch (Exception e) when (e is TypeError or ValueError)
            {
                name = null;
            }
            output[about] = name is { Length: > 0 } ? name : memory.NameOf(about) is { Length: > 0 } known ? known : "someone";
        }
        return output;
    }

    public string PickAbout(Memory memory, object? value)
    {
        var text = Py.Strip(Py.Truthy(value) ? Py.Str(value) : "");
        if (text is "" or "self" or "server") return text.Length > 0 ? text : "server";
        foreach (var (about, name) in AboutNames(memory))
            if (Py.Lower((string)name!) == Py.Lower(text)) return about;
        var found = memory.IdOf(text);
        if (found is not { } f || f == 0) throw new Fail(400, "don't know anyone called that");
        return Py.Str(f);
    }

    public async Task<Reply> MemoryTab(Req req)
    {
        var memory = Memory;
        var query = Py.Head(req.Query.GetValueOrDefault("q", ""), 100);
        var labels = AboutNames(memory);
        var about = Py.Head(req.Query.GetValueOrDefault("about", ""), 100);
        var kind = req.Query.GetValueOrDefault("kind", "");
        var weight = req.Query.GetValueOrDefault("weight", "");
        List<string>? abouts = null;
        if (about.Length > 0)
            abouts = labels.Where(kv => Py.Lower((string)kv.Value!) == Py.Lower(about) || kv.Key == about).Select(kv => kv.Key).ToList();
        object? level = Py.IsDigitStr(weight) && Py.Int(weight) is >= 1 and <= 5 ? Py.Int(weight) : null;
        var facts = memory.ListFacts(query, about: abouts, kind: Db.Kinds.Contains(kind) ? kind : null, weight: level);
        var counts = memory.FactCounts();
        var people = new Row();
        foreach (var (a, c) in counts)
        {
            var label = labels.TryGetValue(a, out var l) ? (string)l! : "someone";
            people[label] = (people.TryGetValue(label, out var had) ? (long)had! : 0L) + c;
        }
        var reflector = Client.Reflector;
        var chars = memory.Sql.Scalar("SELECT COALESCE(SUM(LENGTH(text)), 0) FROM facts");
        var consent = new Dictionary<long, long>();
        foreach (var r in memory.Sql.Rows("SELECT opted_in, COUNT(*) AS n FROM consent GROUP BY opted_in")) consent[r.Long("opted_in")] = r.Long("n");
        var names = new List<string>();
        foreach (var userId in Py.Sorted(memory.OptedInIds(), x => x))
        {
            var name = Live?.MemberName(userId);
            if (!string.IsNullOrEmpty(name)) names.Add(name);
        }
        var stats = MemoryInfo(memory);
        stats["chars"] = chars;
        return Answer(new Row
        {
            ["facts"] = facts.Select(f => new Row
            {
                ["id"] = f.Get("id"), ["text"] = f.Get("text"), ["ts"] = f.Get("ts"),
                ["about"] = labels.TryGetValue(f.Str("about"), out var lab) ? lab : "someone",
                ["kind"] = f.Get("kind"), ["weight"] = f.Get("weight"), ["last_used"] = f.Get("last_used"), ["created"] = f.Get("created"),
            }).ToList(),
            ["people"] = Py.Sorted(people.ToList(), kv => -(long)kv.Value!).Select(kv => new Row { ["name"] = kv.Key, ["count"] = kv.Value }).ToList(),
            ["kinds"] = Db.Kinds.ToList(),
            ["log"] = memory.MemoryLog(100),
            ["summaries"] = memory.Summaries().Select(r => new Row
            {
                ["channel"] = Py.Str(r.Get("channel_id")),
                ["name"] = ChannelName(r.Long("channel_id")) is { Length: > 0 } cn ? cn : "channel",
                ["text"] = r.Get("text"),
                ["ts"] = r.Get("ts"),
            }).ToList(),
            ["reflect"] = reflector?.Status(),
            ["stats"] = stats,
            ["consent"] = new Row { ["opted_in"] = consent.GetValueOrDefault(1, 0), ["opted_out"] = consent.GetValueOrDefault(0, 0), ["names"] = names },
            ["training"] = await TrainingInfo.Get(),
        });
    }

    public (string Kind, long Weight) FactFields(JsonObject data)
    {
        var raw = data.TryGetPropertyValue("kind", out var k) ? PyJson.ToPlain(k) : null;
        var kind = Py.Truthy(raw) ? raw : "fact";
        if (kind is not string sort || !Db.Kinds.Contains(sort)) throw new Fail(400, "kind must be one of " + string.Join(", ", Db.Kinds));
        var weight = data.TryGetPropertyValue("weight", out var w) ? PyJson.ToPlain(w) : 3L;
        if (weight is not long level || level < 1 || level > 5) throw new Fail(400, "weight must be 1-5");
        return (sort, level);
    }

    public string SafeText(JsonObject data)
    {
        try
        {
            return Mind.CheckText(Text(data, "text", 1, 500));
        }
        catch (Refused err)
        {
            Memory.LogMemory("drop", Py.F("dashboard note refused: %s", err.PyStr), "dashboard");
            throw new Fail(400, Py.F("not saved: %s", err.PyStr));
        }
    }

    static object? Field(JsonObject data, string key) => data.TryGetPropertyValue(key, out var n) ? PyJson.ToPlain(n) : null;

    public Task<Reply> FactAdd(Req req)
    {
        var data = Body(req);
        var text = SafeText(data);
        var (kind, weight) = FactFields(data);
        var about = PickAbout(Memory, Field(data, "about"));
        var factId = Memory.AddFact(text, about: about, kind: kind, weight: weight);
        Memory.LogMemory("add", text, "dashboard", about: about);
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["id"] = factId }));
    }

    public long FactId(JsonObject data)
    {
        if (Field(data, "id") is not long value || value < 1) throw new Fail(400, "bad fact id");
        return value;
    }

    public Task<Reply> FactEdit(Req req)
    {
        var data = Body(req);
        var factId = FactId(data);
        var text = SafeText(data);
        var (sort, level) = FactFields(data);
        var kind = data.ContainsKey("kind") ? sort : null;
        object? weight = data.ContainsKey("weight") ? level : null;
        var about = Py.Truthy(Field(data, "about")) ? PickAbout(Memory, Field(data, "about")) : null;
        if (Memory.UpdateFact(factId, text, kind: kind, weight: weight, about: about) == 0) throw new Fail(404, "no such fact");
        Memory.LogMemory("update", text, "dashboard", about: about ?? Memory.GetFact(factId)!.Get("about"));
        return Task.FromResult(Answer(new Row { ["ok"] = true }));
    }

    public Task<Reply> FactDelete(Req req)
    {
        var data = Body(req);
        var fact = Memory.GetFact(FactId(data));
        if (fact == null || Memory.DeleteFact(fact.Long("id")) == 0) throw new Fail(404, "no such fact");
        Memory.LogMemory("delete", fact.Get("text"), "dashboard", about: fact.Get("about"));
        return Task.FromResult(Answer(new Row { ["ok"] = true }));
    }

    public Task<Reply> SummaryEdit(Req req)
    {
        var data = Body(req);
        var channel = Snowflake(data, "channel")!.Value;
        string text;
        try
        {
            text = Mind.CleanSummary(Text(data, "text", 1, 600));
        }
        catch (Refused err)
        {
            throw new Fail(400, Py.F("not saved: %s", err.PyStr));
        }
        var old = Memory.Summary(channel);
        var upto = old != null ? old.Get("upto_message_id") : Memory.Sql.Scalar("SELECT COALESCE(MAX(id), 0) FROM messages WHERE channel_id=?", channel);
        Memory.SetSummary(channel, text, upto!);
        Memory.LogMemory("summary", Py.F("channel %s summary edited", channel), "dashboard");
        return Task.FromResult(Answer(new Row { ["ok"] = true }));
    }

    public Task<Reply> SummaryClear(Req req)
    {
        var data = Body(req);
        var channel = Snowflake(data, "channel")!.Value;
        if (Memory.ClearSummary(channel) == 0) throw new Fail(404, "no summary for that channel");
        Memory.LogMemory("summary", Py.F("channel %s summary cleared", channel), "dashboard");
        return Task.FromResult(Answer(new Row { ["ok"] = true }));
    }

    public Task<Reply> ReflectNow(Req req)
    {
        Body(req);
        var reflector = Client.Reflector ?? throw new Fail(409, "reflection isn't running");
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["state"] = reflector.Request() }));
    }

    public Task<Reply> FactWipe(Req req)
    {
        var data = Body(req);
        if (Field(data, "confirm") is not "wipe") throw new Fail(400, "type wipe to confirm");
        var count = Memory.Count("facts");
        Memory.WipeFacts();
        Platform.Out.Print(Py.F("web: wiped %d notes", count));
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["cleared"] = count }));
    }

    public List<Row> BackupList()
    {
        if (!Directory.Exists(Backups)) return [];
        var output = new List<Row>();
        var names = Directory.EnumerateFileSystemEntries(Backups).Select(p => System.IO.Path.GetFileName(p)!);
        foreach (var name in Py.Sorted(names, true))
            if (Backup.Match(name) != null)
                output.Add(new Row { ["name"] = name, ["file"] = Py.Split(name, "-", 1)[0], ["bytes"] = new FileInfo(System.IO.Path.Join(Backups, name)).Length });
        return output.Take(100).ToList();
    }

    static string Strftime(string format, double t)
    {
        var at = DateTimeOffset.FromUnixTimeSeconds((long)Math.Floor(t)).ToLocalTime();
        return format.Replace("%Y", at.Year.ToString("D4")).Replace("%m", at.Month.ToString("D2")).Replace("%d", at.Day.ToString("D2"))
            .Replace("%H", at.Hour.ToString("D2")).Replace("%M", at.Minute.ToString("D2")).Replace("%S", at.Second.ToString("D2"));
    }

    static string Stamp(double now) => Strftime("%Y%m%d-%H%M%S", now) + Py.F("-%03d", (long)Math.Truncate(now * 1000 % 1000));

    public string? BackUp(string name)
    {
        var path = System.IO.Path.Join(Root, Files[name]);
        if (!File.Exists(path) && !Directory.Exists(path)) return null;
        Directory.CreateDirectory(Backups);
        var now = Clock();
        var ext = Py.RSplit(Files[name], ".", 1)[1];
        var target = System.IO.Path.Join(Backups, Py.F("%s-%s.%s", name, Stamp(now), ext));
        while (File.Exists(target) || Directory.Exists(target))
        {
            now += 0.001;
            target = System.IO.Path.Join(Backups, Py.F("%s-%s.%s", name, Stamp(now), ext));
        }
        File.WriteAllBytes(target, File.ReadAllBytes(path));
        return System.IO.Path.GetFileName(target);
    }

    public void WriteFile(string name, string text)
    {
        var path = System.IO.Path.Join(Root, Files[name]);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new System.Text.UTF8Encoding(false));
        File.Move(tmp, path, true);
    }

    public string FileName(JsonObject data)
    {
        if (Field(data, "name") is not string name || !Files.ContainsKey(name)) throw new Fail(400, "unknown file");
        return name;
    }

    public Task<Reply> PersonaTab(Req req)
    {
        var files = new Row();
        foreach (var (name, file) in Files)
        {
            var path = System.IO.Path.Join(Root, file);
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) throw new FileNotFoundException(path);
                files[name] = new Row
                {
                    ["file"] = file, ["text"] = File.ReadAllText(path, new System.Text.UTF8Encoding(false, true)), ["bytes"] = info.Length,
                    ["mtime"] = (info.LastWriteTimeUtc - DateTime.UnixEpoch).Ticks / 1e7,
                };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                files[name] = new Row { ["file"] = file, ["text"] = "", ["bytes"] = 0L, ["mtime"] = null };
            }
        }
        return Task.FromResult(Answer(new Row { ["files"] = files, ["backups"] = BackupList() }));
    }

    public Task<Reply> PersonaDiff(Req req)
    {
        var data = Body(req);
        var name = FileName(data);
        var text = Text(data, "text", 0, 400000, strip: false);
        var old = ReadFile(name);
        var diff = Difflib.UnifiedDiff(Py.SplitLines(old), Py.SplitLines(text), "saved", "yours", lineterm: "", n: 2);
        return Task.FromResult(Answer(new Row { ["diff"] = string.Join("\n", diff), ["same"] = old == text }));
    }

    public Task<Reply> PersonaSave(Req req)
    {
        var data = Body(req);
        var name = FileName(data);
        var text = Text(data, "text", 1, 400000, strip: false);
        var backup = BackUp(name);
        WriteFile(name, text);
        Platform.Out.Print(Py.F("web: saved %s (backup %s)", Files[name], backup));
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["backup"] = backup }));
    }

    public Task<Reply> PersonaReload(Req req)
    {
        Body(req);
        if (!HasAgent()) throw new Fail(503, "her brain isn't wired up");
        var persona = Agent.ReadPersona(System.IO.Path.Join(Root, Files["persona"]));
        SetPersona(persona);
        Platform.Out.Print("web: persona reloaded");
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["chars"] = (long)Py.Len(persona) }));
    }

    public Task<Reply> PersonaRevert(Req req)
    {
        var data = Body(req);
        var raw = Field(data, "backup");
        var backup = Py.Truthy(raw) ? Py.Str(raw) : "";
        if (Backup.Match(backup) == null || !File.Exists(System.IO.Path.Join(Backups, backup))) throw new Fail(404, "no such backup");
        var name = Py.Split(backup, "-", 1)[0];
        var saved = BackUp(name);
        WriteFile(name, File.ReadAllText(System.IO.Path.Join(Backups, backup), new System.Text.UTF8Encoding(false, true)));
        Platform.Out.Print(Py.F("web: reverted %s to %s", Files[name], backup));
        return Task.FromResult(Answer(new Row { ["ok"] = true, ["name"] = name, ["backup"] = saved }));
    }
}
