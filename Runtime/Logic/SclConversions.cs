using System.Globalization;
using System.Text;

namespace IPC.Plc.Runtime;

public sealed partial class LogicProgram
{
    private sealed partial class Parser
    {
        private Expr? ExtraCall(string name,List<Argument> args)
        {
            if (name == "__IPC_S_MOVE")
            {
                if (args.Count != 2 || args.Any(a => a.Output || a.Name != "" || a.Value.Type != typeof(string))
                    || !args[1].Value.Writable)
                    throw Error("S_MOVE 需要 STRING 输入和可写的 STRING 输出");
                var source = args[0].Value;
                var target = args[1].Value;
                return new(typeof(bool), e =>
                {
                    string value = (string)source.Read(e);
                    bool fits = value.Length <= target.Capacity;
                    target.Set(e, fits ? value : value[..target.Capacity]);
                    return fits;
                });
            }
            if(name is not ("__IPC_STRG_VAL_REAL" or "__IPC_CHARS_TO_STRG")) return null;
            if(args.Count!=4 || args.Any(a=>a.Output || a.Name!="") || !args[3].Value.Writable
                || !Integral(args[1].Value.Type) || !Integral(args[2].Value.Type))
                throw Error($"{name} 需要输入、两个整数参数和可写的输出变量");
            Expr input=args[0].Value, arg1=args[1].Value, arg2=args[2].Value, dest=args[3].Value;
            if(name=="__IPC_CHARS_TO_STRG")
            {
                var bytes=ArrayElements(input);
                if(bytes.Length==0 || bytes[0].Type!=typeof(byte) || arrayBindings[input].Low!=0 || dest.Type!=typeof(string))
                    throw Error("Chars_TO_Strg 需要从零开始的 BYTE 数组和 STRING 输出");
                var text=new StringBuilder();
                return new(typeof(bool),e=>
                {
                    long offset=Convert.ToInt64(arg1.Read(e),Inv), count=Convert.ToInt64(arg2.Read(e),Inv);
                    if(offset<0 || offset>=bytes.Length || count<0 || count>bytes.Length-offset) return false;
                    int last=count==0?bytes.Length:(int)(offset+count);
                    text.Clear();
                    bool ok=true;
                    for(int i=(int)offset;i<last;i++)
                    {
                        byte ch=(byte)bytes[i].Read(e);
                        if(ch==0) break;
                        if(ch>127 || text.Length>=dest.Capacity){ ok=false; break; }
                        text.Append((char)ch);
                    }
                    dest.Set(e,text.ToString());
                    return ok;
                });
            }
            if(input.Type!=typeof(string) || dest.Type!=typeof(float)) throw Error("STRG_VAL 需要 STRING 输入和 REAL 输出");
            return new(typeof(bool),e=>
            {
                string source=(string)input.Read(e);
                long format=Convert.ToInt64(arg1.Read(e),Inv), start=Convert.ToInt64(arg2.Read(e),Inv);
                if(start<1 || start>source.Length || format is not (0 or 1)) return false;
                var span=source.AsSpan((int)start-1).TrimStart();
                int len=0;
                while(len<span.Length && (char.IsAsciiDigit(span[len]) || "+-.,eE".Contains(span[len]))) len++;
                var number=span[..len];
                var locale=format==0 ? Inv : CultureInfo.GetCultureInfo("de-DE");
                if(!float.TryParse(number,NumberStyles.Float|NumberStyles.AllowThousands,locale,out float value)
                    || !float.IsFinite(value)) return false;
                dest.Set(e,value);
                return true;
            });
        }
    }
}
