namespace IPC.Plc.Runtime;

public sealed partial class LogicProgram
{
    private static string IecName(string type) => type.Trim().ToUpperInvariant() switch
    {
        "TON_TIME" => "TON", "TOF_TIME" => "TOF", "TP_TIME" => "TP", "TONR_TIME" => "TONR",
        "CTU_INT" => "CTU", "CTD_INT" => "CTD", "CTUD_INT" => "CTUD",
        "IEC_TIMER" => "IEC_TIMER", "IEC_COUNTER" => "IEC_COUNTER",
        "TON" or "TOF" or "TP" or "TONR" or "CTU" or "CTD" or "CTUD" or "R_TRIG" or "F_TRIG" or "SR" or "RS"
            => type.Trim().ToUpperInvariant(),
        _ => ""
    };

    private static Block? IecBlock(string type)
    {
        string name = IecName(type);
        if (name.Length == 0) return null;
        var block = new Block(new() { Name = name, Kind = "IEC" });
        void Pin(string pin, bool output = false, bool integer = false)
        {
            Type t = integer ? typeof(int) : typeof(bool);
            block.Add(pin, output ? "Output" : "Input", t, Default(t));
        }
        if (name is "TON" or "TP" or "TOF" or "TONR" or "IEC_TIMER")
        {
            Pin("IN"); Pin("PT", integer: true); Pin("Q", true); Pin("ET", true, true);
            if (name is "TONR" or "IEC_TIMER") Pin("R");
        }
        else if (name is "R_TRIG" or "F_TRIG") { Pin("CLK"); Pin("Q", true); }
        else if (name is "SR" or "RS")
        {
            Pin(name == "SR" ? "S" : "S1"); Pin(name == "SR" ? "R1" : "R"); Pin("Q1", true);
        }
        else
        {
            if (name != "CTD") { Pin("CU"); Pin("R"); }
            if (name != "CTU") { Pin("CD"); Pin("LD"); }
            Pin("PV", integer: true); Pin("CV", true, true);
            if (name is "CTUD" or "IEC_COUNTER") { Pin("QU", true); Pin("QD", true); }
            if (name != "CTUD") Pin("Q", true);
        }
        return block;
    }

    private static void EvaluateIec(string name, State state, Execution e)
    {
        var fields = state.Block.Fields;
        object[] slots = state.Slots;
        bool On(string key) => (bool)slots[fields[key].Slot];
        int Number(string key) => (int)slots[fields[key].Slot];
        void Set(string key, object value) => slots[fields[key].Slot] = value;
        if (name is "TON" or "TP" or "TOF" or "TONR")
        {
            bool input = On("IN");
            int preset = Math.Max(0, Number("PT"));
            int elapsed = (int)Math.Clamp(e.Now - state.Start, 0L, preset);
            bool q;
            switch (name)
            {
                case "TON":
                    if (!input || !state.Prev) { elapsed = 0; state.Start = e.Now; }
                    q = input && elapsed >= preset;
                    break;
                case "TOF":
                    if (input) { state.Active = false; elapsed = 0; }
                    else if (state.Prev) { state.Active = true; state.Start = e.Now; elapsed = 0; }
                    else if (!state.Active) elapsed = 0;
                    q = input || state.Active && elapsed < preset;
                    break;
                case "TP":
                    if (input && !state.Prev && !state.Active) { state.Start = e.Now; elapsed = 0; state.Active = true; }
                    if (elapsed >= preset) state.Active = false;
                    if (!state.Active) elapsed = input && state.Prev ? preset : 0;
                    q = state.Active;
                    break;
                default:
                    if (On("R")) { state.Active = false; elapsed = 0; }
                    else
                    {
                        if (!state.Active) elapsed = Math.Min(Number("ET"), preset);
                        if (input && !state.Active) state.Start = e.Now - elapsed;
                        state.Active = input;
                    }
                    q = !On("R") && elapsed >= preset;
                    break;
            }
            Set("Q", q); Set("ET", elapsed);
            state.Prev = input;
        }
        else if (name is "R_TRIG" or "F_TRIG")
        {
            bool clk = On("CLK");
            Set("Q", name == "R_TRIG" ? clk && !state.Prev : !clk && state.Prev);
            state.Prev = clk;
        }
        else if (name is "SR" or "RS")
        {
            Set("Q1", name == "SR" ? (On("Q1") || On("S")) && !On("R1") : On("S1") || On("Q1") && !On("R"));
        }
        else
        {
            bool up = name != "CTD" && On("CU"), down = name != "CTU" && On("CD");
            bool rise = up && !state.Prev, fall = down && !state.PrevDown;
            int preset = Number("PV"), count = Number("CV");
            if (preset is < short.MinValue or > short.MaxValue) throw new OverflowException("IEC 计数器预置值超出 INT 范围");
            if (name != "CTD" && On("R")) count = 0;
            else if (name != "CTU" && On("LD")) count = preset;
            else if (rise != fall)
            {
                if (rise && count < short.MaxValue) count++;
                if (fall && count > short.MinValue) count--;
            }
            if (name == "CTUD") { Set("QU", count >= preset); Set("QD", count <= 0); }
            else Set("Q", name == "CTU" ? count >= preset : count <= 0);
            Set("CV", count);
            state.Prev = up;
            state.PrevDown = down;
        }
    }
}
