namespace Sim;

internal sealed class Ads : Protocol
{
    private readonly Image memory = new();
    private int nextHandle = 1000;
    private const int MaxSize = 1_048_576;
    private sealed record Symbol(PointValue Point, int Offset);
    private sealed class Session
    {
        public Dictionary<uint, Symbol> Handles { get; } = [];
    }

    public override void Seed(Device d)
    {
        d.Add("MAIN.Counter", "Int32", "1234");
        d.Add("MAIN.Speed", "Float", "47.5");
        d.Add("MAIN.Running", "Bool", "true");
        d.Add("MAIN.Message", "String", "TwinCAT");
        d.Add("MAIN.Values", "Int16Array", "1,2,3,4,5");
        d.Add("0x4020:0", "Int16", "100");
    }

    private void Sync(PointValue p, bool write)
    {
        if (write && p.Type.Equals("String", StringComparison.OrdinalIgnoreCase))
        {
            if (p.Length > 4096) throw new FormatException("ADS 字符串最多 4096 字节");
            Image.CheckAscii(p);
        }
        var pair = p.Address.Split(':');
        if (pair.Length != 2 || !pair[0].StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return;
        int group = Convert.ToInt32(pair[0], 16), offset = int.Parse(pair[1]);
        if (offset is < 0 or > 16_777_215) throw new FormatException("ADS 偏移越界");
        // ADS STRING(n) 多占一个结束符字节。
        memory.Sync(p, write, group, offset * 8, strLength: p.Length > 0 ? p.Length + (write ? 1 : 0) : 81);
    }
    public override void Apply(Device d, PointValue p) => Sync(p, true);
    public override void Refresh(Device d, PointValue p) => Sync(p, false);

    private static Symbol? Resolve(Device d, string address)
    {
        var point = d.Find(address);
        if (point != null) return new(point, 0);
        int bracket = address.LastIndexOf('[');
        if (bracket < 1 || !address.EndsWith(']') || !int.TryParse(address[(bracket + 1)..^1], out var n) || n < 0) return null;
        point = d.Find(address[..bracket]);
        if (point == null || !point.Type.EndsWith("Array", StringComparison.OrdinalIgnoreCase)) return null;
        int width = Codec.Encode(point.Type[..^5], "0").Length;
        return n < Codec.Encode(point.Type, point.Value).Length / width ? new(point, n * width) : null;
    }

    public override async Task ServeAsync(Device d, Stream stream, CancellationToken ct)
    {
        var session = new Session();
        while (true)
        {
            var head = await Wire.ReadAsync(stream, 6, ct);
            int size = checked((int)Wire.U32(head, 2));
            if (size > MaxSize + 64) throw new InvalidDataException("AMS/TCP 长度超限");
            var request = await Wire.ReadAsync(stream, size, ct);
            int tcpCommand = Wire.U16(head, 0);
            byte[] response;
            if (tcpCommand == 0x1000)
            {
                // A local AdsClient may first ask the router for a source port.
                int port = size >= 2 ? Wire.U16(request, 0) : 0;
                response = [127, 0, 0, 1, 1, 1, .. U16(port == 0 ? 30000 : port)];
            }
            else if (tcpCommand == 0x1002) response = [127, 0, 0, 1, 1, 1];
            else if (tcpCommand == 1) return;
            else if (tcpCommand != 0 || size < 32 || Wire.U32(request, 20) != size - 32)
                throw new InvalidDataException("AMS/TCP 头无效");
            else
            {
                int command = Wire.U16(request, 16);
                byte[] payload;
                lock (d.Sync)
                {
                    try { payload = Command(d, session, command, request[32..]); }
                    catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or FormatException or OverflowException)
                    { payload = U32(0x705); }
                }
                response = new byte[32 + payload.Length];
                Array.Copy(request, 0, response, 8, 8);
                Array.Copy(request, 8, response, 0, 8);
                Wire.U16(response, 16, command);
                Wire.U16(response, 18, Wire.U16(request, 18) | 1);
                Wire.U32(response, 20, payload.Length);
                Wire.U32(response, 28, Wire.U32(request, 28));
                payload.CopyTo(response, 32);
            }
            Wire.U32(head, 2, response.Length);
            await stream.WriteAsync(head.Concat(response).ToArray(), ct);
        }
    }

    private static byte[] U16(int n) => [(byte)n, (byte)(n >> 8)];
    private static byte[] U32(int n) => [(byte)n, (byte)(n >> 8), (byte)(n >> 16), (byte)(n >> 24)];
    private static byte[] Result(int status, byte[] bytes) => [.. U32(status), .. U32(bytes.Length), .. bytes];

    private byte[] Command(Device d, Session session, int command, byte[] q)
    {
        switch (command)
        {
            case 1: return [0, 0, 0, 0, 3, 1, 0, 0, .. Encoding.ASCII.GetBytes("IPC PLC Sim".PadRight(16, '\0'))];
            case 4: return [0, 0, 0, 0, 5, 0, 0, 0];
            case 6:
                if (Wire.U32(q, 0) != 0xF008) return [.. U32(0x702), 0, 0, 0, 0];
                return [0, 0, 0, 0, .. U32(Interlocked.Increment(ref nextHandle))];
            case 7: return U32(0);
            case 2 or 3 or 9: break;
            default: return U32(0x701);
        }
        int group = checked((int)Wire.U32(q, 0));
        uint offset = Wire.U32(q, 4);
        int length = checked((int)Wire.U32(q, 8));
        if (length > MaxSize) return U32(0x705);
        if (command == 3)
            return U32(length == q.Length - 12 ? Write(session, group, offset, q[12..]) : 0x705);
        if (command == 2)
        {
            int status = Read(session, group, offset, length, out var value);
            return Result(status, value);
        }
        if (Wire.U32(q, 12) != q.Length - 16) return Result(0x705, []);
        byte[] data = q[16..];
        if (group == 0xF003)
        {
            var symbol = Resolve(d, Encoding.ASCII.GetString(data).TrimEnd('\0'));
            if (symbol == null) return Result(0x710, []);
            if (session.Handles.Count >= 65536 || length < 4) return Result(0x705, []);
            int handle = Interlocked.Increment(ref nextHandle);
            session.Handles[(uint)handle] = symbol;
            return Result(0, U32(handle));
        }
        if (group is 0xF080 or 0xF081 or 0xF083 or 0xF084)
            return Sum(session, group, checked((int)offset), data, length);
        if (data.Length > 0)
        {
            int status = Write(session, group, offset, data);
            if (status != 0) return Result(status, []);
        }
        int err = Read(session, group, offset, length, out var bytes);
        return Result(err, bytes);
    }

    private int Read(Session s, int group, uint offset, int n, out byte[] value)
    {
        value = [];
        if (group == 0xF005)
        {
            if (!s.Handles.TryGetValue(offset, out var symbol)) return 0x714;
            var p = symbol.Point;
            var data = Codec.Encode(p.Type, p.Value);
            if (p.Type.Equals("String", StringComparison.OrdinalIgnoreCase))
            {
                if (p.Length > 0 && n > p.Length + 1) return 0x705;
                Array.Resize(ref data, n);
            }
            if (data.Length - symbol.Offset < n) return 0x705;
            value = data[symbol.Offset..(symbol.Offset + n)];
        }
        else if (group == 0xF008 && n is >= 1 and <= 4) value = U32(1)[..n];
        else if (group == 0xF00F && n is >= 4 and <= 64)
        {
            // Extended upload information. No downloadable type dictionary.
            value = new byte[n];
            if (n >= 28) Wire.U32(value, 24, 65001);
        }
        else if (offset > 0xFFFFFF) return 0x703;
        else if (group is 0x4020 or 0x4030 or 0x4040 or 0xF020 or 0xF030)
            value = memory.Bytes(group, (int)offset, n);
        else return 0x702;
        return 0;
    }

    private int Write(Session s, int group, uint offset, byte[] value)
    {
        if (group == 0xF006) return s.Handles.Remove(Wire.U32(value, 0)) ? 0 : 0x714;
        if (group == 0xF005)
        {
            if (!s.Handles.TryGetValue(offset, out var symbol)) return 0x714;
            var p = symbol.Point;
            if (p.Type.Equals("String", StringComparison.OrdinalIgnoreCase))
            {
                if (p.Length > 0 && (value.Length > p.Length + 1 || value.Length == p.Length + 1 && value[^1] != 0))
                    return 0x705;
                p.Value = Encoding.ASCII.GetString(value).Split('\0')[0];
            }
            else
            {
                var data = Codec.Encode(p.Type, p.Value);
                if (symbol.Offset + value.Length > data.Length) return 0x705;
                value.CopyTo(data, symbol.Offset);
                p.Value = Codec.Decode(p.Type, data);
            }
        }
        else if (offset > 0xFFFFFF) return 0x703;
        else if (group is 0x4020 or 0x4030 or 0x4040 or 0xF020 or 0xF030)
            memory.Bytes(group, (int)offset, value.Length, value);
        else return 0x702;
        return 0;
    }

    private byte[] Sum(Session s, int group, int count, byte[] data, int max)
    {
        bool write = group == 0xF081, extended = group is 0xF083 or 0xF084;
        if (count is < 1 or > 4096 || data.Length < count * 12) return Result(0x705, []);
        int pos = count * 12;
        List<byte> status = [], values = [];
        for (int i = 0; i < count; i++)
        {
            int g = checked((int)Wire.U32(data, i * 12));
            uint offset = Wire.U32(data, i * 12 + 4);
            int length = checked((int)Wire.U32(data, i * 12 + 8));
            if (length > MaxSize || (!write && values.Count + length > max)) return Result(0x705, []);
            if (write)
            {
                status.AddRange(U32(Write(s, g, offset, data[pos..(pos + length)])));
                pos += length;
            }
            else
            {
                int err = Read(s, g, offset, length, out var part);
                status.AddRange(U32(err));
                if (extended) status.AddRange(U32(part.Length));
                values.AddRange(err == 0 || group == 0xF084 ? part : new byte[length]);
            }
        }
        return status.Count + values.Count <= max ? Result(0, [.. status, .. values]) : Result(0x705, []);
    }
}
