namespace Sim;

internal sealed class Toyopuc : NativeMemory
{
    public override void Seed(Device d)
    {
        d.Add("P1-D0100", "Int16", "123");
        d.Add("P2-D0100", "Int16", "234");
        d.Add("P3-D0100", "Int16", "345");
        d.Add("P1-X0000", "Bool", "1");
        d.Add("P1-Y0001", "Bool", "0");
        d.Add("P2-M0010", "Bool", "1");
        d.Add("B0000", "UInt16", "16");
    }

    protected override Location Locate(string address, bool bits)
    {
        int offset = address[0] == 'B' ? 0 : 3;
        string program = offset == 0 ? "B" : address[..2];
        Require(program is "P1" or "P2" or "P3" or "B");
        int index = Hex(address[(offset + 1)..]);
        var (start, last, bit) = address[offset] switch
        {
            'D' => (0x1000, 0xfff, false),
            'R' => (0x800, 0x7ff, false),
            'S' => (0x200, 0x3ff, false),
            'N' => (0x600, 0x1ff, false),
            'B' when offset == 0 => (0x6000, 0x1fff, false),
            'P' => (0, 0x1ff, true),
            'K' => (0x200, 0x2ff, true),
            'V' => (0x500, 0xff, true),
            'C' or 'T' => (0x600, 0x1ff, true),
            'L' => (0x800, 0x7ff, true),
            'X' or 'Y' => (0x1000, 0x7ff, true),
            'M' => (0x1800, 0x7ff, true),
            _ => throw new FormatException()
        };
        Require(index >= 0 && index <= last && bits == bit);
        return new(program, (start + index) * (bits ? 1 : 2), bits);
    }

    protected override Task<byte[]> Receive(Stream stream, CancellationToken ct) => Framed(stream, 4, b => Wire.U16(b, 2), ct);

    protected override byte[] Respond(Device d, byte[] b, Session session)
    {
        Require(b.Length >= 5 && b[0] == 0);
        var reply = new byte[] { 0x80, 0, 1, 0, b[4] };
        try
        {
            int cmd = b[4];
            bool write = (cmd & 1) != 0;
            Require(b.Length == 4 + Wire.U16(b, 2));
            if (cmd is 0x98 or 0x99)
            {
                int count = b[5], width = write ? 4 : 3;
                Require(count is > 0 and <= 128 && b.Length == 8 + count * width);
                var positions = new Location[count];
                var data = new byte[count];
                for (int i = 0; i < count; i++)
                {
                    int j = 8 + i * width;
                    int program = b[j] & 15, bit = b[j] >> 4, n = Wire.U16(b, j + 1) * 8 + bit;
                    Require(program is >= 1 and <= 3 && bit <= 7 && n < 0x2000);
                    positions[i] = new("P" + program, n, true);
                    if (write)
                    {
                        data[i] = b[j + 3];
                        Require(data[i] <= 1);
                    }
                    else data[i] = Read(positions[i], 1)[0];
                }
                if (write)
                {
                    for (int i = 0; i < count; i++) Write(positions[i], [data[i]]);
                }
                else reply = [.. reply, .. Pack(data)];
            }
            else
            {
                Require(cmd is 0x94 or 0x95 or 0x1c or 0x1d);
                bool shared = cmd < 0x80;
                Require(shared || b[5] is >= 1 and <= 3);
                int i = shared ? 5 : 6;
                int n = Wire.U16(b, i), count = write ? (b.Length - i - 2) / 2 : Wire.U16(b, i + 2);
                Require(count is > 0 and <= 512 && b.Length == i + 2 + (write ? 2 * count : 2));
                Require(shared ? n >= 0x6000 && n + count <= 0x8000 : n >= 0x200 && n + count <= 0x2000);
                var pos = new Location(shared ? "B" : "P" + b[5], n * 2);
                if (write) Write(pos, b.AsSpan(i + 2));
                else reply = [.. reply, .. Read(pos, count * 2)];
            }
            Wire.U16(reply, 2, reply.Length - 4);
            return reply;
        }
        catch (Exception ex) when (ParseError(ex)) { return [0x80, 0x10, 2, 0, b[4], 0x20]; }
    }
}

internal sealed class Memobus : NativeMemory
{
    public override void Seed(Device d)
    {
        d.Add("COIL0", "Bool", "1");
        d.Add("INPUT0", "Bool", "0");
        d.Add("HR0", "UInt16", "100");
        d.Add("HR100", "Float", "26.5");
        d.Add("IR0", "Int16", "1200");
    }

    protected override Task<byte[]> Receive(Stream stream, CancellationToken ct) => Framed(stream, 12, b => Wire.U16(b, 6) - 12, ct);

    protected override byte[]? Respond(Device d, byte[] b, Session session)
    {
        if (b.Length < 17 || b[0] != 0x11 || b[14] != 0x20 || b[16] >> 4 != d.Station) return null;
        byte[] reply = b[..17];
        reply[0] = 0x19;
        reply[16] = (byte)d.Station;
        try
        {
            int op = b[15];
            string area = op switch
            {
                1 or 15 => "COIL",
                2 => "INPUT",
                9 or 11 => "HR",
                10 => "IR",
                _ => throw new FormatException()
            };
            bool write = op is 15 or 11, bits = op is 1 or 2 or 15;
            int start = bits ? Wire.B16(b, 17) : Wire.U16(b, 18);
            int count = bits ? Wire.B16(b, 19) : Wire.U16(b, 20);
            int size = bits ? (count + 7) / 8 : count * 2;
            int header = bits ? 21 : 22;
            int limit = bits ? (write ? 800 : 2000) : (write ? 507 : 508);
            Require(Wire.U16(b, 6) == b.Length && Wire.U16(b, 12) == b.Length - 14 && b.Length == header + (write ? size : 0));
            Require(count > 0 && count <= limit && start + count <= 65536);
            var pos = new Location(area, bits ? start : start * 2, bits);
            if (write)
            {
                Write(pos, bits ? Unpack(b.AsSpan(header), count) : b[header..]);
                reply = [.. reply, .. b[17..header]];
            }
            else if (bits) reply = [.. reply, .. Pack(Read(pos, count))];
            else reply = [.. reply, 0, (byte)count, (byte)(count >> 8), .. Read(pos, size)];
        }
        catch (Exception ex) when (ParseError(ex))
        {
            reply[15] |= 0x80;
            reply = [.. reply, 2];
        }
        Wire.U16(reply, 6, reply.Length);
        Wire.U16(reply, 12, reply.Length - 14);
        return reply;
    }
}

internal sealed class FaM3 : NativeMemory
{
    public override void Seed(Device d)
    {
        d.Add("I1", "Bool", "1");
        d.Add("X101", "Bool", "1");
        d.Add("Y201", "Bool", "0");
        d.Add("D100", "Int16", "123");
        d.Add("W1", "Float", "18.75");
        d.Add("TS1", "UInt16", "10");
        d.Add("CU1", "Bool", "0");
    }

    protected override async Task<byte[]> Receive(Stream stream, CancellationToken ct)
    {
        var header = await Wire.ReadAsync(stream, 4, ct);
        if (header[0] == '0') return await Until(stream, 10, ct, header);
        return [.. header, .. await Wire.ReadAsync(stream, Wire.B16(header, 2), ct)];
    }

    private byte[] Transfer(string area, int start, int count, bool bits, byte[]? data)
    {
        Require(start > 0 && count > 0 && count <= (bits ? 256 : 64));
        Require(bits ? area is "X" or "Y" or "I" or "E" or "L" or "M" or "TU" or "CU"
            : area is "D" or "R" or "B" or "W" or "V" or "Z" or "TS" or "TP" or "TI" or "CS" or "CP" or "CI");
        if (area is "X" or "Y")
            Require(start / 10000 <= 7 && start / 100 % 100 is >= 1 and <= 16 && start % 100 >= 1 && start % 100 + count <= 65);
        int size = bits ? count : count * 2;
        var pos = new Location(area, checked((start - 1) * (bits ? 1 : 2)), bits);
        if (data == null)
        {
            var bytes = Read(pos, size);
            if (!bits) ReverseWords(bytes);
            return bytes;
        }
        Require(area is not ("X" or "TS" or "CS") && data.Length == size);
        if (bits) Require(data.All(x => x <= 1));
        else ReverseWords(data);
        Write(pos, data);
        return [];
    }

    protected override Location Locate(string address, bool bits)
    {
        var (area, digits) = Split(address);
        return new(area, checked((Dec(digits) - 1) * (bits ? 1 : 2)), bits);
    }

    protected override byte[] Respond(Device d, byte[] b, Session session)
    {
        if (b[0] == '0')
        {
            string s = Ascii.GetString(b), op = s[2..5], prefix = "1" + s[1];
            if (s[1] - '0' != d.Station) return Ascii.GetBytes(prefix + "ER5100" + op + "\r\n");
            try
            {
                Require(op is "BRD" or "BWR" or "WRD" or "WWR" && s.EndsWith("\r\n"));
                bool bits = op[0] == 'B', write = op.EndsWith("WR");
                var parts = s[5..^2].Split(',');
                Require(parts.Length == (write ? 3 : 2));
                var (area, digits) = Split(parts[0]);
                byte[]? input = !write ? null : bits ? parts[2].Select(x => (byte)(x - 48)).ToArray() : Convert.FromHexString(parts[2]);
                var bytes = Transfer(area, Dec(digits), Dec(parts[1]), bits, input);
                string data = bits ? string.Concat(bytes) : Convert.ToHexString(bytes);
                return Ascii.GetBytes(prefix + "OK" + data + "\r\n");
            }
            catch (Exception ex) when (ParseError(ex)) { return Ascii.GetBytes(prefix + "ER0400" + op + "\r\n"); }
        }
        byte cmd = (byte)(b[0] | 128);
        if (b[1] != d.Station) return [cmd, 0x51, 0, 0];
        try
        {
            Require(b[0] is 1 or 2 or 0x11 or 0x12 && b.Length == 4 + Wire.B16(b, 2));
            bool bits = b[0] < 16, write = (b[0] & 1) == 0;
            int code = Wire.B16(b, 4);
            string area = code switch
            {
                0x20 => "TS",
                0x21 => "TP",
                0x25 => "TI",
                0x30 => "CS",
                0x31 => "CP",
                0x35 => "CI",
                20 => "TU",
                3 => "CU",
                >= 1 and <= 26 => ((char)(64 + code)).ToString(),
                _ => throw new FormatException()
            };
            Require(write || b.Length == 12);
            var data = Transfer(area, (int)Wire.B32(b, 6), Wire.B16(b, 10), bits, write ? b[12..] : null);
            return [cmd, 0, (byte)(data.Length >> 8), (byte)data.Length, .. data];
        }
        catch (Exception ex) when (ParseError(ex)) { return [cmd, 4, 0, 0]; }
    }
}
