using System.Text.RegularExpressions;

namespace Sim;

internal sealed partial class EtherNetIp
{
    private static int CipType(string t) => t.ToLowerInvariant().Replace("array", "") switch
    {
        "bool" => 0xC1,
        "int8" => 0xC2,
        "int16" => 0xC3,
        "int32" => 0xC4,
        "int64" => 0xC5,
        "uint8" => 0xC6,
        "uint16" => 0xC7,
        "uint32" => 0xC8,
        "uint64" => 0xC9,
        "float" => 0xCA,
        "double" => 0xCB,
        "byte" => 0xD1,
        "string" => 0x2A0,
        _ => 0
    };

    // STRING is a DINT length, 82 SINTs and two bytes of padding. Clients can
    // update LEN and DATA separately, in either order, including partial writes.
    private const int StringCapacity = 82;
    // 缩小可写内容上限，但仍按标准 STRING 的固定结构传输。
    private static int StringLimit(PointValue p) => p.Length > 0 ? p.Length : StringCapacity;
    private sealed record StringImage(string Text, byte[] Bytes);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<PointValue, StringImage> strings = new();

    private byte[] StringBytes(PointValue p)
    {
        if (strings.TryGetValue(p, out var image) && image.Text == p.Value)
            return (byte[])image.Bytes.Clone();
        var bytes = new byte[88];
        Encoding.UTF8.GetEncoder().Convert(p.Value.AsSpan(), bytes.AsSpan(4, StringCapacity),
            true, out _, out int length, out _);
        Wire.U32(bytes, 0, length);
        return bytes;
    }

    private byte[] Logix(Device d, int service, byte[] path, byte[] body)
    {
        string name = "";
        int index = 0;
        for (int pos = 0; pos < path.Length;)
        {
            if (path[pos] == 0x91)
            {
                int len = path[pos + 1];
                name += (name.Length == 0 ? "" : ".") + Encoding.ASCII.GetString(path, pos + 2, len);
                pos += 2 + len + (len & 1);
            }
            else if (path[pos] is 0x28 or 0x29 or 0x2A)
            {
                int item = Logical(path, ref pos);
                if (pos == path.Length) index = item;
                else name += $"[{item}]";
            }
            else return Error(service, 4);
        }
        var p = d.Find(name) ?? d.Find(name + "[0]");
        int dot = name.LastIndexOf('.');
        string member = p == null && dot > 0 ? name[(dot + 1)..].ToUpperInvariant() : "";
        if (member is "LEN" or "DATA")
        {
            p = d.Find(name[..dot]) ?? d.Find(name[..dot] + "[0]");
            if (p == null || CipType(p.Type) != 0x2A0) return Error(service, 5);
        }
        if (p == null) return Error(service, 5);
        int code = member switch { "LEN" => 0xC4, "DATA" => 0xC2, _ => CipType(p.Type) };
        bool packed = p.Type.Equals("BoolArray", StringComparison.OrdinalIgnoreCase) &&
            !d.Parameter.Contains("nativeBool", StringComparison.OrdinalIgnoreCase);
        if (packed) code = 0xD3;
        if (code == 0) return Error(service, 9);
        int width = code switch { 0xC1 or 0xC2 or 0xC6 or 0xD1 => 1, 0xC3 or 0xC7 => 2, 0xC5 or 0xC9 or 0xCB => 8, 0x2A0 => 88, _ => 4 };
        var image = code == 0x2A0 || member != "" ? StringBytes(p) : null;
        byte[] data = image == null ? Codec.Encode(p.Type, p.Value) : member switch
        {
            "LEN" => image[..4],
            "DATA" => image[4..(4 + StringCapacity)],
            _ => image
        };
        int elements = data.Length;
        if (packed)
        {
            data = Image.Pack(data);
            Array.Resize(ref data, (data.Length + 3) & ~3);
        }
        int start = checked(index * width);
        if (service == 0x4E)
        {
            if (start > data.Length - width || Wire.U16(body, 0) != width || body.Length != 2 + width * 2) return Error(service, 9);
            for (int i = 0; i < width; i++) data[start + i] = (byte)((data[start + i] | body[2 + i]) & body[2 + width + i]);
        }
        else
        {
            bool read = service is 0x4C or 0x52;
            if (!read && service is not (0x4D or 0x53)) return Error(service, 8);
            int h = 0;
            if (!read)
            {
                int actual = Wire.U16(body, 0);
                if (service == 0x4D && code == 0x2A0 && actual == 0xD0 && Wire.U16(body, 2) == 1 && index == 0)
                {
                    int length = Wire.U16(body, 4);
                    if (length > StringLimit(p)) return Error(service, 9);
                    if (body.Length < 6 + length) return Error(service, 0x13);
                    Array.Clear(data);
                    Wire.U32(data, 0, length);
                    Array.Copy(body, 6, data, 4, length);
                    p.Value = Encoding.Latin1.GetString(data, 4, length);
                    strings.AddOrUpdate(p, new StringImage(p.Value, data));
                    return Success(service);
                }
                if (actual != code || code == 0x2A0 && Wire.U16(body, 2) != 0xFCE) return Error(service, 9);
                h = code == 0x2A0 ? 4 : 2;
            }
            int size = width * Wire.U16(body, h);
            h += 2;
            // Hsl follows a zero LEN with an empty DATA[0] write.
            if (size == 0 && service == 0x4D && member == "DATA" && index == 0 && body.Length == h && Wire.U32(image!, 0) == 0)
                return Success(service);
            if (size == 0 || start > data.Length - size) return Error(service, 5);
            if (service is 0x52 or 0x53)
            {
                int offset = checked((int)Wire.U32(body, h));
                if (offset >= size) return Error(service, 0x13);
                h += 4;
                start += offset;
                size -= offset;
            }
            if (read)
            {
                byte[] header = code == 0x2A0 ? [0xA0, 2, 0xCE, 0x0F] : Word(code);
                int n = Math.Min(size, 4096);
                var reply = Success(service, [.. header, .. data[start..(start + n)]]);
                if (n < size) reply[2] = 6;
                return reply;
            }
            if (service == 0x53 && body.Length <= h) return Error(service, 0x13);
            if (service == 0x53) size = Math.Min(body.Length - h, size);
            if (body.Length - h < size) return Error(service, 0x13);
            Array.Copy(body, h, data, start, size);
        }
        if (packed) data = Image.Unpack(data, elements);
        if (image != null)
        {
            if (member != "") data.CopyTo(image, member == "LEN" ? 0 : 4);
            uint length = Wire.U32(image, 0);
            int limit = StringLimit(p);
            if (length > limit) return Error(service, 9);
            if (limit < StringCapacity)
            {
                var tail = image.AsSpan(4 + limit, StringCapacity - limit);
                if (member == "DATA" && tail.ContainsAnyExcept((byte)0)) return Error(service, 9);
                tail.Clear();
            }
            p.Value = Encoding.UTF8.GetString(image, 4, (int)length).TrimEnd('\0');
            strings.AddOrUpdate(p, new StringImage(p.Value, image));
        }
        else p.Value = Codec.Decode(p.Type, data);
        return Success(service);
    }

    private static int FileWidth(int type) => type switch
    {
        0x84 or 0x85 or 0x89 or 0x8B or 0x8C => 2,
        0x86 or 0x87 or 0x88 => 6,
        0x8A or 0x91 => 4,
        0x8D => 84,
        _ => 0
    };

    private readonly Dictionary<(int Area, int Offset), int> stLimits = new();

    private void SyncPccc(PointValue p, bool write)
    {
        var m = Regex.Match(p.Address.Trim().ToUpperInvariant(), @"^(ST|[NBFLOTICSR])(\d+):(\d+)(?:\.([A-Z]+|\d+))?(?:/(\d+))?$");
        if (!m.Success) throw new FormatException("PCCC 地址无效");
        int code = m.Groups[1].Value switch
        {
            "S" => 0x84,
            "B" => 0x85,
            "T" => 0x86,
            "C" => 0x87,
            "R" => 0x88,
            "N" => 0x89,
            "F" => 0x8A,
            "O" => 0x8B,
            "I" => 0x8C,
            "ST" => 0x8D,
            _ => 0x91
        };
        int area = (code << 16) + ushort.Parse(m.Groups[2].Value);
        string member = m.Groups[4].Value;
        int sub = member switch { "PRE" => 1, "ACC" => 2, _ => ushort.TryParse(member, out var n) ? n : 0 };
        int bit = m.Groups[5].Success ? int.Parse(m.Groups[5].Value) : member switch
        {
            "EN" or "CU" => 15,
            "TT" or "CD" => 14,
            "DN" => 13,
            "OV" => 12,
            "UN" => 11,
            _ => 0
        };
        int offset = ushort.Parse(m.Groups[3].Value) * FileWidth(code) + sub * 2;
        if (bit > 15 || sub * 2 >= FileWidth(code)) throw new FormatException("PCCC 子元素越界");
        if (code != 0x8D) Memory.Sync(p, write, area, offset * 8 + bit);
        else if (write)
        {
            if (p.Type == "String" && p.Length > 0)
            {
                if (p.Length > StringCapacity) throw new FormatException($"ST 最多 {StringCapacity} 字节");
                Image.CheckAscii(p);
                stLimits[(area, offset)] = p.Length;
            }
            byte[] str = Encoding.ASCII.GetBytes(p.Value);
            if (str.Length > StringCapacity) throw new FormatException("ST 最多 82 字节");
            var data = new byte[84];
            data[0] = (byte)str.Length;
            for (int i = 0; i < str.Length; i++) data[2 + (i ^ 1)] = str[i];
            Memory.Bytes(area, offset, 84, data);
        }
        else
        {
            var data = Memory.Bytes(area, offset, 84);
            byte[] text = new byte[Math.Min(stLimits.GetValueOrDefault((area, offset), StringCapacity), (int)Wire.U16(data, 0))];
            for (int i = 0; i < text.Length; i++) text[i] = data[2 + (i ^ 1)];
            p.Value = Encoding.ASCII.GetString(text);
        }
    }

    private byte[] Pccc(byte[] body)
    {
        int h = body[0];
        if (h < 7 || body[h] != 0x0F) return Error(0x4B, 0x13);
        byte[] Result(byte status, byte[]? value = null) => Success(0x4B,
            [.. body[..h], 0x4F, status, body[h + 2], body[h + 3], .. value ?? []]);
        int command = body[h + 4], n = body[h + 5], pos = h + 6;
        int Number()
        {
            int a = body[pos++];
            if (a < 255) return a;
            pos += 2;
            return Wire.U16(body, pos - 2);
        }
        int file = Number(), type = body[pos++], element = Number(), sub = Number();
        int width = FileWidth(type), area = (type << 16) + file, start = element * width + sub * 2;
        if (width == 0 || n == 0 || sub * 2 >= width || start + n > width * 65536) return Result(0x50);
        if (command == 0xA2) return Result(0, Memory.Bytes(area, start, n));
        if (command == 0xAA && pos + n == body.Length)
        {
            // 一次文件写入可能携带多个 ST 元素，先检查每个被修改的长度字。
            if (type == 0x8D && stLimits.Count != 0)
                for (int i = (width - sub * 2) % width; i < n; i += width)
                    if (stLimits.TryGetValue((area, start + i), out int limit) &&
                        (i + 2 > n || Wire.U16(body, pos + i) > limit)) return Result(0x50);
            Memory.Bytes(area, start, n, body[pos..]);
        }
        else if (command == 0xAB && pos + 4 == body.Length && n == 2)
        {
            int mask = Wire.U16(body, pos), value = Wire.U16(body, pos + 2);
            int old = Wire.U16(Memory.Bytes(area, start, 2), 0);
            int next = (old & ~mask) | (value & mask);
            if (stLimits.TryGetValue((area, start), out int limit) && next > limit) return Result(0x50);
            Memory.Bytes(area, start, 2, Word(next));
        }
        else return Result(0x50);
        return Result(0);
    }
}
