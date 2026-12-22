namespace IPC.Plc.Runtime;

/// <summary>Per-CPU SCL interpreter. Compile before RUN; call Scan on one thread with an isolated work image.</summary>
public sealed partial class LogicProgram : IPlcProgram
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, Block> blocks = new(Names);
    private readonly Dictionary<string, State> instances = new(Names);
    private readonly Dictionary<string, TagSlot> symbols = new(Names), addresses = new(Names);
    private readonly List<State> startupBlocks = [], cyclicBlocks = [];
    private readonly List<State> states = [];
    private readonly List<(State state, Field field, object value)> initialOverrides = [];
    private int tagCount, allocated, tokensUsed;
    private long clock;
    private S7MarkerMemory? markerMemory;
    private LogicProgram() { }

    private sealed record TagSlot(int Index, Type Type, int Capacity);
    private sealed record Field(string Name, string Scope, int Slot, Type Type, object Initial, Block? Instance = null, int Capacity = 254);
    private static int StringCapacity(string type)
    {
        type = type.Trim();
        if (!type.StartsWith("STRING[", StringComparison.OrdinalIgnoreCase)) return 254;
        if (type.EndsWith(']') && int.TryParse(type.AsSpan(7, type.Length - 8), out int n) && n is >= 1 and <= 254)
            return n;
        throw new FormatException($"无效的 STRING 容量：{type}");
    }
    private sealed class Block(PlcBlock source)
    {
        public PlcBlock Source { get; } = source;
        public string Name => Source.Name;
        public string Label => $"{Source.Source} {Source.Name}".Trim();
        public Dictionary<string, Field> Fields { get; } = new(Names);
        public List<Block> Dependencies { get; } = [];
        public Field? Result;
        public Op Body = _ => Flow.Next;
        public void Add(string name, string scope, Type type, object initial, Block? instance = null, int capacity = 254)
        {
            if (initial is string text && text.Length > capacity)
                throw new FormatException($"{Label}.{name} 字符串初始值超过 {capacity} 字节");
            var f = new Field(name, scope, Fields.Count, type, initial, instance, capacity);
            if (!Fields.TryAdd(name, f)) throw new FormatException($"{Label}：重复局部变量 {name}");
            if (scope == "Return") Result = f;
            if (instance != null) Dependencies.Add(instance);
        }
    }

    private sealed class State(Block block)
    {
        public readonly Block Block = block;
        public readonly object[] Slots = new object[block.Fields.Count];
        public bool Prev, PrevDown, Active;
        public long Start;
        public void Reset()
        {
            Prev = PrevDown = Active = false;
            Start = 0;
            foreach (var field in Block.Fields.Values)
                if (field.Instance == null) Slots[field.Slot] = field.Initial;
        }
    }

    private sealed class Execution(object[] tags, long now, S7MarkerMemory? markers)
    {
        internal readonly object[] Tags = tags;
        internal readonly long Now = now;
        internal void SetTag(int index, object value)
        {
            Tags[index] = value;
            markers?.Propagate(Tags, index, value);
        }
        internal State Frame = null!;
        private int depth;
        private int remaining = 250000;
        internal void Enter()
        {
            if (++depth > 128) throw new InvalidOperationException("执行嵌套过深");
        }
        internal void Leave() => depth--;
        internal void Step(int cost = 1)
        {
            remaining -= cost;
            if (remaining < 0) throw new InvalidOperationException("单次扫描超过指令预算，请检查循环或块调用");
        }
    }

    private enum Flow { Next, Break, Continue, Return }
    private delegate Flow Op(Execution e);
    private sealed class Expr(Type type, Func<Execution, object> read, Action<Execution, object>? write = null, int capacity = 254)
    {
        public Type Type => type;
        public int Capacity => capacity;
        public bool Writable => write != null;
        public object Read(Execution e)
        {
            e.Step();
            e.Enter();
            object result = read(e);
            e.Leave();
            return result;
        }
        public void Set(Execution e, object value)
        {
            if (value is string text && type == typeof(string) && text.Length > capacity)
                throw new InvalidOperationException($"STRING 超过 {capacity} 字节");
            write!(e, Cast(type, value));
        }
        public static Expr Literal(object value) => new(value.GetType(), _ => value);
    }

    public static LogicProgram Compile(PlcProject project)
    {
        try { return CompileCore(project); }
        catch (Exception ex) when (ex is OverflowException or ArgumentException or InvalidCastException)
        {
            throw new FormatException($"程序声明或字面量无效：{ex.Message}", ex);
        }
    }

    private static LogicProgram CompileCore(PlcProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var p = new LogicProgram { tagCount = project.Tags.Count };
        if (project.AllowMemoryAliases || project.ClockByte != null || project.SystemByte != null)
            p.markerMemory = S7MarkerMemory.Create(project);
        for (int i = 0; i < project.Tags.Count; i++)
        {
            var t = project.Tags[i];
            var slot = new TagSlot(i, DataType(t.Type), t.Capacity);
            if (!p.symbols.TryAdd(t.Name, slot)) throw new FormatException($"重复符号 {t.Name}");
            if (t.Address.Length != 0 && !p.addresses.TryAdd(t.Address.TrimStart('%'), slot))
                throw new FormatException($"重复地址 {t.Address}");
        }
        foreach (var src in project.Blocks)
        {
            if (src.Kind is not ("OB" or "FB" or "FC") || src.Kind == "OB" && src.Number is not (1 or 100))
                throw new FormatException($"不支持 {src.Kind}{src.Number} {src.Name}");
            if (!p.blocks.TryAdd(src.Name, new(src))) throw new FormatException($"重复程序块 {src.Name}");
        }
        foreach (var block in p.blocks.Values)
        {
            var src = block.Source;
            if (src.ReturnType.Length > 0 && !Names.Equals(src.ReturnType, "Void"))
            {
                if (src.Kind != "FC") throw new FormatException($"{src.Name} 仅 FC 可以返回值");
                var type = DataType(src.ReturnType);
                block.Add(src.Name, "Return", type, Default(type), capacity: StringCapacity(src.ReturnType));
            }
            foreach (var local in src.Locals)
            {
                if (local.Scope is not ("Temp" or "Input" or "Output" or "Static" or "InOut" or "Constant"))
                    throw new FormatException($"{block.Name} 变量作用域不支持 {local.Scope}");
                if (p.InstanceType(local.Type) is { } instance)
                {
                    if (local.Scope != "Static" || src.Kind == "FC" || local.Initial.Length > 0)
                        throw new FormatException($"{block.Name} 实例 {local.Name} 应为无初始值的静态变量");
                    block.Add(local.Name, local.Scope, typeof(State), null!, instance);
                }
                else
                {
                    var type = DataType(local.Type);
                    object initial = local.Initial.Length == 0 ? Default(type) : Cast(type, LiteralValue(local.Initial.Trim()));
                    block.Add(local.Name, local.Scope, type, initial, capacity: StringCapacity(local.Type));
                }
            }
        }
        CheckGraph(p.blocks.Values);
        foreach (var x in project.Instances)
        {
            var type = p.InstanceType(x.Block) ?? throw new FormatException($"实例 {x.Name} 未找到功能块 {x.Block}");
            var state = p.CreateState(type);
            if (!p.instances.TryAdd(x.Name, state)) throw new FormatException($"重复实例 {x.Name}");
            if (x.Initials == null) throw new FormatException($"实例 {x.Name} 初始值为空");
            foreach (var (path, literal) in x.Initials)
            {
                var location = state;
                string member = path.Trim();
                while (!location.Block.Fields.ContainsKey(member) && member.IndexOf('.') is > 0 and var dot)
                {
                    if (!location.Block.Fields.TryGetValue(member[..dot], out var child) || child.Instance == null)
                        throw new FormatException($"实例 {x.Name} 无嵌套字段 {path}");
                    location = (State)location.Slots[child.Slot];
                    member = member[(dot + 1)..];
                }
                if (!location.Block.Fields.TryGetValue(member, out var field) || field.Instance != null ||
                    field.Scope is "Constant" or "Temp" or "Return" or "InOut" || string.IsNullOrWhiteSpace(literal))
                    throw new FormatException($"实例 {x.Name} 不支持的初始值 {path}");
                object value = Cast(field.Type, LiteralValue(literal.Trim()));
                if (value is string text && text.Length > field.Capacity)
                    throw new FormatException($"实例 {x.Name}.{path} 初始值超出 STRING 容量");
                p.initialOverrides.Add((location, field, value));
            }
        }
        foreach (var block in p.blocks.Values)
        {
            if (block.Source.Kind == "OB")
            {
                var group = block.Source.Number == 100 ? p.startupBlocks : p.cyclicBlocks;
                if (group.Count > 0) throw new FormatException($"重复 OB{block.Source.Number}");
                group.Add(p.CreateState(block));
            }
            var parser = new Parser(p, block);
            block.Body = parser.Parse();
        }
        if (p.cyclicBlocks.Count == 0) throw new FormatException("缺少主循环程序 OB1");
        CheckGraph(p.blocks.Values);
        p.Reset();
        return p;
    }

    private Block? InstanceType(string type)
    {
        type = type.Trim().Trim('"');
        if (blocks.TryGetValue(type, out var block) && block.Source.Kind == "FB") return block;
        return IecBlock(type);
    }

    private State CreateState(Block block)
    {
        allocated += block.Fields.Count + 1;
        if (allocated > 200000) throw new FormatException("实例变量总数超出限制");
        var result = new State(block);
        states.Add(result);
        foreach (var f in block.Fields.Values)
            if (f.Instance != null) result.Slots[f.Slot] = CreateState(f.Instance);
        return result;
    }

    private static void CheckGraph(IEnumerable<Block> all)
    {
        var depths = new Dictionary<Block, int>();
        var path = new HashSet<Block>();
        int Visit(Block b)
        {
            if (depths.TryGetValue(b, out int known)) return known;
            if (!path.Add(b)) throw new FormatException($"禁止递归引用 {b.Name}");
            if (path.Count > 24) throw new FormatException($"嵌套调用超过 24 层 {b.Name}");
            int n = 1;
            foreach (var child in b.Dependencies) n = Math.Max(n, 1 + Visit(child));
            if (n > 24) throw new FormatException($"嵌套调用超过 24 层 {b.Name}");
            path.Remove(b);
            return depths[b] = n;
        }
        foreach (var block in all) Visit(block);
    }

    public void Reset()
    {
        clock = 0;
        markerMemory?.Reset();
        foreach (var state in states) state.Reset();
        foreach (var (state, field, value) in initialOverrides) state.Slots[field.Slot] = value;
    }

    public void Scan(object[] values, int elapsedMs, bool startup)
    {
        if (values.Length != tagCount || elapsedMs < 0) throw new ArgumentException("扫描数据或时间无效");
        clock = checked(clock + elapsedMs);
        var exec = new Execution(values, clock, markerMemory);
        markerMemory?.Prepare(values, clock);
        if (startup) foreach (var state in startupBlocks) Execute(state, exec);
        if (startup) markerMemory?.SetFirstScan(values, true);
        foreach (var state in cyclicBlocks)
        {
            if (state.Block.Fields.TryGetValue("Initial_Call",out var initial) &&
                initial.Scope == "Input" && initial.Type == typeof(bool))
                state.Slots[initial.Slot] = startup;
            Execute(state, exec);
        }
        if (startup) markerMemory?.SetFirstScan(values, false);
        markerMemory?.Commit(values);
    }

    private static void Execute(State state, Execution e)
    {
        e.Step(state.Slots.Length + 1);
        var previous = e.Frame;
        e.Frame = state;
        foreach (var f in state.Block.Fields.Values)
            if (f.Scope is "Temp" or "Return" || state.Block.Source.Kind == "FC" && f.Scope == "Output")
                state.Slots[f.Slot] = f.Initial;
        try { state.Block.Body(e); }
        finally { e.Frame = previous; }
    }
}
