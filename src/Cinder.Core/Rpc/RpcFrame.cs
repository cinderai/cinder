using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;

namespace Cinder.Core;

public static class RpcOp
{
    public const int Handshake = 0;
    public const int Frame = 1;
    public const int Close = 2;
    public const int Ping = 3;
    public const int Pong = 4;
}

public static class RpcFrame
{
    public const int MaxBody = 65536;

    public static byte[] Encode(int op, string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var data = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(data, op);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), body.Length);
        body.CopyTo(data, 8);
        return data;
    }

    public static byte[] Encode(int op, JsonNode node) => Encode(op, node.ToJsonString());

    public static async Task<(int Op, string Json)?> Read(Stream stream, CancellationToken ct = default)
    {
        var head = new byte[8];
        if (!await Fill(stream, head, ct)) return null;
        var op = BinaryPrimitives.ReadInt32LittleEndian(head);
        var size = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4));
        if (size < 0 || size > MaxBody) throw new InvalidDataException("rpc frame too big");
        var body = new byte[size];
        if (!await Fill(stream, body, ct)) return null;
        return (op, Encoding.UTF8.GetString(body));
    }

    static async Task<bool> Fill(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var got = 0;
        while (got < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(got), ct);
            if (n == 0) return false;
            got += n;
        }
        return true;
    }
}
