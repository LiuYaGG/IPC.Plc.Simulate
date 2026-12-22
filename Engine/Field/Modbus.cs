using static Sim.Wire;
namespace Sim;

// The same coils and register image is visible through bit, word and typed views.
public sealed class Modbus : Protocol
{
    readonly byte[][] areas = [new byte[65536], new byte[65536], [], new byte[131072], new byte[131072]];
    public override void Seed(Device d)
    {
        d.Add("40001", "Int16", "123");
        d.Add("40002", "Float", "25.5");
        d.Add("40004", "UInt32", "123456");
        d.Add("30001", "UInt16", "777");
        d.Add("00001", "Bool", "True");
        d.Add("10001", "Bool", "False");
    }

    static (int area, int start) Location(string address)
    {
        var s = address.Trim().ToUpperInvariant();
        if (s.Length is 5 or 6 && s.All(char.IsAsciiDigit) && "0134".Contains(s[0]))
            return (s[0] - '0', int.Parse(s[1..]) - 1);
        foreach (var (prefix, area) in new[] { ("HR", 4), ("IR", 3), ("DI", 1), ("COIL", 0), ("C", 0) })
            if (s.StartsWith(prefix)) return (area, int.Parse(s[prefix.Length..].TrimStart(':')));
        throw new FormatException("请用 40001、30001、00001、10001 或 HR:0 等地址");
    }

    static void Swap(Device d, byte[] data, string type)
    {
        string format = d.Parameter.Trim().ToUpperInvariant().Split(',')[0];
        if (format is "BADC" or "DCBA")
            for (int i = 0; i + 1 < data.Length; i += 2) (data[i], data[i + 1]) = (data[i + 1], data[i]);
        if (format is not ("CDAB" or "DCBA")) return;
        int n = type.Contains("64") || type.Contains("Double") ? 8 : type.Contains("32") || type.Contains("Float") ? 4 : 2;
        for (int i = 0; i + n <= data.Length; i += n)
            for (int j = 0; j < n / 2; j += 2)
            {
                int a = i + j, b = i + n - j - 2;
                (data[a], data[b]) = (data[b], data[a]);
                (data[a + 1], data[b + 1]) = (data[b + 1], data[a + 1]);
            }
    }
    static int Limit(Device d) => int.TryParse(d.Parameter.Split(',').ElementAtOrDefault(1), out var n) ? Math.Clamp(n, 1, 65536) : 65536;
    void Bind(Device d, PointValue p, bool write)
    {
        var (area, start) = Location(p.Address);
        var bytes = !write && p.Type == "String" && p.Length > 0 ? new byte[p.Length] : Codec.MemoryBytes(p, true);
        int width = area >= 3 ? 2 : 1;
        if (bytes.Length == 0 || start < 0 || start + (bytes.Length + width - 1) / width > Limit(d)) throw new FormatException("地址超出寄存器范围");
        if (area < 2 && bytes.Any(x => x > 1)) throw new FormatException("线圈和离散输入只接受布尔值");
        var region = areas[area].AsSpan(start * width, bytes.Length);
        if (!write) region.CopyTo(bytes);
        if (width == 2) Swap(d, bytes, p.Type);
        if (write) bytes.CopyTo(region); else p.Value = Codec.Decode(p.Type, bytes, true);
    }
    public override void Apply(Device d, PointValue p) => Bind(d, p, true);
    public override void Refresh(Device d, PointValue p) => Bind(d, p, false);

    public override byte[]? Datagram(Device d, byte[] b, IPEndPoint remote)
    {
        if (b.Length is < 8 or > 260 || B16(b, 2) != 0 || B16(b, 4) != b.Length - 6 || (d.Station != 0 && b[6] != d.Station)) return null;
        var pdu = Process(d, b[7..]);
        byte[] reply = [.. b[..7], .. pdu];
        B16(reply, 4, pdu.Length + 1);
        return reply;
    }

    public byte[] Process(Device d, byte[] p)
    {
        byte fc = p[0];
        byte[] Error(byte code) => [(byte)(fc | 128), code];
        if (fc is not (1 or 2 or 3 or 4 or 5 or 6 or 15 or 16 or 22 or 23)) return Error(1);
        if (p.Length < 5) return Error(3);
        int start = B16(p, 1), count = B16(p, 3);
        var a = areas[fc switch { 1 or 5 or 15 => 0, 2 => 1, 4 => 3, _ => 4 }];
        int limit = Limit(d);
        lock (d.Sync)
        {
            if (fc is 5 or 6 or 22)
            {
                if (p.Length != (fc == 22 ? 7 : 5)) return Error(3);
                if (start >= limit) return Error(2);
                if (fc == 5)
                {
                    if (count is not (0 or 0xff00)) return Error(3);
                    a[start] = (byte)(count == 0 ? 0 : 1);
                }
                else B16(a, start * 2, fc == 6 ? count : (B16(a, start * 2) & count) | (B16(p, 5) & ~count));
                return p;
            }
            int max = fc switch { 1 or 2 => 2000, 15 => 1968, 16 => 123, _ => 125 };
            if (count < 1 || count > max) return Error(3);
            if (start + count > limit) return Error(2);
            if (fc is 15 or 16)
            {
                int size = fc == 15 ? (count + 7) / 8 : count * 2;
                if (p.Length != 6 + size || p[5] != size) return Error(3);
                if (fc == 15) for (int i = 0; i < count; i++) a[start + i] = (byte)((p[6 + i / 8] >> (i % 8)) & 1);
                else p.AsSpan(6).CopyTo(a.AsSpan(start * 2));
                return p[..5];
            }
            if (fc == 23)
            {
                if (p.Length < 10) return Error(3);
                int dest = B16(p, 5), n = B16(p, 7);
                if (n is < 1 or > 121 || p.Length != 10 + n * 2 || p[9] != n * 2) return Error(3);
                if (dest + n > limit) return Error(2);
                p.AsSpan(10).CopyTo(a.AsSpan(dest * 2));
            }
            else if (p.Length != 5) return Error(3);
            if (fc >= 3) return [fc, (byte)(count * 2), .. a.AsSpan(start * 2, count * 2)];
            var r = new byte[2 + (count + 7) / 8];
            r[0] = fc; r[1] = (byte)(r.Length - 2);
            for (int i = 0; i < count; i++) r[2 + i / 8] |= (byte)(a[start + i] << (i % 8));
            return r;
        }
    }
    public override async Task ServeAsync(Device d, Stream stream, CancellationToken ct)
    {
        while (true)
        {
            if (d.Index < 2)
            {
                var hdr = await ReadAsync(stream, 6, ct);
                int n = B16(hdr, 4);
                if (n is < 2 or > 254 || B16(hdr, 2) != 0) throw new InvalidDataException("MBAP 长度或协议标识错误");
                var data = await ReadAsync(stream, n, ct);
                var answer = Datagram(d, [.. hdr, .. data], new(IPAddress.Loopback, 0));
                if (answer != null) await stream.WriteAsync(answer, ct);
                continue;
            }
            bool ascii = d.Index == 59;
            byte[] frame;
            if (ascii)
            {
                string line = await SerialLines.Read(stream, 10, ct);
                if (!line.StartsWith(':') || !line.EndsWith('\r')) continue;
                try { frame = Convert.FromHexString(line[1..^1]); } catch (FormatException) { continue; }
                if (frame.Length < 3 || frame.Sum(b => (int)b) % 256 != 0) continue;
                frame = frame[..^1];
            }
            else
            {
                var head = await ReadAsync(stream, 2, ct);
                int extra = head[1] switch { 15 or 16 => 5, 22 => 6, 23 => 9, _ => 4 };
                byte[] fields = await ReadAsync(stream, extra, ct);
                byte[] tail = await ReadAsync(stream, head[1] is 15 or 16 or 23 ? fields[^1] + 2 : 2, ct);
                frame = [.. head, .. fields, .. tail[..^2]];
                if (Crc(frame) != U16(tail, tail.Length - 2)) continue;
            }
            if (frame[0] != d.Station && frame[0] != 0) continue;
            byte[] res = [frame[0], .. Process(d, frame[1..])];
            if (frame[0] == 0) continue;
            if (ascii)
                await stream.WriteAsync(Encoding.ASCII.GetBytes($":{Convert.ToHexString(res)}{(byte)(-res.Sum(x => (int)x)):X2}\r\n"), ct);
            else
                await stream.WriteAsync((byte[])[.. res, .. BitConverter.GetBytes(Crc(res))], ct);
        }
    }
    static ushort Crc(byte[] data)
    {
        int crc = 65535;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xa001 : crc >> 1;
        }
        return (ushort)crc;
    }
}
