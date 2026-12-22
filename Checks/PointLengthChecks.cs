using Sim;
using System.Text.Json;

internal static class PointLengthChecks
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    static void Reject(Action action)
    {
        try { action(); }
        catch (FormatException) { return; }
        throw new InvalidDataException("超出点位长度的值未被拒绝");
    }

    public static async Task RunAsync()
    {
        await using var lab = Lab.Create(2);
        var legacy = JsonSerializer.Deserialize<PointValue>("""{"Address":"D0","Type":"Int16Array","Value":"7,8"}""")!;
        var array = new PointValue { Address = "D10", Type = "Int16Array", Value = "11,22", Length = 4 };
        var bits = new PointValue { Address = "M0", Type = "BoolArray", Value = "true", Length = 3 };
        lab.Replace([legacy, array, bits]);
        lab.Refresh();
        var saved = JsonSerializer.Serialize(lab.Device.Points);
        lab.Replace(JsonSerializer.Deserialize<List<PointValue>>(saved)!);
        lab.Refresh();
        var points = lab.Device.Points;
        Check(points[0].Value == "7,8", "旧点表未按原值保留数组");
        Check(points[1].Length == 4 && points[1].Value == "11,22,0,0", "数组长度或补零在点表往返后丢失");
        Check(Codec.Encode(points[2].Type, points[2].Value).SequenceEqual(new byte[] { 1, 0, 0 }), "布尔数组未补齐");
        var invalid = array.Copy();
        invalid.Value = "1,2,3,4,5";
        Reject(() => lab.Replace([invalid]));
        Check(lab.Device.Points == points, "长度错误导致原点表丢失");

        var blank = new PointValue { Address = "D30", Type = "FloatArray", Length = 3, Value = "" };
        Lab.Validate(blank);
        Check(blank.Value == "0,0,0", "空数组未按配置长度初始化");
        var utf8 = new PointValue { Address = "40001", Type = "String", Length = 3, Value = "中" };
        Lab.Validate(utf8);
        utf8.Value += "文";
        Reject(() => Lab.Validate(utf8));
        CheckText(new Modbus(), 0, "40001", "40002", "40003");
        CheckText(PlcProtocols.Create(2), 2, "D0", "D1", "D2");
        CheckS7();
    }

    static void CheckText(Protocol protocol, int index, string start, string lastWord, string following)
    {
        var d = new Device(index);
        var text = d.Add(start, "String", "ABCD");
        text.Length = 4;
        var next = d.Add(following, "Int16", "765");
        var tail = new PointValue { Address = lastWord, Type = "UInt16" };
        protocol.Apply(d, next);
        protocol.Apply(d, text);
        protocol.Refresh(d, tail);
        Check(tail.Value != "0", $"{index} 字符串未写满两个寄存器");
        text.Value = "A";
        protocol.Apply(d, text);
        protocol.Refresh(d, tail);
        protocol.Refresh(d, next);
        protocol.Refresh(d, text);
        Check(text.Value == "A" && tail.Value == "0" && next.Value == "765", $"{index} 字符串尾部未清零或覆盖了相邻点");
        text.Value = "ABCDE";
        Reject(() => Lab.Validate(text));
    }

    static void CheckS7()
    {
        var s7 = PlcProtocols.Create(4);
        var d = new Device(4) { Parameter = "stringLength=32" };
        var text = d.Add("DB1.DBB0", "String", "AB");
        text.Length = 4;
        var next = d.Add("DB1.DBW8", "Int16", "987");
        var header = d.Add("DB1.DBW0", "UInt16", "0");
        s7.Apply(d, next);
        s7.Apply(d, text);
        s7.Refresh(d, header);
        Check(header.Value == "1026", "S7 STRING 头应为 04 02");
        text.Length = 7;
        text.Value = "1234567";
        Reject(() => s7.Apply(d, text));
        s7.Refresh(d, next);
        Check(next.Value == "987", "超长 S7 STRING 覆盖了相邻点");
    }
}
