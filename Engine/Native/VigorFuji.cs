namespace Sim;

internal sealed class VigorVs : NativeMemory
{
    private static readonly Dictionary<byte, (string Area, int Width, int Limit)> Codes = new()
    {
        [0x90] = ("X", 1, 256),
        [0x91] = ("Y", 1, 256),
        [0x92] = ("M", 1, 8192),
        [0x93] = ("S", 1, 4096),
        [0x94] = ("SM", 1, 512),
        [0x95] = ("D", 1, 9000 * 16),
        [0x97] = ("R", 1, 26000 * 16),
        [0x98] = ("TC", 1, 512),
        [0x99] = ("TS", 1, 512),
        [0x9C] = ("CC", 1, 256),
        [0x9D] = ("CS", 1, 256),
        [0xA0] = ("D", 2, 9000),
        [0xA1] = ("SD", 2, 512),
        [0xA2] = ("R", 2, 26000),
        [0xA8] = ("T", 2, 512),
        [0xAC] = ("C", 2, 200),
        [0xAD] = ("C32", 4, 256)
    };

    public override void Seed(Device d)
    {
        d.Add("M0", "Bool", "1");
        d.Add("X10", "Bool", "1");
        d.Add("D100", "UInt16", "16");
        d.Add("D100.B", "Bool", "0");
        d.Add("D9000", "UInt16", "60");
        d.Add("C199", "Int16", "100");
        d.Add("C200", "Int32", "100000");
        d.Add("R0", "Float", "25.5");
    }

    protected override Location Locate(string address, bool bits)
    {
        var (area, suffix) = Split(address);
        var parts = suffix.Split('.');
        int n = area is "X" or "Y" ? Convert.ToInt32(parts[0], 8) : Dec(parts[0]);
        if (parts.Length == 2)
        {
            Require(bits && area is "D" or "R" && parts[1].Length == 1);
            n = checked(n * 16 + Hex(parts[1]));
        }
        else if (area is "D" or "M" && n >= 9000) { area = "S" + area; n -= 9000; }
        else if (area == "C" && n >= 200) area = "C32";
        var spec = Codes.Values.FirstOrDefault(x => x.Area == area && (x.Width == 1) == bits);
        Require(n >= 0 && n < spec.Limit);
        return new(area, n * spec.Width, bits);
    }

    protected override async Task<byte[]> Receive(Stream stream, CancellationToken ct)
    {
        var frame = new List<byte>(await Wire.ReadAsync(stream, 2, ct));
        var c = new byte[1];
        while (frame.Count < 300)
        {
            await stream.ReadExactlyAsync(c, ct);
            frame.Add(c[0]);
            if (c[0] != 16) continue;
            await stream.ReadExactlyAsync(c, ct);
            frame.Add(c[0]);
            if (c[0] == 3) return [.. frame, .. await Wire.ReadAsync(stream, 2, ct)];
            Require(c[0] == 16);
        }
        throw new InvalidDataException("丰炜 VS 帧过长");
    }

    private static string Checksum(IEnumerable<byte> body) => ((byte)body.Sum(v => (int)v)).ToString("X2");

    protected override byte[]? Respond(Device d, byte[] frame, Session session)
    {
        if (frame.Length < 16 || frame[0] != 16 || frame[1] != 2 || frame[2] != d.Station || frame[^4] != 16 || frame[^3] != 3)
            return null;
        byte[] Reply(byte code, byte[] data)
        {
            byte[] body = [(byte)d.Station, (byte)(data.Length + 1), 0, code, .. data];
            var reply = new List<byte> { 16, 6 };
            foreach (byte c in body)
            {
                reply.Add(c);
                if (c == 16) reply.Add(c);
            }
            return [.. reply, 16, 3, .. Ascii.GetBytes(Checksum(body))];
        }
        try
        {
            var raw = new List<byte>();
            for (int i = 2; i < frame.Length - 4; i++)
            {
                raw.Add(frame[i]);
                if (frame[i] == 16) Require(frame[++i] == 16 && i < frame.Length - 4);
            }
            var b = raw.ToArray();
            Require(b.Length >= 10 && Wire.U16(b, 1) == b.Length - 3 && Checksum(b) == Ascii.GetString(frame[^2..]));
            Require(b[3] is 0x20 or 0x21 or 0x28 or 0x29 && Codes.ContainsKey(b[4]));
            bool write = (b[3] & 8) != 0, bits = (b[3] & 1) != 0;
            var (area, width, limit) = Codes[b[4]];
            int packed = Wire.U16(b, 5) | (b[7] << 16);
            int n = b[4] is 0x95 or 0x97
                ? Dec((packed >> 4).ToString("X")) * 16 + (packed & 15)
                : Convert.ToInt32(packed.ToString("X"), area is "X" or "Y" ? 8 : 10);
            int count = Wire.U16(b, 8), size = bits ? (count + 7) / 8 : count * width;
            Require(bits == (width == 1) && count > 0 && n + count <= limit && size <= 128 && b.Length == 10 + (write ? size : 0));
            var pos = new Location(area, n * width, bits);
            if (!write) return Reply(0, bits ? Pack(Read(pos, count)) : Read(pos, size));
            Write(pos, bits ? Unpack(b.AsSpan(10), count) : b[10..]);
            return Reply(0, []);
        }
        catch (Exception ex) when (ParseError(ex)) { return Reply(4, []); }
    }
}

internal sealed class FujiSph : NativeMemory
{
    public override void Seed(Device d)
    {
        d.Add("M1.1000", "Int16", "123");
        d.Add("M1.1002", "Float", "27.25");
        d.Add("M3.1", "Int32", "56789");
        d.Add("M10.0", "Double", "125.75");
    }

    protected override Location Locate(string address, bool bits)
    {
        var parts = address.Replace("%MW", "M").Split('.');
        Require(parts[0] is "M1" or "M3" or "M10");
        return new(parts[0], checked(2 * Dec(parts[1])));
    }

    protected override Task<byte[]> Receive(Stream stream, CancellationToken ct) => Framed(stream, 20, b => Wire.U16(b, 18), ct);

    protected override byte[] Respond(Device d, byte[] b, Session session)
    {
        Require(b.Length >= 26 && b[0] == 0xfb && b[1] == 0x80 && b[2] == 0x80);
        var reply = b[..26];
        reply[0] = 0x80;
        reply[1] = 0xfb;
        reply[2] = 0xc0;
        reply[3] = reply[4] = 0;
        int n = Wire.U16(b, 21) | (b[23] << 16), count = Wire.U16(b, 24);
        var area = b[20] switch { 2 => "M1", 4 => "M3", 8 => "M10", _ => "" };
        Location pos = new(area, n * 2);
        if (d.Station == 0 ? b[5] != 0x7a || b[6] != 0 : b[5] != 0x7b || b[6] != 0xfe - d.Station) reply[3] = 0x10;
        else if (area.Length == 0 || n + count > 0x1000000 || count is < 1 or > 243 ||
                 b[14] > 1 || b.Length != 26 + b[14] * count * 2) reply[3] = 0x40;
        else if (b[14] == 1) Write(pos, b.AsSpan(26));
        else reply = [.. reply, .. Read(pos, count * 2)];
        Wire.U16(reply, 18, reply.Length - 20);
        return reply;
    }
}
