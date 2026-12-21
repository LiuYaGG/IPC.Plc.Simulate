global using System.Net;
global using System.Net.Sockets;
global using System.Text;
global using System.Buffers.Binary;
global using System.Globalization;
global using System.Collections.Concurrent;

namespace Sim;

public abstract class Protocol
{
    public abstract void Seed(Device d);
    public virtual void Apply(Device d, PointValue p) { }
    public virtual void Refresh(Device d, PointValue p) { }
    public virtual Task ServeAsync(Device d, Stream stream, CancellationToken ct) => throw new NotSupportedException("不支持流式连接");
    public virtual byte[]? Datagram(Device d, byte[] request, IPEndPoint remote) => throw new NotSupportedException("不支持数据报");
    public virtual Task RunAsync(Device d, CancellationToken ct) => throw new NotSupportedException("尚未配置传输方式");
}

public sealed class PointValue
{
    public string Address { get; set; } = "";
    public string Type { get; set; } = "Int16";
    public string Value { get; set; } = "0";
    public string Mode { get; set; } = "手动";
    public double Minimum { get; set; }
    public double Maximum { get; set; } = 100;
    public double Step { get; set; } = 1;
    // Keep sampled changes with the point, independent of the visible WinForms tab.
    private string? observed;
    [System.Text.Json.Serialization.JsonIgnore]
    public long Changes { get; private set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime LastChange { get; private set; }
    internal void Observe()
    {
        if (observed == Value) return;
        if (observed != null)
        {
            Changes++;
            LastChange = DateTime.Now;
        }
        observed = Value;
    }
    public PointValue Copy() => (PointValue)MemberwiseClone();
}

public sealed class Device(int index)
{
    public int Index { get; } = index;
    public string Host { get; set; } = "127.0.0.1";
    public string Parity { get; set; } = "None";
    public int DataBits { get; set; } = 8;
    public string StopBits { get; set; } = "One";
    public int Port { get; set; }
    public int Station { get; set; } = 1;
    public int Interval { get; set; } = 500;
    public string Transport { get; set; } = "TCP";
    public string Parameter { get; set; } = "";
    public List<PointValue> Points { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public object Sync { get; } = new();
    [System.Text.Json.Serialization.JsonIgnore]
    public ConcurrentQueue<string> Messages { get; } = new();
    public void Log(string message)
    {
        Messages.Enqueue($"{DateTime.Now:HH:mm:ss.fff}  {message}");
        while (Messages.Count > 120 && Messages.TryDequeue(out _)) { }
    }
    public PointValue Add(string address, string type, string value)
    {
        lock (Sync)
        {
            var p = new PointValue { Address = address, Type = type, Value = value };
            Points.Add(p);
            return p;
        }
    }
    readonly Dictionary<string, PointValue> byAddress = new(StringComparer.OrdinalIgnoreCase);
    List<PointValue>? indexed;
    int indexedCount = -1;
    public PointValue? Find(string address)
    {
        lock (Sync)
        {
            if (indexed != Points || indexedCount != Points.Count)
            {
                byAddress.Clear();
                foreach (var point in Points) byAddress.TryAdd(point.Address, point);
                indexed = Points;
                indexedCount = Points.Count;
            }
            return byAddress.GetValueOrDefault(address);
        }
    }
    public string Get(string address, string fallback = "0")
    {
        lock (Sync) return Find(address)?.Value ?? fallback;
    }
    public void Set(string address, string value)
    {
        lock (Sync)
        {
            var p = Find(address);
            if (p != null) p.Value = value;
            else if (Points.Count < 50000) Add(address, "String", value);
        }
    }
}

public static class Wire
{
    public static async Task<byte[]> ReadAsync(Stream stream, int count, CancellationToken ct)
    {
        if (count < 0 || count > 4194304) throw new InvalidDataException("帧长度超限");
        var b = new byte[count];
        await stream.ReadExactlyAsync(b, ct).ConfigureAwait(false);
        return b;
    }
    public static ushort U16(byte[] b, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(offset));
    public static ushort B16(byte[] b, int offset) => BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(offset));
    public static uint U32(byte[] b, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(offset));
    public static uint B32(byte[] b, int offset) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(offset));
    public static void U16(byte[] b, int offset, int value) => BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(offset), (ushort)value);
    public static void B16(byte[] b, int offset, int value) => BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(offset), (ushort)value);
    public static void U32(byte[] b, int offset, long value) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(offset), (uint)value);
    public static void B32(byte[] b, int offset, long value) => BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(offset), (uint)value);
}
public interface IPeerStream { IPEndPoint? RemoteEndPoint { get; } }
