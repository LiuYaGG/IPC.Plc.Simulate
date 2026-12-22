using IPC.Plc.Runtime;
using System.Diagnostics;

namespace Sim;

public sealed partial class Lab
{
    public S7Cpu? Cpu { get; private set; }

    public void LoadProgram(string file) => LoadProgram(ProjectFile.Read(file));

    public void LoadProgram(PlcProject project)
    {
        if (Device.Index != 4 || project.Target != "Siemens.S7") throw new InvalidOperationException("当前运行时仅支持西门子 S7");
        if (Running) throw new InvalidOperationException("请先停止设备再加载程序");
        ProjectFile.Validate(project);
        var cpu = new S7Cpu(Device, project);
        var points = project.Tags.Select(t => new PointValue
        {
            Address = t.Address, Type = t.Type, Value = t.Initial, Length = t.Type == "String" ? t.Capacity : 0
        });
        ReplaceCore(points, cpu);
        Hold = false;
        Device.Log($"已加载 {cpu.Name} · {cpu.CycleMs} ms · STOP，启动设备后点击 RUN");
    }
}

// Every program owns its own scan loop. Only snapshot and commit hold Device.Sync.
// Incoming writes overlapping a pending result take precedence until the next scan.
public sealed class S7Cpu
{
    private readonly Device device;
    private readonly IPlcProgram logic;
    private readonly object gate = new();
    private Image memory = null!;
    private readonly PlcTag[] tags;
    private readonly S7Location[] locations;
    private readonly object[] initial, input, values;
    private readonly bool markerAliases;
    private readonly Dictionary<string, PlcTag> byAddress;
    private readonly Dictionary<int,int> dbBits = new();
    private readonly List<(int Area,int Start,int End)> writes = [];
    private bool scanning, first=true;
    private volatile bool running;
    private long count, overruns, previousTime;
    private double lastMs;
    private volatile string? fault;

    public string Name { get; }
    public int CycleMs { get; }
    public string CpuType { get; }
    public bool Running => running;
    public long ScanCount => Interlocked.Read(ref count);
    public long Overruns => Interlocked.Read(ref overruns);
    public double LastMs => Volatile.Read(ref lastMs);
    public string? Fault => fault;
    public string Symbol(string address) => byAddress.GetValueOrDefault(address)?.Name ?? "";
    internal int StringCapacity(string address) => byAddress[address].Capacity;
    internal bool InRange(int area, int endBit) => area < 0 || endBit <= dbBits.GetValueOrDefault(area);

    internal S7Cpu(Device device, PlcProject project)
    {
        this.device=device;
        Name=project.Name; CpuType=project.Cpu; CycleMs=project.CycleMs;
        tags=project.Tags.ToArray();
        markerAliases=project.AllowMemoryAliases;
        logic=PlcTargets.Resolve(project).Compile(project);
        locations=tags.Select(S7Location.Parse).ToArray();
        byAddress=tags.ToDictionary(t => t.Address,StringComparer.OrdinalIgnoreCase);
        initial=tags.Select(ProjectFile.InitialValue).ToArray();
        input=new object[tags.Length]; values=new object[tags.Length];
        foreach (var a in locations)
            dbBits[a.Area]=Math.Max(dbBits.GetValueOrDefault(a.Area),(a.Bit+a.Width+15)&~15);
    }

    internal void Bind(Image image) => memory=image;
    internal void Written(int area, int bit, int length)
    {
        if (scanning) writes.Add((area,bit,bit+length));
    }

    public void Run()
    {
        lock(gate)
        {
            if (fault != null) throw new InvalidOperationException("请复位后再运行：" + fault);
            if (running) return;
            previousTime=0;
            running=true;
            device.Log("PLC · RUN");
        }
    }
    public void Stop()
    {
        lock(gate)
        {
            if (running) device.Log("PLC · STOP，保留内存与实例状态");
            running=false;
        }
    }
    public void Reset()
    {
        lock(gate)
        {
            running=false;
            lock(device.Sync)
            {
                memory.Clear();
                for (int i=0;i<tags.Length;i++) Write(i,initial[i]);
                logic.Reset();
                first=true; count=overruns=0; fault=null; lastMs=0;
            }
            device.Log("PLC · 已恢复初始值与实例状态");
        }
    }
    public void Step()
    {
        lock(gate)
        {
            if (running || fault!=null) throw new InvalidOperationException("请先 STOP 或复位故障");
            Scan(CycleMs);
            if (fault!=null) throw new InvalidOperationException(fault);
        }
    }

    internal async Task LoopAsync(CancellationToken ct)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(CycleMs));
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            if (!running) continue;
            lock(gate)
            {
                if (!running || ct.IsCancellationRequested) continue;
                long now=Environment.TickCount64;
                int elapsed=previousTime==0 ? CycleMs : (int)Math.Clamp(now-previousTime,0,int.MaxValue);
                previousTime=now;
                Scan(elapsed);
            }
        }
    }

    private void Scan(int elapsed)
    {
        long began=Stopwatch.GetTimestamp();
        try
        {
            lock(device.Sync)
            {
                for (int i=0;i<tags.Length;i++) values[i]=input[i]=Read(i);
                writes.Clear();
                scanning=true;
            }
            logic.Scan(values,elapsed,first);
            for (int i=0;i<tags.Length;i++)
            {
                if (values[i]?.GetType()!=initial[i].GetType() ||
                    values[i] is string text && (text.Length > tags[i].Capacity || text.Any(c=>c>127)) ||
                    values[i] is float f && !float.IsFinite(f) || values[i] is double d && !double.IsFinite(d))
                    throw new InvalidOperationException(tags[i].Name+" 结果类型、长度或数值无效");
            }
            if (Stopwatch.GetElapsedTime(began).TotalMilliseconds > Math.Max(250,CycleMs*3))
                throw new TimeoutException("扫描超时，已停止程序，当前扫描结果未提交");
            lock(device.Sync)
            {
                scanning=false;
                for (int i=0;i<values.Length;i++)
                {
                    if (SameValue(values[i],input[i])) continue;
                    var a=locations[i];
                    bool conflict=false;
                    foreach (var w in writes)
                        if (a.Area==w.Area && w.Start < a.Bit+a.Width && a.Bit < w.End) { conflict=true; break; }
                    if (!conflict) Write(i,values[i]);
                    else if (markerAliases && a.Area==-3 && a.Width>1 && values[i] is not string)
                        Write(i,values[i],protectExternal:true);
                }
            }
            first=false;
            Interlocked.Increment(ref count);
        }
        catch (Exception ex)
        {
            lock(device.Sync) scanning=false;
            running=false;
            fault=ex.Message;
            device.Log("PLC · FAULT · "+fault);
        }
        finally
        {
            lastMs=Stopwatch.GetElapsedTime(began).TotalMilliseconds;
            if (lastMs>CycleMs) Interlocked.Increment(ref overruns);
        }
    }

    // +0 and -0 have distinct sign bits, visible through marker aliases.
    private static bool SameValue(object after, object before) => after switch
    {
        float f => BitConverter.SingleToUInt32Bits(f)==BitConverter.SingleToUInt32Bits((float)before),
        double d => BitConverter.DoubleToUInt64Bits(d)==BitConverter.DoubleToUInt64Bits((double)before),
        _ => Equals(after,before)
    };

    private object Read(int i)
    {
        var a=locations[i];
        int offset=a.Bit/8;
        if (a.Width==1) return (memory[a.Area,offset] & (1<<(a.Bit%8)))!=0;
        if (tags[i].Type=="String")
        {
            int n=Math.Min(tags[i].Capacity,memory[a.Area,offset+1]);
            return Encoding.ASCII.GetString(memory.Bytes(a.Area,offset+2,n));
        }
        ulong n64=0;
        for (int j=0;j<a.Width/8;j++) n64=(n64<<8)|memory[a.Area,offset+j];
        return tags[i].Type switch
        {
            // Force boxing per arm, otherwise C# promotes all numeric arms to Double.
            "Int8" => (object)(sbyte)n64, "UInt8" or "Byte" => (byte)n64,
            "Int16" => (short)n64, "UInt16" => (ushort)n64,
            "Int32" => (int)n64, "UInt32" => (uint)n64,
            "Int64" => (long)n64, "UInt64" => n64,
            "Float" => BitConverter.Int32BitsToSingle((int)n64),
            "Double" => BitConverter.Int64BitsToDouble((long)n64),
            _ => throw new FormatException(tags[i].Type)
        };
    }

    private void Write(int i,object value,bool protectExternal=false)
    {
        var a=locations[i];
        int offset=a.Bit/8;
        if (value is bool flag)
        {
            int mask=1<<(a.Bit%8);
            int b=memory[a.Area,offset];
            memory[a.Area,offset]=(byte)(flag ? b|mask : b&~mask);
            return;
        }
        if (value is string s)
        {
            memory[a.Area,offset]=(byte)tags[i].Capacity;
            memory[a.Area,offset+1]=(byte)s.Length;
            for(int j=0;j<tags[i].Capacity;j++) memory[a.Area,offset+2+j]=(byte)(j<s.Length?s[j]:0);
            return;
        }
        ulong n=value switch
        {
            float f => BitConverter.SingleToUInt32Bits(f), double d => BitConverter.DoubleToUInt64Bits(d),
            ulong u => u, _ => unchecked((ulong)Convert.ToInt64(value,CultureInfo.InvariantCulture))
        };
        for(int j=a.Width/8-1;j>=0;j--)
        {
            byte next=(byte)n;
            // An external bit write during a scan must survive every alias
            // commit without discarding a PLC result in a different bit.
            if (protectExternal)
            {
                int bit=a.Bit+j*8, mask=0;
                foreach(var w in writes)
                {
                    if(w.Area!=a.Area || w.End<=bit || w.Start>=bit+8) continue;
                    int lo=Math.Max(0,w.Start-bit), hi=Math.Min(8,w.End-bit);
                    mask|=(1<<hi)-(1<<lo);
                }
                next=(byte)((memory[a.Area,offset+j]&mask)|(next&~mask));
            }
            memory[a.Area,offset+j]=next;
            n>>=8;
        }
    }
}
