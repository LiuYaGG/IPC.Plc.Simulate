namespace Sim;

internal sealed class KvHostLink : NativeMemory
{
    public override void Seed(Device d)
    {
        d.Add("R15", "Bool", "1");
        d.Add("R100", "Bool", "0");
        d.Add("MR100", "Bool", "1");
        d.Add("LR0", "Bool", "0");
        d.Add("DM100", "Int16", "123");
        d.Add("DM200", "Float", "12.5");
        d.Add("EM0", "Int32", "-1000");
        d.Add("FM0", "UInt16", "42");
    }

    protected override Location Locate(string address, bool bits)
    {
        var (area, digits) = Split(address);
        int n = Dec(digits);
        Require(bits == (area is "R" or "MR" or "LR") && (!bits || n % 100 < 16));
        return new(area, bits ? n / 100 * 16 + n % 100 : checked(n * 2), bits);
    }

    protected override byte[] Respond(Device d, byte[] request, Session session)
    {
        try
        {
            Require(request[^1] == '\r');
            string[] parts = Ascii.GetString(request, 0, request.Length - 1).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            Require(parts[0] is "RD" or "WR" or "RDS" or "WRS");
            bool write = parts[0][0] == 'W', batch = parts[0].Length == 3;
            var spec = parts[1].Split('.');
            string format = spec.Length == 1 ? "" : spec[1];
            string type = format switch
            {
                "" => "Bool",
                "S" => "Int16",
                "U" => "UInt16",
                "L" => "Int32",
                "D" => "UInt32",
                _ => throw new FormatException()
            };
            var address = Locate(spec[0], type == "Bool");
            int limit = address.Area switch
            {
                "DM" or "EM" => 65535 * 2,
                "FM" => 32768 * 2,
                "R" => 2000 * 16,
                "MR" => 4000 * 16,
                "LR" => 1000 * 16,
                _ => 0
            };
            int count = batch ? Dec(parts[2]) : 1;
            int first = batch ? 3 : 2;
            int width = address.Bits ? 1 : format is "L" or "D" ? 4 : 2;
            Require(count is > 0 and <= 256 && width * count <= 512 && address.Offset <= limit - width * count);
            Require(parts.Length == first + (write ? count : 0));
            if (write)
            {
                var data = new List<byte>();
                foreach (string token in parts.Skip(first))
                {
                    if (address.Bits) Require(token is "0" or "1");
                    data.AddRange(Codec.Encode(type, token));
                }
                Write(address, data.ToArray());
                return "OK\r\n"u8.ToArray();
            }

            var bytes = Read(address, count * width);
            string[] values = new string[count];
            for (int i = 0; i < count; i++)
                values[i] = address.Bits ? bytes[i].ToString() : Codec.Decode(type, bytes.AsSpan(i * width, width));
            return Ascii.GetBytes(string.Join(" ", values) + "\r\n");
        }
        catch (Exception e) when (ParseError(e)) { return "E0\r\n"u8.ToArray(); }
    }
}

internal sealed class Facon : NativeMemory
{
    public override void Seed(Device d)
    {
        d.Add("X0", "Bool", "1");
        d.Add("Y0", "Bool", "0");
        d.Add("M0", "Bool", "1");
        d.Add("R0", "UInt16", "45");
        d.Add("R100", "Int16", "-10");
        d.Add("D100", "Float", "23.5");
        d.Add("RC1", "UInt16", "10");
    }

    protected override Task<byte[]> Receive(Stream stream, CancellationToken ct) => Until(stream, 3, ct);
    protected override Location Locate(string address, bool bits)
    {
        var (area, digits) = Split(address);
        if (area is "DR" or "DD" or "DF" or "DRC" or "DRT") area = area[1..];
        Require(area is "X" or "Y" or "M" or "S" or "T" or "C" or "R" or "D" or "F" or "RC" or "RT");
        Require(bits == (area is "X" or "Y" or "M" or "S" or "T" or "C"));
        return base.Locate(area + digits, bits);
    }

    private (Location pos, int size) Next(string body, ref int index)
    {
        var (area, _) = Split(body[index..]);
        bool bit = area is "X" or "Y" or "M" or "S" or "T" or "C";
        int n = area.Length + (bit || area.EndsWith("RC") || area.EndsWith("RT") ? 4 : 5);
        var pos = Locate(body.Substring(index, n), bit);
        index += n;
        return (pos, bit ? 1 : area != pos.Area ? 4 : 2);
    }

    private string ReadField(Location pos, int width)
    {
        var bytes = Read(pos, width);
        Array.Reverse(bytes);
        return pos.Bits ? bytes[0].ToString() : Convert.ToHexString(bytes);
    }

    private static string Checksum(string s) => ((byte)s.Sum(c => (int)c)).ToString("X2");

    protected override byte[]? Respond(Device d, byte[] request, Session session)
    {
        var frame = Ascii.GetString(request);
        if (frame.Length < 10 || frame[0] != 2 || frame[^1] != 3 || frame[1..3] != d.Station.ToString("X2")) return null;
        byte[] Reply(string result)
        {
            var s = frame[..5] + result;
            return Ascii.GetBytes(s + Checksum(s) + "\u0003");
        }
        if (Checksum(frame[..^3]) != frame[^3..^1]) return Reply("4");
        try
        {
            string op = frame[3..5], body = frame[5..^3];
            int count = Hex(body[..2]);
            if (count == 0) count = 256;
            int index = 2;
            var reply = new StringBuilder("0");
            if (op == "48")
            {
                int words = 0;
                for (int i = 0; i < count; i++)
                {
                    var (pos, width) = Next(body, ref index);
                    words += width == 4 ? 2 : 1;
                    Require(words <= 64);
                    reply.Append(ReadField(pos, width));
                }
                Require(index == body.Length);
            }
            else
            {
                Require(op is "44" or "45" or "46" or "47");
                var (pos, width) = Next(body, ref index);
                Require(pos.Bits == (op is "44" or "45") && (pos.Bits || width * count <= 128));
                int limit = pos.Bits ? 10000 : pos.Area is "RT" or "RC" ? 20000 : 131072;
                Require(pos.Offset <= limit - width * count);
                if (op is "44" or "46")
                {
                    Require(index == body.Length);
                    for (int i = 0; i < count; i++) reply.Append(ReadField(pos.Step(i * width), width));
                }
                else
                {
                    if (pos.Area == "X") return Reply("A");
                    var data = pos.Bits ? body[index..].Select(c => (byte)(c - '0')).ToArray() : Convert.FromHexString(body[index..]);
                    Require(data.Length == width * count && (!pos.Bits || data.All(x => x <= 1)));
                    for (int i = 0; i < count; i++) Array.Reverse(data, i * width, width);
                    Write(pos, data);
                }
            }
            return Reply(reply.ToString());
        }
        catch (Exception e) when (ParseError(e)) { return Reply("4"); }
    }
}

internal sealed class AzbilCpl : NativeMemory
{
    public override void Seed(Device d)
    {
        d.Add("4096", "Int16", "235");
        d.Add("4097", "Int16", "250");
        d.Add("0x1002", "UInt16", "1");
    }

    protected override Task<byte[]> Receive(Stream stream, CancellationToken ct) => Until(stream, 10, ct);
    protected override Location Locate(string address, bool bits)
        => new("CPL", checked(2 * (address.StartsWith("0X") ? Hex(address[2..]) : Dec(address))));

    private static string Checksum(string text) => ((byte)-text.Sum(c => (int)c)).ToString("X2");

    protected override byte[]? Respond(Device d, byte[] request, Session session)
    {
        var frame = Ascii.GetString(request);
        if (frame.Length < 17 || !frame.StartsWith($"\u0002{d.Station:X2}00X")) return null;
        byte[] Reply(string data)
        {
            string s = frame[..6] + data + "\u0003";
            return Ascii.GetBytes(s + Checksum(s) + "\r\n");
        }
        if (!frame.EndsWith("\r\n") || frame[^5] != 3 || frame[^4..^2] != Checksum(frame[..^4])) return Reply("10");
        try
        {
            int start = Hex(frame[8..12]);
            var pos = new Location("CPL", start * 2);
            string payload = frame[12..^5];
            if (frame[6..8] == "RD")
            {
                int n = Hex(payload);
                Require(payload.Length == 4 && n is >= 1 and <= 28 && start + n <= 65536);
                var data = Read(pos, 2 * n);
                ReverseWords(data);
                return Reply("00" + Convert.ToHexString(data));
            }
            Require(frame[6..8] == "WD" && payload.Length is >= 4 and <= 112 && start + payload.Length / 4 <= 65536);
            var bytes = Convert.FromHexString(payload);
            ReverseWords(bytes);
            Write(pos, bytes);
            return Reply("00");
        }
        catch (Exception e) when (ParseError(e)) { return Reply("11"); }
    }
}
