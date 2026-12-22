using System.Globalization;
using System.Text;

namespace IPC.Plc.Runtime;

public sealed partial class LogicProgram
{
    private enum Kind { Word, Quoted, Local, Address, Number, Text, Operator, End }
    private readonly record struct Token(Kind Kind, string Text, int Line)
    {
        internal bool Is(string symbol) => Kind is Kind.Word or Kind.Operator &&
            Text.Equals(symbol, StringComparison.OrdinalIgnoreCase);
        public override string ToString() => Kind == Kind.End ? "程序结尾" : Text;
    }

    private static List<Token> Lex(string source, string block, int firstLine = 1)
    {
        int i = 0, line = 1, regions = 0;
        var tokens = new List<Token>();
        char CharAt(int n) => n < source.Length ? source[n] : '\0';
        FormatException Error(string reason) => new($"{block} 第 {line + Math.Max(0, firstLine - 1)} 行：{reason}");
        static bool Start(char c) => char.IsLetter(c) || c == '_';
        static bool Name(char c) => char.IsLetterOrDigit(c) || c == '_';
        while (i < source.Length)
        {
            if (tokens.Count >= 100000) throw Error("程序块过长");
            int start = i, startLine = line;
            char c = source[i++], next = CharAt(i);
            if (c == '\n') { line++; continue; }
            if (char.IsWhiteSpace(c)) continue;
            if (c == '/' && next == '/')
            {
                while (i < source.Length && CharAt(i) != '\n') i++;
                continue;
            }
            if (c is '(' or '/' && next == '*')
            {
                char end = c == '(' ? ')' : '/';
                i++;
                int depth = 1;
                while (depth > 0 && i < source.Length)
                {
                    char d = source[i++];
                    if (d == '\n') line++;
                    else if (d == '*' && CharAt(i) == end) { depth--; i++; }
                    else if (d == c && CharAt(i) == '*') { depth++; i++; }
                }
                if (depth != 0) throw Error("多行注释未闭合");
                continue;
            }
            bool quotedLocal = c == '#' && next == '"';
            if (quotedLocal) c = source[i++];
            if (c is '"' or '\'')
            {
                var b = new StringBuilder();
                bool closed = false;
                while (i < source.Length)
                {
                    char d = source[i++];
                    if (d == '\n') throw Error("引号未闭合");
                    if (d == c)
                    {
                        if (CharAt(i) == c) { b.Append(d); i++; continue; }
                        closed = true;
                        break;
                    }
                    if (d == '$' && c == '\'' && i < source.Length)
                    {
                        d = char.ToUpperInvariant(source[i++]);
                        if (Uri.IsHexDigit(d) && Uri.IsHexDigit(CharAt(i)))
                        {
                            d = (char)int.Parse(source.AsSpan(i - 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                            i++;
                        }
                        else d = d switch
                        {
                            '$' or '\'' => d, 'T' => '\t', 'R' => '\r', 'L' or 'N' => '\n',
                            _ => throw Error("字符串中有无法识别的转义")
                        };
                    }
                    b.Append(d);
                }
                if (!closed) throw Error("引号未闭合");
                if (c == '"' && b.Length == 0) throw Error("符号名为空");
                if (b.Length > (c == '"' ? 512 : 254)) throw Error("符号名或字符串过长");
                tokens.Add(new(quotedLocal ? Kind.Local : c == '"' ? Kind.Quoted : Kind.Text, b.ToString(), startLine));
                continue;
            }
            Kind kind;
            if (c == '%')
            {
                kind = Kind.Address;
                start++;
                while (Name(CharAt(i)) || CharAt(i) == '.' && CharAt(i + 1) != '.') i++;
                if (i == start) throw Error("绝对地址为空");
            }
            else if (c == '#' || Start(c) || char.IsAsciiDigit(c))
            {
                bool numeric = char.IsAsciiDigit(c);
                kind = numeric ? Kind.Number : c == '#' ? Kind.Local : Kind.Word;
                if (c == '#')
                {
                    start++;
                    if (!Start(next)) throw Error("局部变量名无效");
                }
                if (numeric) while (char.IsAsciiDigit(CharAt(i)) || CharAt(i) == '_') i++;
                else while (Name(CharAt(i))) i++;
                if (kind == Kind.Word && source.AsSpan(start, i - start).Equals("REGION", StringComparison.OrdinalIgnoreCase))
                {
                    regions++;
                    while (i < source.Length && CharAt(i) != '\n') i++;
                    continue;
                }
                if (kind == Kind.Word && source.AsSpan(start, i - start).Equals("END_REGION", StringComparison.OrdinalIgnoreCase))
                {
                    if (--regions < 0) throw Error("END_REGION 缺少 REGION");
                    continue;
                }
                if (CharAt(i) == '#' && c != '#')
                {
                    var type = source.AsSpan(start, i-start);
                    kind = Kind.Number;
                    i++;
                    if (CharAt(i) == '\'' && type.Equals("STRING", StringComparison.OrdinalIgnoreCase)) continue;
                    if (CharAt(i) is '-' or '+') i++;
                    while (Name(CharAt(i)) || CharAt(i) == '#' || CharAt(i) == '.' && CharAt(i+1) != '.') i++;
                    if ((type.Equals("REAL", StringComparison.OrdinalIgnoreCase) ||
                         type.Equals("LREAL", StringComparison.OrdinalIgnoreCase)) &&
                        source[i-1] is 'E' or 'e' && CharAt(i) is '+' or '-')
                    {
                        i++;
                        while (char.IsAsciiDigit(CharAt(i)) || CharAt(i) == '_') i++;
                    }
                }
                else if (numeric)
                {
                    if (CharAt(i) == '.' && CharAt(i + 1) != '.')
                    {
                        i++;
                        while (char.IsAsciiDigit(CharAt(i)) || CharAt(i) == '_') i++;
                    }
                    if (CharAt(i) is 'e' or 'E')
                    {
                        i++;
                        if (CharAt(i) is '+' or '-') i++;
                        while (char.IsAsciiDigit(CharAt(i)) || CharAt(i) == '_') i++;
                    }
                }
            }
            else
            {
                kind = Kind.Operator;
                if ((c, next) is (':', '=') or ('=', '>') or ('<', '=') or ('>', '=') or ('<', '>') or ('.', '.') or ('*', '*')) i++;
                else if (!"()[]+-*/<>=:;,.&".Contains(c)) throw Error($"不支持字符 {c}");
            }
            if (i - start > 512) throw Error("标识符或字面量过长");
            tokens.Add(new(kind, source[start..i], startLine));
        }
        if (regions != 0) throw Error("REGION 缺少 END_REGION");
        tokens.Add(new(Kind.End, "", line));
        return tokens;
    }
}
