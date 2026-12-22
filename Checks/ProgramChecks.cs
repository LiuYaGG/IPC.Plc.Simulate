using IPC.Plc.Communication.Core;
using IPC.Plc.Communication.SiemensS7;
using IPC.Plc.Runtime;
using Sim;
using T=IPC.Plc.Communication.Core.PlcDataType;

internal static class ProgramChecks
{
    static void Check(bool condition,string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    public static async Task RunAsync()
    {
        LogicChecks.Run();
        await using var lab=Lab.Create(4);
        var d=lab.Device;
        d.Host="127.0.0.1"; d.Port=0;
        string folder=Path.Combine(AppContext.BaseDirectory,"Samples");
        var file=Path.Combine(folder,"Motor.ipcsim");
        lab.LoadProgram(file);
        var cpu=lab.Cpu!;
        var bad=ProjectFile.Read(file);
        bad.Blocks.Single(b=>b.Number==1 && b.Kind=="OB").Body="Nonexistent();";
        try { lab.LoadProgram(bad); throw new Exception("错误工程未拒绝"); } catch(FormatException) { }
        Check(lab.Cpu==cpu,"错误导入影响已加载的程序");
        await lab.StartAsync();
        using (var client=Connect(d.Port))
        {
            void Expect(string address,T type,object expected)
            {
                var value=client.Read(address,type,1,0).Value;
                Check(Equals(expected,value),$"{address} 预期 {expected} 实际 {value}");
            }
            client.Write("DB10.DBX0.0",T.Bool,"true",0);
            for (int i=0;i<20;i++) cpu.Step();
            Expect("DB10.DBX30.0",T.Bool,true);
            Expect("DB10.DBX0.2",T.Bool,false);
            cpu.Step();
            Expect("DB10.DBX0.2",T.Bool,true);
            Expect("DB10.DBD2",T.Float,0.5f);
            Expect("DB10.DBD14",T.Int32,1);
            for (int i=0;i<14;i++) cpu.Step();
            Expect("DB10.DBD2",T.Float,7.5f);
            Expect("DB10.DBD26",T.Float,6.5f);
            client.Write("DB10.DBD10",T.Float,"90",0);
            cpu.Step();
            Expect("DB10.DBX0.3",T.Bool,true);
            Expect("DB10.DBX0.2",T.Bool,false);
            Expect("DB10.DBD2",T.Float,0f);
            cpu.Reset();
            Expect("DB10.DBD14",T.Int32,0);
            Expect("DB10.DBD10",T.Float,20f);
            cpu.Run();
            client.Write("DB10.DBX0.0",T.Bool,"true",0);
            for(int n=0;n<120 && !Equals(client.Read("DB10.DBX0.2",T.Bool,1,0).Value,true);n++) await Task.Delay(20);
            Expect("DB10.DBX0.2",T.Bool,true);
            Expect("DB10.DBD14",T.Int32,1);
            cpu.Stop();
            long scans=cpu.ScanCount;
            await Task.Delay(50);
            Expect("DB10.DBX0.2",T.Bool,true);
            Check(scans==cpu.ScanCount && scans>1,"STOP 未停止扫描");
        }
        await lab.StopAsync();
        lab.LoadProgram(Path.Combine(folder,"Conveyor.ipcsim"));
        d.Port=0;
        await lab.StartAsync();
        using (var client=Connect(d.Port))
        {
            client.Write("I0.0",T.Bool,"true",0);
            lab.Cpu!.Step();
            client.Write("I0.0",T.Bool,"false",0);
            lab.Cpu.Step();
            Check(Equals(client.Read("Q0.0",T.Bool,1,0).Value,true),"自保持错误");
            client.Write("I0.2",T.Bool,"true",0);
            lab.Cpu.Step();
            Check(Equals(client.Read("Q0.0",T.Bool,1,0).Value,false),"故障联锁错误");
            Check(Equals(client.Read("DB10.DBD0",T.Int32,1,0).Value,2),"计数错误");
        }
        await lab.StopAsync();
        var p=ProjectFile.Read(file);
        p.Blocks.Single(b=>b.Kind=="OB" && b.Number==1).Body="WHILE TRUE DO END_WHILE;";
        lab.LoadProgram(p);
        try { lab.Cpu!.Step(); throw new Exception("循环超限应当停机"); } catch(InvalidOperationException) { }
        lab.Refresh();
        Check(lab.Cpu!.Fault!=null && !lab.Cpu.Running && d.Get("DB10.DBX30.0")=="False","超限未回滚");
    }

    static IPlcClient Connect(int port)
    {
        var client=new S7Client(new PlcConnectionOptions{Host="127.0.0.1",Port=port,TimeoutMilliseconds=2500,Transport=NetworkTransport.Tcp});
        client.Connect();
        return client;
    }
}
