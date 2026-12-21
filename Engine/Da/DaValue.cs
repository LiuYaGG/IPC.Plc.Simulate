using System.Runtime.InteropServices;

namespace Sim;

internal static class DaValue
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Dictionary<string, (VarEnum Code, Type Clr)> Scalar = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Bool"] = (VarEnum.VT_BOOL, typeof(bool)),
        ["Int8"] = (VarEnum.VT_I1, typeof(sbyte)),
        ["UInt8"] = (VarEnum.VT_UI1, typeof(byte)),
        ["Byte"] = (VarEnum.VT_UI1, typeof(byte)),
        ["Int16"] = (VarEnum.VT_I2, typeof(short)),
        ["UInt16"] = (VarEnum.VT_UI2, typeof(ushort)),
        ["Int32"] = (VarEnum.VT_I4, typeof(int)),
        ["UInt32"] = (VarEnum.VT_UI4, typeof(uint)),
        ["Int64"] = (VarEnum.VT_I8, typeof(long)),
        ["UInt64"] = (VarEnum.VT_UI8, typeof(ulong)),
        ["Float"] = (VarEnum.VT_R4, typeof(float)),
        ["Double"] = (VarEnum.VT_R8, typeof(double)),
        ["String"] = (VarEnum.VT_BSTR, typeof(string))
    };

    internal static short GetTypeCode(string name)
    {
        bool array = name.EndsWith("Array", StringComparison.OrdinalIgnoreCase);
        if (!Scalar.TryGetValue(array ? name[..^5] : name, out var info))
            throw new FormatException($"OPC DA 不支持 {name}");
        return (short)(info.Code | (array ? VarEnum.VT_ARRAY : VarEnum.VT_EMPTY));
    }

    private static object ConvertScalar(object? value, Type type)
    {
        if (value is not (bool or sbyte or byte or short or ushort or int or uint or long or ulong or float or double or string))
            throw new InvalidCastException();
        if (type == typeof(bool) && value is string text) return Codec.True(text);
        return Convert.ChangeType(value, type, Inv);
    }

    internal static object Parse(PointValue point)
    {
        var code = (VarEnum)GetTypeCode(point.Type);
        bool array = (code & VarEnum.VT_ARRAY) != 0;
        var type = Scalar[array ? point.Type[..^5] : point.Type].Clr;
        if (!array) return ConvertScalar(point.Value, type);
        string[] fields = point.Value.Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (fields.Length is < 1 or > 65536) throw new FormatException("OPC DA 数组长度应为 1 至 65536");
        var result = Array.CreateInstance(type, fields.Length);
        for (int i = 0; i < fields.Length; i++) result.SetValue(ConvertScalar(fields[i], type), i);
        return result;
    }

    internal static string Format(PointValue point, object? value)
    {
        string Text(object? o, Type t) => Convert.ToString(ConvertScalar(o, t), Inv)!;
        if (!point.Type.EndsWith("Array", StringComparison.OrdinalIgnoreCase)) return Text(value, Scalar[point.Type].Clr);
        if (value is not Array { Rank: 1 } array || array.Length != ((Array)Parse(point)).Length)
            throw new InvalidCastException("数组长度不一致");
        var type = Scalar[point.Type[..^5]].Clr;
        return string.Join(",", array.Cast<object>().Select(x => Text(x, type)));
    }
}
