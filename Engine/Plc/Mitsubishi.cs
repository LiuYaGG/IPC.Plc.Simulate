using System.Text.RegularExpressions;

namespace Sim;

internal sealed class Mitsubishi(bool one) : MemoryProtocol
{
    private readonly record struct Area(string Name, int Code, bool Bit, int Radix = 10);
    private static readonly Area[] Mc =
    [
        new("M",0x90,true), new("SM",0x91,true), new("L",0x92,true), new("F",0x93,true),
        new("V",0x94,true), new("S",0x98,true), new("X",0x9C,true,16), new("Y",0x9D,true,16),
        new("B",0xA0,true,16), new("SB",0xA1,true,16), new("DX",0xA2,true,16), new("DY",0xA3,true,16),
        new("D",0xA8,false), new("SD",0xA9,false), new("R",0xAF,false), new("ZR",0xB0,false),
        new("W",0xB4,false,16), new("SW",0xB5,false,16), new("TC",0xC0,true), new("TS",0xC1,true),
        new("TN",0xC2,false), new("CC",0xC3,true), new("CS",0xC4,true), new("CN",0xC5,false), new("Z",0xCC,false)
    ];
    private static readonly Area[] A =
    [
        new("X",0x5820,true,8), new("Y",0x5920,true,8), new("M",0x4D20,true), new("S",0x5320,true),
        new("D",0x4420,false), new("R",0x5220,false), new("TN",0x4E54,false), new("CN",0x4E43,false)
    ];

    public override void Seed(Device d)
    {
        d.Add("D0", "Int16", "42");
        d.Add("D100", "Int16", "1234");
        d.Add("D102", "Float", "23.5");
        d.Add("D110", "Int16Array", "10,20,30,40");
        d.Add("D200", "String", "MC PLC");
        d.Add("M0", "Bool", "true");
        d.Add("M100", "Bool", "true");
        d.Add("X0", "Bool", "true");
        d.Add("Y0", "Bool", "false");
    }

    protected override void Sync(Device d, PointValue p, bool write)
    {
        var match = Regex.Match(p.Address.Trim().ToUpperInvariant(),
            @"^(SM|SB|DX|DY|SD|SW|TC|TS|TN|CC|CS|CN|ZR|[MLFVSXYBDWZRTC])(0X[0-9A-F]+|[0-9A-F]+)(?:\.(\d+))?$");
        string name = match.Groups[1].Value;
        if (one && name is "T" or "C") name += "N";
        var area = (one ? A : Mc).FirstOrDefault(a => a.Name == name);
        if (area.Code == 0) throw new FormatException($"MC 地址无效 {p.Address}");
        string number = match.Groups[2].Value;
        int radix = number.StartsWith("0X") || (area.Radix == 8 && d.Parameter.Contains("hex", StringComparison.OrdinalIgnoreCase)) ? 16 : area.Radix;
        int index = Convert.ToInt32(number, radix);
        int bit = match.Groups[3].Success ? int.Parse(match.Groups[3].Value) : 0;
        if (bit > 15 || index is < 0 or > 0xFFFFFF) throw new FormatException("MC 地址越界");
        Memory.Sync(p, write, area.Code, index * (area.Bit ? 1 : 16) + bit, expandBits: area.Bit);
    }

    private static int Hex(byte[] b, int start) => Convert.ToInt32(Encoding.ASCII.GetString(b, start, 4), 16);
    private static int Header(byte[] b) => (b[0], b[1]) switch
    {
        (0x50, 0) => 9,
        (0x54, 0) => 13,
        (53, 48) => 18,
        (53, 52) => 26,
        _ => throw new InvalidDataException("MC 帧头无效")
    };

    public override async Task ServeAsync(Device d, Stream stream, CancellationToken ct)
    {
        while (true)
        {
            byte[] first = await Wire.ReadAsync(stream, 2, ct);
            int size = one ? 12 : Header(first);
            byte[] head = [.. first, .. await Wire.ReadAsync(stream, size - 2, ct)];
            int count = one ? Wire.U16(head, 10) : 0;
            int len = one ? head[0] switch { 2 => (count + 1) / 2, 3 => count * 2, _ => 0 }
                : size >= 18 ? Hex(head, size - 4) : Wire.U16(head, size - 2);
            if (len > 65535) throw new InvalidDataException("MC 长度越界");
            byte[] frame = len == 0 ? head : [.. head, .. await Wire.ReadAsync(stream, len, ct)];
            await stream.WriteAsync(Reply(d, frame), ct);
        }
    }

    public override byte[]? Datagram(Device d, byte[] request, IPEndPoint remote)
    {
        try { return Reply(d, request); }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or InvalidDataException or FormatException) { return null; }
    }

    private byte[] Reply(Device d, byte[] q)
    {
        int h = one ? 12 : Header(q);
        bool ascii = h >= 18;
        byte[] Answer(int error, byte[]? bytes = null)
        {
            bytes ??= [];
            if (one) return error == 0 ? [(byte)(q[0] | 0x80), 0, .. bytes] :
                [(byte)(q[0] | 0x80), 0x5B, (byte)(error >> 8), (byte)error];
            if (ascii)
            {
                var text = "D" + Encoding.ASCII.GetString(q, 1, h - 5) + $"{bytes.Length + 4:X4}{error:X4}";
                return [.. Encoding.ASCII.GetBytes(text), .. bytes];
            }
            var header = q[..h];
            header[0] |= 128;
            Wire.U16(header, h - 2, bytes.Length + 2);
            return [.. header, (byte)error, (byte)(error >> 8), .. bytes];
        }

        if (q.Length < h) throw new InvalidDataException();
        if (!one && q.Length < h + (ascii ? 24 : 12)) return Answer(0xC061);
        try
        {
            if (!one && q.Length - h != (ascii ? Hex(q, h - 4) : Wire.U16(q, h - 2))) return Answer(0xC061);
            int cmd = one ? q[0] switch { 0 or 1 => 0x401, 2 or 3 => 0x1401, _ => 0 }
                : ascii ? Hex(q, h + 4) : Wire.U16(q, h + 2);
            int sub = one ? 1 - (q[0] & 1) : ascii ? Hex(q, h + 8) : Wire.U16(q, h + 4);
            if (cmd is not (0x401 or 0x1401) || sub > 1) return Answer(0xC059);
            bool bits = sub == 1, write = cmd == 0x1401;
            var area = one ? A.FirstOrDefault(a => a.Code == Wire.U16(q, 8))
                : ascii ? Mc.FirstOrDefault(a => a.Name == Encoding.ASCII.GetString(q, h + 12, 2).TrimEnd('*').ToUpperInvariant())
                : Mc.FirstOrDefault(a => a.Code == q[h + 9]);
            if (area.Code == 0 || bits && !area.Bit) return Answer(0xC05B);
            int index = one ? (int)Wire.U32(q, 4)
                : ascii ? Convert.ToInt32(Encoding.ASCII.GetString(q, h + 14, 6), area.Radix)
                : Wire.U16(q, h + 6) + (q[h + 8] << 16);
            int count = one ? Wire.U16(q, 10) : ascii ? Hex(q, h + 20) : Wire.U16(q, h + 10);
            if (count < 1 || count > (bits ? 7168 : 960)) return Answer(0xC051);
            if (index < 0 || index > 0x1000000 - count * (area.Bit && !bits ? 16 : 1)) return Answer(0xC056);
            byte[] payload = q[(one ? h : h + (ascii ? 24 : 12))..];
            int size = bits ? (ascii ? count : (count + 1) / 2) : count * (ascii ? 4 : 2);
            if (payload.Length != (write ? size : 0)) return Answer(0xC061);
            lock (d.Sync)
            {
                if (bits)
                {
                    if (write)
                    {
                        byte[] data = new byte[count];
                        for (int i = 0; i < count; i++)
                        {
                            int bit = ascii ? payload[i] - 48 : (payload[i / 2] >> (4 - 4 * (i & 1))) & 15;
                            if (bit is not (0 or 1)) return Answer(0xC05C);
                            data[i] = (byte)bit;
                        }
                        Memory.Bits(area.Code, index, count, data);
                        return Answer(0);
                    }
                    var values = Memory.Bits(area.Code, index, count);
                    byte[] result = new byte[size];
                    for (int i = 0; i < count; i++)
                        if (ascii) result[i] = (byte)(48 + values[i]);
                        else result[i / 2] |= (byte)(values[i] << (4 - 4 * (i & 1)));
                    return Answer(0, result);
                }
                if (write)
                {
                    if (ascii)
                    {
                        var binary = new byte[count * 2];
                        for (int i = 0; i < count; i++) Wire.U16(binary, i * 2, Hex(payload, i * 4));
                        payload = binary;
                    }
                    if (area.Bit) Memory.Bits(area.Code, index, count * 16, Image.Unpack(payload, count * 16));
                    else Memory.Bytes(area.Code, index * 2, count * 2, payload);
                    return Answer(0);
                }
                var words = area.Bit ? Image.Pack(Memory.Bits(area.Code, index, count * 16)) : Memory.Bytes(area.Code, index * 2, count * 2);
                if (!ascii) return Answer(0, words);
                var text = new StringBuilder();
                for (int i = 0; i < count; i++) text.Append(Wire.U16(words, i * 2).ToString("X4"));
                return Answer(0, Encoding.ASCII.GetBytes(text.ToString()));
            }
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException) { return Answer(0xC050); }
    }
}
