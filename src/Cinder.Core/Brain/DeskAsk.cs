namespace Cinder.Core;

public sealed record BrowserWish(string? Url, string? Query, string What, bool Refused = false);

public sealed record WindowWish(string Action, string? Window);

public static class DeskAsk
{
    const string Lead = CinderCore.Lead;
    const string Tail = @"(?:\s+(?:pls|plz|please|now|rn|for\s+me))*[\s.!?,]*(?:(?:and|then)\b.*)?$";
    const string OpenV = @"(?:open|launch|start|fire\s+up|boot(?:\s+up)?|pull\s+up|bring\s+up|load(?:\s+up)?)";
    const string Det = @"(?:(?:your|ur|the|a|my)\s+)?";
    const string Brow = @"(?:(?:brave|google|web|internet)\s+)?(?:browser|brave|chrome|firefox|internet|web|net)(?![\w-])";
    const string Tlds = "com|org|net|io|gg|tv|app|dev|wtf|co|me|xyz|edu|gov|info|ai|us|uk|ca|de|fm|ly|so|sh|cc|to|lol";
    const string Where = @"(?:browser|brave|google|chrome|firefox)";

    static readonly PyRegex openBrowser = Py.Re(Lead + OpenV + @"\s+(?:up\s+)?" + Det + Brow + @"(.*)$", PyReFlags.I | PyReFlags.S);
    static readonly PyRegex restGo = Py.Re(@"^[\s,;]*(?:(?:and|then|to|so)\s+)*(?:(?:go|head|navigate|surf)\s+(?:on\s+)?to\s+|visit\s+|open\s+|load\s+|pull\s+up\s+)?(\S+?)[\s.!?,]*$", PyReFlags.I | PyReFlags.S);
    static readonly PyRegex restSearch = Py.Re(@"^[\s,;]*(?:(?:and|then|so)\s+)*(?:search(?:\s+(?:google|the\s+web|the\s+internet|it))?\s+(?:for|up)|look\s+(?:up|for)|search|google(?:\s+for)?)\s+(.+)$", PyReFlags.I | PyReFlags.S);
    static readonly PyRegex goTo = Py.Re(Lead + @"(?:(?:go|head|navigate|surf)\s+(?:on\s+)?to|(?:open|visit|load|pull\s+up|bring\s+up)(?:\s+up)?)\s+(\S+)(.*)$", PyReFlags.I | PyReFlags.S);
    static readonly PyRegex searchIn = Py.Re(Lead + @"(?:search|look\s+up)\s+(?:for\s+|up\s+)?(.+?)\s+(?:in|on|using|with|via)\s+(?:your\s+|ur\s+|the\s+)?" + Where + @"\b(?:\s+(?:pls|plz|please|now|rn|for\s+me))*(?:\s+and\s+(?:then\s+)?(?:send|show|take|post|give)\b.*)?[\s.!?,]*$", PyReFlags.I | PyReFlags.S);
    static readonly PyRegex searchBrowserFor = Py.Re(Lead + @"(?:search|look\s+up|google)\s+(?:in|on|using|with)\s+(?:your\s+|ur\s+|the\s+)?" + Where + @"\s+(?:for\s+)?(.+)$", PyReFlags.I | PyReFlags.S);
    static readonly PyRegex searchEngineFor = Py.Re(Lead + @"search\s+(?:google|brave|the\s+browser)\s+for\s+(.+)$", PyReFlags.I | PyReFlags.S);
    static readonly PyRegex googleIt = Py.Re(Lead + @"google\s+(.+)$", PyReFlags.I | PyReFlags.S);
    static readonly PyRegex googleOk = Py.Re(@"\b(?:browser|brave|chrome|firefox|open|pull\s+up)\b", PyReFlags.I);
    static readonly PyRegex negated = Py.Re(@"\b(?:don'?t|dont|do\s+not|never|stop|no\s+need|without)\b[^.?!]{0,30}\b(?:open|launch|start|pull|bring|load|go|search|move|put|snap|tile|maxim\w+|minim\w+)\b", PyReFlags.I);
    static readonly PyRegex trailer = Py.Re(@"(?:\s+(?:for\s+me|pls|plz|please|real\s+quick|now|rn))+[\s.!?,]*$|[\s.!?,]+$", PyReFlags.I);
    static readonly PyRegex scheme = Py.Re(@"^[a-z][a-z0-9+.-]*:", PyReFlags.I);
    static readonly PyRegex domain = Py.Re(@"^(?:www\.)?[a-z0-9-]+(?:\.[a-z0-9-]+)*\.(?:" + Tlds + @")(?:/\S*)?$", PyReFlags.I);

    static readonly Dictionary<string, string> sites = new(StringComparer.Ordinal)
    {
        ["youtube"] = "https://www.youtube.com", ["reddit"] = "https://www.reddit.com", ["google"] = "https://www.google.com", ["twitter"] = "https://twitter.com",
        ["github"] = "https://github.com", ["wikipedia"] = "https://www.wikipedia.org", ["twitch"] = "https://www.twitch.tv", ["amazon"] = "https://www.amazon.com",
        ["netflix"] = "https://www.netflix.com", ["tiktok"] = "https://www.tiktok.com", ["instagram"] = "https://www.instagram.com", ["facebook"] = "https://www.facebook.com",
        ["spotify"] = "https://open.spotify.com", ["imgur"] = "https://imgur.com", ["stackoverflow"] = "https://stackoverflow.com", ["bing"] = "https://www.bing.com",
        ["duckduckgo"] = "https://duckduckgo.com", ["gmail"] = "https://mail.google.com", ["pinterest"] = "https://www.pinterest.com", ["ebay"] = "https://www.ebay.com",
    };

    public static string SearchUrl(string query)
    {
        var q = query.Length > 200 ? query[..200] : query;
        var url = "https://search.brave.com/search?q=" + Uri.EscapeDataString(q);
        while (url.Length > 380 && q.Length > 10)
        {
            q = q[..(q.Length * 2 / 3)];
            url = "https://search.brave.com/search?q=" + Uri.EscapeDataString(q);
        }
        return url;
    }

    public static bool Safe(string url)
    {
        UrlParts parts;
        int? port;
        try
        {
            parts = UrlParts.Split(Py.Strip(url));
            port = parts.Port;
        }
        catch (ValueError)
        {
            return false;
        }
        if (parts.Scheme != "http" && parts.Scheme != "https") return false;
        if (!string.IsNullOrEmpty(parts.Username) || !string.IsNullOrEmpty(parts.Password) || parts.Netloc.Contains('@')) return false;
        if (port != null && port != 80 && port != 443) return false;
        var host = Py.RStrip(parts.Hostname ?? "", ".");
        if (host.Length == 0) return false;
        if (IpAddr.Parse(host) != null) return WebTools.Public(host);
        return host != "localhost" && !new[] { ".localhost", ".local", ".internal", ".lan", ".home.arpa" }.Any(e => host.EndsWith(e, StringComparison.Ordinal));
    }

    static (string? Url, bool Refused) Site(string token)
    {
        var t = Py.Lower(token.Trim('.', ',', '!', '?', ';', '\'', '"', '(', ')', '<', '>'));
        if (t.Length == 0) return (null, false);
        if (scheme.Search(t) != null)
            return (t, !(t.StartsWith("http://", StringComparison.Ordinal) || t.StartsWith("https://", StringComparison.Ordinal)) || !Safe(t));
        if (sites.TryGetValue(t, out var known)) return (known, false);
        if (domain.Search(t) == null) return (null, false);
        var url = "https://" + t;
        return (url, !Safe(url));
    }

    static string CleanQuery(string raw)
    {
        var q = Py.Strip(trailer.Sub("", Py.Strip(raw)));
        return Py.Strip(q.Trim('"', '\''));
    }

    static BrowserWish? Aim(string query) => CleanQuery(query) is { Length: > 0 } q ? new BrowserWish(SearchUrl(q), q, Py.F("a search for %r", q)) : null;

    static BrowserWish Site(string url, bool refused) => new(url, null, url, refused);

    public static BrowserWish? Browser(string text)
    {
        if (negated.Search(text) != null) return null;
        if (openBrowser.Search(text) is { } open)
        {
            var rest = open.Group(1) ?? "";
            if (restSearch.Search(rest) is { } found && Aim(found.Group(1)!) is { } search) return search;
            if (restGo.Search(rest) is { } go && Site(go.Group(1)!) is ({ } url, var refused)) return Site(url, refused);
            return new BrowserWish(null, null, "");
        }
        if (goTo.Search(text) is { } to && Site(to.Group(1)!) is ({ } link, var bad)) return Site(link, bad);
        foreach (var re in new[] { searchIn, searchBrowserFor, searchEngineFor })
            if (re.Search(text) is { } hit && Aim(hit.Group(1)!) is { } query) return query;
        if (googleIt.Search(text) is { } g && googleOk.Search(text) != null && Aim(g.Group(1)!) is { } searched) return searched;
        return null;
    }

    static readonly PyRegex tile = Py.Re(Lead + @"(?:put|move|snap|tile|stick|slide|shove)\s+(.+?)\s+(?:(?:on|to|onto|in|at)\s+)?(?:the\s+)?(left|right)\b(?:\s+(?:half|side))?(?:\s+of\s+(?:the\s+|your\s+|ur\s+)?(?:screen|monitor|display))?" + Tail, PyReFlags.I | PyReFlags.S);
    static readonly PyRegex tileBare = Py.Re(Lead + @"(?:snap|tile)\s+(left|right)\b" + Tail, PyReFlags.I | PyReFlags.S);
    static readonly PyRegex alwaysTop = Py.Re(Lead + @"(?:(?:keep|pin|put)\s+(.+?)\s+always\s+on\s+top|(?:keep|pin)\s+(.+?)\s+on\s+top)" + Tail, PyReFlags.I | PyReFlags.S);
    static readonly PyRegex make = Py.Re(Lead + @"make\s+(.+?)\s+(?:go\s+)?(fullscreen|full\s+screen|maximi(?:z|s)ed|minimi(?:z|s)ed|always\s+on\s+top|centered|centred)" + Tail, PyReFlags.I | PyReFlags.S);
    static readonly PyRegex front = Py.Re(Lead + @"(?:bring|pull|put|move|raise)\s+(.+?)\s+(?:to|on|in)\s+(?:the\s+)?(?:front|top|forefront)" + Tail, PyReFlags.I | PyReFlags.S);
    static readonly PyRegex back = Py.Re(Lead + @"(?:send|put|push|move)\s+(.+?)\s+(?:to|in|at)\s+(?:the\s+)?(?:back|bottom)" + Tail, PyReFlags.I | PyReFlags.S);
    static readonly PyRegex verb = Py.Re(Lead + @"(unmaximi(?:z|s)e|unfullscreen|maximi(?:z|s)e|minimi(?:z|s)e|fullscreen|full\s+screen|restore|raise|lower|cent(?:er|re))\s+(.*?)" + Tail, PyReFlags.I | PyReFlags.S);
    static readonly PyRegex roomy = Py.Re(@"\b(?:window|app|half|screen)\b", PyReFlags.I);
    static readonly PyRegex windowWord = Py.Re(@"\bwindow\b", PyReFlags.I);

    static readonly HashSet<string> filler = new(StringComparer.Ordinal) { "the", "your", "ur", "my", "a", "this", "that", "those", "these", "window", "windows", "app", "application", "screen", "it", "them", "up" };

    static readonly (string[] Words, string Title)[] names =
    [
        (["browser", "brave", "web", "internet", "chrome", "firefox", "net"], "Brave"),
        (["paint", "pinta", "drawing"], "Pinta"),
        (["terminal", "xterm", "console"], "xterm"),
        (["files", "file", "manager", "thunar"], "Thunar"),
        (["editor", "mousepad"], "Mousepad"),
        (["steam"], "Steam"),
        (["roblox", "sober"], "Sober"),
        (["discord"], "Discord"),
        (["minecraft"], "Minecraft"),
    ];

    static readonly Dictionary<string, string> actions = new(StringComparer.Ordinal)
    {
        ["maximize"] = "maximize", ["minimize"] = "minimize", ["unmaximize"] = "unmaximize", ["unfullscreen"] = "unfullscreen", ["fullscreen"] = "fullscreen", ["full screen"] = "fullscreen",
        ["restore"] = "restore", ["raise"] = "raise", ["lower"] = "lower", ["center"] = "center", ["maximized"] = "maximize", ["minimized"] = "minimize", ["centered"] = "center", ["centerd"] = "center",
        ["always on top"] = "always_on_top",
    };

    public static (bool Ok, string? Window) Who(string who, string whole)
    {
        var words = Py.Split(Py.Lower(who)).Select(w => w.Trim('\'', '"', ',')).Where(w => w.Length > 0).ToList();
        if (words.Count > 4) return (false, null);
        var rest = words.Where(w => !filler.Contains(w)).ToList();
        if (rest.Count == 0) return (true, null);
        foreach (var (list, title) in names)
            if (rest.Any(list.Contains)) return (true, title);
        return roomy.Search(whole) != null ? (true, string.Join(" ", rest)) : (false, null);
    }

    static string Act(string word)
    {
        var key = Py.Lower(Py.Join(" ", Py.Split(word))).Replace("maximis", "maximiz").Replace("minimis", "minimiz").Replace("centre", "center");
        return actions.GetValueOrDefault(key, "");
    }

    static WindowWish? Mk(string action, string who, string whole)
    {
        var (ok, window) = Who(who, whole);
        return ok && action.Length > 0 ? new WindowWish(action, window) : null;
    }

    public static WindowWish? Window(string text)
    {
        if (negated.Search(text) != null) return null;
        if (tile.Search(text) is { } t && Mk("tile_" + Py.Lower(t.Group(2)!), t.Group(1)!, text) is { } tiled) return tiled;
        if (tileBare.Search(text) is { } b) return new WindowWish("tile_" + Py.Lower(b.Group(1)!), null);
        if (alwaysTop.Search(text) is { } a && Mk("always_on_top", a.Group(1) is { Length: > 0 } g ? g : a.Group(2)!, text) is { } top) return top;
        if (make.Search(text) is { } m && Mk(Act(m.Group(2)!), m.Group(1)!, text) is { } made) return made;
        if (front.Search(text) is { } f && Mk("raise", f.Group(1)!, text) is { } fronted) return fronted;
        if (back.Search(text) is { } k && Mk("lower", k.Group(1)!, text) is { } sent) return sent;
        if (verb.Search(text) is { } v)
        {
            var action = Act(v.Group(1)!);
            var (ok, window) = Who(v.Group(2)!, text);
            if (action is "raise" or "lower" or "restore" or "center" && ok && window == null && windowWord.Search(text) == null) return null;
            return Mk(action, v.Group(2)!, text);
        }
        return null;
    }
}
