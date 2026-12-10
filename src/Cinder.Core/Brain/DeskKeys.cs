namespace Cinder.Core;


public static class DeskKeys
{
    const string Lead = CinderCore.Lead;
    const string Tail = @"(?:\s+(?:pls|plz|please|now|rn|for\s+me))*[\s.!?,]*$";

    static readonly PyRegex negated = Py.Re(@"\b(?:don'?t|dont|do\s+not|never|did\s+you|can'?t|cannot|won'?t|why\s+(?:did|do|are|is))\b", PyReFlags.I);
    static readonly PyRegex scroll = Py.Re(Lead + @"scroll\s+(up|down|left|right)(?:\s+(?:a\s+)?(little|bit|lot|more|way\s+down|way\s+up|a\s+lot))?" + Tail, PyReFlags.I);
    static readonly PyRegex back = Py.Re(Lead + @"(?:go\s+back|back\s+a\s+page|navigate\s+back|hit\s+back)" + Tail, PyReFlags.I);
    static readonly PyRegex forward = Py.Re(Lead + @"(?:go\s+forward|navigate\s+forward)" + Tail, PyReFlags.I);
    static readonly PyRegex reload = Py.Re(Lead + @"(?:refresh|reload)(?:\s+(?:the|this)\s+(?:page|tab|site))?" + Tail, PyReFlags.I);
    static readonly PyRegex newTab = Py.Re(Lead + @"(?:open\s+)?(?:a\s+)?new\s+tab" + Tail, PyReFlags.I);
    static readonly PyRegex closeTab = Py.Re(Lead + @"close\s+(?:the\s+|this\s+|that\s+)?tab" + Tail, PyReFlags.I);
    static readonly PyRegex nextTab = Py.Re(Lead + @"(?:next|switch\s+to\s+the\s+next)\s+tab" + Tail, PyReFlags.I);
    static readonly PyRegex press = Py.Re(Lead + @"(?:press|hit|tap)\s+(?:the\s+)?(enter|return|escape|esc|tab|space|spacebar|page\s*down|page\s*up|home|end)(?:\s+key)?" + Tail, PyReFlags.I);
    static readonly PyRegex click = Py.Re(Lead + @"click(?:\s+on)?\s+(?:the\s+|that\s+|this\s+)?[""“']?([^""”'\n]{2,40}?)[""”']?" + Tail, PyReFlags.I);
    static readonly PyRegex vague = Py.Re(@"\b(?:it|that|this|there|here|something|anything|them|him|her|me|you|us|first|second|third|top|bottom|result|results|link|links|button|one|thing)\b", PyReFlags.I);

    static readonly Dictionary<string, string> keys = new(StringComparer.Ordinal)
    {
        ["enter"] = "Return", ["return"] = "Return", ["escape"] = "Escape", ["esc"] = "Escape", ["tab"] = "Tab", ["space"] = "space", ["spacebar"] = "space",
        ["pagedown"] = "Page_Down", ["pageup"] = "Page_Up", ["home"] = "Home", ["end"] = "End",
    };

    public static (string Tool, Dictionary<string, object?> Args, string What)? Parse(string text)
    {
        if (negated.Search(text) != null) return null;
        if (scroll.Search(text) is { } s)
        {
            var more = Py.Lower(s.Group(2) ?? "");
            var amount = more.Contains("lot") || more.Contains("way") || more == "more" ? 10 : more.Length > 0 ? 3 : 5;
            return ("desktop_scroll", new() { ["direction"] = Py.Lower(s.Group(1)!), ["amount"] = amount }, "scrolled " + Py.Lower(s.Group(1)!));
        }
        if (back.Search(text) != null) return ("desktop_key", new() { ["combo"] = "alt+Left" }, "went back");
        if (forward.Search(text) != null) return ("desktop_key", new() { ["combo"] = "alt+Right" }, "went forward");
        if (reload.Search(text) != null) return ("desktop_key", new() { ["combo"] = "F5" }, "reloaded the page");
        if (newTab.Search(text) != null) return ("desktop_key", new() { ["combo"] = "ctrl+t" }, "opened a new tab");
        if (closeTab.Search(text) != null) return ("desktop_key", new() { ["combo"] = "ctrl+w" }, "closed the tab");
        if (nextTab.Search(text) != null) return ("desktop_key", new() { ["combo"] = "ctrl+Tab" }, "switched tab");
        if (press.Search(text) is { } p && keys.TryGetValue(Py.Lower(p.Group(1)!).Replace(" ", ""), out var combo)) return ("desktop_key", new() { ["combo"] = combo }, "pressed " + combo);
        if (click.Search(text) is { } c)
        {
            var what = Py.Strip(c.Group(1)!);
            if (what.Length >= 2 && Py.Split(what).Count <= 6 && vague.Search(what) == null && !what.Contains(" and ", StringComparison.OrdinalIgnoreCase))
                return ("desktop_click_text", new() { ["text"] = what }, "clicked " + what);
        }
        return null;
    }
}
