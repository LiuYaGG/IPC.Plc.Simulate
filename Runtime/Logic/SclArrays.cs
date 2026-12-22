namespace IPC.Plc.Runtime;

public sealed partial class LogicProgram
{
    private sealed class ArrayIndex : Dictionary<string, List<(int Index, string Key)>>
    {
        public ArrayIndex(IEnumerable<string> keys) : base(Names)
        {
            foreach (string key in keys)
            {
                int bracket = key.LastIndexOf('[');
                if (bracket <= 0 || !key.EndsWith(']') ||
                    !int.TryParse(key.AsSpan(bracket + 1, key.Length - bracket - 2), out int index)) continue;
                string prefix = key[..bracket];
                if (!TryGetValue(prefix, out var list)) Add(prefix, list = []);
                list.Add((index, key));
            }
            foreach (var list in Values) list.Sort((a, b) => a.Index.CompareTo(b.Index));
        }
    }

    private ArrayIndex? globalArrays;

    private sealed partial class Parser
    {
        private ArrayIndex? localArrays;
        private readonly Dictionary<Expr, (int Low, Expr[] Elements)> arrayBindings = [];

        private Expr[] ArrayElements(Expr value) => arrayBindings.TryGetValue(value, out var array)
            ? array.Elements : throw Error("需要一维数组参数");

        // Resolve only explicitly declared elements. Never walk neighbouring addresses or slots.
        private Expr? ArrayReference(string name, Kind kind)
        {
            bool global = kind != Kind.Local &&
                (program.globalArrays ??= new(program.symbols.Keys)).ContainsKey(name);
            if (!global && kind == Kind.Quoted) return null;
            var index = global ? program.globalArrays! : localArrays ??= new(block.Fields.Keys);
            if (!index.TryGetValue(name, out var keys)) return null;
            program.tokensUsed += keys.Count;
            if (program.tokensUsed > 1000000) throw Error("数组参数展开后超过编译上限");
            int low = keys[0].Index;
            var elements = new Expr[keys.Count];
            for (int i = 0; i < keys.Count; i++)
            {
                var (offset, key) = keys[i];
                elements[i] = global ? Tag(program.symbols[key]) : Variable(block.Fields[key], e => e.Frame, false);
                if (offset != (long)low + i || elements[i].Type != elements[0].Type)
                    throw Error($"数组 {name} 下标不连续或类型不一致");
            }
            var value = Expr.Literal(elements);
            arrayBindings.Add(value, (low, elements));
            return value;
        }
    }
}
