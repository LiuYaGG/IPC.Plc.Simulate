namespace Sim;

internal sealed class Motoman : Protocol
{
    private static readonly string[] Bits = ["Step", "Cycle", "Auto", "Running", "Safeguard", "Teach", "Play", "Remote",
        "", "PendantHold", "ExternalHold", "CommandHold", "Alarming", "Error", "ServoOn"];
    private static readonly string[] Alarm = ["", "Code", "Data", "Type", "Time", "Text"];
    private static readonly string[] Job = ["", "Name", "Line", "Step", "Override"];
    private static readonly string[] Info = ["", "Version", "Model", "Parameters"];

    public override void Seed(Device d)
    {
        d.Add("STATUS1", "UInt32", "204");
        d.Add("STATUS2", "UInt32", "64");
        d.Add("Running", "Bool", "true");
        d.Add("IO/1", "UInt8", "5");
        d.Add("JOB/1/Name", "String", "WELD_A");
        d.Add("JOB/1/Line", "UInt32", "12");
        d.Add("ALARM/1/Code", "UInt32", "0");
        d.Add("ALARM/1/Text", "String", "OK");
        d.Add("HISTORY/1/Text", "String", "OPERATOR STOP");
        d.Add("POS/101/1", "Int32", "425000");
        d.Add("INFO/11/Model", "String", "YRC1000");
        d.Add("M0", "UInt16", "42");
        d.Add("B0", "UInt8", "3");
        d.Add("I0", "Int16", "-42");
        d.Add("D0", "Int32", "12000");
        d.Add("R0", "Float", "12.5");
        d.Add("S0", "String", "IPC");
        d.Add("S32/0", "String", "IPC SIM");
    }

    static (string? Address, int Bit) Related(string name)
    {
        int bit = Array.FindIndex(Bits, b => name.Equals(b, StringComparison.OrdinalIgnoreCase));
        if (bit >= 0) return ("STATUS" + (1 + bit / 8), bit % 8);
        var fields = name.Split('/');
        if (fields is ["IO", _, var index] && int.TryParse(index, out int n) && n is >= 0 and < 8)
            return ("IO/" + fields[1], n);
        return (null, 0);
    }

    public override void Apply(Device d, PointValue p)
    {
        var (address, bit) = Related(p.Address);
        if (address == null || d.Find(address) == null) return;
        uint value = uint.Parse(d.Get(address), CultureInfo.InvariantCulture);
        value = RobotProtocols.IsOn(p.Value) ? value | (1u << bit) : value & ~(1u << bit);
        d.Set(address, value.ToString(CultureInfo.InvariantCulture));
    }

    public override void Refresh(Device d, PointValue p)
    {
        var (address, bit) = Related(p.Address);
        if (address != null && d.Find(address) != null)
            p.Value = ((uint.Parse(d.Get(address), CultureInfo.InvariantCulture) & (1u << bit)) != 0).ToString();
    }

    public override byte[]? Datagram(Device d, byte[] request, IPEndPoint remote)
    {
        if (request.Length < 32 || !request.AsSpan(0, 4).SequenceEqual("YERC"u8) ||
            Wire.U16(request, 4) != 32 || Wire.U16(request, 6) != request.Length - 32 || request[10] != 0) return null;
        int cmd = Wire.U16(request, 24);
        int n = Wire.U16(request, 26);
        int a = request[28];
        byte[] reply = new byte[32];
        Array.Copy(request, reply, 24);
        reply[10] = 1;
        reply[24] = (byte)(request[29] | 0x80);
        Wire.U16(reply, 6, 0);
        (string key, string type, int width) = cmd switch
        {
            0x70 or 0x71 when a is >= 1 and <= 5 => ($"{(cmd == 0x70 ? "ALARM" : "HISTORY")}/{n}/{Alarm[a]}",
                a <= 3 ? "UInt32" : "String", a switch { 4 => 16, 5 => 32, _ => 4 }),
            0x72 when a is 1 or 2 => ($"STATUS{a}", "UInt32", 4),
            0x73 when a is >= 1 and <= 4 => ($"JOB/{n}/{Job[a]}", a == 1 ? "String" : "UInt32", a == 1 ? 32 : 4),
            0x75 when a is >= 6 and <= 13 => ($"POS/{n}/{a - 5}", "Int32", 4),
            0x78 => ($"IO/{n}", "UInt8", 1),
            0x79 => ($"M{n}", "UInt16", 2),
            0x7a => ($"B{n}", "UInt8", 1),
            0x7b => ($"I{n}", "Int16", 2),
            0x7c => ($"D{n}", "Int32", 4),
            0x7d => ($"R{n}", "Float", 4),
            0x7e => ($"S{n}", "String", 16),
            0x89 when a is >= 1 and <= 3 => ($"INFO/{n}/{Info[a]}", "String", 32 - a * 8),
            0x8c => ($"S32/{n}", "String", 32),
            _ => ("", "", 0)
        };

        lock (d.Sync)
        {
            if (width > 0 && request[29] == 0x0e)
            {
                byte[] body;
                if (type == "String")
                {
                    string charset = cmd is 0x70 or 0x71 or 0x73 ? RobotProtocols.Option(d, "encoding", "us-ascii") : "us-ascii";
                    var enc = CodePagesEncodingProvider.Instance.GetEncoding(charset) ?? Encoding.GetEncoding(charset);
                    body = enc.GetBytes(d.Get(key, ""));
                    Array.Resize(ref body, width);
                }
                else if (cmd is 0x72 or 0x78 && d.Find(key) == null)
                {
                    uint bits = 0;
                    foreach (var point in d.Points)
                    {
                        var flag = Related(point.Address);
                        if (flag.Address == key && RobotProtocols.IsOn(point.Value)) bits |= 1u << flag.Bit;
                    }
                    body = Codec.Encode(type, bits.ToString(CultureInfo.InvariantCulture));
                }
                else body = Codec.Encode(type, d.Get(key));
                Wire.U16(reply, 6, body.Length);
                return [.. reply, .. body];
            }
            if (request[29] == 0x10 && cmd is >= 0x79 and <= 0x7e or 0x8c && request.Length == 32 + width)
            {
                string text = Codec.Decode(type, request.AsSpan(32));
                if (d.Find(key) == null && d.Points.Count < 50000) d.Add(key, type, text);
                else d.Set(key, text);
            }
            else reply[25] = 8;
            return reply;
        }
    }
}
