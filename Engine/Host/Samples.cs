using System.Globalization;

namespace Sim;

public static class Samples
{
    public static string? StressName(int index) => index switch
    {
        0 or 1 or 58 or 59 => "保持寄存器 · 40001 至 41000（1000 点）",
        2 or 6 => "三菱 · D0 至 D1999（2000 点）",
        3 => "欧姆龙 · D0 至 D999（1000 点）",
        4 => "西门子 · DB1、DB2、DB3（各 500 点）",
        5 => "Logix · 不同类型标签（1000 点）",
        _ => null
    };

    public static IEnumerable<PointValue> Stress(int index)
    {
        if (StressName(index) == null) throw new ArgumentOutOfRangeException(nameof(index));
        int count = index switch { 2 or 6 => 2000, 4 => 1500, _ => 1000 };
        string[] plc = ["Bool", "Int16", "UInt16", "Int32", "UInt32", "Float", "Double", "Byte"];
        string[] logix = ["Bool", "Byte", "Int8", "UInt8", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Float", "Double"];
        for (int i = 0; i < count; i++)
        {
            string type = "Int16";
            string address;
            if (index == 4)
            {
                int pos = (i % 500) * 8;
                type = plc[i % plc.Length];
                string code = type switch { "Bool" => "X" + pos + ".0", "Byte" => "B" + pos, "Int16" or "UInt16" => "W" + pos, _ => "D" + pos };
                address = $"DB{1 + i / 500}.DB{code}";
            }
            else if (index == 5)
            {
                type = logix[i % logix.Length];
                address = $"{type}_{i / logix.Length + 1:D3}";
            }
            else if (index is 2 or 3 or 6) address = "D" + i;
            else address = (40001 + i).ToString(CultureInfo.InvariantCulture);
            yield return new PointValue
            {
                Address = address,
                Type = type,
                Value = type == "Bool" ? "False" : (i % 100).ToString(CultureInfo.InvariantCulture),
                Mode = type switch { "Bool" => "翻转", "Float" or "Double" => "正弦", _ => "递增" },
                Minimum = 0,
                Maximum = type is "Int8" or "UInt8" or "Byte" ? 100 : 10000,
                Step = type is "Float" or "Double" ? 10 : 1
            };
        }
    }
}
