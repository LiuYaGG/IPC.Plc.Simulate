namespace Sim;

internal sealed class LsXgt : NativeMemory
{
    public override void Seed(Device d)
    {
        d.Add("%MX10", "Bool", "1");
        d.Add("%MB100", "Byte", "32");
        d.Add("%DW100", "Int16", "123");
        d.Add("%DD100", "Float", "23.75");
        d.Add("%DL100", "Double", "135.25");
    }

    protected override Location Locate(string address, bool bits)
    {
        Require(address[0] == '%' && "PMKFLTCDN".Contains(address[1]) && (address[2] == 'X') == bits);
        int width = address[2] switch
        {
            'X' or 'B' => 1,
            'W' => 2,
            'D' => 4,
            'L' => 8,
            _ => throw new FormatException()
        };
        return new(address[1].ToString(), checked(Dec(address[3..]) * width), bits);
    }

    protected override Task<byte[]> Receive(Stream stream, CancellationToken ct) => Framed(stream, 20, b => Wire.U16(b, 16), ct);
    private static byte Checksum(byte[] b) => (byte)b.Take(19).Sum(v => (int)v);

    protected override byte[] Respond(Device d, byte[] b, Session session)
    {
        Require(b.Length >= 28 && b.AsSpan(0, 8).SequenceEqual("LSIS-XGT"u8) && b[13] == 0x33);
        byte[] response = b[..28];
        response[13] = 0x11;
        response[20]++;
        var body = new List<byte> { b[26], b[27] };
        Wire.U16(response, 26, 0);
        try
        {
            int cmd = Wire.U16(b, 20), type = Wire.U16(b, 22), blocks = Wire.U16(b, 26);
            bool write = cmd == 0x58, bits = type == 0;
            Require((b[19] == 0 || Checksum(b) == b[19]) && Wire.U16(b, 16) == b.Length - 20);
            Require(cmd is 0x54 or 0x58 && type is 0 or 0x14 && blocks > 0 && blocks <= (bits ? 16 : 1));
            var positions = new List<Location>();
            int cursor = 28;
            for (int i = 0; i < blocks; i++)
            {
                int n = Wire.U16(b, cursor);
                string name = Ascii.GetString(b, cursor + 2, n);
                Require(name[2] == (bits ? 'X' : 'B'));
                positions.Add(Locate(name, bits));
                cursor += n + 2;
            }
            var changes = new List<(Location, byte[])>();
            foreach (var pos in positions)
            {
                int size = 1;
                if (!bits || write)
                {
                    size = Wire.U16(b, cursor);
                    cursor += 2;
                }
                Require(size is >= 1 and <= 256 && (!bits || size == 1) && pos.Offset <= int.MaxValue - size);
                if (write)
                {
                    Require(!bits || b[cursor] < 2);
                    changes.Add((pos, b[cursor..(cursor + size)]));
                    cursor += size;
                }
                else
                {
                    body.Add((byte)size);
                    body.Add((byte)(size >> 8));
                    body.AddRange(Read(pos, size));
                }
            }
            Require(cursor == b.Length);
            foreach (var (pos, data) in changes) Write(pos, data);
        }
        catch (Exception ex) when (ParseError(ex))
        {
            Wire.U16(response, 26, 0xffff);
            body = [0x11];
        }
        Wire.U16(response, 16, body.Count + 8);
        response[19] = Checksum(response);
        return [.. response, .. body];
    }
}

internal sealed class CimonHmi : NativeMemory
{
    public override void Seed(Device d)
    {
        d.Add("D100", "Int16", "123");
        d.Add("D101", "UInt16", "456");
        d.Add("X0", "Bool", "1");
        d.Add("Y0", "Bool", "0");
        d.Add("M10F", "Bool", "1");
        d.Add("K10", "Bool", "0");
        d.Add("L10", "Bool", "1");
    }

    protected override Location Locate(string address, bool bits)
    {
        Require("DXYMKL".Contains(address[0]) && bits == (address[0] != 'D'));
        if (!bits) return new("D", checked(2 * Dec(address[1..])));
        int word = address.Length == 2 ? 0 : Dec(address[1..^1]);
        return new(address[..1], checked(word * 16 + Hex(address[^1..])), true);
    }

    protected override Task<byte[]> Receive(Stream stream, CancellationToken ct) => Framed(stream, 14, b => Wire.B16(b, 12) + 2, ct);
    private static ushort Checksum(byte[] frame) => (ushort)frame[..^2].Sum(v => (int)v);

    protected override byte[] Respond(Device d, byte[] b, Session session)
    {
        Require(b.Length >= 26 && b.AsSpan(0, 9).SequenceEqual("KDT_PLC_M"u8));
        byte[] reply = new byte[18];
        reply[10] = (byte)'A';
        try
        {
            Require(Wire.B16(b, 12) == b.Length - 16 && Checksum(b) == Wire.B16(b, b.Length - 2));
            char cmd = (char)b[10];
            Require(cmd is 'R' or 'W' or 'r' or 'w' && b[15] == '0');
            bool bits = char.IsLower(cmd), write = cmd is 'W' or 'w';
            int count = Wire.B16(b, 22);
            int size = bits ? count : count * 2;
            var pos = Locate((char)b[14] + Ascii.GetString(b, 16, 6), bits);
            Require(count > 0 && count <= (bits ? 256 : 64) && b.Length == 26 + (write ? size : 0));
            Require(pos.Offset <= (bits ? 1600000 : 2000000) - size);
            if (write)
            {
                Require(pos.Area != "X");
                byte[] data = b[24..^2];
                if (bits)
                {
                    for (int i = 0; i < size; i++)
                    {
                        Require(data[i] is 48 or 49);
                        data[i] -= 48;
                    }
                }
                else ReverseWords(data);
                Write(pos, data);
            }
            else
            {
                var data = Read(pos, size);
                if (bits)
                    for (int i = 0; i < size; i++) data[i] += 48;
                else ReverseWords(data);
                reply = [.. b[..24], .. data, 0, 0];
            }
        }
        catch (Exception ex) when (ParseError(ex)) { Wire.B16(reply, 14, 2); }
        "KDT_PLC_S"u8.CopyTo(reply);
        reply[9] = (byte)(b[9] | 0x80);
        reply[11] = 0;
        Wire.B16(reply, 12, reply.Length - 16);
        Wire.B16(reply, reply.Length - 2, Checksum(reply));
        return reply;
    }
}
