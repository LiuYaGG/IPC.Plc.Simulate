using Automatak.DNP3.Adapter;
using Automatak.DNP3.Interface;
using static Automatak.DNP3.Interface.CommandStatus;
namespace Sim;

sealed class Dnp : Protocol
{
    public override void Seed(Device d)
    {
        d.Add("Analog:0", "Double", "20.3");
        d.Add("Analog:12", "Double", "45.5");
        d.Add("Counter:0", "UInt32", "832");
        d.Add("Binary:0", "Bool", "True");
        d.Add("DoubleBitBinary:0", "UInt16", "2");
        d.Add("AnalogOutput:0", "Double", "32");
        d.Add("BinaryOutput:0", "Bool", "True");
    }
    class Handler(Device d) : ILogHandler, IChannelListener, ICommandHandler
    {
        public void Log(LogEntry e) => d.Log(e.message);
        public void OnStateChange(ChannelState s) => d.Log(s.ToString());
        public void Begin() { }
        public void End() { }
        public CommandStatus Select(ControlRelayOutputBlock c, ushort i) => Check("BinaryOutput", i);
        public CommandStatus Select(AnalogOutputInt16 c, ushort i) => Check("AnalogOutput", i);
        public CommandStatus Select(AnalogOutputInt32 c, ushort i) => Check("AnalogOutput", i);
        public CommandStatus Select(AnalogOutputFloat32 c, ushort i) => Check("AnalogOutput", i);
        public CommandStatus Select(AnalogOutputDouble64 c, ushort i) => Check("AnalogOutput", i);
        CommandStatus Check(string type, ushort i) => d.Find(type + ":" + i) == null ? OUT_OF_RANGE : SUCCESS;
        CommandStatus Set(ushort i, double value, IDatabase db)
        {
            if (Check("AnalogOutput", i) != SUCCESS) return OUT_OF_RANGE;
            d.Set("AnalogOutput:" + i, value.ToString(CultureInfo.InvariantCulture));
            db.Update(new AnalogOutputStatus(value, new Flags(1)), i, EventMode.Detect);
            return SUCCESS;
        }
        public CommandStatus Operate(AnalogOutputInt16 c, ushort i, IDatabase db, OperateType t) => Set(i, c.value, db);
        public CommandStatus Operate(AnalogOutputInt32 c, ushort i, IDatabase db, OperateType t) => Set(i, c.value, db);
        public CommandStatus Operate(AnalogOutputFloat32 c, ushort i, IDatabase db, OperateType t) => Set(i, c.value, db);
        public CommandStatus Operate(AnalogOutputDouble64 c, ushort i, IDatabase db, OperateType t) => Set(i, c.value, db);
        public CommandStatus Operate(ControlRelayOutputBlock c, ushort i, IDatabase db, OperateType t)
        {
            if (Select(c, i) != SUCCESS) return OUT_OF_RANGE;
            bool v = c.opType is OperationType.LATCH_ON or OperationType.PULSE_ON;
            d.Set("BinaryOutput:" + i, v.ToString());
            db.Update(new BinaryOutputStatus(v, new Flags(1)), i, EventMode.Detect);
            return SUCCESS;
        }
    }
    static readonly Lazy<bool> Runtime = new(() =>
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Dnp3Runtime");
        foreach (string file in new[] { "libcrypto-1_1-x64.dll", "libssl-1_1-x64.dll" })
        {
            var path = Path.Combine(folder, file);
            if (!File.Exists(path)) throw new FileNotFoundException("缺少 DNP3 组件 " + file + "，请检查 Dnp3Runtime 目录。");
            System.Runtime.InteropServices.NativeLibrary.Load(path);
        }
        return true;
    });

    public override Task RunAsync(Device d, CancellationToken ct)
    {
        _ = Runtime.Value;
        return RunOutstation(d, ct);
    }
    static async Task RunOutstation(Device d, CancellationToken ct)
    {
        var handler = new Handler(d);
        var manager = DNP3ManagerFactory.CreateManager(1, handler);
        try
        {
            var channel = manager.AddTCPServer("sim", LogLevels.NORMAL, ServerAcceptMode.CloseNew, new(d.Host, (ushort)d.Port), handler);
            if (channel == null) throw new IOException("DNP3 监听失败");
            var cfg = new OutstationStackConfig { databaseTemplate = new DatabaseTemplate(checked((ushort)(1 + d.Points.Max(p => int.Parse(p.Address.Split(':')[1]))))) };
            cfg.link.localAddr = (ushort)d.Station;
            cfg.link.remoteAddr = ushort.Parse(d.Parameter);
            cfg.outstation.buffer = new EventBufferConfig(128);
            cfg.outstation.config.allowUnsolicited = true;
            var station = channel.AddOutstation("PLC", handler, DefaultOutstationApplication.Instance, cfg);
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(d.Interval));
            bool started = false;
            do
            {
                var changes = new ChangeSet();
                lock (d.Sync) foreach (var p in d.Points)
                {
                    var a = p.Address.Split(':');
                    ushort i = ushort.Parse(a[1]);
                    var flags = new Flags(1);
                    switch (a[0])
                    {
                        case "Binary": changes.Update(new Binary(Codec.True(p.Value), flags), i, EventMode.Detect); break;
                        case "DoubleBitBinary": changes.Update(new DoubleBitBinary((DoubleBit)byte.Parse(p.Value), flags), i, EventMode.Detect); break;
                        case "Analog": changes.Update(new Analog(double.Parse(p.Value, CultureInfo.InvariantCulture), flags), i, EventMode.Detect); break;
                        case "Counter": changes.Update(new Counter(uint.Parse(p.Value), flags), i, EventMode.Detect); break;
                        case "BinaryOutput": changes.Update(new BinaryOutputStatus(Codec.True(p.Value), flags), i, EventMode.Detect); break;
                        case "AnalogOutput": changes.Update(new AnalogOutputStatus(double.Parse(p.Value, CultureInfo.InvariantCulture), flags), i, EventMode.Detect); break;
                        default: throw new FormatException("不支持的 DNP3 组");
                    }
                }
                station.Load(changes);
                if (!started) { station.Enable(); started = true; }
            } while (await timer.WaitForNextTickAsync(ct));
        }
        finally { manager.Shutdown(); }
    }
}
