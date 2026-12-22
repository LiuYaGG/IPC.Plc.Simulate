namespace IPC.Plc.Runtime;

// S7 markers may have simultaneous byte, bit and numeric views. Only link
// actually overlapping views; execution must see a write in the same scan.
internal sealed class S7MarkerMemory
{
    private sealed class View(int index, object initial)
    {
        public readonly int Index = index;
        public readonly object Initial = initial;
        public readonly List<Link> Links = [];
        public ulong Previous = Bits(initial);
        public bool Changed;
    }

    private readonly record struct Link(View Target, int ReadShift, int WriteShift, ulong Mask);
    private readonly Dictionary<int,View> views = [];
    private int clock = -1, system = -1;
    private static readonly int[] HalfPeriods = [50,100,200,250,400,500,800,1000];

    // Build once per CPU. The same checks are used for deserialization before
    // a program can replace the running simulator image.
    internal static S7MarkerMemory? Create(PlcProject project, bool validateOnly = false)
    {
        var result = new S7MarkerMemory();
        var spans = project.Tags.Select((t,i) => (Tag:t, Index:i, Location:S7Location.Parse(t)))
            .OrderBy(x => x.Location.Area).ThenBy(x => x.Location.Bit).ThenBy(x => x.Location.Width).ToArray();

        int ByteIndex(int? offset, string role)
        {
            if (offset == null) return -1;
            if (offset is < 0 or > 0x1fffff || !project.AllowMemoryAliases)
                throw new FormatException($"{role}需要启用 M 区共享地址并配置有效的字节偏移。");
            foreach (var span in spans)
                if (span.Location.Area == -3 && span.Location.Bit == offset * 8 && span.Tag.Type is "Byte" or "UInt8")
                    return span.Index;
            throw new FormatException($"{role}未声明 MB{offset}，请在变量表添加该地址的 Byte 变量。");
        }
        result.clock = ByteIndex(project.ClockByte, "时钟存储器");
        result.system = ByteIndex(project.SystemByte, "系统存储器");
        if (result.clock >= 0 && result.clock == result.system)
            throw new FormatException("时钟存储器和系统存储器不能使用同一个字节。");

        View Get(int index)
        {
            if (!result.views.TryGetValue(index, out var v))
                result.views.Add(index, v = new(index, ProjectFile.InitialValue(project.Tags[index])));
            return v;
        }

        for (int i = 0; i < spans.Length; i++)
        {
            var a = spans[i];
            var x = a.Location;
            for (int j = i+1; j < spans.Length; j++)
            {
                var b = spans[j];
                var y = b.Location;
                if (x.Area != y.Area || y.Bit >= x.Bit + x.Width) break;
                if (!project.AllowMemoryAliases || x.Area != -3 || x == y
                    || a.Tag.Type == "String" || b.Tag.Type == "String")
                    throw new FormatException($"地址重叠，请使用同一变量：{a.Tag.Name} / {b.Tag.Name}");

                int end = Math.Min(x.Bit + x.Width, y.Bit + y.Width);
                int width = end - y.Bit;
                // Integers are big endian, and bit .0 is the least significant bit
                // *within* its byte. For a one-bit overlap locate the containing byte.
                int Shift(S7Location loc) => loc.Width == 1 ? 0 : width != 1
                    ? loc.Bit + loc.Width - end
                    : loc.Bit + loc.Width - (y.Bit & ~7) - 8 + (y.Bit & 7);
                int left = Shift(x), right = Shift(y);
                ulong mask = width == 64 ? ulong.MaxValue : (1UL << width) - 1;
                var first = Get(a.Index);
                var second = Get(b.Index);
                if ((((first.Previous >> left) ^ (second.Previous >> right)) & mask) != 0)
                    throw new FormatException($"M 区共享地址初始值冲突：{a.Tag.Name} / {b.Tag.Name}");
                if (validateOnly) continue;
                first.Links.Add(new(second, left, right, mask));
                second.Links.Add(new(first, right, left, mask));
            }
        }
        return validateOnly || result.views.Count == 0 && result.clock < 0 && result.system < 0 ? null : result;
    }

    internal void Reset()
    {
        foreach (var view in views.Values) view.Previous = Bits(view.Initial);
    }

    internal void Prepare(object[] values, long elapsedMs)
    {
        // Lab reads all aliases from shared memory. Direct Scan callers may
        // instead change only one slot between scans. Merge nonconflicting edits.
        foreach (var view in views.Values)
            view.Changed = Bits(values[view.Index]) != view.Previous;
        foreach (var view in views.Values)
            if (view.Changed) Propagate(values, view.Index, values[view.Index], external: true);

        if (clock >= 0)
        {
            byte flags = 0;
            for (int bit = 0; bit < HalfPeriods.Length; bit++)
                if (((elapsedMs / HalfPeriods[bit]) & 1) != 0) flags |= (byte)(1 << bit);
            values[clock] = flags;
            Propagate(values, clock, flags);
        }
        SetFirstScan(values, false);
    }

    // The first-cycle bit is visible in the first OB1 cycle, not in OB100.
    // No hardware diagnostics are emulated. Bit 1 stays low, bit 2 stays high.
    internal void SetFirstScan(object[] values, bool first)
    {
        if (system < 0) return;
        byte flags = first ? (byte)5 : (byte)4;
        values[system] = flags;
        Propagate(values, system, flags);
    }

    internal void Commit(object[] values)
    {
        foreach (var view in views.Values) view.Previous = Bits(values[view.Index]);
    }

    internal void Propagate(object[] values, int index, object value, bool external = false)
    {
        if (!views.TryGetValue(index, out var source)) return;
        ulong bits = Bits(value);
        foreach (var link in source.Links)
        {
            var target = link.Target;
            ulong original = Bits(values[target.Index]);
            ulong difference = ((bits >> link.ReadShift) ^ (original >> link.WriteShift)) & link.Mask;
            if (difference == 0) continue;
            if (external && target.Changed)
                throw new InvalidOperationException("同一扫描周期内外部提交的 M 区共享地址数值不一致。");
            values[target.Index] = FromBits(target.Initial, original ^ (difference << link.WriteShift));
        }
    }

    private static ulong Bits(object value) => value switch
    {
        bool flag => flag ? 1UL : 0,
        float f => BitConverter.SingleToUInt32Bits(f),
        double d => BitConverter.DoubleToUInt64Bits(d),
        ulong u => u,
        _ => unchecked((ulong)Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture))
    };

    private static object FromBits(object kind, ulong bits) => kind switch
    {
        bool => bits != 0,
        byte => (byte)bits, sbyte => (sbyte)bits, ushort => (ushort)bits, short => (short)bits,
        uint => (uint)bits, int => (int)bits, long => (long)bits, ulong => bits,
        float => BitConverter.UInt32BitsToSingle((uint)bits), double => BitConverter.UInt64BitsToDouble(bits),
        _ => throw new InvalidOperationException("M 区共享地址类型无效。")
    };
}
