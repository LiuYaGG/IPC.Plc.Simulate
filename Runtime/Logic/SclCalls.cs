namespace IPC.Plc.Runtime;

public sealed partial class LogicProgram
{
    private sealed partial class Parser
    {
        private sealed record Argument(string Name, bool Output, Expr Value);
        private Expr Call(string name, Kind kind, bool statement)
        {
            var args = new List<Argument>();
            if (!Take(")"))
            {
                do
                {
                    string key = "";
                    bool output = false;
                    if (Current.Kind is Kind.Word or Kind.Quoted && (tokens[pos+1].Is(":=") || tokens[pos+1].Is("=>")))
                    {
                        key = tokens[pos++].Text;
                        output = tokens[pos++].Is("=>");
                    }
                    if (args.Count >= 256) throw Error("调用参数不能超过 256 个");
                    args.Add(new(key, output, Expression()));
                } while (Take(","));
                Want(")");
            }
            if (kind == Kind.Word && BuiltIn(name.ToUpperInvariant(), args) is { } built)
            {
                if (statement && built.Type != typeof(void)) throw Error($"{name} 的返回值未使用");
                return built;
            }

            Block target;
            Func<Execution, State> frame;
            string operation = "";
            if (kind != Kind.Local && program.blocks.TryGetValue(name, out var function) && function.Source.Kind == "FC")
            {
                target = function;
                var reusable = program.CreateState(target);
                frame = _ => reusable;
            }
            else
            {
                int dot = name.LastIndexOf('.');
                if (dot > 0 && IecName(name[(dot + 1)..]) is { Length: > 0 } method)
                {
                    operation = method;
                    name = name[..dot];
                }
                (target, frame) = Target(name, kind);
                if (target.Source.Kind == "IEC")
                {
                    if (operation == "") operation = target.Name;
                    string group = operation switch
                    {
                        "TON" or "TOF" or "TP" or "TONR" => "IEC_TIMER",
                        "CTU" or "CTD" or "CTUD" => "IEC_COUNTER",
                        _ => ""
                    };
                    if (!(target.Name == operation || target.Name == group) || operation is "IEC_TIMER" or "IEC_COUNTER")
                        throw Error($"请为 {name} 指定正确的 IEC 指令，如 #delay.TON(...)");
                }
                else if (operation != "") throw Error($"实例 {name} 类型不符");
            }
            block.Dependencies.Add(target);
            var signature = target.Source.Kind == "IEC" ? IecBlock(operation)! : target;
            var fields = signature.Fields.Values.Where(f => f.Scope is "Input" or "InOut").ToArray();
            var inputs = new List<(Field field, Expr source)>();
            var outputs = new List<(Field field, Expr destination)>();
            var assigned = new HashSet<string>(Names);
            int next = 0;
            void Bind(Argument a)
            {
                var param = a.Name;
                if (param == "")
                {
                    if (next >= fields.Length) throw Error($"{name} 输入参数过多");
                    param = fields[next++].Name;
                }
                if (!assigned.Add(param)) throw Error($"重复参数 {name}.{param}");
                if (!signature.Fields.ContainsKey(param) || !target.Fields.TryGetValue(param, out var f))
                    throw Error($"{name} 未定义参数 {param}");
                if (a.Output || f.Scope == "InOut")
                {
                    if (f.Scope != "Output" && (a.Output || f.Scope != "InOut")) throw Error($"{name}.{param} 不是输出参数");
                    VerifyAssignment(a.Value, f.Type);
                    outputs.Add((f, a.Value));
                }
                if (!a.Output)
                {
                    if (f.Scope is not ("Input" or "InOut") || !Accepts(f.Type, a.Value.Type))
                        throw Error($"{name}.{param} 输入参数或类型无效");
                    inputs.Add((f, a.Value));
                }
            }
            foreach (var a in args)
            {
                if (!arrayBindings.TryGetValue(a.Value, out var array))
                {
                    Bind(a);
                    continue;
                }
                // The importer expands one-dimensional interface arrays into scalar fields.
                // Reuse normal input copying, InOut write-back and duplicate checks per element.
                string formal = a.Name;
                if (formal == "" && next < fields.Length && fields[next].Name.LastIndexOf('[') is > 0 and var bracket)
                {
                    formal = fields[next].Name[..bracket];
                    next += array.Elements.Length;
                }
                string prefix = formal + "[";
                if (formal == "" || signature.Fields.Keys.Count(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) != array.Elements.Length)
                    throw Error($"{name}.{formal} 数组参数长度不匹配");
                for (int i = 0; i < array.Elements.Length; i++)
                {
                    string key = prefix + (array.Low + i).ToString(Inv) + "]";
                    if (!signature.Fields.TryGetValue(key, out var field) || field.Type != array.Elements[i].Type)
                        throw Error($"{name}.{key} 数组参数下标或类型不匹配");
                    Bind(new(key, a.Output, array.Elements[i]));
                }
            }
            foreach (var f in fields)
            {
                if (!assigned.Contains(f.Name) && (target.Source.Kind != "FB" || f.Scope == "InOut"))
                    throw Error($"{name} 缺少输入 {f.Name}");
            }
            Type resultType = statement ? typeof(void) : target.Result?.Type ?? throw Error($"{name} 没有返回值");
            var inputBuffer = new object[inputs.Count];
            return new(resultType, e =>
            {
                var instance = frame(e);
                for (int i = 0; i < inputs.Count; i++)
                {
                    var (field, source) = inputs[i];
                    var value = Cast(field.Type, source.Read(e));
                    if (value is string text && text.Length > field.Capacity)
                        throw new InvalidOperationException($"{name}.{field.Name} STRING 超过 {field.Capacity} 字节");
                    inputBuffer[i] = value;
                }
                for (int i = 0; i < inputs.Count; i++) instance.Slots[inputs[i].field.Slot] = inputBuffer[i];
                if (target.Source.Kind == "IEC") EvaluateIec(operation, instance, e);
                else Execute(instance, e);
                foreach (var (field, dst) in outputs) dst.Set(e, instance.Slots[field.Slot]);
                return target.Result == null ? false : instance.Slots[target.Result.Slot];
            });
        }

        private Expr? BuiltIn(string name, List<Argument> args)
        {
            if (ExtraCall(name,args) is { } extra) return extra;
            void Count(int min, int max)
            {
                if (args.Count < min || args.Count > max) throw Error($"{name} 参数数量不正确");
            }
            Expr[] Inputs(params string[] names)
            {
                Count(names.Length, names.Length);
                var v = new Expr[names.Length];
                for (int i = 0; i < names.Length; i++)
                {
                    var a = args[i];
                    int j = a.Name == "" ? i : Array.FindIndex(names, n => Names.Equals(n, a.Name));
                    if (j < 0 || v[j] != null || a.Output) throw Error($"{name} 输入参数无效 {a.Name}");
                    v[j] = a.Value;
                }
                return v;
            }
            void Numbers(Expr[] v)
            {
                if (v.Any(x => !Numeric(x.Type))) throw Error($"{name} 需要数值");
            }
            if (name == "MOVE")
            {
                if (args.Count == 1) return Inputs("IN")[0];
                Count(2, 2);
                var src = args.FirstOrDefault(a => !a.Output && a.Name.ToUpperInvariant() is "" or "IN")?.Value;
                var dst = args.FirstOrDefault(a => a.Output && a.Name.ToUpperInvariant() is "OUT" or "OUT1")?.Value;
                if (src == null || dst == null) throw Error("请使用 MOVE(IN := 数据, OUT => 目标)");
                VerifyAssignment(dst, src.Type);
                return new(typeof(void), e => { dst.Set(e, src.Read(e)); return false; });
            }
            if (name is "MIN" or "MAX" or "LIMIT")
            {
                Count(2, 256);
                Expr[] vs = name == "LIMIT" ? Inputs("MN","IN","MX") :
                    Inputs(Enumerable.Range(1, args.Count).Select(n => "IN" + n).ToArray());
                Numbers(vs);
                var type = vs.Select(v => v.Type).Aggregate(Common);
                return new(type, e =>
                {
                    object value = vs[0].Read(e);
                    for (int i = 1; i < vs.Length; i++)
                    {
                        object other = vs[i].Read(e);
                        bool higher = name == "MAX" || name == "LIMIT" && i == 1;
                        if (higher ? Compare(other, value) > 0 : Compare(other, value) < 0) value = other;
                    }
                    return Cast(type, value);
                });
            }
            if (name is "SHL" or "SHR" or "ROL" or "ROR")
            {
                var vs = Inputs("IN","N");
                if (!Integral(vs[0].Type) || !Integral(vs[1].Type)) throw Error($"{name} 需要整数");
                var type = vs[0].Type;
                int width = Width(type);
                return new(type, e =>
                {
                    ulong bits = Bits(vs[0].Read(e)) & (ulong.MaxValue >> (64 - width));
                    int n = Convert.ToInt32(vs[1].Read(e), Inv);
                    if (n < 0) throw new InvalidOperationException("移位量不能为负");
                    if (name is "ROL" or "ROR") n %= width;
                    ulong result = n >= width ? 0 : n == 0 ? bits : name switch
                    {
                        "SHL" => bits << n, "SHR" => bits >> n, "ROL" => bits << n | bits >> (width - n),
                        _ => bits >> n | bits << (width - n)
                    };
                    return FromBits(type, result);
                });
            }
            if (name == "SEL")
            {
                var vs = Inputs("G", "IN0", "IN1");
                if (vs[0].Type != typeof(bool) || !Accepts(vs[1].Type, vs[2].Type)) throw Error("SEL 类型不匹配");
                Type t = vs[1].Type == vs[2].Type ? vs[1].Type : Common(vs[1].Type, vs[2].Type);
                return new(t, e => Cast(t, vs[(bool)vs[0].Read(e) ? 2 : 1].Read(e)));
            }
            if (name is "ABS" or "SQRT" or "SIN" or "COS" or "TAN" or "EXP" or "LN" or "ROUND" or "TRUNC" or "FLOOR" or "CEIL")
            {
                var vs = Inputs("IN");
                Numbers(vs);
                var v = vs[0];
                if (name == "ABS")
                    return new(v.Type, e => Real(v.Type) ? Cast(v.Type, Math.Abs(Convert.ToDouble(v.Read(e), Inv)))
                        : Cast(v.Type, Math.Abs(Convert.ToDecimal(v.Read(e), Inv))));
                var t = name is "ROUND" or "TRUNC" or "FLOOR" or "CEIL" ? typeof(int) : v.Type == typeof(double) ? typeof(double) : typeof(float);
                return new(t, e =>
                {
                    double x = Convert.ToDouble(v.Read(e), Inv);
                    return Cast(t, name switch
                    {
                        "SQRT" => Math.Sqrt(x), "SIN" => Math.Sin(x), "COS" => Math.Cos(x), "TAN" => Math.Tan(x),
                        "EXP" => Math.Exp(x), "LN" => Math.Log(x), "ROUND" => Math.Round(x), "TRUNC" => Math.Truncate(x),
                        "FLOOR" => Math.Floor(x), _ => Math.Ceiling(x)
                    });
                });
            }
            int sep = name.IndexOf("_TO_", StringComparison.Ordinal);
            if (sep > 0)
            {
                Type t = DataType(name[(sep+4)..]);
                Type input = DataType(name[..sep]);
                var v = Inputs("IN")[0];
                if (!Accepts(input, v.Type) || t == typeof(string) || v.Type == typeof(string))
                    throw Error($"不支持的类型转换 {name}");
                if (name == "WORD_TO_INT")
                    return new(t, e => unchecked((short)(ushort)Cast(input, v.Read(e))));
                return new(t, e => Cast(t, Cast(input, v.Read(e))));
            }
            return null;
        }
    }
}
