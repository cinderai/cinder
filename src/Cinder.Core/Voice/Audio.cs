using System.Buffers.Binary;

namespace Cinder.Core;

public static class Audio
{
    const int Min = -32768;
    const int Max = 32767;

    static int At(byte[] b, int i) => BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(i));

    static void Put(byte[] b, int i, int v) => BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(i), (short)v);

    static double Bound(double v)
    {
        if (v > Max) v = Max;
        else if (v < Min + 1) v = Min;
        return Math.Floor(v);
    }

    static void Check(byte[] data, int width)
    {
        if (width != 2) throw new ValueError("Size should be 1, 2, 3 or 4");
        if (data.Length % width != 0) throw new ValueError("not a whole number of frames");
    }

    public static long Rms(byte[] data, int width)
    {
        Check(data, width);
        if (data.Length == 0) return 0;
        var sum = 0.0;
        for (var i = 0; i < data.Length; i += width)
        {
            double v = At(data, i);
            sum += v * v;
        }
        return (uint)Math.Sqrt(sum / (data.Length / width));
    }

    public static long MaxAbs(byte[] data, int width)
    {
        Check(data, width);
        long max = 0;
        for (var i = 0; i < data.Length; i += width)
        {
            long v = At(data, i);
            var a = v < 0 ? -v : v;
            if (a > max) max = a;
        }
        return max;
    }

    public static byte[] ToMono(byte[] data, int width, double left, double right)
    {
        Check(data, width);
        if (data.Length % (width * 2) != 0) throw new ValueError("not a whole number of frames");
        var output = new byte[data.Length / 2];
        for (var i = 0; i < data.Length; i += width * 2)
        {
            double a = At(data, i);
            double b = At(data, i + width);
            var v = Math.Floor(Bound(a * left + b * right));
            Put(output, i / 2, (int)v);
        }
        return output;
    }

    public static byte[] Mul(byte[] data, int width, double factor)
    {
        Check(data, width);
        var output = new byte[data.Length];
        for (var i = 0; i < data.Length; i += width)
        {
            var v = (int)Bound(At(data, i) * factor);
            Put(output, i, v);
        }
        return output;
    }

    public sealed record RateState(long D, int[][] Samples);

    public static (byte[] Data, RateState State) RateCv(byte[] data, int width, int channels, int inRate, int outRate, RateState? state, int weightA = 1, int weightB = 0)
    {
        Check(data, width);
        var frameBytes = width * channels;
        if (data.Length % frameBytes != 0) throw new ValueError("not a whole number of frames");
        var g = Gcd(inRate, outRate);
        inRate /= g;
        outRate /= g;
        g = Gcd(weightA, weightB);
        weightA /= g;
        weightB /= g;
        var prev = new int[channels];
        var cur = new int[channels];
        long d;
        if (state == null)
        {
            d = -outRate;
        }
        else
        {
            d = state.D;
            for (var c = 0; c < channels; c++)
            {
                prev[c] = state.Samples[c][0];
                cur[c] = state.Samples[c][1];
            }
        }
        var len = data.Length / frameBytes;
        var output = new List<byte>(len * frameBytes * outRate / inRate + frameBytes * 2);
        var cp = 0;
        while (true)
        {
            while (d < 0)
            {
                if (len == 0)
                {
                    var samples = new int[channels][];
                    for (var c = 0; c < channels; c++) samples[c] = [prev[c], cur[c]];
                    return (output.ToArray(), new RateState(d, samples));
                }
                for (var c = 0; c < channels; c++)
                {
                    prev[c] = cur[c];
                    cur[c] = At(data, cp) << 16;
                    cp += width;
                    cur[c] = (int)(((double)weightA * cur[c] + (double)weightB * prev[c]) / ((double)weightA + weightB));
                }
                len--;
                d += outRate;
            }
            while (d >= 0)
            {
                for (var c = 0; c < channels; c++)
                {
                    var o = (int)(((double)prev[c] * d + (double)cur[c] * (outRate - d)) / outRate);
                    var v = (short)(o >> 16);
                    output.Add((byte)(v & 0xff));
                    output.Add((byte)((v >> 8) & 0xff));
                }
                d -= inRate;
            }
        }
    }

    static int Gcd(int a, int b)
    {
        while (b > 0)
        {
            var t = a % b;
            a = b;
            b = t;
        }
        return a;
    }

    public static byte[] Wav(byte[] frames, int channels, int width, int rate)
    {
        var output = new byte[44 + frames.Length];
        var s = output.AsSpan();
        "RIFF"u8.CopyTo(s);
        BinaryPrimitives.WriteUInt32LittleEndian(s[4..], (uint)(36 + frames.Length));
        "WAVE"u8.CopyTo(s[8..]);
        "fmt "u8.CopyTo(s[12..]);
        BinaryPrimitives.WriteUInt32LittleEndian(s[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(s[20..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(s[22..], (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(s[24..], (uint)rate);
        BinaryPrimitives.WriteUInt32LittleEndian(s[28..], (uint)(channels * rate * width));
        BinaryPrimitives.WriteUInt16LittleEndian(s[32..], (ushort)(channels * width));
        BinaryPrimitives.WriteUInt16LittleEndian(s[34..], (ushort)(width * 8));
        "data"u8.CopyTo(s[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(s[40..], (uint)frames.Length);
        frames.CopyTo(s[44..]);
        return output;
    }
}
