using IPC.Plc.Runtime;

internal static class AliasChecks
{
    public static void Run()
    {
        var p = new PlcProject
        {
            Name = "M 区共享地址",
            Tags =
            [
                new() { Name="Clock_Byte", Address="MB0", Type="Byte", Initial="0" },
                new() { Name="Clock_2.5Hz", Address="M0.2", Type="Bool", Initial="0" },
                new() { Name="System_Byte", Address="MB1", Type="Byte", Initial="0" },
                new() { Name="FirstScan", Address="M1.0", Type="Bool", Initial="0" },
                new() { Name="AtStartup", Address="Q0.0", Type="Bool", Initial="0" },
                new() { Name="AtOB1", Address="Q0.1", Type="Bool", Initial="0" },
                new() { Name="RealValue", Address="MD100", Type="Float", Initial="0" },
                new() { Name="HighWord", Address="MW100", Type="UInt16", Initial="0" },
                new() { Name="HighCopy", Address="MW110", Type="UInt16", Initial="0" },
                new() { Name="SignBit", Address="M100.7", Type="Bool", Initial="0" }
            ],
            Blocks =
            [
                new() { Name="Startup", Kind="OB", Number=100, Body="AtStartup := FirstScan;" },
                new() { Name="Main", Kind="OB", Number=1, Body="""
                    AtOB1 := FirstScan;
                    IF FirstScan THEN
                        RealValue := 1.0;
                        HighCopy := HighWord;
                        HighWord := 16384;
                    END_IF;
                    """ }
            ]
        };

        void Reject(string reason)
        {
            try { ProjectFile.Validate(p); }
            catch (FormatException) { return; }
            throw new InvalidDataException(reason);
        }
        Reject("默认不得启用 M 区重叠");
        p.AllowMemoryAliases = true;
        p.SystemByte = p.ClockByte = 0;
        Reject("时钟与系统存储器不能共用 MB0");
        p.SystemByte = 1;
        p.Tags[0].Initial = "4";
        Reject("不能允许冲突的重叠初值");
        p.Tags[0].Initial = "0";
        ProjectFile.Validate(p);
        var cpu = LogicProgram.Compile(p);
        var values = p.Tags.Select(ProjectFile.InitialValue).ToArray();
        cpu.Scan(values,10,true);
        if (!values[4].Equals(false) || !values[5].Equals(true) || !values[2].Equals((byte)4)
            || !values[8].Equals((ushort)0x3F80) || !values[6].Equals(2f))
            throw new InvalidDataException("首扫时段或 MD100/MW100 扫描内双向同步有误");
        values[9] = true;
        cpu.Scan(values,190,false);
        if (!values[1].Equals(true) || !values[5].Equals(false) || !values[6].Equals(-2f))
            throw new InvalidDataException("2.5 Hz 时钟、首扫复位或 M100.7 外部写入有误");
        cpu.Scan(values,200,false);
        if (!values[1].Equals(false)) throw new InvalidDataException("时钟周期有误");
        cpu.Reset();
        cpu.Scan(values,10,true);
        if (!values[5].Equals(true) || !values[6].Equals(2f) || !values[0].Equals((byte)0))
            throw new InvalidDataException("复位后必须重新执行首扫并从零计时");
    }
}
