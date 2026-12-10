namespace Cinder.Core;

public sealed class Row : OrderedDictionary<string, object?>
{
    public Row()
    {
    }

    public Row(IEnumerable<KeyValuePair<string, object?>> pairs)
    {
        foreach (var kv in pairs) this[kv.Key] = kv.Value;
    }

    public object? Get(string key) => TryGetValue(key, out var v) ? v : null;

    public string Str(string key) => Get(key) switch
    {
        null => "",
        string s => s,
        var o => Py.Str(o),
    };

    public string? NStr(string key) => Get(key) is { } o ? Py.Str(o) : null;

    public long Long(string key) => Get(key) switch
    {
        null => 0,
        long l => l,
        int i => i,
        double d => (long)d,
        bool b => b ? 1 : 0,
        var o => Py.Int(o),
    };

    public long? NLong(string key) => Get(key) is null ? null : Long(key);

    public double Dbl(string key) => Get(key) switch
    {
        null => 0.0,
        double d => d,
        long l => l,
        int i => i,
        var o => Py.Float(o),
    };

    public double? NDbl(string key) => Get(key) is null ? null : Dbl(key);

    public bool Bool(string key) => Py.Truthy(Get(key));

    public Row Copy() => new(this);
}
