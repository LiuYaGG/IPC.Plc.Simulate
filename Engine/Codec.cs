namespace Sim;

public static class Codec
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static bool True(string value) => value.Trim().ToLowerInvariant() switch
    {
        "1" or "true" or "on" or "是" => true,
        "0" or "false" or "off" or "否" => false,
        _ => throw new FormatException("布尔值应为 true / false 或 1 / 0")
    };

    // 只有固定内存区需要补零，点表显示和文本协议保留原文。
    internal static byte[] MemoryBytes(PointValue point, bool bigEndian = false)
    {
        if (point.Type != "String" || point.Length == 0) return Encode(point.Type, point.Value, bigEndian);
        var bytes = new byte[point.Length];
        Encoding.UTF8.GetBytes(point.Value, bytes);
        return bytes;
    }

    public static byte[] Encode(string type, string value, bool bigEndian = false, int length = 0)
    {
        string t = type.ToLowerInvariant();
        byte[] result;
        if (t.EndsWith("array", StringComparison.Ordinal))
        {
            result = value.Trim('[', ']').Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .SelectMany(x => Encode(t[..^5], x, bigEndian)).ToArray();
        }
        else if (t is "string" or "text") result = Encoding.UTF8.GetBytes(value);
        else
        {
            result = t switch
            {
                "bool" or "boolean" or "coil" or "discreteinput" => [(byte)(True(value) ? 1 : 0)],
                "int8" or "sint" or "sbyte" => [unchecked((byte)sbyte.Parse(value, Inv))],
                "uint8" or "usint" or "byte" => [byte.Parse(value, Inv)],
                "int16" or "int" or "short" => BitConverter.GetBytes(short.Parse(value, Inv)),
                "uint16" or "word" or "ushort" or "uint" => BitConverter.GetBytes(ushort.Parse(value, Inv)),
                "int32" or "dint" => BitConverter.GetBytes(int.Parse(value, Inv)),
                "uint32" or "dword" or "udint" => BitConverter.GetBytes(uint.Parse(value, Inv)),
                "int64" or "lint" or "long" => BitConverter.GetBytes(long.Parse(value, Inv)),
                "uint64" or "ulint" or "ulong" => BitConverter.GetBytes(ulong.Parse(value, Inv)),
                "float" or "single" or "real" or "float32" => BitConverter.GetBytes(float.Parse(value, Inv)),
                "double" or "lreal" or "float64" => BitConverter.GetBytes(double.Parse(value, Inv)),
                _ => throw new FormatException($"不支持的数据类型 {type}")
            };
            if (bigEndian == BitConverter.IsLittleEndian) Array.Reverse(result);
        }
        if (length > 0) Array.Resize(ref result, length);
        return result;
    }

    public static string Decode(string type, ReadOnlySpan<byte> bytes, bool bigEndian = false)
    {
        var t = type.ToLowerInvariant();
        if (t is "string" or "text") return Encoding.UTF8.GetString(bytes).TrimEnd('\0');
        if (t.EndsWith("array", StringComparison.Ordinal))
        {
            var basic = t[..^5];
            var n = Encode(basic, "0").Length;
            List<string> values = [];
            for (int i = 0; i + n <= bytes.Length; i += n) values.Add(Decode(basic, bytes.Slice(i, n), bigEndian));
            return string.Join(",", values);
        }
        var size = Encode(t, "0").Length;
        Span<byte> v = stackalloc byte[size];
        bytes[..size].CopyTo(v);
        if (bigEndian == BitConverter.IsLittleEndian) v.Reverse();
        return t switch
        {
            "bool" or "boolean" or "coil" or "discreteinput" => (v[0] != 0).ToString(),
            "int8" or "sint" or "sbyte" => ((sbyte)v[0]).ToString(Inv),
            "uint8" or "usint" or "byte" => v[0].ToString(Inv),
            "int16" or "int" or "short" => BitConverter.ToInt16(v).ToString(Inv),
            "uint16" or "word" or "ushort" or "uint" => BitConverter.ToUInt16(v).ToString(Inv),
            "int32" or "dint" => BitConverter.ToInt32(v).ToString(Inv),
            "uint32" or "dword" or "udint" => BitConverter.ToUInt32(v).ToString(Inv),
            "int64" or "lint" or "long" => BitConverter.ToInt64(v).ToString(Inv),
            "uint64" or "ulint" or "ulong" => BitConverter.ToUInt64(v).ToString(Inv),
            "float" or "single" or "real" or "float32" => BitConverter.ToSingle(v).ToString("R", Inv),
            _ => BitConverter.ToDouble(v).ToString("R", Inv)
        };
    }
}
