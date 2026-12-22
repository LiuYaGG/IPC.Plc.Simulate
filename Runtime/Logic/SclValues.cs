using System.Globalization;

namespace IPC.Plc.Runtime;

public sealed partial class LogicProgram
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static Type DataType(string name)
    {
        var n = name.Trim().ToUpperInvariant();
        if (n.StartsWith("STRING[", StringComparison.Ordinal) && n.EndsWith(']')) return typeof(string);
        return n switch
        {
            "BOOL" => typeof(bool),
            "INT8" or "SINT" => typeof(sbyte),
            "BYTE" or "USINT" or "UINT8" => typeof(byte),
            "INT16" or "INT" => typeof(short),
            "UINT16" or "WORD" or "UINT" => typeof(ushort),
            "INT32" or "TIME" or "DINT" => typeof(int),
            "UINT32" or "DWORD" or "UDINT" => typeof(uint),
            "INT64" or "LINT" => typeof(long),
            "UINT64" or "ULINT" or "LWORD" => typeof(ulong),
            "REAL" or "FLOAT" => typeof(float),
            "LREAL" or "DOUBLE" => typeof(double),
            "STRING" => typeof(string),
            _ => throw new FormatException($"不支持数据类型 {name}")
        };
    }
    private static bool Real(Type t) => t == typeof(float) || t == typeof(double);
    private static bool Numeric(Type t) => t != typeof(bool) && t != typeof(string) && t != typeof(void) &&
        t != typeof(State) && t != typeof(Expr[]);
    private static bool Integral(Type t) => Numeric(t) && !Real(t);
    private static bool Accepts(Type target, Type input) => target != typeof(Expr[]) &&
        (target == input || Numeric(target) && Numeric(input));
    private static object Default(Type t) => t == typeof(string) ? "" : Activator.CreateInstance(t)!;
    private static object Cast(Type to, object value)
    {
        object result = value.GetType() == to ? value : Convert.ChangeType(value, to, Inv);
        if (result is float f && !float.IsFinite(f) || result is double d && !double.IsFinite(d))
            throw new OverflowException("浮点数非有限值");
        return result;
    }

    private static object LiteralValue(string text)
    {
        if (text.StartsWith('\'') || text.StartsWith("STRING#'", StringComparison.OrdinalIgnoreCase))
        {
            var tokens = Lex(text, "初始值");
            if (tokens.Count == 2 && tokens[0].Kind == Kind.Text) return tokens[0].Text;
            throw new FormatException("字符串初始值无效");
        }
        text = text.Replace("_", "").ToUpperInvariant();
        if (bool.TryParse(text, out bool b)) return b;
        int hash = text.IndexOf('#');
        if (hash > 0)
        {
            var type = text[..hash] switch { "B" => "BYTE", "W" => "WORD", "DW" => "DWORD", var raw => raw };
            var literal = text[(hash + 1)..];
            if (type is "T" or "TIME") return Duration(literal);
            if (type == "LREAL") return Cast(typeof(double), double.Parse(literal, NumberStyles.Float, Inv));
            if (type is "2" or "8" or "16")
            {
                ulong n = Convert.ToUInt64(literal, int.Parse(type, Inv));
                if (n <= int.MaxValue) return (int)n;
                if (n <= uint.MaxValue) return (uint)n;
                return n;
            }
            if (literal.Contains('#') && literal[..literal.IndexOf('#')] is not ("2" or "8" or "16"))
                throw new FormatException($"初始值格式无效 {text}");
            return Cast(DataType(type), LiteralValue(literal));
        }
        if (text.Contains('.') || text.Contains('E')) return Cast(typeof(float), float.Parse(text, NumberStyles.Float, Inv));
        if (int.TryParse(text, NumberStyles.Integer, Inv, out var num)) return num;
        if (long.TryParse(text, NumberStyles.Integer, Inv, out var wide)) return wide;
        return ulong.Parse(text, Inv);
    }

    private static int Duration(string value)
    {
        int sign = value.StartsWith('-') ? -1 : 1;
        int i = value.StartsWith('+') || sign < 0 ? 1 : 0;
        decimal result = 0;
        if (i == value.Length) throw new FormatException("TIME 字面量无效");
        while (i < value.Length)
        {
            int start = i;
            while (i < value.Length && (char.IsAsciiDigit(value[i]) || value[i] == '.')) i++;
            if (start == i || i == value.Length) throw new FormatException($"TIME 字面量无效 {value}");
            decimal n = decimal.Parse(value[start..i], Inv);
            int factor;
            if (value.AsSpan(i).StartsWith("MS", StringComparison.Ordinal)) { factor = 1; i += 2; }
            else factor = value[i++] switch
            {
                'D' => 86400000, 'H' => 3600000, 'M' => 60000, 'S' => 1000,
                _ => throw new FormatException($"TIME 单位无效 {value}")
            };
            result += n * factor;
        }
        return checked((int)(sign * result));
    }

    private static Type Common(Type a, Type b)
    {
        if (a == typeof(double) || b == typeof(double)) return typeof(double);
        if (a == typeof(float) || b == typeof(float)) return typeof(float);
        if (a == typeof(ulong) || b == typeof(ulong)) return typeof(ulong);
        if (a == typeof(long) || b == typeof(long)) return typeof(long);
        if (a == typeof(uint) || b == typeof(uint)) return typeof(uint);
        return typeof(int);
    }

    private static int Compare(object a, object b)
    {
        if (a is string s) return string.CompareOrdinal(s, (string)b);
        if (a is bool flag) return flag.CompareTo((bool)b);
        if (a is double or float || b is double or float) return Convert.ToDouble(a, Inv).CompareTo(Convert.ToDouble(b, Inv));
        return Convert.ToDecimal(a, Inv).CompareTo(Convert.ToDecimal(b, Inv));
    }

    private static int Width(Type type) => type == typeof(byte) || type == typeof(sbyte) ? 8 :
        type == typeof(short) || type == typeof(ushort) ? 16 :
        type == typeof(int) || type == typeof(uint) ? 32 : 64;
    private static ulong Bits(object v) => v is ulong u ? u : unchecked((ulong)Convert.ToInt64(v, Inv));
    private static object FromBits(Type t, ulong u) => Type.GetTypeCode(t) switch
    {
        TypeCode.SByte => (sbyte)u, TypeCode.Byte => (byte)u, TypeCode.Int16 => (short)u,
        TypeCode.UInt16 => (ushort)u, TypeCode.Int32 => (int)u, TypeCode.UInt32 => (uint)u,
        TypeCode.Int64 => (long)u, TypeCode.UInt64 => u, _ => throw new InvalidOperationException()
    };
    private static object Calculate(string op, Type type, object a, object b)
    {
        if (op is "=" or "<>" or "<" or ">" or ">=" or "<=")
        {
            int cmp = Compare(a, b);
            return op switch { "=" => cmp == 0, "<>" => cmp != 0, ">" => cmp > 0, "<" => cmp < 0, ">=" => cmp >= 0, _ => cmp <= 0 };
        }
        if (op is "AND" or "OR" or "XOR")
        {
            if (a is bool x && b is bool y) return op switch { "AND" => x && y, "OR" => x || y, _ => x ^ y };
            return FromBits(type, op switch { "AND" => Bits(a) & Bits(b), "OR" => Bits(a) | Bits(b), _ => Bits(a) ^ Bits(b) });
        }
        if (Real(type))
        {
            double x = Convert.ToDouble(a, Inv), y = Convert.ToDouble(b, Inv);
            return Cast(type, op switch
            {
                "+" => x + y, "-" => x - y, "*" => x * y, "/" => x / y, "**" => Math.Pow(x, y),
                _ => throw new InvalidOperationException(op)
            });
        }
        decimal left = Convert.ToDecimal(a, Inv), right = Convert.ToDecimal(b, Inv);
        return Cast(type, op switch
        {
            "+" => left + right, "-" => left - right, "*" => left * right,
            "/" => decimal.Truncate(left / right), "MOD" => left % right,
            _ => throw new InvalidOperationException(op)
        });
    }
}
