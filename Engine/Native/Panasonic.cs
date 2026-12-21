namespace Sim;

internal abstract class MewMemory : NativeMemory
{
    protected static readonly string[] Areas = ["WL", "WR", "WY", "WX", "SV", "EV", "LD", "SWR", "SDT", "DT", "FL"];

    public override void Seed(Device d)
    {
        d.Add("DT100", "Int16", "123");
        d.Add("DT102", "Float", "31.5");
        d.Add("LD0", "UInt16", "8");
        d.Add("FL0", "Int32", "-400");
        d.Add("X0", "Bool", "1");
        d.Add("Y0", "Bool", "0");
        d.Add("R10F", "Bool", "1");
    }

    protected override Location Locate(string address, bool bits)
    {
        var (area, digits) = Split(address);
        if (address[0] is 'X' or 'Y' or 'R' or 'L' && !address.StartsWith("LD"))
        {
            area = "W" + address[0];
            digits = address[1..];
            if (!digits.Contains('.'))
            {
                int word = digits.Length == 1 ? 0 : Dec(digits[..^1]);
                Require(bits);
                return new(area, checked(word * 16 + Hex(digits[^1..])), true);
            }
        }
        Require(Areas.Contains(area));
        var parts = digits.Split('.');
        Require(bits == (parts.Length == 2));
        int n = Dec(parts[0]);
        if (!bits) return new(area, checked(n * 2));
        int bit = Dec(parts[1]);
        Require(bit <= 15);
        return new(area, checked(n * 16 + bit), true);
    }
}

internal sealed class MewCom : MewMemory
{
    private static string Bcc(string s) => s.Aggregate(0, (acc, c) => acc ^ c).ToString("X2");

    protected override byte[]? Respond(Device d, byte[] request, Session session)
    {
        string s = Ascii.GetString(request);
        if (s.Length < 10 || !s.StartsWith($"%{d.Station:D2}#")) return null;
        byte[] Reply(string data)
        {
            string b = s[..3] + data;
            return Ascii.GetBytes(b + Bcc(b) + "\r");
        }
        if (s[^1] != '\r' || s[^3..^1] != Bcc(s[..^3])) return Reply("!40");
        try
        {
            string op = s[4..6], payload = s[6..^3];
            Require(op is "RD" or "WD" or "RC" or "WC");
            bool write = op[0] == 'W';
            string result = "$" + op;
            if (op[1] == 'D')
            {
                var area = payload[0] switch { 'D' => "DT", 'L' => "LD", 'F' => "FL", _ => throw new FormatException() };
                int word = Dec(payload[1..6]), count = Dec(payload[6..11]) - word + 1;
                Require(count is >= 1 and <= 24 && payload.Length == 11 + (write ? count * 4 : 0));
                Location addr = new(area, word * 2);
                if (write) Write(addr, Convert.FromHexString(payload[11..]));
                else result += Convert.ToHexString(Read(addr, count * 2));
            }
            else
            {
                bool multi = payload[0] == 'P';
                int offset = multi ? 2 : 1;
                int count = multi ? Dec(payload[1..2]) : 1;
                Require((multi || payload[0] == 'S') && count is >= 1 and <= 8 && payload.Length == offset + count * (write ? 6 : 5));
                var updates = new List<(Location, byte)>();
                for (int i = 0; i < count; i++)
                {
                    var addr = Locate(payload.Substring(offset, 5), true);
                    offset += 5;
                    if (write)
                    {
                        Require(addr.Area != "WX" && payload[offset] is '0' or '1');
                        updates.Add((addr, (byte)(payload[offset++] - '0')));
                    }
                    else result += Read(addr, 1)[0].ToString();
                }
                foreach (var (addr, value) in updates) Write(addr, [value]);
            }
            return Reply(result);
        }
        catch (Exception e) when (ParseError(e)) { return Reply("!60"); }
    }
}

internal sealed class MewDat : MewMemory
{
    protected override Task<byte[]> Receive(Stream stream, CancellationToken ct) => Framed(stream, 12, b => Wire.U16(b, 2), ct);

    protected override byte[]? Respond(Device d, byte[] b, Session session)
    {
        if (b.Length < 19 || b[0] != 0x10 || b[10] != d.Station || b[12] != 0x80) return null;
        var header = b[..15];
        (header[10], header[11]) = (b[11], b[10]);
        header[13] |= 0x80;
        header[14] = 0xFF;
        byte[] data = [];
        try
        {
            bool fp2 = d.Parameter.Trim().StartsWith("FP2", StringComparison.OrdinalIgnoreCase);
            Require(fp2 ? b[11] is >= 1 and <= 64 && b[11] != b[10] : b[10] == 1 && b[11] is >= 1 and <= 16);
            Require(Wire.U16(b, 2) == b.Length - 12 && b[13] is >= 0x50 and <= 0x53 && b[14] < Areas.Length);
            int start = Wire.U16(b, 15), arg = Wire.U16(b, 17);
            if (b[13] is 0x50 or 0x51)
            {
                Require(arg > 0 && arg <= (fp2 ? 1020 : 2038) && start + arg <= 65536);
                Require(b.Length == 19 + (b[13] == 0x50 ? arg * 2 : 0));
                var pos = new Location(Areas[b[14]], start * 2);
                if (b[13] == 0x50) Write(pos, b.AsSpan(19));
                else data = Read(pos, arg * 2);
            }
            else
            {
                Require(b.Length == 19 && b[17] < 16 && b[18] <= (b[13] == 0x52 ? 1 : 0));
                var pos = new Location(Areas[b[14]], start * 16 + b[17], true);
                if (b[13] == 0x52) Write(pos, [b[18]]);
                else data = [Read(pos, 1)[0], 0];
            }
        }
        catch (Exception e) when (ParseError(e)) { header[14] = 0x60; }
        Wire.U16(header, 2, 3 + data.Length);
        return [.. header, .. data];
    }
}

internal sealed class MewFp7 : NativeServer
{
    public override void Seed(Device d)
    {
        d.Add("CPU.STATUS", "String", "0007010000");
        d.Add("CPU.SERIES", "String", "07");
        d.Add("CPU.MODEL", "String", "01");
        d.Add("MMRD:00", "String", "0100");
    }

    public override void Apply(Device d, PointValue p)
    {
        string s = d.Get("CPU.STATUS", "000701");
        if (s.Length < 6) return;
        if (p.Address.Equals("CPU.STATUS", StringComparison.OrdinalIgnoreCase))
        {
            if (d.Find("CPU.SERIES") is { } series) series.Value = s[2..4];
            if (d.Find("CPU.MODEL") is { } model) model.Value = s[4..6];
        }
        else if (p.Address.ToUpperInvariant() is "CPU.SERIES" or "CPU.MODEL" && p.Value.Length == 2)
            d.Set("CPU.STATUS", s[..2] + d.Get("CPU.SERIES", s[2..4]) + d.Get("CPU.MODEL", s[4..6]) + s[6..]);
    }

    private static string Checksum(string s)
    {
        int crc = 0xffff;
        foreach (var c in s)
        {
            crc ^= c;
            for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0x8408 : 0);
        }
        return crc.ToString("X4");
    }

    protected override byte[]? Respond(Device d, byte[] b, Session session)
    {
        string s = Ascii.GetString(b);
        string station = int.TryParse(d.Parameter, out int number) ? number.ToString("D3") : "EEE";
        if (s.Length < 20 || !s.StartsWith(">@" + station) || s[7] != '#' || s[^1] != '\r') return null;
        string op = s[8..14];
        string? data = op switch
        {
            "30STRD" when s[14..^5] == "00" => d.Find("CPU.STATUS")?.Value,
            "00MMRD" => d.Find("MMRD:" + s[14..^5])?.Value,
            _ => null
        };
        bool ok = data is { Length: > 0 and <= 4077 } && data.All(c => c is >= ' ' and <= '~') && s[^5..^1] == Checksum(s[..^5]);
        string body = s[..7] + (ok ? "$" : "!") + op + (ok ? data : "60");
        return Ascii.GetBytes(body + Checksum(body) + "\r");
    }
}
