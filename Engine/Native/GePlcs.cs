namespace Sim;

internal sealed class GeSrtp : NativeMemory
{
    private static readonly Dictionary<byte, string> Areas = new()
    {
        [0x08] = "R",
        [0x0a] = "AI",
        [0x0c] = "AQ",
        [0x46] = "I",
        [0x48] = "Q",
        [0x4a] = "T",
        [0x4c] = "M",
        [0x4e] = "SA",
        [0x50] = "SB",
        [0x52] = "SC",
        [0x54] = "S",
        [0x56] = "G"
    };
    public override void Seed(Device d)
    {
        d.Add("%R1", "Int16", "123");
        d.Add("%R10", "Float", "37.5");
        d.Add("%AI1", "Int16", "500");
        d.Add("%AQ1", "UInt16", "25");
        d.Add("%M1", "Bool", "1");
        d.Add("%I1", "Bool", "1");
        d.Add("%Q1", "Bool", "0");
        d.Add("%S1", "Bool", "1");
    }

    protected override Location Locate(string address, bool bits)
    {
        var (area, digits) = Split(address.TrimStart('%'));
        int n = Dec(digits) - 1;
        Require(Areas.ContainsValue(area) && n is >= 0 and <= 65535 && bits == (area is not ("R" or "AI" or "AQ")));
        return new(area, bits ? n : n * 2, bits);
    }

    protected override Task<byte[]> Receive(Stream stream, CancellationToken ct) => Framed(stream, 56, b => Wire.U16(b, 4), ct);

    protected override byte[] Respond(Device d, byte[] b, Session s)
    {
        var result = new byte[56];
        if (b.All(x => x == 0))
        {
            s.Handle = 1;
            s.Ready = false;
            result[0] = 1;
            return result;
        }
        result[0] = 3;
        result[2] = result[30] = b[2];
        result[3] = b[3];
        result[9] = result[17] = 1;
        result[31] = 0xd4;
        if (b[0] == 8 && b[42] == 0x4f && b[43] == 1 && s.Handle != 0)
        {
            s.Ready = true;
            return result;
        }
        bool extended = b.Length > 56;
        int i = extended ? 50 : 42;
        bool write = b[i] == 7, bits = b[i + 1] >= 0x40;
        int n = Wire.U16(b, i + 2), count = Wire.U16(b, i + 4);
        int skip = n % 8, size = bits ? (skip + count + 7) / 8 : count * 2;
        var area = Areas.GetValueOrDefault(b[i + 1]);
        if (!s.Ready || b[0] != 2 || b[i] is not (4 or 7) || area == null || write && area == "S" ||
            count < 1 || count > (bits ? 1024 : 128) || n + count > 65536 ||
            b.Length != 56 + (write && size > 6 ? size : 0))
        {
            result[31] = 0xd1;
            result[42] = 1;
            return result;
        }
        if (write)
        {
            var raw = b.AsSpan(extended ? 56 : 48, size);
            if (bits) Write(new(area, n, true), Unpack(raw, skip + count).AsSpan(skip));
            else Write(new(area, n * 2), raw);
            return result;
        }
        var data = Read(new(area, bits ? n / 8 : n * 2), size);
        if (size <= 6)
        {
            data.CopyTo(result, 44);
            return result;
        }
        Wire.U16(result, 4, size);
        result[9] = result[17] = 2;
        result[31] = 0x94;
        return [.. result, .. data];
    }
}

internal sealed class EgdProducer : NativeMemory
{
    public override void Seed(Device d)
    {
        d.Add("ExchangeId", "UInt32", "1");
        d.Add("Status", "UInt32", "1");
        d.Add("Signature", "UInt32", "0");
        d.Add("Sequence", "UInt16", "0");
        d.Add("SequenceStep", "Int16", "1");
        d.Add("PayloadSize", "UInt16", "1400");
        d.Add("BIT:0.0", "Bool", "1");
        d.Add("BYTE:2", "Int16", "123");
        d.Add("BYTE:4", "Float", "25.5");
        d.Add("BYTE:8", "String", "EGD-SIM");
    }

    public override void Apply(Device d, PointValue p)
    {
        if (p.Address.Contains(':'))
        {
            if (p.Type.Equals("String", StringComparison.OrdinalIgnoreCase) && !p.Value.All(char.IsAscii))
                throw new FormatException("EGD 字符串只支持 ASCII");
            base.Apply(d, p);
            return;
        }
        switch (p.Address.ToUpperInvariant())
        {
            case "EXCHANGEID" or "STATUS" or "SIGNATURE": _ = uint.Parse(p.Value); break;
            case "SEQUENCE": _ = ushort.Parse(p.Value); break;
            case "SEQUENCESTEP": _ = short.Parse(p.Value); break;
            case "PAYLOADSIZE": Require(Dec(p.Value) <= 1400); break;
            default: throw new FormatException("EGD 点地址请使用 BIT:字节.位 或 BYTE:字节");
        }
    }

    protected override void ValidateSize(Location where, int size)
        => Require(size <= (where.Bits ? 11200 : 1400) - where.Offset);

    protected override Location Locate(string address, bool bits)
    {
        int n;
        if (bits)
        {
            Require(address.StartsWith("BIT:"));
            var parts = address[4..].Split('.');
            int shift = Dec(parts[1]);
            Require(shift < 8);
            n = checked(Dec(parts[0]) * 8 + shift);
        }
        else
        {
            Require(address.StartsWith("BYTE:"));
            n = Dec(address[5..]);
        }
        Require(n < (bits ? 11200 : 1400));
        return new("DATA", n, bits);
    }

    // EGD is a publisher. Incoming requests never cause responses.
    protected override byte[]? Respond(Device d, byte[] request, Session s) => null;

    public override async Task RunAsync(Device d, CancellationToken ct)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        var dest = new IPEndPoint(IPAddress.Parse(d.Host), d.Port);
        var producer = IPAddress.Parse(string.IsNullOrWhiteSpace(d.Parameter) ? "127.0.0.1" : d.Parameter.Trim());
        Require(producer.AddressFamily == AddressFamily.InterNetwork && dest.AddressFamily == AddressFamily.InterNetwork);
        d.Log($"EGD 生产者 {producer} 向 {dest} 发送交换数据");
        while (!ct.IsCancellationRequested)
        {
            byte[] frame;
            lock (d.Sync)
            {
                var elapsed = DateTime.UtcNow - DateTime.UnixEpoch;
                var seq = ushort.Parse(d.Get("Sequence"));
                int size = Math.Clamp(Dec(d.Get("PayloadSize", "1400")), 0, 1400);
                frame = new byte[32 + size];
                frame[0] = 13;
                frame[1] = 1;
                Wire.U16(frame, 2, seq);
                producer.GetAddressBytes().CopyTo(frame, 4);
                Wire.U32(frame, 8, uint.Parse(d.Get("ExchangeId", "1")));
                Wire.U32(frame, 12, elapsed.Ticks / TimeSpan.TicksPerSecond);
                Wire.U32(frame, 16, elapsed.Ticks % TimeSpan.TicksPerSecond * 100);
                Wire.U32(frame, 20, uint.Parse(d.Get("Status", "1")));
                Wire.U32(frame, 24, uint.Parse(d.Get("Signature")));
                Read(new("DATA", 0), size).CopyTo(frame, 32);
                d.Set("Sequence", unchecked((ushort)(seq + short.Parse(d.Get("SequenceStep", "1")))).ToString());
            }
            await udp.SendAsync(frame, dest, ct);
            await Task.Delay(Math.Max(d.Interval, 1), ct);
        }
    }
}
