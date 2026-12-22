using static Sim.Wire;
namespace Sim;

static class SerialLines
{
    public static async Task<string> Read(Stream s, byte stop, CancellationToken ct)
    {
        var buf = new StringBuilder();
        while (buf.Length < 4096)
        {
            byte ch = (await ReadAsync(s, 1, ct))[0];
            if (ch == stop) return buf.ToString();
            buf.Append((char)ch);
        }
        throw new InvalidDataException("串口帧超长");
    }
}

sealed class MitsubishiSerial : Protocol
{
    readonly Dictionary<string, byte[]> image = new();
    byte[] Area(string key) => image.TryGetValue(key, out var a) ? a : image[key] = new byte[131072];
    public override void Seed(Device d)
    {
        d.Add("D0", "Int16", "42");
        d.Add("M0", "Bool", "True");
        d.Add("D10", "Float", "3.25");
    }
    static bool Hex(string area) => area is "W" or "X" or "Y" or "B";
    void Map(Device d, PointValue p, bool put)
    {
        string area = new(p.Address.ToUpperInvariant().TakeWhile(char.IsLetter).ToArray());
        if (area is not ("M" or "D" or "R" or "S" or "X" or "Y" or "B" or "W" or "L" or "F" or "V" or "ZR" or "T" or "C")) throw new FormatException("不支持的区");
        int addr = Convert.ToInt32(p.Address[area.Length..], d.Index == 61 && Hex(area) ? 16 : 10);
        var bytes = !put && p.Type == "String" && p.Length > 0 ? new byte[p.Length] : Codec.MemoryBytes(p);
        var target = Area(area).AsSpan(addr * (area is "M" or "S" or "X" or "Y" or "B" or "L" or "F" or "V" ? 1 : 2), bytes.Length);
        if (put) bytes.CopyTo(target); else p.Value = Codec.Decode(p.Type, target);
    }
    public override void Apply(Device d, PointValue p) => Map(d, p, true);
    public override void Refresh(Device d, PointValue p) => Map(d, p, false);
    public override async Task ServeAsync(Device d, Stream s, CancellationToken ct)
    {
        bool q = d.Index == 61;
        int Check(string body, bool etx) => q ? (body.Sum(c => c) + (etx ? 3 : 0)) & 255 : body.Aggregate(3, (a, c) => a ^ c);
        while (true)
        {
            if ((await ReadAsync(s, 1, ct))[0] != (q ? 5 : 2)) continue;
            string body, area, header = "", data;
            bool write, bit;
            int offset, n;
            if (q)
            {
                body = Encoding.ASCII.GetString(await ReadAsync(s, 30, ct));
                header = body[..10];
                write = body[10..14] == "1401"; bit = body[14..18] == "0001";
                area = body[18..20].TrimEnd('*');
                offset = Convert.ToInt32(body[20..26], Hex(area) ? 16 : 10);
                n = Convert.ToInt32(body[26..30], 16);
                if (n > 480) throw new InvalidDataException();
                data = write ? Encoding.ASCII.GetString(await ReadAsync(s, n * (bit ? 1 : 4), ct)) : "";
                body += data;
            }
            else
            {
                body = await SerialLines.Read(s, 3, ct);
                write = body[0] == 'W'; bit = body[1] == 'S';
                area = body[2..3]; offset = Convert.ToInt32(body[3..7], 16);
                n = Convert.ToInt32(body[7..9], 16);
                data = body[9..];
            }
            var sum = Encoding.ASCII.GetString(await ReadAsync(s, 2, ct));
            if (q && header[2..4] != d.Station.ToString("X2")) continue;
            string reply;
            if (Check(body, false).ToString("X2") != sum || n == 0 || offset + n > 65536 ||
                !new[] { "D", "X", "Y", "B", "W", "L", "F", "V", "ZR", "M", "T", "C", "R", "S" }.Contains(area) ||
                (q ? body[10..14] is not ("0401" or "1401") : body[..2] is not ("RR" or "WR" or "RS" or "WS")))
                reply = q ? "\x15" + header + "C05B" : "\x15";
            else
            {
                var result = new StringBuilder(header);
                lock (d.Sync)
                {
                    var bytes = Area(area);
                    for (int i = 0; i < n; i++)
                    {
                        int pos = offset + i;
                        if (write)
                        {
                            if (bit) bytes[pos] = (byte)(data[i] == '1' ? 1 : 0);
                            else U16(bytes, pos * 2, Convert.ToUInt16(data.Substring(i * 4, 4), 16));
                        }
                        else result.Append(bit ? bytes[pos].ToString() : U16(bytes, pos * 2).ToString("X4"));
                    }
                }
                reply = write ? "\x06" + header : "\x02" + result + "\x03" + Check(result.ToString(), true).ToString("X2");
            }
            await s.WriteAsync(Encoding.ASCII.GetBytes(reply), ct);
        }
    }
}

sealed class CanOpen : Protocol
{
    public override void Seed(Device d)
    {
        d.Add("1:0x6041:0", "UInt16", "39");
        d.Add("1:0x6064:0", "Int32", "100");
        d.Add("1:0x6040:0", "UInt16", "6");
    }
    public override async Task ServeAsync(Device d, Stream stream, CancellationToken ct)
    {
        var sendGate = new SemaphoreSlim(1);
        async Task Send(string msg)
        {
            await sendGate.WaitAsync(ct);
            try { await stream.WriteAsync(Encoding.ASCII.GetBytes(msg + "\r"), ct); } finally { sendGate.Release(); }
        }
        int state = 127;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        async Task Heartbeats()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(d.Interval));
            while (await timer.WaitForNextTickAsync(stop.Token)) if (state >= 0) await Send($"t{0x700 + d.Station:X3}1{state:X2}");
        }
        var ping = Heartbeats();
        try
        {
            while (true)
            {
                string cmd = await SerialLines.Read(stream, 13, ct);
                if (cmd is "C" or "O" || cmd.StartsWith('S')) { state = cmd == "O" ? 127 : -1; await Send(""); continue; }
                if (cmd.Length < 5 || cmd[0] != 't') continue;
                var id = Convert.ToInt32(cmd[1..4], 16);
                byte[] b = Convert.FromHexString(cmd[5..]);
                if (id == 0 && b.Length == 2 && (b[1] == 0 || b[1] == d.Station))
                {
                    state = b[0] switch { 1 => 5, 2 => 4, 128 => 127, _ => 0 };
                    if (state == 0) { await Send($"t{0x700 + d.Station:X3}100"); state = 127; }
                    continue;
                }
                if (id != 0x600 + d.Station || b.Length != 8) continue;
                string key = $"{d.Station}:0x{U16(b, 1):X4}:{b[3]}";
                var output = (byte[])b.Clone();
                Array.Clear(output, 4, 4);
                void Abort(int code) { output[0] = 0x80; U32(output, 4, code); }
                lock (d.Sync)
                {
                    if (d.Find(key) is not { } p) Abort(0x06020000);
                    else
                    {
                        byte[] value = Codec.Encode(p.Type, p.Value);
                        if (value.Length is < 1 or > 4) Abort(0x06070010);
                        else if (b[0] == 0x40) { output[0] = (byte)(0x43 | ((4 - value.Length) << 2)); value.CopyTo(output, 4); }
                        else if ((b[0] & 0xf3) == 0x23 && 4 - ((b[0] >> 2) & 3) == value.Length) { p.Value = Codec.Decode(p.Type, b.AsSpan(4, value.Length)); output[0] = 0x60; }
                        else Abort(0x05040001);
                    }
                }
                await Send($"t{0x580 + d.Station:X3}8{Convert.ToHexString(output)}");
            }
        }
        finally { stop.Cancel(); try { await ping; } catch (OperationCanceledException) { } sendGate.Dispose(); }
    }
}
