using System.Text.RegularExpressions;

namespace Sim;

internal sealed class Siemens : MemoryProtocol
{
    private S7Cpu? cpu;
    internal void Attach(S7Cpu program)
    {
        cpu = program;
        program.Bind(Memory);
    }
    private static readonly Regex Pattern = new(@"^(?:DB(\d+)\.DB|([MIQAVE]))[XBWDL]?(\d+)(?:\.(\d+))?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public override void Seed(Device d)
    {
        d.Add("DB1.DBW0", "Int16", "1235");
        d.Add("DB1.DBX0.0", "Bool", "false");
        d.Add("DB1.DBD4", "Float", "25.5");
        d.Add("DB1.DBW10", "Int16Array", "100,200,300");
        d.Add("DB1.DBB20", "String", "S7 PLC");
        d.Add("DB1.DBW54", "Int16", "875");
        d.Add("DB2.DBD0", "Int32", "256");
        d.Add("M0.0", "Bool", "true");
        d.Add("MW10", "UInt16", "42");
        d.Add("I0.0", "Bool", "true");
        d.Add("Q0.0", "Bool", "false");
    }

    private static (int area, int offset, int bit) Parse(PointValue p)
    {
        var m = Pattern.Match(p.Address.Trim());
        if (!m.Success) throw new FormatException($"S7 地址无效 {p.Address}");
        int area = m.Groups[2].Value.ToUpperInvariant() switch
        {
            "I" or "E" => -1,
            "Q" or "A" => -2,
            "M" => -3,
            "V" => 1,
            _ => ushort.Parse(m.Groups[1].Value)
        };
        int offset = int.Parse(m.Groups[3].Value);
        int bit = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 0;
        if (offset > 0x1FFFFF || bit > 7) throw new FormatException("S7 地址越界");
        return (area, offset, bit);
    }

    // Replace() creates a new protocol instance. Index the complete table once, including
    // overlapping word/bit views, to avoid reparsing all DB addresses on every S7 item.
    private readonly Dictionary<PointValue, (int area, int offset, int bit)> locations = new();
    private readonly Dictionary<int, int[]> blockOffsets = new();
    private readonly Dictionary<(int, int), PointValue> strings = new();
    private void BuildIndex(Device d)
    {
        locations.Clear(); blockOffsets.Clear(); strings.Clear();
        foreach (var point in d.Points)
        {
            var pos = Parse(point);
            locations[point] = pos;
            if (point.Type == "String") strings[(pos.area, pos.offset)] = point;
        }
        foreach (var group in locations.Values.GroupBy(x => x.area))
            blockOffsets[group.Key] = group.Select(x => x.offset).Distinct().Order().ToArray();
    }

    private int Capacity(Device d, PointValue p, int area, int offset)
    {
        if (cpu != null) return cpu.StringCapacity(p.Address);
        int capacity = p.Length > 0 ? p.Length : LegacyCapacity(d, p);
        if (capacity is < 1 or > 254) throw new FormatException("S7 字符串容量范围 1..254");
        // 两字节头和有效载荷均须落在本点位可用的范围内。显式容量不能静默缩小。
        var offsets = blockOffsets[area];
        int following = Array.BinarySearch(offsets, offset) + 1;
        int end = following < offsets.Length ? offsets[following] : 0x200000;
        int available = end - offset - 2;
        if (available < 1 || p.Length > available)
            throw new FormatException($"S7 字符串 {p.Address} 与相邻点重叠或地址越界，最大可用长度为 {Math.Max(0, available)}");
        return Math.Min(capacity, available);
    }

    private static int LegacyCapacity(Device d, PointValue p)
    {
        int capacity = 32, local = 0;
        foreach (string option in d.Parameter.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] kv = option.Split('=', 2, StringSplitOptions.TrimEntries);
            if (kv.Length != 2 || !int.TryParse(kv[1], out int n)) continue;
            if (kv[0].Equals("stringLength", StringComparison.OrdinalIgnoreCase)) capacity = n;
            if (kv[0].Equals(p.Address, StringComparison.OrdinalIgnoreCase)) local = n;
        }
        return local == 0 ? capacity : local;
    }

    protected override void Sync(Device d, PointValue p, bool write)
    {
        if (locations.Count != d.Points.Count || !locations.ContainsKey(p)) BuildIndex(d);
        var (area, offset, bit) = locations[p];
        bool text = p.Type.Equals("String", StringComparison.OrdinalIgnoreCase);
        int capacity = text ? Capacity(d, p, area, offset) : 0;
        if (text && write && p.Value.Length > capacity)
            throw new FormatException($"S7 字符串 {p.Address} 超出容量 {capacity}");
        Memory.Sync(p, write, area, offset * 8 + bit, true, s7: true, strLength: capacity);
        if (write) cpu?.Written(area, offset * 8 + bit, p.Type == "Bool" ? 1 : text ? (capacity + 2) * 8 : Codec.Encode(p.Type,p.Value).Length * 8);
    }

    public override async Task ServeAsync(Device d, Stream stream, CancellationToken ct)
    {
        int pdu = 960;
        while (true)
        {
            var head = await Wire.ReadAsync(stream, 4, ct);
            if (head[0] != 3 || Wire.B16(head, 2) < 7) throw new InvalidDataException("TPKT 帧头无效");
            byte[] q = await Wire.ReadAsync(stream, Wire.B16(head, 2) - 4, ct);
            byte[] resp;
            if (q[1] == 0xE0 && q.Length >= 7)
            {
                q[1] = 0xD0;
                Wire.B16(q, 2, Wire.B16(q, 4));
                Wire.B16(q, 4, 1);
                resp = q;
            }
            else if (q[1] == 0xF0 && q.Length >= 15)
            {
                lock (d.Sync) resp = [2, 0xF0, 0x80, .. Reply(d, q[(q[0] + 1)..], ref pdu)];
            }
            else return;
            Wire.B16(head, 2, resp.Length + 4);
            await stream.WriteAsync(head.Concat(resp).ToArray(), ct);
        }
    }

    private byte[] Reply(Device d, byte[] q, ref int pdu)
    {
        if (q.Length < 12 || q[0] != 0x32 || q[1] != 1) throw new InvalidDataException("S7 Job 无效");
        byte[] Answer(byte[] param, byte[] data, int error = 0)
        {
            byte[] ack = new byte[12];
            ack[0] = 0x32; ack[1] = 3;
            Wire.B16(ack, 4, Wire.B16(q, 4));
            Wire.B16(ack, 6, param.Length);
            Wire.B16(ack, 8, data.Length);
            Wire.B16(ack, 10, error);
            return [.. ack, .. param, .. data];
        }
        int len = Wire.B16(q, 6), pos = 10 + len;
        if (q.Length != pos + Wire.B16(q, 8)) return Answer([], [], 0x8104);
        if (q[10] == 0xF0 && len == 8)
        {
            pdu = Math.Clamp((int)Wire.B16(q, 16), 240, 960);
            return Answer([0xF0, 0, 0, 1, 0, 1, (byte)(pdu >> 8), (byte)pdu], []);
        }
        bool write = q[10] == 5;
        int count = q[11];
        if (q[10] is not (4 or 5) || len != 2 + count * 12 || count == 0 || q.Length > pdu)
            return Answer([], [], 0x8104);
        List<byte> result = [];
        for (int i = 0; i < count; i++)
        {
            int a = 12 + i * 12;
            int kind = q[a + 3], amount = Wire.B16(q, a + 4), block = Wire.B16(q, a + 6);
            int area = q[a + 8] switch { 0x81 => -1, 0x82 => -2, 0x83 => -3, 0x84 => block, _ => -4 };
            int index = (q[a + 9] << 16) + Wire.B16(q, a + 10);
            bool bits = kind == 1;
            int size = kind switch { 1 => (amount + 7) / 8, 2 or 3 => amount, 4 or 5 => amount * 2, 6 or 7 or 8 => amount * 4, _ => 0 };
            byte status = 0xFF;
            if (q[a] != 0x12 || q[a + 2] != 0x10 || size == 0) status = 6;
            else if (area == -4 || area >= 0 && !blockOffsets.ContainsKey(area)) status = 10;
            else if (!bits && (index & 7) != 0 || index / 8 + size > 0x200000 || size > pdu - 18) status = 5;
            else if (cpu != null && !cpu.InRange(area, index + (bits ? amount : size * 8))) status = 5;
            byte[]? input = null;
            if (write)
            {
                if (pos + 4 > q.Length) return Answer([], [], 0x8104);
                int n = Wire.B16(q, pos + 2);
                int length = q[pos + 1] is 7 or 9 ? n : (n + 7) / 8;
                if (length != size || bits && n != amount) status = 7;
                pos += 4;
                if (pos + length > q.Length) return Answer([], [], 0x8104);
                input = q[pos..(pos + length)];
                if (status == 0xFF && !bits && strings.TryGetValue((area, index / 8), out var str))
                {
                    // 部分客户端只传实际内容，也有客户端传完整的定长缓冲区。
                    int capacity = Capacity(d, str, area, index / 8);
                    if (str.Length > 0 && length > capacity + 2) status = 7;
                    else if (length >= 2 && (str.Length > 0 || length >= 3 && input[0] + 2 == length) &&
                        (input[1] > input[0] || input[0] > capacity)) status = 7;
                }
                pos += length + (length & 1);
            }
            result.Add(status);
            if (status != 0xFF)
            {
                if (!write) result.AddRange([0, 0, 0]);
                continue;
            }
            if (write)
            {
                if (bits) Memory.Bits(area, index, amount, Image.Unpack(input!, amount));
                else Memory.Bytes(area, index / 8, size, input);
                cpu?.Written(area, index, bits ? amount : size * 8);
                continue;
            }
            int encoded = bits ? amount : size * 8;
            result.AddRange([(byte)(bits ? 3 : 4), (byte)(encoded >> 8), (byte)encoded]);
            result.AddRange(bits ? Image.Pack(Memory.Bits(area, index, amount)) : Memory.Bytes(area, index / 8, size));
            if (i + 1 < count && (size & 1) == 1) result.Add(0);
            if (14 + result.Count > pdu) return Answer([], [], 0x8500);
        }
        return Answer([q[10], q[11]], result.ToArray());
    }
}
