namespace IPC.Plc.Runtime;

public sealed partial class LogicProgram
{
    private sealed partial class Parser(LogicProgram program, Block block)
    {
        private readonly List<Token> tokens = Lex(block.Source.Body, block.Label, block.Source.Line);
        private int pos, nesting, loops;
        private Token Current => tokens[pos];
        private bool Take(string value)
        {
            if (!Current.Is(value)) return false;
            pos++;
            return true;
        }
        private void Want(string value)
        {
            if (!Take(value)) throw Error($"需要 {value}，遇到 {Current}");
        }
        private string Location(int line) => $"{block.Label} 第 {line + Math.Max(0, block.Source.Line - 1)} 行";
        private FormatException Error(string message) => new($"{Location(Current.Line)}：{message}");
        private void Enter()
        {
            if (++nesting > 64) throw Error("表达式或语句嵌套过深");
        }

        public Op Parse()
        {
            try
            {
                program.tokensUsed += tokens.Count;
                if (program.tokensUsed > 1000000) throw Error("工程程序量超过编译上限");
                var op = Sequence();
                if (Current.Kind != Kind.End) throw Error($"不支持 {Current}");
                return op;
            }
            catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or InvalidCastException)
            {
                if (ex.Message.StartsWith(block.Label, StringComparison.Ordinal)) throw;
                throw Error(ex.Message);
            }
        }

        private Op Sequence(bool inCase = false)
        {
            Enter();
            var ops = new List<(int line, Op op)>();
            while (Current.Kind != Kind.End && !Current.Is("ELSE") && !Current.Is("ELSIF") &&
                   !Current.Is("END_IF") && !Current.Is("END_WHILE") && !Current.Is("END_FOR") &&
                   !Current.Is("END_CASE") && !Current.Is("UNTIL") && !Current.Is("END_REPEAT"))
            {
                if (inCase && (Current.Kind == Kind.Number || Current.Is("-") || Current.Is("TRUE") || Current.Is("FALSE") ||
                    tokens[pos+1].Is(":") || tokens[pos+1].Is(",") || tokens[pos+1].Is(".."))) break;
                if (Take(";")) continue;
                int line = Current.Line;
                ops.Add((line, Statement()));
                if (!Take(";") && Current.Kind != Kind.End) throw Error($"语句缺少分号，遇到 {Current}");
            }
            nesting--;
            return e =>
            {
                e.Enter();
                foreach (var (line, op) in ops)
                {
                    try
                    {
                        e.Step();
                        var f = op(e);
                        if (f != Flow.Next) { e.Leave(); return f; }
                    }
                    catch (Exception ex) when (ex is ArithmeticException or ArgumentException or InvalidOperationException or IndexOutOfRangeException or InvalidCastException)
                    {
                        string detail = ex switch
                        {
                            DivideByZeroException => "除数为零",
                            OverflowException => "算术溢出或类型转换超限",
                            _ => ex.Message
                        };
                        throw new InvalidDataException($"{Location(line)}：{detail}", ex);
                    }
                }
                e.Leave();
                return Flow.Next;
            };
        }

        private Op Statement()
        {
            if (Take("IF"))
            {
                var arms = new List<(Expr test, Op execute)>();
                do
                {
                    var test = Condition();
                    Want("THEN");
                    arms.Add((test, Sequence()));
                } while (Take("ELSIF"));
                var fallback = Take("ELSE") ? Sequence() : null;
                Want("END_IF");
                return e =>
                {
                    foreach (var (test, exec) in arms) if ((bool)test.Read(e)) return exec(e);
                    return fallback?.Invoke(e) ?? Flow.Next;
                };
            }
            if (Take("CASE")) return Case();
            if (Take("FOR")) return For();
            if (Current.Is("WHILE") || Current.Is("REPEAT"))
            {
                bool repeat = Take("REPEAT");
                Expr? condition = null;
                if (!repeat) { Want("WHILE"); condition = Condition(); Want("DO"); }
                loops++;
                var body = Sequence();
                loops--;
                if (repeat) { Want("UNTIL"); condition = Condition(); Take(";"); }
                Want(repeat ? "END_REPEAT" : "END_WHILE");
                return e =>
                {
                    while (repeat || (bool)condition!.Read(e))
                    {
                        e.Step();
                        Flow flow = body(e);
                        if (flow == Flow.Return) return flow;
                        if (flow == Flow.Break || repeat && (bool)condition!.Read(e)) break;
                    }
                    return Flow.Next;
                };
            }
            if (Take("RETURN")) return _ => Flow.Return;
            if (loops > 0 && Take("CONTINUE")) return _ => Flow.Continue;
            if (loops > 0 && Take("EXIT")) return _ => Flow.Break;
            var left = Reference(true);
            if (left.Type == typeof(void)) return e => { left.Read(e); return Flow.Next; };
            Want(":=");
            var right = Expression();
            VerifyAssignment(left, right.Type);
            return e => { left.Set(e, right.Read(e)); return Flow.Next; };
        }

        private Op Case()
        {
            var selector = Expression();
            if (!Integral(selector.Type) && selector.Type != typeof(bool)) throw Error("CASE 需要整数或 BOOL");
            Want("OF");
            var targets = new List<(object min, object max, Op body)>();
            object Label()
            {
                bool minus = Take("-");
                if (!minus && block.Fields.TryGetValue(Current.Text, out var field) && field.Scope == "Constant")
                {
                    pos++;
                    return Cast(selector.Type, field.Initial);
                }
                if (!(Current.Kind == Kind.Number || Current.Is("TRUE") || Current.Is("FALSE"))) throw Error("CASE 需要常量");
                return Cast(selector.Type, LiteralValue((minus ? "-" : "") + tokens[pos++].Text));
            }
            do
            {
                var labels = new List<(object, object)>();
                do
                {
                    var first = Label();
                    var last = Take("..") ? Label() : first;
                    if (Compare(first, last) > 0) throw Error("CASE 范围下限大于上限");
                    labels.Add((first, last));
                } while (Take(","));
                Want(":");
                var body = Sequence(true);
                foreach (var (min, max) in labels) targets.Add((min, max, body));
            } while (!Current.Is("ELSE") && !Current.Is("END_CASE"));
            var fallback = Take("ELSE") ? Sequence() : null;
            Want("END_CASE");
            return e =>
            {
                object key = selector.Read(e);
                foreach (var (min, max, body) in targets)
                {
                    e.Step();
                    if (Compare(key, min) >= 0 && Compare(key, max) <= 0) return body(e);
                }
                return fallback?.Invoke(e) ?? Flow.Next;
            };
        }

        private Op For()
        {
            var index = Reference(false);
            if (!index.Writable || !Integral(index.Type)) throw Error("FOR 需要可写的整数变量");
            Want(":=");
            var first = Expression();
            Want("TO");
            var last = Expression();
            var increment = Take("BY") ? Expression() : Expr.Literal(1);
            if (!Integral(first.Type) || !Integral(last.Type) || !Integral(increment.Type)) throw Error("FOR 起止和步长应为整数");
            Want("DO");
            loops++;
            var body = Sequence();
            loops--;
            Want("END_FOR");
            return e =>
            {
                var from = Convert.ToDecimal(first.Read(e), Inv);
                var to = Convert.ToDecimal(last.Read(e), Inv);
                var step = Convert.ToDecimal(increment.Read(e), Inv);
                if (step == 0) throw new InvalidOperationException("FOR 步长为零");
                index.Set(e, from);
                while (step > 0 ? from <= to : from >= to)
                {
                    e.Step();
                    var flow = body(e);
                    if (flow == Flow.Return) return flow;
                    if (flow == Flow.Break) break;
                    from += step;
                    index.Set(e, from);
                }
                return Flow.Next;
            };
        }

        private void VerifyAssignment(Expr dst, Type src)
        {
            if (!dst.Writable) throw Error("赋值目标不可写");
            if (!Accepts(dst.Type, src)) throw Error($"无法将 {src.Name} 赋给 {dst.Type.Name}");
        }

        private Expr Condition()
        {
            var v = Expression();
            if (v.Type != typeof(bool)) throw Error("条件表达式必须返回 BOOL");
            return v;
        }

        private static int Precedence(string op) => op switch
        {
            "OR" => 1, "XOR" => 2, "AND" => 3, "=" or "<>" or "<" or ">" or "<=" or ">=" => 4,
            "+" or "-" => 5, "*" or "/" or "MOD" => 6, "**" => 7, _ => 0
        };

        private Expr Expression(int min = 1)
        {
            Enter();
            var left = Primary();
            int count = 0;
            while (Current.Kind is Kind.Operator or Kind.Word)
            {
                string op = Current.Text == "&" ? "AND" : Current.Text.ToUpperInvariant();
                int power = Precedence(op);
                if (power < min) break;
                if (++count > 128) throw Error("表达式过长，请拆分");
                pos++;
                var right = Expression(power + 1);
                left = Binary(op, left, right);
            }
            nesting--;
            return left;
        }

        private Expr Binary(string op, Expr a, Expr b)
        {
            Type type;
            bool flags = a.Type == typeof(bool) && b.Type == typeof(bool);
            if (op is "AND" or "OR" or "XOR")
            {
                if (!flags && !(Integral(a.Type) && Integral(b.Type))) throw Error($"{op} 需要两个 BOOL 或两个整数");
                type = a.Type == b.Type ? a.Type : Common(a.Type, b.Type);
            }
            else if (Precedence(op) == 4)
            {
                if (!Accepts(a.Type, b.Type)) throw Error("比较操作数类型不匹配");
                type = typeof(bool);
            }
            else
            {
                if (!Numeric(a.Type) || !Numeric(b.Type)) throw Error("算术操作数必须是数值");
                type = op == "**" ? typeof(double) : Common(a.Type, b.Type);
                if (op == "MOD" && !Integral(type)) throw Error("MOD 需要整数");
            }
            return new(type, e => Calculate(op, type, a.Read(e), b.Read(e)));
        }

        private Expr Primary()
        {
            if (Take("("))
            {
                var x = Expression(); Want(")"); return x;
            }
            if (Current.Is("-") || Current.Is("+") || Current.Is("NOT"))
            {
                var op = tokens[pos++].Text.ToUpperInvariant();
                var v = Expression(8);
                if (op == "NOT")
                {
                    if (v.Type == typeof(bool)) return new(v.Type, e => !(bool)v.Read(e));
                    if (!Integral(v.Type)) throw Error("NOT 需要 BOOL 或整数");
                    return new(v.Type, e => FromBits(v.Type, ~Bits(v.Read(e))));
                }
                if (!Numeric(v.Type)) throw Error("一元 +/- 需要数值");
                return op == "+" ? v : Binary("-", Expr.Literal(0), v);
            }
            if (Take("TRUE")) return Expr.Literal(true);
            if (Take("FALSE")) return Expr.Literal(false);
            if (Current.Kind == Kind.Number) return Expr.Literal(LiteralValue(tokens[pos++].Text));
            if (Current.Kind == Kind.Text) return Expr.Literal(tokens[pos++].Text);
            var expr = Reference(false);
            if (expr.Type == typeof(void)) throw Error("调用没有返回值");
            return expr;
        }
    }
}
