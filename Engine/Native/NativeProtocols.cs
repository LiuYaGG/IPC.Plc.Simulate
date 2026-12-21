namespace Sim;

public static class NativeProtocols
{
    public static Protocol Create(int index) => index switch
    {
        10 => new KvHostLink(),
        11 => new MewCom(),
        12 => new MewDat(),
        13 => new MewFp7(),
        14 => new EasyEthernet(),
        15 => new XinjeInternal(),
        16 => new Lx6Identity(),
        18 => new Facon(),
        19 => new VigorVs(),
        20 => new FujiSph(),
        21 => new GeSrtp(),
        22 => new EgdProducer(),
        23 => new LsXgt(),
        24 => new CimonHmi(),
        25 => new Toyopuc(),
        26 => new Memobus(),
        27 => new FaM3(),
        31 => new AzbilCpl(),
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };
}

// One session per TCP connection. A protocol instance and its register image belong to a single device.
internal abstract class NativeServer : Protocol
{
    protected sealed class Session
    {
        public uint Handle;
        public bool Ready;
    }

    protected static readonly Encoding Ascii = Encoding.ASCII;
    protected static int Dec(string s) => int.Parse(s, NumberStyles.None, CultureInfo.InvariantCulture);
    protected static int Hex(string s) => int.Parse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
    protected static (string area, string suffix) Split(string address)
    {
        int n = 0;
        while (n < address.Length && char.IsAsciiLetter(address[n])) n++;
        return (address[..n], address[n..]);
    }

    protected static void Require(bool condition)
    {
        if (!condition) throw new InvalidDataException("请求格式、范围或站号无效");
    }

    protected static bool ParseError(Exception error) => error is ArgumentException or IndexOutOfRangeException
        or FormatException or OverflowException or InvalidDataException;

    protected static async Task<byte[]> Until(Stream stream, byte end, CancellationToken ct, byte[]? start = null)
    {
        var bytes = new List<byte>(start ?? []);
        var single = new byte[1];
        do
        {
            Require(bytes.Count < 8192);
            await stream.ReadExactlyAsync(single, ct);
            bytes.Add(single[0]);
        } while (single[0] != end);
        return bytes.ToArray();
    }

    protected static async Task<byte[]> Framed(Stream stream, int headerSize, Func<byte[], int> payloadLength, CancellationToken ct)
    {
        var header = await Wire.ReadAsync(stream, headerSize, ct);
        int count = payloadLength(header);
        Require(count is >= 0 and <= 65535);
        if (count == 0) return header;
        return [.. header, .. await Wire.ReadAsync(stream, count, ct)];
    }

    protected virtual Task<byte[]> Receive(Stream stream, CancellationToken ct) => Until(stream, 13, ct);
    protected abstract byte[]? Respond(Device d, byte[] request, Session session);

    public override async Task ServeAsync(Device d, Stream stream, CancellationToken ct)
    {
        var session = new Session();
        // Keep read-ahead across requests, including CR-terminated commands and escaped VS frames.
        using var input = new BufferedStream(stream, 4096);
        while (!ct.IsCancellationRequested)
        {
            var request = await Receive(input, ct);
            byte[]? reply;
            lock (d.Sync) reply = Respond(d, request, session);
            if (reply is null) return;
            if (reply.Length != 0) await stream.WriteAsync(reply, ct);
        }
    }

    public override byte[]? Datagram(Device d, byte[] request, IPEndPoint remote)
    {
        lock (d.Sync)
        {
            try { return Respond(d, request, new()); }
            catch (Exception ex) when (ParseError(ex)) { d.Log("忽略无效报文 " + ex.Message); return null; }
        }
    }
}

internal abstract class NativeMemory : NativeServer
{
    // Offsets use bytes for registers, bits for contacts. Both views share the same sparse pages.
    protected readonly record struct Location(string Area, int Offset, bool Bits = false)
    {
        public Location Step(int n) => this with { Offset = checked(Offset + n) };
    }
    private readonly Dictionary<(string, int), byte[]> pages = [];
    private readonly Dictionary<PointValue, (Location Where, int Length)> mapped = [];

    protected virtual Location Locate(string address, bool bits)
    {
        var (area, digits) = Split(address);
        return new(area, checked(Dec(digits) * (bits ? 1 : 2)), bits);
    }

    public override void Apply(Device d, PointValue p)
    {
        var where = Locate(p.Address.Trim().ToUpperInvariant(), p.Type.StartsWith("Bool", StringComparison.OrdinalIgnoreCase));
        var data = Codec.Encode(p.Type, p.Value);
        ValidateSize(where, data.Length);
        if (mapped.TryGetValue(p, out var old) && old.Where == where && old.Length > data.Length)
            Write(where.Step(data.Length), new byte[old.Length - data.Length]);
        Write(where, data);
        mapped[p] = (where, data.Length);
    }

    protected virtual void ValidateSize(Location where, int size)
        => Require(where.Offset >= 0 && size <= 8388608 && where.Offset <= int.MaxValue - size);

    public override void Refresh(Device d, PointValue p)
    {
        if (mapped.TryGetValue(p, out var entry)) p.Value = Codec.Decode(p.Type, Read(entry.Where, entry.Length));
    }

    protected byte[] Read(Location address, int count)
    {
        Require(address.Offset >= 0 && count is >= 0 and <= 8388608 && address.Offset <= int.MaxValue - count);
        var data = new byte[count];
        for (int i = 0; i < count; i++)
        {
            int offset = address.Offset + i;
            int b = address.Bits ? offset / 8 : offset;
            if (!pages.TryGetValue((address.Area, b >> 8), out var page)) continue;
            byte value = page[b & 255];
            data[i] = address.Bits ? (byte)((value >> (offset & 7)) & 1) : value;
        }
        return data;
    }

    protected void Write(Location address, ReadOnlySpan<byte> data)
    {
        Require(address.Offset >= 0 && data.Length <= 8388608 && address.Offset <= int.MaxValue - data.Length);
        for (int i = 0; i < data.Length; i++)
        {
            int offset = address.Offset + i;
            int b = address.Bits ? offset / 8 : offset;
            var key = (address.Area, b >> 8);
            if (!pages.TryGetValue(key, out var page)) pages[key] = page = new byte[256];
            ref byte cell = ref page[b & 255];
            if (address.Bits)
            {
                int mask = 1 << (offset & 7);
                cell = (byte)(data[i] != 0 ? cell | mask : cell & ~mask);
            }
            else cell = data[i];
        }
    }

    protected static byte[] Pack(byte[] bits)
    {
        byte[] result = new byte[(bits.Length + 7) / 8];
        for (int i = 0; i < bits.Length; i++) result[i / 8] |= (byte)(bits[i] << (i % 8));
        return result;
    }

    protected static byte[] Unpack(ReadOnlySpan<byte> packed, int count)
    {
        Require(packed.Length == (count + 7) / 8);
        var result = new byte[count];
        for (int i = 0; i < count; i++) result[i] = (byte)((packed[i / 8] >> (i % 8)) & 1);
        return result;
    }

    protected static void ReverseWords(byte[] data)
    {
        Require(data.Length % 2 == 0);
        for (int i = 0; i < data.Length; i += 2) (data[i], data[i + 1]) = (data[i + 1], data[i]);
    }
}
