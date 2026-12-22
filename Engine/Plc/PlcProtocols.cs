namespace Sim;

public static class PlcProtocols
{
    public static Protocol Create(int index) => index switch
    {
        2 or 6 => new Mitsubishi(index == 6),
        3 => new Fins(),
        4 => new Siemens(),
        9 => new Ads(),
        5 or 7 or 8 or 17 or 32 or 33 => new EtherNetIp(),
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };
}

// Sparse pages keep large PLC address spaces cheap. Addresses and bit views share bytes.
internal sealed class Image
{
    private const int PageSize = 256;
    private readonly Dictionary<(int, int), byte[]> pages = new();
    public void Clear() => pages.Clear();
    public byte this[int area, int offset]
    {
        get => pages.TryGetValue((area, offset / PageSize), out var page) ? page[offset % PageSize] : (byte)0;
        set
        {
            if (!pages.TryGetValue((area, offset / PageSize), out var page))
            {
                if (pages.Count >= 65536) throw new InvalidDataException("模拟内存已满");
                pages[(area, offset / PageSize)] = page = new byte[PageSize];
            }
            page[offset % PageSize] = value;
        }
    }

    public byte[] Bytes(int area, int offset, int count, byte[]? source = null)
    {
        byte[] data = source ?? new byte[count];
        for (int i = 0; i < count; i++)
            if (source == null) data[i] = this[area, offset + i];
            else this[area, offset + i] = source[i];
        return data;
    }

    public byte[] Bits(int area, int index, int count, byte[]? source = null, bool bigWord = false)
    {
        byte[] data = source ?? new byte[count];
        for (int i = 0; i < count; i++)
        {
            int offset = ((index + i) / 8) ^ (bigWord ? 1 : 0);
            int bit = (index + i) & 7;
            byte old = this[area, offset];
            if (source == null) data[i] = (byte)((old >> bit) & 1);
            else this[area, offset] = (byte)(source[i] == 0 ? old & ~(1 << bit) : old | 1 << bit);
        }
        return data;
    }

    public static void CheckAscii(PointValue p)
    {
        if (p.Length <= 0) return;
        if (p.Value.Length > p.Length) throw new FormatException($"字符串 {p.Address} 超出容量 {p.Length}");
        if (!p.Value.All(char.IsAscii)) throw new FormatException($"字符串 {p.Address} 仅支持 ASCII 字符");
    }

    public void Sync(PointValue p, bool write, int area, int bitIndex, bool big = false,
        bool s7 = false, bool expandBits = false, int strLength = 0)
    {
        bool booleans = p.Type.StartsWith("Bool", StringComparison.OrdinalIgnoreCase);
        bool str = p.Type.Equals("String", StringComparison.OrdinalIgnoreCase);
        byte[] data;
        if (str)
        {
            // S7、ADS 的协议容量由调用处给出。旧的 MC/FINS 点表继续保留 82 字节。
            if (strLength == 0) strLength = p.Length > 0 ? p.Length : 82;
            data = new byte[strLength + (s7 ? 2 : 0)];
            if (write)
            {
                CheckAscii(p);
                var text = Encoding.ASCII.GetBytes(p.Value);
                int n = Math.Min(text.Length, strLength);
                if (s7) { data[0] = (byte)strLength; data[1] = (byte)n; }
                Array.Copy(text, 0, data, s7 ? 2 : 0, n);
            }
        }
        else data = Codec.Encode(p.Type, p.Value, big);

        if (booleans)
            data = Bits(area, bitIndex, data.Length, write ? data : null, big && !s7);
        else if (expandBits && bitIndex % 8 != 0)
        {
            if (write) Bits(area, bitIndex, data.Length * 8, Unpack(data, data.Length * 8));
            else data = Pack(Bits(area, bitIndex, data.Length * 8));
        }
        else data = Bytes(area, bitIndex / 8, data.Length, write ? data : null);
        if (!write)
            p.Value = str ? (s7 ? Encoding.ASCII.GetString(data, 2, Math.Min(strLength, data[1]))
                                : Encoding.ASCII.GetString(data).Split('\0')[0]) : Codec.Decode(p.Type, data, big);
    }

    public static byte[] Pack(byte[] bits)
    {
        byte[] packed = new byte[(bits.Length + 7) / 8];
        for (int i = 0; i < bits.Length; i++)
            if (bits[i] != 0) packed[i / 8] |= (byte)(1 << (i & 7));
        return packed;
    }

    public static byte[] Unpack(byte[] data, int count)
    {
        byte[] bits = new byte[count];
        for (int i = 0; i < bits.Length; i++) bits[i] = (byte)((data[i / 8] >> (i & 7)) & 1);
        return bits;
    }
}

internal abstract class MemoryProtocol : Protocol
{
    protected readonly Image Memory = new();
    protected abstract void Sync(Device d, PointValue p, bool write);
    public override void Apply(Device d, PointValue p) => Sync(d, p, true);
    public override void Refresh(Device d, PointValue p) => Sync(d, p, false);
}
