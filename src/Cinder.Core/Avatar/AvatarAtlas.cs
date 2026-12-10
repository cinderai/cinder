namespace Cinder.Core;

public static partial class Avatar
{
    public static (long W, long H, int Color)? PngInfo(string path)
    {
        byte[] head;
        using (var f = System.IO.File.OpenRead(path))
        {
            head = new byte[33];
            var got = 0;
            while (got < 33)
            {
                var n = f.Read(head, got, 33 - got);
                if (n == 0) break;
                got += n;
            }
            if (got < 33) return null;
        }
        byte[] magic = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 0x1a, 10];
        if (!head.AsSpan(0, 8).SequenceEqual(magic) || head[12] != 'I' || head[13] != 'H' || head[14] != 'D' || head[15] != 'R') return null;
        var w = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(16));
        var h = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(20));
        return (w, h, head[25]);
    }

    public static HashSet<string> Files(object? atlas)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        void Add(object? v)
        {
            if (v is string s) found.Add(s);
            else if (v is Row d)
                foreach (var x in d.Values) Add(x);
        }
        if (atlas is not Row a) return found;
        Add(a.Get("base"));
        Add(a.Get("outfits"));
        foreach (var (part, key) in new[] { ("mouth", "visemes"), ("eyes", "states") })
            if (a.Get(part) is Row sec)
            {
                Add(sec.Get(key));
                Add(sec.Get("mask"));
            }
        if (a.Get("blush") is Row blush) Add(blush.Get("file"));
        return found.Where(f => File.Match(f) != null && !f.Contains("..")).ToHashSet(StringComparer.Ordinal);
    }

    static bool IsInt(object? x) => x is long or bool;

    static bool IsNum(object? x) => x is long or double or bool;

    static double Num(object? x) => x switch { long l => l, double d => d, bool b => b ? 1 : 0, _ => throw new InvalidCastException() };

    static long N(object? x) => x is bool b ? (b ? 1 : 0) : (long)x!;

    public static bool IsRect(object? r, List<object?> size) =>
        r is List<object?> l && l.Count == 4 && l.All(IsInt) && N(l[2]) > 0 && N(l[3]) > 0 && N(l[0]) >= 0 && N(l[1]) >= 0 && N(l[0]) + N(l[2]) <= Num(size[0]) && N(l[1]) + N(l[3]) <= Num(size[1]);

    public static bool IsPoint(object? p) => p is List<object?> l && l.Count == 2 && l.All(IsNum);

    public static List<object?> Union(List<object?> a, List<object?> b)
    {
        var x = Math.Min(N(a[0]), N(b[0]));
        var y = Math.Min(N(a[1]), N(b[1]));
        return [x, y, Math.Max(N(a[0]) + N(a[2]), N(b[0]) + N(b[2])) - x, Math.Max(N(a[1]) + N(a[3]), N(b[1]) + N(b[3])) - y];
    }

    static List<object?> Tail2(object? r) => ((List<object?>)r!).Skip(2).ToList();

    static bool SameList(List<object?> a, List<object?> b) => a.Count == b.Count && a.Zip(b).All(p => Num(p.First) == Num(p.Second));

    public static List<string> Check(string folder)
    {
        var bad = new List<string>();
        object? atlasRaw;
        var path = Path.Combine(folder, "atlas.json");
        try
        {
            atlasRaw = PyJson.ToPlain(PyJson.Loads(System.IO.File.ReadAllText(path)));
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return [Py.F("atlas.json: [Errno 2] No such file or directory: %r", path)];
        }
        catch (UnauthorizedAccessException)
        {
            return [Py.F("atlas.json: [Errno 13] Permission denied: %r", path)];
        }
        catch (IOException e)
        {
            return [Py.F("atlas.json: %s", e.Message)];
        }
        catch (ValueError e)
        {
            return [Py.F("atlas.json: %s", e.PyStr)];
        }
        if (atlasRaw is not Row atlas) return ["atlas.json is not an object"];
        var version = atlas.Get("version");
        if (!(IsNum(version) && Num(version) == 1)) bad.Add("version must be 1");
        if (!(atlas.Get("size") is List<object?> size && size.Count == 2 && size.All(x => IsInt(x) && N(x) > 0)))
        {
            bad.Add("size must be [W,H] positive ints");
            return bad;
        }

        void Png(object? name, List<object?>? want, string where)
        {
            if (name is not string s || File.Match(s) == null || s.Contains(".."))
            {
                bad.Add(Py.F("%s: bad file name %r", where, name));
                return;
            }
            (long W, long H, int Color)? info;
            try
            {
                info = PngInfo(Path.Combine(folder, s));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                bad.Add(Py.F("%s: %s missing", where, s));
                return;
            }
            if (info == null)
            {
                bad.Add(Py.F("%s: %s is not a png", where, s));
                return;
            }
            int[] ok = where.EndsWith("mask", StringComparison.Ordinal) ? [0, 2, 4, 6] : [4, 6];
            if (!ok.Contains(info.Value.Color)) bad.Add(Py.F("%s: %s has no alpha (RGBA wanted)", where, s));
            if (want is { Count: > 0 } && !SameList([info.Value.W, info.Value.H], want))
                bad.Add(Py.F("%s: %s is %dx%d, wanted %dx%d", where, s, info.Value.W, info.Value.H, want[0], want[1]));
        }

        Png(atlas.Get("base"), size, "base");
        if (!IsPoint(atlas.Get("anchor"))) bad.Add("anchor must be [x,y]");
        if (atlas.Get("mouth") is not Row mouth || !IsRect(mouth.Get("rect"), size)) bad.Add("mouth.rect missing or outside the image");
        else
        {
            if (!IsNum(mouth.Get("feather")) || Num(mouth.Get("feather")) < 0) bad.Add("mouth.feather must be a number >= 0");
            var vis = mouth.Get("visemes") as Row ?? new Row();
            foreach (var k in Visemes)
            {
                if (!vis.ContainsKey(k)) bad.Add(Py.F("mouth.visemes.%s missing", k));
                else Png(vis[k], Tail2(mouth.Get("rect")), Py.F("mouth.visemes.%s", k));
            }
            if (mouth.Get("mask") != null) Png(mouth.Get("mask"), Tail2(mouth.Get("rect")), "mouth.mask");
        }
        var eyes = atlas.Get("eyes") as Row;
        var rects = eyes?.Get("rects");
        if (rects is not Row rs || !new[] { "left", "right" }.All(s => IsRect(rs.Get(s), size))) bad.Add("eyes.rects.left/right missing or outside the image");
        else
        {
            if (!IsNum(eyes!.Get("feather")) || Num(eyes.Get("feather")) < 0) bad.Add("eyes.feather must be a number >= 0");
            var split = Py.Truthy(eyes.Get("split"));
            var states = eyes.Get("states") as Row ?? new Row();
            var left = (List<object?>)rs["left"]!;
            var right = (List<object?>)rs["right"]!;
            foreach (var k in Eyes)
            {
                var v = states.Get(k);
                var where = Py.F("eyes.states.%s", k);
                if (v == null) bad.Add(where + " missing");
                else if (v is Row both)
                {
                    foreach (var side in new[] { "left", "right" }) Png(both.Get(side), Tail2(rs[side]), Py.F("%s.%s", where, side));
                }
                else if (split)
                {
                    if (!SameList(Tail2(left), Tail2(right))) bad.Add(where + ": one file for both eyes needs same size rects, use {left,right}");
                    Png(v, Tail2(left), where);
                }
                else Png(v, Tail2(Union(left, right)), where);
            }
            var mask = eyes.Get("mask");
            if (mask is Row m)
            {
                foreach (var side in new[] { "left", "right" }) Png(m.Get(side), Tail2(rs[side]), Py.F("eyes.mask.%s mask", side));
            }
            else if (mask != null)
            {
                var single = split || states.Values.Any(x => x is Row);
                Png(mask, single ? Tail2(left) : Tail2(Union(left, right)), "eyes.mask");
            }
        }
        var blushRaw = atlas.Get("blush");
        if (atlas.ContainsKey("blush") && blushRaw != null)
        {
            if (blushRaw is not Row blush || !IsRect(blush.Get("rect"), size)) bad.Add("blush.rect missing or outside the image");
            else Png(blush.Get("file"), Tail2(blush.Get("rect")), "blush");
        }

        void Region(object? raw, string where, bool segments = false)
        {
            if (raw is not Row sec)
            {
                bad.Add(where + " must be an object");
                return;
            }
            if (!(sec.Get("poly") is List<object?> poly && poly.Count >= 3 && poly.All(IsPoint))) bad.Add(where + ".poly needs 3+ [x,y] points");
            if (!IsPoint(sec.Get("pivot"))) bad.Add(where + ".pivot must be [x,y]");
            if (segments && !(IsInt(sec.Get("segments")) && N(sec.Get("segments")) >= 1)) bad.Add(where + ".segments must be an int >= 1");
        }

        var ears = atlas.Get("ears");
        if (ears != null)
            foreach (var side in new[] { "left", "right" })
                if (ears is Row e && e.ContainsKey(side)) Region(e[side], "ears." + side);
        if (atlas.Get("tail") != null) Region(atlas["tail"], "tail", true);
        if (atlas.Get("hair") != null) Region(atlas["hair"], "hair");
        return bad;
    }

    public static int Main(IReadOnlyList<string> argv)
    {
        if (argv.Count != 3 || argv[1] != "check")
        {
            Out.Print("usage: python avatar.py check <dir>");
            return 2;
        }
        var bad = Check(argv[2]);
        foreach (var line in bad) Out.Print(line);
        Out.Print(bad.Count == 0 ? "ok" : Py.F("%d problems", bad.Count));
        return bad.Count > 0 ? 1 : 0;
    }
}
