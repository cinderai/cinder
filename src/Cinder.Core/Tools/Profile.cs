namespace Cinder.Core;

public partial class Profile : IToolGroup
{
    static readonly PyRegex Banned = Py.Re(@"[@#:]|```");
    static readonly PyRegex PronounShape = Py.Re(@"[\w/ ,.'-]+");

    readonly Platform platform;

    public Profile(Memory memory, Platform platform, IFetcher? fetcher = null, IAccount? account = null)
    {
        this.platform = platform;
        Memory = memory;
        Fetcher = fetcher;
        Account = account;
        Memory.Sql.Script(Profiles.Table);
    }

    public Memory Memory { get; }
    public IFetcher? Fetcher { get; set; }
    public IToolbox? Tools { get; set; }
    public IAccount? Account { get; set; }

    public IReadOnlyList<ToolSpec> Handlers() =>
    [
        new("set_status", "Profile.set_status", ["text"], ["kind"], (ctx, a) => SetStatus(ctx, a.Get("text"), a.Get("kind", "custom"))),
        new("set_bio", "Profile.set_bio", ["text"], [], (ctx, a) => SetBio(ctx, a.Get("text"))),
        new("set_avatar_from_url", "Profile.set_avatar_from_url", ["url"], [], (ctx, a) => SetAvatarFromUrl(ctx, a.Get("url"))),
        new("set_banner_from_url", "Profile.set_banner_from_url", ["url"], [], (ctx, a) => SetBannerFromUrl(ctx, a.Get("url"))),
        new("set_username", "Profile.set_username", ["name"], [], (ctx, a) => SetUsername(ctx, a.Get("name"))),
        new("set_pronouns", "Profile.set_pronouns", ["text"], [], (ctx, a) => SetPronouns(ctx, a.Get("text"))),
    ];

    public double Now() => Tools is Tools t ? t.Clock() : platform.Clock.Time();

    public long Changes(string kind, double since) =>
        Convert.ToInt64(Memory.Sql.Scalar("SELECT COUNT(*) FROM profile_log WHERE kind=? AND ts>?", kind, since));

    public double? LastChange(string kind) => Memory.Sql.Scalar("SELECT MAX(ts) FROM profile_log WHERE kind=?", kind) is { } v and not DBNull ? Convert.ToDouble(v) : null;

    public List<Row> History(int limit = 20) => Memory.Sql.Rows("SELECT * FROM profile_log ORDER BY ts DESC, id DESC LIMIT ?", limit);

    public double WaitLeft(string kind) => LastChange(kind) is { } last ? Math.Max(0, Profiles.Gap(kind) - (Now() - last)) : 0;

    public long NamesLeft() => Math.Max(0, Profiles.NamesPerHour - Changes("username", Now() - 3600));

    public string? Gate(string kind, RunContext? ctx = null, bool web = false)
    {
        var owner = ctx?.Owner ?? false;
        if (kind == "status" && Dress.IsOn(Memory)) return Dress.Refusal;
        if (kind != "status" && !owner && !WebTools.SwitchOn(Memory, "profile_on")) return "profile changes are off right now, ned has to turn them on";
        if (web && !WebTools.SwitchOn(Memory, "web_on")) return "web access is off right now, so I can't grab pictures from links";
        if (Account == null) return "can't reach my discord profile right now";
        var left = WaitLeft(kind);
        if (left != 0 && !(owner && (ctx?.Force ?? false)))
            return Py.F("changed my %s too recently, try again in %d minutes", kind, Math.Floor(left / 60) + 1);
        if (kind == "username" && NamesLeft() == 0) return "discord only lets me rename twice an hour";
        return null;
    }

    void Log(RunContext ctx, string kind, string value) =>
        Memory.Sql.Exec("INSERT INTO profile_log(kind, value, user_id, user_name, guild_id, ts) VALUES (?,?,?,?,?,?)",
            kind, value, ctx.AuthorId, ctx.AuthorName ?? "", ctx.GuildId, Now());

    public async Task<string> Done(RunContext ctx, string kind, string value, string line)
    {
        Log(ctx, kind, value);
        if (ctx.ChannelId == 0) return Py.F("done: %s", line);
        if (Tools != null && Tools.Surface != null)
        {
            var messageId = await Tools.Surface.Send(ctx.ChannelId, line);
            Tools.LogOwn(ctx, line, messageId);
        }
        return Py.F("done, and I said so in chat: %s", line);
    }

    public string Pronouns() => Memory.GetState("pronouns") ?? "";

    public string BioWithPronouns(string bio, string pronouns)
    {
        var full = Py.Strip(bio);
        if (pronouns.Length > 0) full = (full.Length > 0 ? full + "\n" : "") + "pronouns: " + pronouns;
        full = BioLink.Add(full, Memory.GetState(BioLink.Key));
        if (Py.Len(full) > Profiles.BioMax)
            throw new ValueError(Py.F("bio is too long, keep it under %d characters with the pronouns line", Profiles.BioMax - Py.Len(pronouns) - 12));
        return full;
    }

    public async Task Restore()
    {
        var kind = Memory.GetState("status_kind");
        var text = Memory.GetState("status_text");
        if (Account != null && !string.IsNullOrEmpty(kind) && !string.IsNullOrEmpty(text)) await Account.Presence(kind, text);
    }

    public async Task<string?> SetStatus(RunContext ctx, object? textArg, object? kindArg = null)
    {
        var kind = Py.Strip(Py.Lower(Py.Str(kindArg ?? "custom")));
        if (!Profiles.StatusKinds.Contains(kind)) throw new ValueError("kind must be one of " + string.Join(", ", Profiles.StatusKinds));
        var text = Profiles.CheckText(textArg);
        if (text.Length == 0 || Py.Len(text) > Profiles.StatusMax) throw new ValueError(Py.F("status has to be 1 to %d characters", Profiles.StatusMax));
        var refused = Gate("status", ctx);
        if (!string.IsNullOrEmpty(refused)) return refused;
        await Account!.Presence(kind, text);
        Memory.SetState("status_kind", kind);
        Memory.SetState("status_text", text);
        Memory.SetState(SelfStatus.ManualKey, Py.Str(Now()));
        var shown = kind == "custom" ? text : Py.F("%s %s", kind, text);
        return await Done(ctx, "status", Py.F("%s: %s", kind, text), Py.F("changed my status to %s", Profiles.Short(shown)));
    }

    public async Task<string?> SetBio(RunContext ctx, object? textArg)
    {
        var text = Profiles.CheckText(textArg);
        if (text.Length == 0) throw new ValueError("empty bio");
        var full = BioWithPronouns(text, Pronouns());
        var refused = Gate("bio", ctx);
        if (!string.IsNullOrEmpty(refused)) return refused;
        await Account!.Bio(full);
        Memory.SetState("bio", text);
        return await Done(ctx, "bio", full, Py.F("changed my bio to: %s", Profiles.Short(text)));
    }

    public async Task<string?> Picture(RunContext ctx, object? url, string kind)
    {
        if (!WebTools.IsUrl(Py.Str(url))) throw new ValueError("give me a direct http or https link to a png, jpeg or gif");
        var refused = Gate(kind, ctx, web: true);
        if (!string.IsNullOrEmpty(refused)) return refused;
        var page = await Fetcher!.Get(Py.Strip(Py.Str(url)), Profiles.AvatarMax, Profiles.AvatarTypes);
        var real = WebTools.Sniff(page.Data);
        if (real == null || !Profiles.AvatarTypes.TryGetValue(page.Kind, out var want) || real != want) throw new WebError(Py.F("that file isn't really a %s", page.Kind));
        if (page.Data.Length < Profiles.AvatarMin) throw new WebError("image is too small");
        await Account!.Edit(kind, page.Data);
        return await Done(ctx, kind, page.Url, Py.F("changed my %s", kind == "avatar" ? "pfp" : kind));
    }

    public async Task<string?> SetPicture(RunContext ctx, string kind, byte[] data)
    {
        if (kind is not ("avatar" or "banner")) throw new ValueError("avatar or banner only");
        if (!Profiles.AvatarTypes.Values.Contains(WebTools.Sniff(data))) throw new ValueError("png, jpeg or gif only");
        if (!(Profiles.AvatarMin <= data.Length && data.Length <= Profiles.AvatarMax))
            throw new ValueError(Py.F("pictures have to be %d KB to %d MB", Profiles.AvatarMin / 1024, Profiles.AvatarMax / 1024 / 1024));
        var refused = Gate(kind, ctx);
        if (!string.IsNullOrEmpty(refused)) return refused;
        await Account!.Edit(kind, data);
        return await Done(ctx, kind, Py.F("upload (%d KB)", data.Length / 1024), Py.F("changed my %s", kind == "avatar" ? "pfp" : kind));
    }

    public Task<string?> SetAvatarFromUrl(RunContext ctx, object? url) => Picture(ctx, url, "avatar");

    public Task<string?> SetBannerFromUrl(RunContext ctx, object? url) => Picture(ctx, url, "banner");

    public string CheckName(object? nameArg)
    {
        var name = Profiles.CheckText(nameArg);
        if (Cinder.Core.Tools.HasSlur(Cinder.Core.Tools.Squash(name))) throw new ValueError("can't use that word");
        if (!(2 <= Py.Len(name) && Py.Len(name) <= 32)) throw new ValueError("usernames are 2 to 32 characters");
        if (Profiles.Reserved.Search(name) != null || Banned.Search(name) != null) throw new ValueError("can't use that name");
        var mine = Cinder.Core.Tools.Squash(name);
        foreach (var other in Account?.Names() ?? [])
        {
            var theirs = Cinder.Core.Tools.Squash(other);
            if (theirs.Length > 0 && (mine == theirs || Cinder.Core.Tools.Echoes(name, other) || (theirs.Length >= 3 && mine.Contains(theirs))))
                throw new ValueError(Py.F("that's too close to %s's name", other));
        }
        return name;
    }

    public async Task<string?> SetUsername(RunContext ctx, object? nameArg)
    {
        var refused = Gate("username", ctx);
        if (!string.IsNullOrEmpty(refused)) return refused;
        var name = CheckName(nameArg);
        await Account!.Username(name);
        return await Done(ctx, "username", name, Py.F("changed my name to %s", name));
    }

    public async Task<string?> SetPronouns(RunContext ctx, object? textArg)
    {
        var text = Profiles.CheckText(textArg);
        if (text.Length == 0 || Py.Len(text) > Profiles.PronounsMax || PronounShape.FullMatch(text) == null)
            throw new ValueError("pronouns should be short, like she/her");
        var refused = Gate("pronouns", ctx);
        if (!string.IsNullOrEmpty(refused)) return refused;
        Memory.SetState("pronouns", text);
        Memory.Sql.Exec("DELETE FROM facts WHERE text LIKE 'my pronouns are %'");
        Memory.AddFact(Py.F("my pronouns are %s", text));
        var note = "";
        var bio = Memory.GetState("bio");
        if (!string.IsNullOrEmpty(bio) && Gate("bio", ctx) == null)
        {
            try
            {
                var full = BioWithPronouns(bio, text);
                await Account!.Bio(full);
                Log(ctx, "bio", full);
            }
            catch (ValueError)
            {
                note = " (bio too long to add them there)";
            }
            catch (Exception err) when (err is not OperationCanceledException and not PyCancelled)
            {
                note = " (couldn't update my bio with them)";
            }
        }
        return await Done(ctx, "pronouns", text, Py.F("my pronouns are %s now%s", text, note));
    }
}

public static partial class Profiles
{
    public const int BioMax = 400;
    public const int StatusMax = 128;
    public const int PronounsMax = 40;
    public const int AvatarMin = 2 * 1024;
    public const int AvatarMax = 8 * 1024 * 1024;
    public static readonly IReadOnlyDictionary<string, string> AvatarTypes = new Dictionary<string, string> { ["image/png"] = "png", ["image/jpeg"] = "jpeg", ["image/gif"] = "gif" };
    public const int KindGap = 600;
    public const int StatusGap = 120;

    public static double Gap(string kind)
    {
        if (kind != "status") return KindGap;
        return double.TryParse(Environment.GetEnvironmentVariable("STATUS_COOLDOWN_S"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) && n >= 0 ? n : StatusGap;
    }
    public const int NamesPerHour = 2;
    public static readonly string[] StatusKinds = ["playing", "listening", "watching", "custom"];

    public const string Table = """

        CREATE TABLE IF NOT EXISTS profile_log (
            id INTEGER PRIMARY KEY,
            kind TEXT NOT NULL,
            value TEXT NOT NULL,
            user_id INTEGER NOT NULL,
            user_name TEXT NOT NULL,
            guild_id INTEGER NOT NULL,
            ts REAL NOT NULL
        );

        """;

    public static IAgent AddPronouns(IAgent agent, Memory memory)
    {
        agent.PromptHook = notes =>
        {
            var said = memory.GetState("pronouns");
            if (!string.IsNullOrEmpty(said)) notes = (notes.Length > 0 ? notes + "\n\n" : "") + Py.F("Your pronouns are %s.", said);
            return agent.SystemPrompt(notes);
        };
        return agent;
    }

    public static string ProfileCommand(Memory memory, bool isOwner, string mode) => WebTools.SwitchCommand(memory, "profile_on", "profile changes", isOwner, mode);
}
