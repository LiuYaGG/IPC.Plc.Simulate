namespace Sim;

internal sealed class EasyEthernet : NativeMemory
{
    public override void Seed(Device d)
    {
        d.Add("X10", "Bool", "1");
        d.Add("Y10", "Bool", "0");
        d.Add("M0", "Bool", "1");
        d.Add("D100", "Int16", "123");
        d.Add("D100.3", "Bool", "1");
        d.Add("R100", "Float", "25.75");
        d.Add("W100", "UInt32", "500");
        d.Add("UW2100010", "UInt16", "400");
    }

    private static Location Absolute(uint bitAddress, bool bits)
    {
        Require(bits || bitAddress % 8 == 0);
        int local = (int)(bitAddress & 0xFFFFF);
        return new((bitAddress >> 20).ToString("X3"), bits ? local : local / 8, bits);
    }

    protected override Location Locate(string address, bool bits)
    {
        if (address.StartsWith("UB") || address.StartsWith("UW"))
        {
            Require(bits == (address[1] == 'B'));
            return Absolute(Convert.ToUInt32(address[2..], 16), bits);
        }
        uint bank = address[0] switch
        {
            'X' => 0,
            'Y' => 0x80000,
            'M' => 0x100000,
            'S' => 0x180000,
            'B' => 0x200000,
            'D' => 0x400000,
            'R' => 0x500000,
            'W' => 0x600000,
            _ => throw new FormatException("汇川地址无效")
        };
        var a = address[1..].Split('.');
        int n = address[0] is 'X' or 'Y' ? Convert.ToInt32(a[0], 8) : Dec(a[0]);
        if (bank >= 0x400000)
        {
            Require(bits == (a.Length == 2) && n < 65536 && (!bits || Dec(a[1]) < 16));
            n = n * 16 + (bits ? Dec(a[1]) : 0);
        }
        else Require(bits && a.Length == 1 && n < 0x80000);
        return Absolute(bank + (uint)n, bits);
    }

    protected override Task<byte[]> Receive(Stream stream, CancellationToken ct) => Framed(stream, 2, b => Wire.U16(b, 0) - 2, ct);
    protected override byte[] Respond(Device d, byte[] b, Session session)
    {
        Require(b.Length >= 22 && b[2] == 1 && b[3] == 3);
        int count = (int)Wire.U32(b, 18);
        var pos = Absolute(Wire.U32(b, 14), true);
        byte[] result;
        if (count is < 1 or > 2048 || pos.Offset + count > 0x100000 || b[8] is not (1 or 2) ||
            b.Length != 22 + (b[8] == 2 ? (count + 7) / 8 : 0))
        {
            result = b[..14];
            result[8] = 0x0f;
            Wire.U32(result, 10, 1);
        }
        else if (b[8] == 2)
        {
            Write(pos, Unpack(b.AsSpan(22), count));
            result = b[..9];
            result[8] = 6;
        }
        else result = [.. b, .. Pack(Read(pos, count))];
        Wire.U16(result, 0, result.Length);
        return result;
    }
}

internal sealed class XinjeInternal : NativeMemory
{
    private static readonly string[] Bits = ["", "X", "Y", "M", "S", "T", "C", "ET", "HM", "HS", "HT", "HC", "HSC", "SM"];
    private static readonly string[] Words = ["D", "TD", "CD", "SD", "", "ETD", "ID", "QD", "HD", "HTD", "HCD", "HSCD", "HSD", "FD", "SFD"];

    public override void Seed(Device d)
    {
        d.Add("M100", "Bool", "1");
        d.Add("X10", "Bool", "1");
        d.Add("Y10", "Bool", "0");
        d.Add("D100", "Int16", "123");
        d.Add("HD100", "Float", "12.5");
        d.Add("ID0", "UInt16", "4096");
        d.Add("QD0", "UInt16", "16");
    }

    protected override Location Locate(string address, bool bits)
    {
        var (area, digits) = Split(address);
        Require(area.Length != 0 && (bits ? Bits : Words).Contains(area));
        int n = area is "X" or "Y" ? Convert.ToInt32(digits, 8) : Dec(digits);
        Require(n < 0x1000000);
        return new(area, bits ? n : 2 * n, bits);
    }

    protected override Task<byte[]> Receive(Stream stream, CancellationToken ct) => Framed(stream, 6, b => Wire.B16(b, 4), ct);
    protected override byte[]? Respond(Device d, byte[] b, Session session)
    {
        if (b.Length < 8 || b[6] != d.Station) return null;
        var header = b[..8];
        byte[] Error(byte code)
        {
            Wire.B16(header, 4, 3);
            header[7] |= 0x80;
            return [.. header, code];
        }
        if (b[7] is < 30 or > 33) return Error(1);
        if (b.Length < 14) return Error(3);
        bool bits = b[7] < 32, write = b[7] % 2 != 0;
        string area = bits ? Bits.ElementAtOrDefault(b[8]) ?? "" : Words.ElementAtOrDefault(b[8] - 128) ?? "";
        int n = (b[9] << 16) | Wire.B16(b, 10), count = Wire.B16(b, 12);
        if (area == "" || n + count > 0x1000000 || (write && area is "X" or "ID" or "QD" or "SFD" or "HSCD")) return Error(2);
        int size = bits ? (count + 7) / 8 : count * 2;
        if (count == 0 || size > 240 || b.Length != (write ? 15 + size : 14) || write && b[14] != size) return Error(3);
        var pos = new Location(area, bits ? n : n * 2, bits);
        if (write)
        {
            var data = bits ? Unpack(b.AsSpan(15), count) : b[15..];
            if (!bits) ReverseWords(data);
            Write(pos, data);
            Wire.B16(header, 4, 8);
            return [.. header, .. b[8..14]];
        }
        var result = bits ? Pack(Read(pos, count)) : Read(pos, size);
        if (!bits) ReverseWords(result);
        Wire.B16(header, 4, 3 + size);
        return [.. header, (byte)size, .. result];
    }
}

internal sealed class Lx6Identity : NativeServer
{
    private static readonly string[] Keys = ["", "VendorId", "DeviceType", "ProductCode", "Revision", "Status", "SerialNumber", "ProductName"];
    private static readonly string[] Defaults = ["", "1", "14", "6", "1.0", "0", "12345678", "WECON LX6 SIM"];
    private uint nextSession;

    public override void Seed(Device d)
    {
        for (int i = 1; i <= 7; i++) d.Add(Keys[i], i switch { 4 or 7 => "String", 6 => "UInt32", _ => "UInt16" }, Defaults[i]);
    }

    private static byte[] Attribute(Device d, int i)
    {
        var s = d.Get(Keys[i], Defaults[i]);
        if (i == 4)
        {
            var fields = s.Split('.');
            return [byte.Parse(fields[0]), byte.Parse(fields[1])];
        }
        if (i != 7) return Codec.Encode(i == 6 ? "UInt32" : "UInt16", s);
        var name = Ascii.GetBytes(s);
        return [checked((byte)name.Length), .. name];
    }

    protected override Task<byte[]> Receive(Stream stream, CancellationToken ct) => Framed(stream, 24, b => Wire.U16(b, 2), ct);
    protected override byte[]? Respond(Device d, byte[] b, Session s)
    {
        int command = Wire.U16(b, 0);
        if (command == 0x66) return null;
        if (command == 0x65)
        {
            Require(b.Length == 28 && Wire.U32(b, 24) == 1);
            s.Handle = ++nextSession;
            Wire.U32(b, 4, s.Handle);
            return b;
        }
        if (command != 0x6f || s.Handle == 0 || Wire.U32(b, 4) != s.Handle)
        {
            var error = b[..24];
            Wire.U16(error, 2, 0);
            Wire.U32(error, 8, command == 0x6f ? 0x64 : 1);
            return error;
        }
        Require(b.Length >= 46 && Wire.U16(b, 36) == 0xb2 && Wire.U16(b, 38) == b.Length - 40);
        int i = 42;
        int Segment(int type)
        {
            int t = b[i++];
            if (t == type) return b[i++];
            Require(t == type + 1);
            i += 3;
            return Wire.U16(b, i - 2);
        }
        var response = b[..44];
        response[40] |= 0x80;
        response[41] = response[42] = response[43] = 0;
        byte[] data = [];
        try
        {
            Require(Segment(0x20) == 1 && Segment(0x24) == 1);
            if (b[40] == 1) data = Enumerable.Range(1, 7).SelectMany(n => Attribute(d, n)).ToArray();
            else if (b[40] == 14)
            {
                int id = Segment(0x30);
                Require(id is >= 1 and <= 7);
                data = Attribute(d, id);
            }
            else response[42] = 8;
        }
        catch (Exception ex) when (ParseError(ex)) { response[42] = 0x14; }
        Wire.U16(response, 38, data.Length + 4);
        Wire.U16(response, 2, data.Length + 20);
        return [.. response, .. data];
    }
}
