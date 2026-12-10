using System.Numerics;

namespace Cinder.Core;

public sealed class PyRandom : IRandom
{
    const int N = 624;
    const int M = 397;
    readonly uint[] mt = new uint[N];
    int mti = N + 1;

    public PyRandom(long seed)
    {
        Seed(seed);
    }

    public PyRandom() : this(BitConverter.ToInt64(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)) & long.MaxValue)
    {
    }

    public void Seed(long seed)
    {
        var n = BigInteger.Abs(seed);
        var key = new List<uint>();
        if (n.IsZero) key.Add(0);
        while (!n.IsZero)
        {
            key.Add((uint)(n & 0xFFFFFFFF));
            n >>= 32;
        }
        InitByArray(key.ToArray());
    }

    void InitGenrand(uint s)
    {
        mt[0] = s;
        for (mti = 1; mti < N; mti++)
            mt[mti] = unchecked(1812433253u * (mt[mti - 1] ^ (mt[mti - 1] >> 30)) + (uint)mti);
    }

    void InitByArray(uint[] key)
    {
        InitGenrand(19650218u);
        int i = 1, j = 0;
        var k = Math.Max(N, key.Length);
        for (; k > 0; k--)
        {
            mt[i] = unchecked((mt[i] ^ ((mt[i - 1] ^ (mt[i - 1] >> 30)) * 1664525u)) + key[j] + (uint)j);
            i++;
            j++;
            if (i >= N) { mt[0] = mt[N - 1]; i = 1; }
            if (j >= key.Length) j = 0;
        }
        for (k = N - 1; k > 0; k--)
        {
            mt[i] = unchecked((mt[i] ^ ((mt[i - 1] ^ (mt[i - 1] >> 30)) * 1566083941u)) - (uint)i);
            i++;
            if (i >= N) { mt[0] = mt[N - 1]; i = 1; }
        }
        mt[0] = 0x80000000u;
    }

    public uint NextUInt32()
    {
        uint y;
        if (mti >= N)
        {
            int kk;
            for (kk = 0; kk < N - M; kk++)
            {
                y = (mt[kk] & 0x80000000u) | (mt[kk + 1] & 0x7fffffffu);
                mt[kk] = mt[kk + M] ^ (y >> 1) ^ ((y & 1u) != 0 ? 0x9908b0dfu : 0u);
            }
            for (; kk < N - 1; kk++)
            {
                y = (mt[kk] & 0x80000000u) | (mt[kk + 1] & 0x7fffffffu);
                mt[kk] = mt[kk + (M - N)] ^ (y >> 1) ^ ((y & 1u) != 0 ? 0x9908b0dfu : 0u);
            }
            y = (mt[N - 1] & 0x80000000u) | (mt[0] & 0x7fffffffu);
            mt[N - 1] = mt[M - 1] ^ (y >> 1) ^ ((y & 1u) != 0 ? 0x9908b0dfu : 0u);
            mti = 0;
        }
        y = mt[mti++];
        y ^= y >> 11;
        y ^= (y << 7) & 0x9d2c5680u;
        y ^= (y << 15) & 0xefc60000u;
        y ^= y >> 18;
        return y;
    }

    public double Random()
    {
        var a = NextUInt32() >> 5;
        var b = NextUInt32() >> 6;
        return (a * 67108864.0 + b) * (1.0 / 9007199254740992.0);
    }

    public BigInteger GetRandBitsBig(int k)
    {
        if (k < 0) throw new ValueError("number of bits must be non-negative");
        if (k == 0) return BigInteger.Zero;
        if (k <= 32) return NextUInt32() >> (32 - k);
        var words = (k - 1) / 32 + 1;
        var result = BigInteger.Zero;
        for (var i = 0; i < words; i++, k -= 32)
        {
            var r = NextUInt32();
            if (k < 32) r >>= 32 - k;
            result |= new BigInteger(r) << (32 * i);
        }
        return result;
    }

    public ulong GetRandBits(int k) => k > 64 ? throw new ValueError("use GetRandBitsBig for more than 64 bits") : (ulong)GetRandBitsBig(k);

    public long RandBelow(long n)
    {
        if (n <= 0) return 0;
        var k = 64 - BitOperations.LeadingZeroCount((ulong)n);
        var r = (long)GetRandBits(k);
        while (r >= n) r = (long)GetRandBits(k);
        return r;
    }

    public long RandRange(long start, long stop)
    {
        var width = stop - start;
        if (width <= 0) throw new ValueError("empty range in randrange(" + start + ", " + stop + ")");
        return start + RandBelow(width);
    }

    public long RandInt(long a, long b) => RandRange(a, b + 1);

    public double Uniform(double a, double b) => a + (b - a) * Random();

    public T Choice<T>(IReadOnlyList<T> seq)
    {
        if (seq.Count == 0) throw new PyError("IndexError", "Cannot choose from an empty sequence");
        return seq[(int)RandBelow(seq.Count)];
    }

    public void Shuffle<T>(IList<T> x)
    {
        for (var i = x.Count - 1; i > 0; i--)
        {
            var j = (int)RandBelow(i + 1);
            (x[i], x[j]) = (x[j], x[i]);
        }
    }

    public List<T> Sample<T>(IReadOnlyList<T> population, int k)
    {
        var n = population.Count;
        if (k < 0 || k > n) throw new ValueError("Sample larger than population or is negative");
        var result = new T[k];
        var setsize = 21;
        if (k > 5) setsize += (int)Math.Pow(4, Math.Ceiling(Math.Log(k * 3, 4)));
        if (n <= setsize)
        {
            var pool = population.ToList();
            for (var i = 0; i < k; i++)
            {
                var j = (int)RandBelow(n - i);
                result[i] = pool[j];
                pool[j] = pool[n - i - 1];
            }
        }
        else
        {
            var selected = new HashSet<int>();
            for (var i = 0; i < k; i++)
            {
                var j = (int)RandBelow(n);
                while (selected.Contains(j)) j = (int)RandBelow(n);
                selected.Add(j);
                result[i] = population[j];
            }
        }
        return result.ToList();
    }

    public byte[] TokenBytes(int n)
    {
        var data = new byte[n];
        for (var i = 0; i < n; i++) data[i] = (byte)(NextUInt32() >> 24);
        return data;
    }

    public long SqlRandom() => unchecked((long)GetRandBits(64));
}
