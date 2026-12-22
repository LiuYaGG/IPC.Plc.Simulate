using Sim;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Simulate;

public partial class PointDialog : Form
{
    static readonly string[] Types = ["Bool","Byte","Int8","UInt8","Int16","UInt16","Int32","UInt32","Int64","UInt64","Float","Double","String",
        "BoolArray","ByteArray","Int8Array","UInt8Array","Int16Array","UInt16Array","Int32Array","UInt32Array","Int64Array","UInt64Array","FloatArray","DoubleArray"];
    readonly bool editing;
    readonly bool lengthLocked;
    readonly int deviceIndex;
    readonly PointValue? original;
    public List<PointValue> Result { get; private set; } = [];
    public PointDialog() : this(null, "", false) { }
    internal PointDialog(PointValue? source, string example, bool running, bool program = false, int deviceIndex = -1)
    {
        running |= program;
        original = source;
        this.deviceIndex = deviceIndex;
        lengthLocked = running;
        InitializeComponent();
        editing = source != null;
        bool batchEdit = editing && !running;
        Text = editing ? "编辑模拟点位" : "添加模拟点位";
        address.ReadOnly = editing && running;
        dataType.Enabled = !editing || batchEdit;
        count.Enabled = stride.Enabled = !editing;
        if (editing) batchTip.Text = running ? "运行中可调整点值和变化方式。修改地址、类型或长度请先停止设备。" : "修改地址、类型或长度会重建此设备的内存。";
        var p = source ?? new PointValue();
        address.Text = p.Address;
        address.PlaceholderText = "地址示例  " + example;
        value.Text = p.Value;
        min.Text = p.Minimum.ToString(CultureInfo.InvariantCulture);
        max.Text = p.Maximum.ToString(CultureInfo.InvariantCulture);
        step.Text = p.Step.ToString(CultureInfo.InvariantCulture);
        dataType.Items.AddRange(Types);
        if (!dataType.Items.Contains(p.Type)) dataType.Items.Add(p.Type);
        dataType.SelectedItem = p.Type;
        mode.SelectedItem = p.Mode;
        if (program)
        {
            mode.Enabled = false;
            batchTip.Text = "当前由程序控制，修改点值后可能在下一次扫描被程序覆盖。";
        }
    }
    void Type_Changed(object? sender, EventArgs e)
    {
        bool array = dataType.Text.EndsWith("Array", StringComparison.Ordinal);
        bool text = dataType.Text == "String";
        bool restore = original?.Type == dataType.Text;
        bool automatic = text && restore && original!.Length == 0;
        lengthLabel.Text = text ? "长度（字节）" : array ? "长度（元素数）" : "长度";
        length.Enabled = !lengthLocked && (array || text);
        length.Minimum = automatic ? 0 : 1;
        length.Maximum = text ? deviceIndex switch { 4 => 254, 5 or 7 => 82, 9 => 4096, _ => 65535 } : 65535;
        int size = text ? 20 : array ? 10 : 1;
        if (restore && (text || array))
        {
            size = original!.Length;
            if (array && size == 0) size = Math.Max(1, original.ElementCount());
        }
        length.Value = Math.Clamp(size, length.Minimum, length.Maximum);
        valueLabel.Text = array ? "当前值  ·  数组使用英文逗号分隔" : "当前值";
        string previous = mode.Text;
        mode.Items.Clear();
        mode.Items.Add("手动");
        if (dataType.Text == "Bool") mode.Items.AddRange(["随机", "翻转"]);
        else if (dataType.Text != "String" && !dataType.Text.EndsWith("Array")) mode.Items.AddRange(["递增", "随机", "正弦"]);
        mode.SelectedItem = mode.Items.Contains(previous) ? previous : "手动";
    }
    void Mode_Changed(object? sender, EventArgs e)
    {
        min.Enabled = max.Enabled = mode.Text != "手动" && dataType.Text != "Bool";
        step.Enabled = mode.Text is "递增" or "正弦";
        tip.Text = mode.Text switch
        {
            "递增" => "每个变化周期增加一个步长，超出上下限后循环。步长可为负数。",
            "正弦" => "每周期按指定角度推进，例如 15° 对应每 24 个周期完成一次波形。",
            "翻转" => "每个变化周期自动切换 True 和 False。",
            "随机" => "按变化周期更新随机值。布尔量在 True 和 False 之间随机切换。",
            _ when dataType.Text == "String" => length.Minimum == 0
                ? "长度 0 沿用原协议的自动长度。设置固定字节数后，超长文本不能保存。"
                : $"字符串最多可设 {length.Maximum} 字节。固定内存区不足部分补零，超长文本不能保存。",
            _ when dataType.Text.EndsWith("Array") => "长度表示单个数组的元素个数。未填满的尾部补 0 或 False，元素过多不能保存。",
            _ => "保持手动值，直到你修改或客户端写入。布尔值请填 true / false 或 1 / 0。"
        };
    }
    void Ok_Click(object? sender, EventArgs e)
    {
        try
        {
            var p = new PointValue
            {
                Address = address.Text.Trim(),
                Type = dataType.Text,
                Length = (int)length.Value,
                Value = value.Text,
                Mode = mode.Text,
                Minimum = double.Parse(min.Text, CultureInfo.InvariantCulture),
                Maximum = double.Parse(max.Text, CultureInfo.InvariantCulture),
                Step = double.Parse(step.Text, CultureInfo.InvariantCulture)
            };
            Lab.Validate(p);
            // 编辑旧点的值时保留原来的自动长度，避免无故重建内存或解除程序绑定。
            if (original is { Length: 0 } && original.Type == p.Type &&
                (!length.Enabled || p.Type.EndsWith("Array") && p.Length == original.ElementCount()))
                p.Length = 0;
            var points = new List<PointValue> { p };
            if (count.Value > 1)
            {
                var m = Regex.Match(p.Address, @"[0-9]+$");
                if (!m.Success) throw new FormatException("批量添加需要地址末尾为数字");
                long first = long.Parse(m.Value);
                for (int i = 1; i < count.Value; i++)
                {
                    var next = p.Copy();
                    next.Address = p.Address[..m.Index] + checked(first + i * (int)stride.Value).ToString("D" + m.Length, CultureInfo.InvariantCulture);
                    points.Add(next);
                }
            }
            Result = points;
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "请检查点位", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }
}
