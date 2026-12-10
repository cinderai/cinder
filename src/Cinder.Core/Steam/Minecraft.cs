using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Cinder.Core;

public sealed class McServer
{
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool AllowPublic { get; set; }
    public string Pack { get; set; } = "";
    public int MaxMinutes { get; set; } = 60;
    public string Notes { get; set; } = "";
}

public sealed class McPack
{
    public string Name { get; set; } = "";
    public string Source { get; set; } = "instance";
    public string Slug { get; set; } = "";
    public string VersionId { get; set; } = "";
    public string FileId { get; set; } = "";
    public string Instance { get; set; } = "";
    public string Loader { get; set; } = "";
    public string McVersion { get; set; } = "";
    public string Java { get; set; } = "";
    public string State { get; set; } = "registered";
    public string Error { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Bytes { get; set; }
    public string Notes { get; set; } = "";
}

public static class McNet
{
    public const int DefaultPort = 25565;
    static readonly Regex Shape = new(@"^(?<host>[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*)(?::(?<port>\d{1,5}))?$", RegexOptions.Compiled);
    static readonly Regex NameRe = new(@"^[a-z0-9][a-z0-9_-]{0,31}$", RegexOptions.Compiled);
    static readonly Regex PackRe = new(@"^[A-Za-z0-9][A-Za-z0-9 ._-]{0,39}$", RegexOptions.Compiled);
    static readonly Regex SlugRe = new(@"^[A-Za-z0-9][A-Za-z0-9_-]{1,63}$", RegexOptions.Compiled);
    static readonly Regex IdRe = new(@"^[A-Za-z0-9]{6,16}$", RegexOptions.Compiled);
    static readonly Regex VerRe = new(@"^[0-9][0-9A-Za-z._+-]{0,23}$", RegexOptions.Compiled);

    public static string? ServerName(string? raw)
    {
        var n = Py.Lower(Py.Strip(raw ?? ""));
        return NameRe.IsMatch(n) ? n : null;
    }

    public static string? PackName(string? raw)
    {
        var n = Py.Strip(raw ?? "");
        return PackRe.IsMatch(n) && !n.Contains("..") && !n.EndsWith('.') ? n : null;
    }

    public static string? Slug(string? raw) => SlugRe.IsMatch(raw ?? "") ? raw : null;

    public static string? VersionId(string? raw) => IdRe.IsMatch(raw ?? "") ? raw : null;

    public static string? Version(string? raw) => VerRe.IsMatch(raw ?? "") ? raw : null;

    public static (string Host, int Port)? Split(string? text)
    {
        var t = Py.Strip(text ?? "");
        if (t.Length == 0 || t.Length > 100) return null;
        var m = Shape.Match(t);
        if (!m.Success) return null;
        var port = DefaultPort;
        if (m.Groups["port"].Success && (!int.TryParse(m.Groups["port"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535)) return null;
        var host = m.Groups["host"].Value.ToLowerInvariant();
        var labels = host.Split('.');
        var numeric = labels.All(l => l.All(char.IsAsciiDigit));
        if (numeric)
        {
            if (labels.Length != 4 || !IPAddress.TryParse(host, out var ip) || ip.ToString() != host) return null;
            return (host, port);
        }
        var last = labels[^1];
        if (last.All(c => char.IsAsciiDigit(c) || char.IsAsciiHexDigit(c)) && last.Any(char.IsAsciiDigit)) return null;
        if (labels.Any(l => l.StartsWith("0x", StringComparison.Ordinal))) return null;
        return (host, port);
    }

    public static string Canon(string host, int port) => host + ":" + port.ToString(CultureInfo.InvariantCulture);

    public static bool Hard(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.None)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 0 || b[0] == 127 || (b[0] == 169 && b[1] == 254) || b[0] >= 224;
        }
        return ip.IsIPv6LinkLocal || ip.IsIPv6Multicast;
    }

    public static bool Private(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
        }
        var v6 = ip.GetAddressBytes();
        return (v6[0] & 0xFE) == 0xFC;
    }

    public static string? Judge(IPAddress ip, bool allowPublic)
    {
        if (Hard(ip)) return "that address points at this machine, a link-local or a reserved range";
        if (!allowPublic && !Private(ip)) return Py.F("%s is a public address, whitelist it explicitly as public to allow it", ip);
        return null;
    }

    public static bool IsLiteral(string host) => IPAddress.TryParse(host, out _) && host.All(c => char.IsAsciiDigit(c) || c == '.');

    public static string? Literal(string host, bool allowPublic) =>
        IPAddress.TryParse(host, out var ip) && host.All(c => char.IsAsciiDigit(c) || c == '.') ? Judge(ip, allowPublic) : null;

    public static async Task<string?> Resolved(string host, bool allowPublic, Func<string, Task<IPAddress[]>> resolver)
    {
        if (IPAddress.TryParse(host, out var literal) && host.All(c => char.IsAsciiDigit(c) || c == '.')) return Judge(literal, allowPublic);
        IPAddress[] found;
        try
        {
            found = await resolver(host);
        }
        catch (Exception err) when (err is SocketException or ArgumentException or InvalidOperationException)
        {
            return "that host doesn't resolve";
        }
        if (found.Length == 0) return "that host doesn't resolve";
        foreach (var ip in found)
            if (Judge(ip, allowPublic) is { } why) return why;
        return null;
    }

    public static Task<IPAddress[]> SystemResolve(string host) => Dns.GetHostAddressesAsync(host);
}

public sealed record MrpackInfo(string Name, string McVersion, string Loader, string LoaderVersion, string VersionId);

public sealed class PackStore
{
    public const long DefaultCap = 1L << 30;
    public const int PartMinutes = 60;
    static readonly byte[] Zip = [0x50, 0x4B, 0x03, 0x04];
    static readonly Regex FileRe = new(@"^[0-9a-f]{16}\.(mrpack|zip)$", RegexOptions.Compiled);
    static readonly Regex PartRe = new(@"^\.part-[0-9a-f]{16}$", RegexOptions.Compiled);

    sealed class Upload
    {
        public long Size;
        public IncrementalHash Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public DateTime At = DateTime.UtcNow;
    }

    readonly Dictionary<string, Upload> open = new();
    readonly object gate = new();

    public PackStore(string dir, long cap = DefaultCap)
    {
        Dir = dir;
        Cap = cap;
    }

    public string Dir { get; }
    public long Cap { get; }

    public static bool GoodFile(string? id) => id != null && FileRe.IsMatch(id);

    public string PathOf(string fileId) => GoodFile(fileId) ? Path.Join(Dir, fileId) : throw new ValueError("bad pack file");

    string Part(string id) => PartRe.IsMatch(".part-" + id) ? Path.Join(Dir, ".part-" + id) : throw new ValueError("bad upload id");

    static string Hex(int bytes) => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(bytes));

    public string Begin()
    {
        Directory.CreateDirectory(Dir);
        Sweep(TimeSpan.FromMinutes(PartMinutes));
        var id = Hex(8);
        File.WriteAllBytes(Part(id), []);
        lock (gate) open[id] = new Upload();
        return id;
    }

    public long Append(string id, byte[] chunk)
    {
        Upload up;
        lock (gate)
        {
            if (!open.TryGetValue(id, out up!)) throw new ValueError("unknown upload, start again");
        }
        if (chunk.Length == 0) throw new ValueError("empty chunk");
        if (up.Size + chunk.Length > Cap)
        {
            Abort(id);
            throw new ValueError(Py.F("that file is over the %d MB limit", Cap / (1024 * 1024)));
        }
        using (var f = new FileStream(Part(id), FileMode.Append, FileAccess.Write, FileShare.None)) f.Write(chunk);
        up.Hash.AppendData(chunk);
        up.Size += chunk.Length;
        up.At = DateTime.UtcNow;
        return up.Size;
    }

    public (string FileId, long Bytes, string Sha256, MrpackInfo? Info) Finish(string id, string ext)
    {
        Upload up;
        lock (gate)
        {
            if (!open.TryGetValue(id, out up!)) throw new ValueError("unknown upload, start again");
            open.Remove(id);
        }
        var part = Part(id);
        try
        {
            if (ext is not ("mrpack" or "zip")) throw new ValueError("pack files end in .mrpack or .zip");
            var head = new byte[4];
            using (var f = File.OpenRead(part))
                if (f.Read(head) < 4 || !head.AsSpan().SequenceEqual(Zip)) throw new ValueError("that isn't a zip or mrpack file");
            var sha = Convert.ToHexStringLower(up.Hash.GetHashAndReset());
            var info = Inspect(part, ext);
            var fileId = Hex(8) + "." + ext;
            File.Move(part, Path.Join(Dir, fileId));
            return (fileId, up.Size, sha, info);
        }
        catch
        {
            if (File.Exists(part)) File.Delete(part);
            throw;
        }
    }

    public void Abort(string id)
    {
        lock (gate) open.Remove(id);
        try
        {
            if (File.Exists(Part(id))) File.Delete(Part(id));
        }
        catch (IOException)
        {
        }
    }

    public int Sweep(TimeSpan age)
    {
        var n = 0;
        if (!Directory.Exists(Dir)) return 0;
        foreach (var path in Directory.GetFiles(Dir, ".part-*"))
        {
            if (!PartRe.IsMatch(System.IO.Path.GetFileName(path)) || DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < age) continue;
            lock (gate) open.Remove(System.IO.Path.GetFileName(path)[6..]);
            File.Delete(path);
            n++;
        }
        return n;
    }

    public void Delete(string fileId)
    {
        if (!GoodFile(fileId)) return;
        var path = Path.Join(Dir, fileId);
        if (File.Exists(path)) File.Delete(path);
    }

    public static MrpackInfo? Inspect(string path, string ext)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            foreach (var e in zip.Entries)
            {
                var n = e.FullName.Replace('\\', '/');
                if (n.StartsWith('/') || n.Split('/').Contains("..") || n.Contains(':')) throw new ValueError("that archive has unsafe paths in it");
            }
            var index = zip.GetEntry("modrinth.index.json");
            if (index == null)
            {
                if (ext == "mrpack") throw new ValueError("an .mrpack needs a modrinth.index.json");
                return null;
            }
            if (index.Length > 4 * 1024 * 1024) throw new ValueError("modrinth.index.json is too big");
            using var rd = new StreamReader(index.Open());
            var json = JsonNode.Parse(rd.ReadToEnd()) as JsonObject ?? throw new ValueError("modrinth.index.json isn't valid");
            var deps = json["dependencies"] as JsonObject ?? new JsonObject();
            var loader = "";
            var lver = "";
            foreach (var (key, name) in new[] { ("neoforge", "neoforge"), ("fabric-loader", "fabric"), ("forge", "forge"), ("quilt-loader", "quilt") })
                if (deps[key] is { } v)
                {
                    loader = name;
                    lver = v.ToString();
                    break;
                }
            return new MrpackInfo(json["name"]?.ToString() ?? "", deps["minecraft"]?.ToString() ?? "", loader, lver, json["versionId"]?.ToString() ?? "");
        }
        catch (InvalidDataException)
        {
            throw new ValueError("that isn't a readable zip file");
        }
        catch (System.Text.Json.JsonException)
        {
            throw new ValueError("modrinth.index.json isn't valid");
        }
    }
}
