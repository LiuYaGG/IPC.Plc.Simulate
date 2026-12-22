using System.Xml.Linq;

namespace Sim;

internal sealed class FanucRobot : Protocol
{
    private readonly byte[] words = new byte[16384 * 2];
    public override void Seed(Device d)
    {
        d.Add("%R1", "Int16", "42");
        d.Add("%R2", "Int32", "12000");
        d.Add("%R4", "FloatArray", "1.5,2.5,3.5,4.5");
        d.Add("%R12", "String", "FANUC");
    }

    private static int Index(PointValue p)
    {
        if (!p.Address.StartsWith("%R", StringComparison.OrdinalIgnoreCase) ||
            !int.TryParse(p.Address.AsSpan(2), out int n) || n is < 1 or > 16384)
            throw new FormatException("SNPX 地址为 %R1 至 %R16384");
        return (n - 1) * 2;
    }

    public override void Apply(Device d, PointValue p)
    {
        int start = Index(p);
        var bytes = p.Type == "String" ? Encoding.ASCII.GetBytes(p.Value) : Codec.Encode(p.Type, p.Value);
        if (p.Type == "String" && p.Length > 0) Array.Resize(ref bytes, p.Length);
        bytes.CopyTo(words, start);
        if (p.Type == "String" && p.Length == 0 && start + bytes.Length < words.Length) words[start + bytes.Length] = 0;
    }

    public override void Refresh(Device d, PointValue p)
    {
        int start = Index(p);
        int length = p.Type == "String" ? (p.Length > 0 ? p.Length : p.Value.Length) : Codec.Encode(p.Type, p.Value).Length;
        p.Value = p.Type == "String" ? Encoding.ASCII.GetString(words, start, length).TrimEnd('\0')
            : Codec.Decode(p.Type, words.AsSpan(start, length));
    }

    public override async Task ServeAsync(Device d, Stream stream, CancellationToken ct)
    {
        while (true)
        {
            byte[] req = await Wire.ReadAsync(stream, 56, ct);
            int extra = Wire.U16(req, 4);
            if (extra > 256) throw new InvalidDataException("SRTP 数据超长");
            int svc = extra == 0 ? 42 : 50;
            byte[] data = extra == 0 ? req[48..54] : await Wire.ReadAsync(stream, extra, ct);
            int offset = Wire.U16(req, svc + 2) * 2;
            int size = Wire.U16(req, svc + 4) * 2;
            bool ok = req[svc + 1] == 8 && size is > 0 and <= 256 && offset + size <= words.Length;
            bool read = ok && req[svc] == 4;
            int more = read && size > 6 ? size : 0;
            byte[] res = new byte[56 + more];
            res[0] = 3;
            res[2] = res[30] = req[2];
            res[3] = req[3];
            res[31] = more > 0 ? (byte)0x94 : (byte)0xd4;
            Wire.U16(res, 4, more);
            lock (d.Sync)
            {
                if (req[0] == 0) { Array.Clear(res); res[0] = 1; }
                else if (req[0] == 8 && req[42] == 0x4f) { /* SCADA session */ }
                else if (read) Array.Copy(words, offset, res, more > 0 ? 56 : 44, size);
                else if (ok && req[svc] == 7 && data.Length >= size) Array.Copy(data, 0, words, offset, size);
                else { res[31] = 0xd1; res[42] = 1; }
            }
            await stream.WriteAsync(res, ct);
        }
    }
}

internal sealed class KukaVariables(bool c3) : Protocol
{
    private readonly Encoding encoding = c3 ? Encoding.Unicode : Encoding.Latin1;

    public override void Seed(Device d)
    {
        d.Add("$IN[1]", "Bool", "true");
        d.Add("$OUT[1]", "Bool", "false");
        d.Add("PART_COUNT", "Int32", "42");
        d.Add("$AXIS_ACT.A1", "Float", "12.25");
        d.Add("$POS_ACT", "String", "{X 425.0,Y 20.0,Z 300.0,A 180.0,B 0.0,C 90.0,S 6,T 35}");
    }

    private byte[] Exchange(Device d, byte[] data)
    {
        byte op = data[0];
        int index = 1;
        string Field()
        {
            int size = Wire.B16(data, index) * (c3 ? 2 : 1);
            index += 2;
            string value = encoding.GetString(data, index, size);
            index += size;
            return value;
        }
        using var response = new MemoryStream();
        response.WriteByte(op);
        bool batch = c3 && op == 6;
        bool write = op == (c3 ? 5 : 1);
        int count = batch ? data[index++] : 1;
        if (count is < 1 or > 32 || !write && !batch && op != (c3 ? 4 : 0)) return [op, 0, 2, 0];
        if (batch) response.WriteByte((byte)count);
        for (int i = 0; i < count; i++)
        {
            string key = Field();
            PointValue? p = d.Find(key);
            if (write)
            {
                var text = Field();
                if (p == null || key.StartsWith("$IN[", StringComparison.OrdinalIgnoreCase) || index != data.Length)
                    return [op, 0, 2, 0];
                try { _ = Codec.Encode(p.Type, text); }
                catch (Exception ex) when (ex is FormatException or OverflowException) { return [op, 0, 4, 0]; }
                d.Set(key, text);
            }
            if (batch) response.WriteByte(p == null ? (byte)2 : (byte)1);
            else if (p == null) return [op, 0, 2, 0];
            string value = p?.Value ?? "";
            if (p?.Type == "Bool") value = RobotProtocols.IsOn(value) ? "TRUE" : "FALSE";
            if (value.Length > 16000) return [op, 0, 3, 0];
            response.WriteByte((byte)(value.Length >> 8));
            response.WriteByte((byte)value.Length);
            response.Write(encoding.GetBytes(value));
        }
        response.Write([0, 1, 1]);
        return response.Length > 65535 ? [op, 0, 3, 0] : response.ToArray();
    }

    public override async Task ServeAsync(Device d, Stream stream, CancellationToken ct)
    {
        while (true)
        {
            byte[] header = await Wire.ReadAsync(stream, 4, ct);
            byte[] body = await Wire.ReadAsync(stream, Wire.B16(header, 2), ct);
            byte[] reply;
            lock (d.Sync) reply = Exchange(d, body);
            Wire.B16(header, 2, reply.Length);
            await stream.WriteAsync((byte[])[.. header, .. reply], ct);
        }
    }
}

internal sealed class KukaXml : RobotFeed
{
    public override void Seed(Device d)
    {
        d.Add("Robot/Job", "String", "WELD_A");
        d.Add("Robot/Ready", "Bool", "true");
        d.Add("Robot/PartCount", "Int32", "42");
        d.Add("Robot/Pose/@X", "Double", "425.25");
        d.Add("Robot/Pose/@Y", "Double", "25");
        d.Add("Robot/Pose/@Z", "Double", "300");
        d.Add("Robot/Temperature", "Float", "36.5");
    }

    protected override byte[] Snapshot(Device d)
    {
        string name = RobotProtocols.Option(d, "root", "Robot");
        var root = new XElement(name, "");
        foreach (var p in d.Points)
        {
            string[] keys = p.Address.Split('/');
            if (keys.Length < 2 || keys[0] != name) continue;
            var node = root;
            foreach (var key in keys[1..^1])
            {
                if (node.Element(key) == null) node.Add(new XElement(key));
                node = node.Element(key)!;
            }
            if (keys[^1].StartsWith('@')) node.SetAttributeValue(keys[^1][1..], p.Value);
            else node.SetElementValue(keys[^1], p.Value);
        }
        return Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting));
    }
}
