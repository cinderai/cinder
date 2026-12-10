namespace Cinder.Core;

public static partial class WebMod
{
    public static readonly IReadOnlyList<PyRegex> Patterns =
    [
        Py.Re(@"[\w-]{24,}\.[\w-]{6}\.[\w-]{27,}"),
        Py.Re(@"\bsk-[\w-]{8,}"),
        Py.Re(@"\b(Bearer|Bot)\s+[\w.~+/=-]{20,}", PyReFlags.I),
        Py.Re(@"\b([\w-]*(?:token|key|secret|password|passwd)[\w-]*)(\s*[=:]\s*|\""\s*:\s*\""|'\s*:\s*')([^\s\""',;&]+)", PyReFlags.I),
    ];
    public static readonly PyRegex Ansi = Py.Re(@"\x1b\[[0-9;?]*[A-Za-z]");

    public static readonly IReadOnlyList<(PyRegex Re, string Reason)> Blocks =
    [
        (Py.Re(@"can't (say|use) that word", PyReFlags.I), "slur filter"),
        (Py.Re(@"repeats what they said", PyReFlags.I), "echo of their message"),
        (Py.Re(@"already said that", PyReFlags.I), "repeating herself"),
        (Py.Re(@"no @everyone|no invite links|role pings", PyReFlags.I), "mention or invite filter"),
        (Py.Re(@"(is|are) off right now", PyReFlags.I), "switch is off"),
        (Py.Re(@"slow down|too soon|too recently|few minutes ago|twice an hour|wait a bit", PyReFlags.I), "rate limit"),
        (Py.Re(@"not posting that kind", PyReFlags.I), "picture filter"),
        (Py.Re(@"private, not going there|no logins in links|only ports|only http", PyReFlags.I), "unsafe link"),
        (Py.Re(@"too close to .*name|can't use that name", PyReFlags.I), "name filter"),
    ];

    public static string? BlockedReason(string? output)
    {
        foreach (var (re, reason) in Blocks)
            if (re.Search(output ?? "") != null) return reason;
        return null;
    }
}

public sealed class Redactor
{
    readonly List<string> values;

    public Redactor(IEnumerable<string?>? values = null)
    {
        var kept = (values ?? []).Where(v => !string.IsNullOrEmpty(v) && Py.Len(v) >= 6).Select(v => v!).Distinct(StringComparer.Ordinal);
        this.values = Py.Sorted(kept, v => Py.Len(v), reverse: true);
    }

    public IReadOnlyList<string> Values => values;

    public string Invoke(string line)
    {
        line = WebMod.Ansi.Sub("", line);
        foreach (var v in values) line = line.Replace(v, "[hidden]", StringComparison.Ordinal);
        for (var i = 0; i < WebMod.Patterns.Count; i++)
        {
            var pat = WebMod.Patterns[i];
            if (i == 3) line = pat.Sub(m => m.Group(1) + m.Group(2) + "[hidden]", line);
            else if (i == 2) line = pat.Sub(m => m.Group(1) + " [hidden]", line);
            else line = pat.Sub("[hidden]", line);
        }
        return line;
    }
}
