using System.Text;

namespace IPC.Plc.Runtime;

public sealed partial class LogicProgram
{
    private sealed partial class Parser
    {
        private Expr Reference(bool statement)
        {
            var token = Current;
            if (token.Kind is not (Kind.Word or Kind.Quoted or Kind.Local or Kind.Address)) throw Error($"需要变量或指令，遇到 {token}");
            pos++;
            var text = new StringBuilder(token.Text);
            Expr? dynamicIndex = null;
            int indexOffset = -1;
            while (Current.Is(".") || Current.Is("["))
            {
                if (Take("."))
                {
                    if (Current.Kind is not (Kind.Word or Kind.Quoted)) throw Error("需要成员名");
                    text.Append('.').Append(tokens[pos++].Text);
                }
                else
                {
                    Want("[");
                    if (Current.Kind == Kind.Number && tokens[pos + 1].Is("]") && int.TryParse(Current.Text, out int n))
                    {
                        text.Append('[').Append(n.ToString(Inv)).Append(']');
                        pos++;
                    }
                    else
                    {
                        if (dynamicIndex != null) throw Error("暂不支持同一路径多个动态数组下标");
                        dynamicIndex = Expression();
                        if (!Integral(dynamicIndex.Type)) throw Error("数组下标必须为整数");
                        indexOffset = text.Length;
                    }
                    Want("]");
                }
                if (text.Length > 1024) throw Error("变量名过长");
            }
            string name = text.ToString();
            if (dynamicIndex != null)
                return Indexed(name[..indexOffset], name[indexOffset..], dynamicIndex, token.Kind == Kind.Local);
            if (Take("(")) return Call(name, token.Kind, statement);
            if (token.Kind == Kind.Address)
            {
                if (!program.addresses.TryGetValue(name, out var slot)) throw Error($"绝对地址 %{name} 未在变量表中声明");
                return Tag(slot);
            }
            if (token.Kind != Kind.Local && program.symbols.TryGetValue(name, out var tag)) return Tag(tag);
            if (token.Kind == Kind.Word && program.addresses.TryGetValue(name, out var absolute)) return Tag(absolute);
            if (block.Fields.TryGetValue(name, out var f) && (token.Kind != Kind.Quoted || f.Scope == "Constant"))
                return Variable(f, e => e.Frame, false);
            if ((Current.Is(",") || Current.Is(")")) && ArrayReference(name, token.Kind) is { } array)
                return array;
            int dot = name.LastIndexOf('.');
            if (dot > 0)
            {
                var (target, get) = Target(name[..dot], token.Kind);
                if (target.Fields.TryGetValue(name[(dot+1)..], out var member)) return Variable(member, get, true);
            }
            throw Error($"未知变量 {name}");
        }

        private static void Store(Execution e, TagSlot slot, object value)
        {
            if (value is string text && (text.Length > slot.Capacity || text.Any(c => c > 127)))
                throw new InvalidOperationException($"STRING 超过 {slot.Capacity} 字节或包含非 ASCII 字符");
            e.SetTag(slot.Index, value);
        }

        private static Expr Tag(TagSlot slot) =>
            new(slot.Type, e => e.Tags[slot.Index], (e, v) => Store(e, slot, v), slot.Capacity);

        private Expr Variable(Field f, Func<Execution, State> get, bool external)
        {
            if (f.Instance != null || external && f.Scope is "Temp" or "Return") throw Error($"无法访问 {f.Name}");
            return new(f.Type, e => get(e).Slots[f.Slot], f.Scope == "Constant" ? null : (e, v) => get(e).Slots[f.Slot] = v,
                f.Capacity);
        }

        // Array elements are flattened by the importer. Only bind keys belonging to
        // the selected array, never compute a raw offset into adjacent variables.
        private Expr Indexed(string prefix, string suffix, Expr index, bool local)
        {
            string head = prefix + "[", tail = "]" + suffix;
            bool Match(string name) => name.Length > head.Length + tail.Length &&
                name.StartsWith(head, StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith(tail, StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(name.AsSpan(head.Length, name.Length - head.Length - tail.Length), out _);
            string Key(Execution e) => head + Convert.ToInt32(index.Read(e), Inv).ToString(Inv) + tail;
            if (local)
            {
                var sample = block.Fields.Values.FirstOrDefault(f => Match(f.Name)) ?? throw Error($"未知局部数组 {prefix}");
                if (sample.Instance != null) throw Error($"暂不支持实例数组 {prefix}");
                Field At(Execution e)
                {
                    string key = Key(e);
                    if (block.Fields.TryGetValue(key, out var item) && item.Type == sample.Type &&
                        item.Scope == sample.Scope && item.Capacity == sample.Capacity) return item;
                    throw new IndexOutOfRangeException($"数组下标越界或类型不符 {key}");
                }
                return new(sample.Type, e => e.Frame.Slots[At(e).Slot], sample.Scope == "Constant"
                    ? null : (e, value) => e.Frame.Slots[At(e).Slot] = value, sample.Capacity);
            }
            var first = program.symbols.FirstOrDefault(kv => Match(kv.Key)).Value ?? throw Error($"未知数组 {prefix}");
            TagSlot Element(Execution e)
            {
                string key = Key(e);
                if (program.symbols.TryGetValue(key, out var item) && item.Type == first.Type &&
                    item.Capacity == first.Capacity) return item;
                throw new IndexOutOfRangeException($"数组下标越界或类型不符 {key}");
            }
            return new(first.Type, e => e.Tags[Element(e).Index], (e, v) => Store(e, Element(e), v), first.Capacity);
        }

        private (Block block, Func<Execution, State> state) Target(string name, Kind kind)
        {
            var path = name.Split('.');
            if (path.Length > 24) throw Error("实例嵌套层数过多");
            Block target;
            Func<Execution, State> get;
            if (kind != Kind.Local && program.instances.TryGetValue(path[0], out var instance))
            {
                target = instance.Block;
                get = _ => instance;
            }
            else if (kind != Kind.Quoted && block.Fields.TryGetValue(path[0], out var local) && local.Instance != null)
            {
                target = local.Instance;
                get = e => (State)e.Frame.Slots[local.Slot];
            }
            else throw Error($"找不到实例 {name}（请导入对应的实例 DB 或声明静态变量）");
            for (int i = 1; i < path.Length; i++)
            {
                if (!target.Fields.TryGetValue(path[i], out var child) || child.Instance == null) throw Error($"找不到实例 {name}");
                var parent = get;
                get = e => (State)parent(e).Slots[child.Slot];
                target = child.Instance;
            }
            return (target, get);
        }
    }
}
