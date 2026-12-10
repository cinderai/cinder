namespace Cinder.Core;

public readonly record struct DiffMatch(int A, int B, int Size);

public readonly record struct Opcode(string Tag, int I1, int I2, int J1, int J2);

public sealed class SequenceMatcher<T> where T : notnull
{
    readonly Func<T, bool>? isjunk;
    readonly bool autojunk;
    IReadOnlyList<T> a = [];
    IReadOnlyList<T> b = [];
    Dictionary<T, List<int>> b2j = new();
    HashSet<T> bjunk = new();
    Dictionary<T, int>? fullbcount;
    List<DiffMatch>? blocks;
    List<Opcode>? opcodes;

    public SequenceMatcher(Func<T, bool>? isjunk = null, IReadOnlyList<T>? a = null, IReadOnlyList<T>? b = null, bool autojunk = true)
    {
        this.isjunk = isjunk;
        this.autojunk = autojunk;
        SetSeqs(a ?? [], b ?? []);
    }

    public HashSet<T> BPopular { get; private set; } = new();

    public void SetSeqs(IReadOnlyList<T> a, IReadOnlyList<T> b)
    {
        SetSeq1(a);
        SetSeq2(b);
    }

    public void SetSeq1(IReadOnlyList<T> a)
    {
        if (ReferenceEquals(a, this.a)) return;
        this.a = a;
        blocks = null;
        opcodes = null;
    }

    public void SetSeq2(IReadOnlyList<T> b)
    {
        if (ReferenceEquals(b, this.b)) return;
        this.b = b;
        blocks = null;
        opcodes = null;
        fullbcount = null;
        ChainB();
    }

    void ChainB()
    {
        b2j = new Dictionary<T, List<int>>();
        for (var i = 0; i < b.Count; i++)
        {
            if (!b2j.TryGetValue(b[i], out var idx)) b2j[b[i]] = idx = new List<int>();
            idx.Add(i);
        }
        bjunk = new HashSet<T>();
        if (isjunk != null)
        {
            foreach (var elt in b2j.Keys) if (isjunk(elt)) bjunk.Add(elt);
            foreach (var elt in bjunk) b2j.Remove(elt);
        }
        BPopular = new HashSet<T>();
        var n = b.Count;
        if (autojunk && n >= 200)
        {
            var ntest = n / 100 + 1;
            foreach (var (elt, idxs) in b2j) if (idxs.Count > ntest) BPopular.Add(elt);
            foreach (var elt in BPopular) b2j.Remove(elt);
        }
    }

    static bool Eq(T x, T y) => EqualityComparer<T>.Default.Equals(x, y);

    public DiffMatch FindLongestMatch(int alo = 0, int? ahi = null, int blo = 0, int? bhi = null)
    {
        var ah = ahi ?? a.Count;
        var bh = bhi ?? b.Count;
        int besti = alo, bestj = blo, bestsize = 0;
        var j2len = new Dictionary<int, int>();
        for (var i = alo; i < ah; i++)
        {
            var newj2len = new Dictionary<int, int>();
            if (b2j.TryGetValue(a[i], out var js))
            {
                foreach (var j in js)
                {
                    if (j < blo) continue;
                    if (j >= bh) break;
                    var k = newj2len[j] = (j2len.TryGetValue(j - 1, out var prev) ? prev : 0) + 1;
                    if (k > bestsize) (besti, bestj, bestsize) = (i - k + 1, j - k + 1, k);
                }
            }
            j2len = newj2len;
        }
        while (besti > alo && bestj > blo && !bjunk.Contains(b[bestj - 1]) && Eq(a[besti - 1], b[bestj - 1]))
            (besti, bestj, bestsize) = (besti - 1, bestj - 1, bestsize + 1);
        while (besti + bestsize < ah && bestj + bestsize < bh && !bjunk.Contains(b[bestj + bestsize]) && Eq(a[besti + bestsize], b[bestj + bestsize]))
            bestsize++;
        while (besti > alo && bestj > blo && bjunk.Contains(b[bestj - 1]) && Eq(a[besti - 1], b[bestj - 1]))
            (besti, bestj, bestsize) = (besti - 1, bestj - 1, bestsize + 1);
        while (besti + bestsize < ah && bestj + bestsize < bh && bjunk.Contains(b[bestj + bestsize]) && Eq(a[besti + bestsize], b[bestj + bestsize]))
            bestsize++;
        return new DiffMatch(besti, bestj, bestsize);
    }

    public List<DiffMatch> GetMatchingBlocks()
    {
        if (blocks != null) return blocks;
        int la = a.Count, lb = b.Count;
        var queue = new List<(int, int, int, int)> { (0, la, 0, lb) };
        var found = new List<DiffMatch>();
        while (queue.Count > 0)
        {
            var (alo, ahi, blo, bhi) = queue[^1];
            queue.RemoveAt(queue.Count - 1);
            var x = FindLongestMatch(alo, ahi, blo, bhi);
            var (i, j, k) = (x.A, x.B, x.Size);
            if (k == 0) continue;
            found.Add(x);
            if (alo < i && blo < j) queue.Add((alo, i, blo, j));
            if (i + k < ahi && j + k < bhi) queue.Add((i + k, ahi, j + k, bhi));
        }
        found.Sort((p, q) => p.A != q.A ? p.A.CompareTo(q.A) : p.B != q.B ? p.B.CompareTo(q.B) : p.Size.CompareTo(q.Size));
        int i1 = 0, j1 = 0, k1 = 0;
        var merged = new List<DiffMatch>();
        foreach (var (i2, j2, k2) in found)
        {
            if (i1 + k1 == i2 && j1 + k1 == j2) k1 += k2;
            else
            {
                if (k1 != 0) merged.Add(new DiffMatch(i1, j1, k1));
                (i1, j1, k1) = (i2, j2, k2);
            }
        }
        if (k1 != 0) merged.Add(new DiffMatch(i1, j1, k1));
        merged.Add(new DiffMatch(la, lb, 0));
        return blocks = merged;
    }

    public List<Opcode> GetOpcodes()
    {
        if (opcodes != null) return opcodes;
        int i = 0, j = 0;
        var answer = new List<Opcode>();
        foreach (var (ai, bj, size) in GetMatchingBlocks())
        {
            var tag = "";
            if (i < ai && j < bj) tag = "replace";
            else if (i < ai) tag = "delete";
            else if (j < bj) tag = "insert";
            if (tag.Length > 0) answer.Add(new Opcode(tag, i, ai, j, bj));
            (i, j) = (ai + size, bj + size);
            if (size != 0) answer.Add(new Opcode("equal", ai, i, bj, j));
        }
        return opcodes = answer;
    }

    public IEnumerable<List<Opcode>> GetGroupedOpcodes(int n = 3)
    {
        var codes = new List<Opcode>(GetOpcodes());
        if (codes.Count == 0) codes.Add(new Opcode("equal", 0, 1, 0, 1));
        if (codes[0].Tag == "equal")
        {
            var c = codes[0];
            codes[0] = c with { I1 = Math.Max(c.I1, c.I2 - n), J1 = Math.Max(c.J1, c.J2 - n) };
        }
        if (codes[^1].Tag == "equal")
        {
            var c = codes[^1];
            codes[^1] = c with { I2 = Math.Min(c.I2, c.I1 + n), J2 = Math.Min(c.J2, c.J1 + n) };
        }
        var nn = n + n;
        var group = new List<Opcode>();
        foreach (var code in codes)
        {
            var (tag, i1, i2, j1, j2) = code;
            if (tag == "equal" && i2 - i1 > nn)
            {
                group.Add(new Opcode(tag, i1, Math.Min(i2, i1 + n), j1, Math.Min(j2, j1 + n)));
                yield return group;
                group = new List<Opcode>();
                (i1, j1) = (Math.Max(i1, i2 - n), Math.Max(j1, j2 - n));
            }
            group.Add(new Opcode(tag, i1, i2, j1, j2));
        }
        if (group.Count > 0 && !(group.Count == 1 && group[0].Tag == "equal")) yield return group;
    }

    static double Ratio(int matches, int length) => length != 0 ? 2.0 * matches / length : 1.0;

    public double Ratio() => Ratio(GetMatchingBlocks().Sum(m => m.Size), a.Count + b.Count);

    public double QuickRatio()
    {
        if (fullbcount == null)
        {
            fullbcount = new Dictionary<T, int>();
            foreach (var elt in b) fullbcount[elt] = fullbcount.GetValueOrDefault(elt) + 1;
        }
        var avail = new Dictionary<T, int>();
        var matches = 0;
        foreach (var elt in a)
        {
            var numb = avail.TryGetValue(elt, out var have) ? have : fullbcount.GetValueOrDefault(elt);
            avail[elt] = numb - 1;
            if (numb > 0) matches++;
        }
        return Ratio(matches, a.Count + b.Count);
    }

    public double RealQuickRatio() => Ratio(Math.Min(a.Count, b.Count), a.Count + b.Count);
}

public static class Difflib
{
    public static SequenceMatcher<int> Chars(string a, string b, Func<int, bool>? isjunk = null, bool autojunk = true) =>
        new(isjunk, Py.CodePoints(a), Py.CodePoints(b), autojunk);

    public static double Ratio(string a, string b) => Chars(a, b).Ratio();

    public static List<string> GetCloseMatches(string word, IEnumerable<string> possibilities, int n = 3, double cutoff = 0.6)
    {
        if (!(n > 0)) throw new ValueError(Py.F("n must be > 0: %r", n));
        if (!(0.0 <= cutoff && cutoff <= 1.0)) throw new ValueError(Py.F("cutoff must be in [0.0, 1.0]: %r", cutoff));
        var result = new List<(double Score, string X)>();
        var s = new SequenceMatcher<int>();
        s.SetSeq2(Py.CodePoints(word));
        foreach (var x in possibilities)
        {
            s.SetSeq1(Py.CodePoints(x));
            if (s.RealQuickRatio() >= cutoff && s.QuickRatio() >= cutoff && s.Ratio() >= cutoff)
                result.Add((s.Ratio(), x));
        }
        return result
            .OrderByDescending(r => r.Score)
            .ThenByDescending(r => r.X, Py.Ordinal)
            .Take(n)
            .Select(r => r.X)
            .ToList();
    }

    static string RangeUnified(int start, int stop)
    {
        var beginning = start + 1;
        var length = stop - start;
        if (length == 1) return beginning.ToString(Py.Inv);
        if (length == 0) beginning--;
        return beginning.ToString(Py.Inv) + "," + length.ToString(Py.Inv);
    }

    public static IEnumerable<string> UnifiedDiff(IReadOnlyList<string> a, IReadOnlyList<string> b, string fromfile = "", string tofile = "", string fromfiledate = "", string tofiledate = "", int n = 3, string lineterm = "\n")
    {
        var started = false;
        foreach (var group in new SequenceMatcher<string>(null, a, b).GetGroupedOpcodes(n))
        {
            if (!started)
            {
                started = true;
                var fromdate = fromfiledate.Length > 0 ? "\t" + fromfiledate : "";
                var todate = tofiledate.Length > 0 ? "\t" + tofiledate : "";
                yield return "--- " + fromfile + fromdate + lineterm;
                yield return "+++ " + tofile + todate + lineterm;
            }
            var (first, last) = (group[0], group[^1]);
            yield return "@@ -" + RangeUnified(first.I1, last.I2) + " +" + RangeUnified(first.J1, last.J2) + " @@" + lineterm;
            foreach (var (tag, i1, i2, j1, j2) in group)
            {
                if (tag == "equal")
                {
                    for (var i = i1; i < i2; i++) yield return " " + a[i];
                    continue;
                }
                if (tag is "replace" or "delete")
                    for (var i = i1; i < i2; i++) yield return "-" + a[i];
                if (tag is "replace" or "insert")
                    for (var j = j1; j < j2; j++) yield return "+" + b[j];
            }
        }
    }
}

public static partial class Py
{
    public static List<string> GetCloseMatches(string word, IEnumerable<string> possibilities, int n = 3, double cutoff = 0.6) => Difflib.GetCloseMatches(word, possibilities, n, cutoff);
}
