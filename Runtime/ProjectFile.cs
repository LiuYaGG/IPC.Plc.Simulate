using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace IPC.Plc.Runtime;

public static class ProjectFile
{
    public const int MaxSize = 32 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, MaxDepth = 24, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Encoder = JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
    };

    public static PlcProject Read(string file)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length is 0 or > MaxSize) throw new FormatException("工程为空或超过 32 MB");
        var project = JsonSerializer.Deserialize<PlcProject>(stream, Options) ?? throw new FormatException("工程为空");
        Validate(project);
        return project;
    }

    public static void Save(PlcProject project, string file)
    {
        Validate(project);
        _ = PlcTargets.Resolve(project).Compile(project);
        if (!file.EndsWith(".ipcsim", StringComparison.OrdinalIgnoreCase)) throw new FormatException("工程文件必须以 .ipcsim 结尾");
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(project, Options);
        if (bytes.Length > MaxSize) throw new FormatException("转换后项目超过 32 MB");
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, file, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static void Validate(PlcProject p)
    {
        if (p.Version != 1) throw new FormatException("不支持的 .ipcsim 版本");
        if (string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 256 || p.CycleMs is < 10 or > 5000)
            throw new FormatException("请填写工程名，扫描周期须在 10～5000 ms 之间");
        PlcTargets.Resolve(p).Validate(p);
    }

    internal static void ValidateS7(PlcProject p)
    {
        if (p.Cpu is not ("S7-1200" or "S7-1500")) throw new FormatException("不支持的 S7 CPU");
        if (p.Tags is not { Count: > 0 and <= 50000 } || p.Blocks is not { Count: > 0 and <= 2048 } ||
            p.Instances is not { Count: <= 4096 } || p.Notes == null)
            throw new FormatException("需要 1～50000 个点位、1～2048 个程序块，最多 4096 个实例");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in p.Tags)
        {
            if (tag == null || string.IsNullOrWhiteSpace(tag.Name) || tag.Name.Length > 512 || !names.Add(tag.Name) ||
                tag.Initial == null || tag.Address == null || tag.Type == null)
                throw new FormatException("无效或重复的符号 " + tag?.Name);
            _ = InitialValue(tag);
        }
        _ = S7MarkerMemory.Create(p, validateOnly: true);
        names.Clear();
        foreach (var b in p.Blocks)
        {
            if (b == null || string.IsNullOrWhiteSpace(b.Name) || !names.Add(b.Name) || b.Kind is not ("OB" or "FC" or "FB") ||
                b.Kind == "OB" && b.Number is not (1 or 100) || b.Body == null || b.Source == null || b.ReturnType == null ||
                b.Locals is not { Count: <= 4096 } || b.Locals.Any(l => l == null || l.Name == null || l.Type == null || l.Initial == null || l.Scope == null))
                throw new FormatException($"程序块无效、重复或暂不支持（仅 OB1、OB100、FC、FB）：{b?.Name}");
        }
        if (p.Blocks.Count(b => b.Kind == "OB" && b.Number == 1 && !string.IsNullOrWhiteSpace(b.Body)) != 1 ||
            p.Blocks.Count(b => b.Kind == "OB") != p.Blocks.Where(b => b.Kind == "OB").Select(b => b.Number).Distinct().Count())
            throw new FormatException("工程需要唯一且非空的 OB1（Main），OB100 可选");
        foreach (var item in p.Instances)
            if (item == null || item.Initials == null || string.IsNullOrWhiteSpace(item.Name) || !names.Add(item.Name) || string.IsNullOrWhiteSpace(item.Block))
                throw new FormatException("实例 DB 无效或重复：" + item?.Name);
    }

    public static object InitialValue(PlcTag tag)
    {
        var s = tag.Initial;
        var inv = CultureInfo.InvariantCulture;
        try
        {
            return tag.Type switch
            {
                "Bool" => s switch { "1" => true, "0" => false, _ => bool.Parse(s) },
                "Byte" or "UInt8" => byte.Parse(s, inv), "Int8" => sbyte.Parse(s, inv),
                "Int16" => short.Parse(s, inv), "UInt16" => ushort.Parse(s, inv),
                "Int32" => int.Parse(s, inv), "UInt32" => uint.Parse(s, inv),
                "Int64" => long.Parse(s, inv), "UInt64" => ulong.Parse(s, inv),
                "Float" when float.TryParse(s, NumberStyles.Float, inv, out var f) && float.IsFinite(f) => f,
                "Double" when double.TryParse(s, NumberStyles.Float, inv, out var d) && double.IsFinite(d) => d,
                "String" when s.Length <= tag.Capacity && s.All(c => c <= 127) => s,
                _ => throw new FormatException()
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new FormatException($"{tag.Name} 的 {tag.Type} 初始值无效、超限或含非 ASCII 字符：{s}");
        }
    }
}

public readonly record struct S7Location(int Area, int Bit, int Width)
{
    private static readonly Regex Address = new(@"^(?:DB(\d{1,5})\.DB|([IQM]))([XBWDL]?)(\d{1,7})(?:\.([0-7]))?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    public static int Bits(string type, int capacity) => type switch
    {
        "Bool" => 1, "Int8" or "UInt8" or "Byte" => 8, "Int16" or "UInt16" => 16,
        "Int32" or "UInt32" or "Float" => 32, "Int64" or "UInt64" or "Double" => 64,
        "String" when capacity is >= 1 and <= 254 => (capacity+2)*8,
        _ => throw new FormatException("不支持的数据类型或长度：" + type)
    };
    public static string Suffix(string type) => type switch
    {
        "Bool" => "X", "Byte" or "Int8" or "UInt8" or "String" => "B", "Int16" or "UInt16" => "W",
        "Int64" or "UInt64" or "Double" => "L", _ => "D"
    };
    public static S7Location Parse(PlcTag tag)
    {
        var m = Address.Match(tag.Address);
        if (!m.Success) throw new FormatException("无效的 S7 地址 " + tag.Address);
        int area = m.Groups[2].Value.ToUpperInvariant() switch
        {
            "I" => -1, "Q" => -2, "M" => -3, _ => int.Parse(m.Groups[1].Value)
        };
        int bit = int.Parse(m.Groups[4].Value) * 8 + (m.Groups[5].Success ? int.Parse(m.Groups[5].Value) : 0);
        int width = Bits(tag.Type, tag.Capacity);
        string suffix = m.Groups[3].Value.ToUpperInvariant();
        if (area is 0 or > 65535 || bit + width > 0x1000000 || (tag.Type == "Bool") != m.Groups[5].Success ||
            suffix != Suffix(tag.Type) && !(area < 0 && tag.Type == "Bool" && suffix == ""))
            throw new FormatException($"{tag.Name} 地址与类型不匹配或越界：{tag.Address} / {tag.Type}");
        return new(area, bit, width);
    }
}
