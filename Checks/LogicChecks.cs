using IPC.Plc.Runtime;

internal static class LogicChecks
{
    private static void Expect(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException("SCL · " + message);
    }

    public static void Run()
    {
        AliasChecks.Run();
        var main = new PlcBlock
        {
            Kind = "OB", Number = 1, Name = "Main", Line = 100, Source = "test.scl",
            Locals = [new() { Name = "MaxValue", Type = "DInt", Scope = "Constant", Initial = "10" }],
            Body = """
                "Left"(Start := %I0.0, Done => %Q0.0);
                "Right"(Start := NOT %I0.0);
                "数据".结果 := "Scale"(A := "Left".Count, B := "MaxValue") + "Right".Count;
                """
        };
        var project = new PlcProject
        {
            Name = "逻辑单元测试",
            Tags =
            [
                new() { Name = "Start", Address = "I0.0", Type = "Bool", Initial = "true" },
                new() { Name = "Done", Address = "Q0.0", Type = "Bool", Initial = "false" },
                new() { Name = "数据.结果", Address = "DB1.DBD0", Type = "Int32", Initial = "0" },
                new() { Name = "数据.A[1]", Address = "DB1.DBD4", Type = "Int32", Initial = "0" },
                new() { Name = "数据.A[2]", Address = "DB1.DBD8", Type = "Int32", Initial = "0" }
            ],
            Blocks =
            [
                main,
                new()
                {
                    Name = "Startup", Kind = "OB", Number = 100,
                    Locals = [new() { Name = "i", Type = "Int", Scope = "Temp" }],
                    Body = "FOR #i := 1 TO 2 DO 数据.A[#i] := 数据.A[#i] + #i * #i; END_FOR;"
                },
                new()
                {
                    Name = "Scale", Kind = "FC", ReturnType = "DInt",
                    Locals =
                    [
                        new() { Name = "A", Type = "DInt", Scope = "Input" },
                        new() { Name = "B", Type = "DInt", Scope = "Input" }
                    ],
                    Body = "#Scale := #A * #B;"
                },
                new()
                {
                    Name = "Drive", Kind = "FB",
                    Locals =
                    [
                        new() { Name = "Start", Type = "Bool", Scope = "Input" },
                        new() { Name = "Done", Type = "Bool", Scope = "Output" },
                        new() { Name = "Count", Type = "DInt", Scope = "Static" },
                        new() { Name = "Timer", Type = "TON_TIME", Scope = "Static" },
                        new() { Name = "Rising", Type = "R_TRIG", Scope = "Static" }
                    ],
                    Body = """
                        #Timer.TON(IN := #Start, PT := T#30ms, Q => #Done);
                        #Rising(CLK := #Timer.Q);
                        IF #Rising.Q THEN #Count := #Count + 1; END_IF;
                        """
                }
            ],
            Instances =
            [
                new() { Name = "Left", Block = "Drive", Initials = new() { ["Count"] = "3" } },
                new() { Name = "Right", Block = "Drive" },
                new() { Name = "Counter", Block = "IEC_COUNTER" }
            ]
        };
        ProjectFile.Validate(project);
        var cpu = LogicProgram.Compile(project);
        object[] v = project.Tags.Select(ProjectFile.InitialValue).ToArray();
        cpu.Scan(v, 10, true);
        cpu.Scan(v, 29, false);
        Expect(v.SequenceEqual(new object[] {true, false, 30, 1, 4}), "启动块、动态数组、FC 和实例初始值");
        cpu.Scan(v, 1, false);
        cpu.Scan(v, 30, false);
        Expect(v[1].Equals(true) && v[2].Equals(40), "计时器应按毫秒计时且上升沿只触发一次");
        v[0] = false;
        cpu.Scan(v, 10, false);
        cpu.Scan(v, 30, false);
        Expect(v[1].Equals(false) && v[2].Equals(41), "两个 FB 实例需要独立计时");
        cpu.Reset();
        cpu.Scan(v, 10, true);
        Expect(v[2].Equals(30), "复位需恢复全部实例状态");

        main.Body = "Counter.CTU(CU:=Start, R:=FALSE, PV:=2, CV=>数据.结果, Q=>Done);";
        cpu = LogicProgram.Compile(project);
        foreach (bool start in new[] { true, true, false, true })
        {
            v[0] = start;
            cpu.Scan(v, 10, false);
        }
        Expect(v[1].Equals(true) && v[2].Equals(2), "CTU 应按上升沿计数");

        void Reject(string source, bool duringScan)
        {
            main.Body = source;
            try
            {
                var invalid = LogicProgram.Compile(project);
                if (duringScan) invalid.Scan(v, 10, false);
            }
            catch (FormatException) when (!duringScan) { return; }
            catch (InvalidDataException) when (duringScan) { return; }
            throw new Exception($"SCL 未拒绝 {source}");
        }
        Reject("UnknownInstruction();", false);
        Reject("Done := 42;", false);
        Reject("\"MaxValue\" := 3;", false);
        Reject("Done := " + new string('(', 1000) + "true" + new string(')', 1000) + ";", false);
        Reject("WHILE TRUE DO END_WHILE;", true);
        Reject("数据.结果 := 3 / 0;", true);
        Reject("数据.结果 := 数据.A[1 + 2];", true);
        var terms = string.Join("+", Enumerable.Repeat("1", 100));
        Reject($"数据.结果 := ({terms}) + {terms};", true);
        project.Blocks[2].Body = "#Scale := \"Scale\"(A:=#A, B:=#B);";
        Reject("RETURN;", false);
    }
}
