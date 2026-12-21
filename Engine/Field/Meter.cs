using static Sim.Wire;
namespace Sim;

sealed class Meter : Protocol
{
    public override void Seed(Device d)
    {
        if (d.Index == 30)
        {
            d.Add("DLT645:000000000001:00010000", "Double", "1234.56");
            d.Add("DLT645:000000000001:02010100", "Float", "220.1");
            d.Add("DLT645:000000000001:02020100", "Double", "2.017");
        }
        else d.Add((d.Index == 28 ? "CJ188" : "CJ188-2018") + ":12345678901234:901F", "Double", "321.45");
    }
    static byte[] Field(string value, string di, bool dl, byte kind)
    {
        (int decimals, int len) = dl ? di[..4] switch
        {
            "0001" or "0010" => (2, 4),
            "0201" => (1, 2),
            "0202" or "0205" => (3, 3),
            "0203" or "0204" => (4, 3),
            "0206" => (2, 2),
            _ => (0, 4)
        } : (di is "901F" or "911F" or "1F90" or "1F91" ? 2 : 0, 4);
        long raw = checked((long)Math.Round(double.Parse(value, CultureInfo.InvariantCulture) * Math.Pow(10, decimals)));
        if (raw < 0 || raw >= Math.Pow(100, len)) throw new FormatException("数值超出当前 BCD 域");
        var bytes = Convert.FromHexString(raw.ToString("D" + 2 * len)).Reverse().ToArray();
        if (dl || decimals == 0) return bytes;
        int offset = kind is >= 0x20 and <= 0x29 ? (di is "901F" or "1F90" ? 5 : 10) : 0;
        var result = new byte[offset + 19];
        bytes.CopyTo(result, offset);
        result[offset + 4] = result[offset + 9] = (byte)(offset == 0 ? 0x2c : 0x05);
        Convert.FromHexString(DateTime.Now.ToString("ssmmHHddMMyyyy")).CopyTo(result, offset + 10);
        return result;
    }
    public override async Task ServeAsync(Device d, Stream s, CancellationToken ct)
    {
        bool dl = d.Index == 30;
        static byte Sum(byte[] x) => (byte)x.Sum(i => (int)i);
        while (true)
        {
            if ((await ReadAsync(s, 1, ct))[0] != 0x68) continue;
            byte[] head = [0x68, .. await ReadAsync(s, dl ? 9 : 10, ct)];
            byte[] body = await ReadAsync(s, head[^1], ct);
            byte[] tail = await ReadAsync(s, 2, ct);
            if (tail[0] != Sum([.. head, .. body]) || tail[1] != 0x16 || head[^2] != (dl ? 0x11 : 1) || body.Length != (dl ? 4 : 3)) continue;
            string addr = Convert.ToHexString((dl ? head[1..7] : head[2..9]).Reverse().ToArray());
            string di = Convert.ToHexString(dl ? body.Select(x => (byte)(x - 0x33)).Reverse().ToArray() : d.Index == 28 ? body[..2] : [body[1], body[0]]);
            string prefix = (dl ? "DLT645" : d.Index == 28 ? "CJ188" : "CJ188-2018") + ":";
            byte[]? payload = null;
            lock (d.Sync)
            {
                var full = prefix + head[1].ToString("X2") + ":" + addr + ":";
                var part = prefix + addr + ":";
                var point = (dl || head[1] == 16 ? d.Find(part + di) : null) ?? d.Find(full + di);
                if (point == null && !d.Points.Any(p => p.Address.Contains(":" + addr + ":", StringComparison.OrdinalIgnoreCase))) continue;
                if (point != null) payload = Field(point.Value, di, dl, head[1]);
            }
            head[^2] = (byte)(dl ? payload == null ? 0xd1 : 0x91 : payload == null ? 0xc1 : 0x81);
            byte[] outData = payload == null ? dl ? [0x35] : [body[2], 1, 0] : [.. body, .. (dl ? payload.Select(x => (byte)(x + 0x33)) : payload)];
            head[^1] = (byte)outData.Length;
            byte[] reply = [.. head, .. outData, Sum([.. head, .. outData]), 0x16];
            await s.WriteAsync(reply, ct);
        }
    }
}

sealed class InvtStream : Protocol
{
    public override void Seed(Device d)
    {
        d.Add("StatusWord", "UInt16", "4");
        d.Add("ActualSpeed", "Int16", "1500");
        d.Add("ActualTorque", "Int16", "330");
    }
    public override async Task RunAsync(Device d, CancellationToken ct)
    {
        var settings = d.Parameter.Split(',');
        IPAddress local = IPAddress.Parse(d.Host);
        IPEndPoint group = new(IPAddress.Parse(settings[0]), d.Port);
        if (group.Address.GetAddressBytes()[0] is < 224 or > 239) throw new FormatException("需要组播组地址");
        uint id = uint.Parse(settings[1]);
        int assembly = int.Parse(settings[2]);
        if (assembly is < 70 or > 77 || id == 0) throw new FormatException("需要非零连接 ID 和 Assembly 70–77");
        bool idle = settings.ElementAtOrDefault(3) == "1";
        int start = idle ? 24 : 20;
        using var socket = new UdpClient(new IPEndPoint(local, 0));
        socket.MulticastLoopback = true;
        socket.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
        // 回环联调限制在本机。仅接收端需要加入组播组。
        socket.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, IPAddress.IsLoopback(local) ? 0 : 1);
        var packet = new byte[start + (assembly <= 71 ? 4 : assembly <= 73 ? 6 : 24)];
        U16(packet, 0, 2); U16(packet, 2, 0x8002); U16(packet, 4, 8); U32(packet, 6, id); U16(packet, 14, 0xb1); U16(packet, 16, packet.Length - 18);
        if (idle) U32(packet, 20, 1);
        uint seq = 0;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(d.Interval));
        do
        {
            U32(packet, 10, ++seq); U16(packet, 18, (ushort)seq);
            lock (d.Sync)
                for (int i = 0; start + i * 2 < packet.Length; i++)
                    U16(packet, start + i * 2, int.Parse(d.Get(i switch { 0 => "StatusWord", 1 => "ActualSpeed", 2 => "ActualTorque", _ => "PZD" + (i + 1) })));
            await socket.SendAsync(packet, group, ct);
        } while (await timer.WaitForNextTickAsync(ct));
    }
}
