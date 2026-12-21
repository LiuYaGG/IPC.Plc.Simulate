using System.Text.RegularExpressions;

namespace Sim;

internal sealed class Fins : MemoryProtocol
{
    public override void Seed(Device d)
    {
        d.Add("D0", "Int16", "42");
        d.Add("D100", "Int16", "1234");
        d.Add("D102", "Float", "25.5");
        d.Add("D110", "Int16Array", "11,22,33");
        d.Add("D200", "String", "FINS PLC");
        d.Add("CIO100.00", "Bool", "true");
        d.Add("W0", "UInt16", "3");
        d.Add("H0", "Int16", "5");
        d.Add("E1_0", "UInt16", "15");
    }

    private static int Limit(int area) => area switch
    {
        0xB0 => 6144,
        0xB1 or 0xB2 => 512,
        0xB3 => 11536,
        0x82 or 0x98 or >= 0xA0 and <= 0xAF or >= 0x60 and <= 0x68 => 32768,
        0x89 or 0x09 => 4096,
        _ => 0
    };

    protected override void Sync(Device d, PointValue p, bool write)
    {
        var m = Regex.Match(p.Address.Trim().ToUpperInvariant(),
            @"^(CIO|WR?|HR?|AR?|DM?|TU?|CU?|EM?)?(?:([0-9A-F]*)_)?(\d+)(?:\.(\d+))?$");
        if (!m.Success) throw new FormatException("FINS 地址无效");
        string prefix = m.Groups[1].Value;
        int word = int.Parse(m.Groups[3].Value);
        int bit = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 0;
        int area = prefix switch
        {
            "CIO" => 0xB0,
            "W" or "WR" => 0xB1,
            "H" or "HR" => 0xB2,
            "A" or "AR" => 0xB3,
            "T" or "TU" or "C" or "CU" => p.Type.StartsWith("Bool", StringComparison.OrdinalIgnoreCase) ? 0x09 : 0x89,
            "E" or "EM" => 0xA0,
            _ => 0x82
        };
        if (m.Groups[2].Success)
        {
            int bank = m.Groups[2].Length == 0 ? -1 : Convert.ToInt32(m.Groups[2].Value, 16);
            if (area != 0xA0 || bank > 0x18) throw new FormatException("FINS EM 区号无效");
            area = bank < 0 ? 0x98 : bank < 16 ? 0xA0 + bank : 0x60 + bank - 16;
        }
        if (word >= Limit(area) || bit > 15) throw new FormatException("FINS 地址越界");
        if (prefix is "C" or "CU") word += 0x8000;
        Memory.Sync(p, write, area, area == 9 ? word : word * 16 + bit, true);
    }

    public override async Task ServeAsync(Device d, Stream stream, CancellationToken ct)
    {
        while (true)
        {
            byte[] head = await Wire.ReadAsync(stream, 16, ct);
            int n = (int)Wire.B32(head, 4);
            int command = (int)Wire.B32(head, 8);
            if (!head.AsSpan(0, 4).SequenceEqual("FINS"u8) || n is < 8 or > 65535)
                throw new InvalidDataException("FINS/TCP 帧头无效");
            byte[] q = await Wire.ReadAsync(stream, n - 8, ct);
            byte[] result;
            if (command == 0 && q.Length == 4)
            {
                int node = Math.Clamp(d.Station, 1, 254);
                result = new byte[8];
                Wire.B32(result, 0, q[3] == 0 ? (node == 239 ? 238 : 239) : q[3]);
                Wire.B32(result, 4, node);
                Wire.B32(head, 8, 1);
            }
            else if (command == 2 && q.Length >= 12) result = Reply(d, q);
            else { Wire.B32(head, 12, 1); result = []; }
            Wire.B32(head, 4, result.Length + 8);
            await stream.WriteAsync(head.Concat(result).ToArray(), ct);
        }
    }

    public override byte[]? Datagram(Device d, byte[] request, IPEndPoint remote) =>
        request.Length < 12 || (request[0] & 0x41) != 0 ? null : Reply(d, request);

    private byte[] Reply(Device d, byte[] q)
    {
        var head = q[..12];
        head[0] |= 0x40;
        Array.Copy(q, 3, head, 6, 3);
        Array.Copy(q, 6, head, 3, 3);
        List<byte> response = [];
        byte[] Answer(int code) => code == 0 ? [.. head, 0, 0, .. response] : [.. head, (byte)(code >> 8), (byte)code];
        int cmd = Wire.B16(q, 10);
        if (cmd is not (0x101 or 0x102 or 0x104)) return Answer(0x0401);
        bool multi = cmd == 0x104, write = cmd == 0x102;
        if (multi ? q.Length < 16 || q.Length % 4 != 0 || q.Length > 12 + 4 * 128 : q.Length < 18) return Answer(0x1003);
        lock (d.Sync)
        {
            for (int pos = 12; pos < (multi ? q.Length : 16); pos += 4)
            {
                int count = multi ? 1 : Wire.B16(q, 16);
                int area = q[pos], word = Wire.B16(q, pos + 1), bit = q[pos + 3];
                if (multi) response.Add((byte)area);
                bool bits = area is 2 or 9 or 10 or >= 0x20 and <= 0x33 or >= 0xE0 and <= 0xE8;
                if (bits) area = area switch { 9 => 9, 10 => 0x98, _ => area ^ 0x80 };
                int max = Limit(area);
                if (max == 0) return Answer(0x1101);
                if (count is < 1 or > 8192) return Answer(0x1103);
                if (bit >= 16 || (!bits || area == 9) && bit != 0) return Answer(0x1102);
                int end = (area is 0x89 or 9 ? word & 0x7FFF : word) +
                          (bits && area != 9 ? (bit + count + 15) / 16 : count);
                if (end > max) return Answer(0x1104);
                int size = count * (bits ? 1 : 2);
                if (!multi && q.Length != 18 + (write ? size : 0)) return Answer(0x1003);
                var data = write ? q[18..] : null;
                if (bits && data?.Any(v => v > 1) == true) return Answer(0x110C);
                var value = bits ? Memory.Bits(area, area == 9 ? word : word * 16 + bit, count, data, true)
                                 : Memory.Bytes(area, word * 2, size, data);
                if (!write) response.AddRange(value);
            }
        }
        return Answer(0);
    }
}
