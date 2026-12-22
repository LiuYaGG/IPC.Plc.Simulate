using System.IO.Ports;
namespace Sim;

public sealed partial class Lab : IAsyncDisposable
{
    public Profile Profile { get; }
    public Device Device { get; }
    Protocol protocol;
    readonly SemaphoreSlim lifecycle = new(1);
    CancellationTokenSource? stop;
    Task? run;
    readonly ConcurrentDictionary<TcpClient, Task> clients = new();
    long received, sent;
    public long Received => Interlocked.Read(ref received);
    public long Sent => Interlocked.Read(ref sent);
    public int Clients => clients.Count;
    public bool Running => run is { IsCompleted: false };
    public volatile bool Trace;
    public volatile int DelayMs;
    public volatile bool DropNext;
    public volatile bool Hold;
    public string? Error { get; private set; }
    public static Lab Create(int index) => new(Catalog.All[index]);
    Lab(Profile profile)
    {
        Profile = profile;
        Device = new(profile.Index)
        {
            Port = profile.Port,
            Transport = profile.Modes[0],
            Station = profile.DefaultStation,
            Host = profile.Transports == "COM" ? "COM2" : "127.0.0.1",
            Parameter = profile.DefaultParameter
        };
        protocol = Catalog.NewProtocol(profile.Index);
        protocol.Seed(Device);
        foreach (var p in Device.Points) protocol.Apply(Device, p);
    }

    // Prepare a complete new image first. A malformed import must not erase the previous device.
    public void Replace(IEnumerable<PointValue> points)
        => ReplaceCore(points, null);

    private void ReplaceCore(IEnumerable<PointValue> points, S7Cpu? cpu)
    {
        if (Running) throw new InvalidOperationException("请先停止此设备再替换点表");
        lock (Device.Sync)
        {
            var table = points.Select(x => x.Copy()).ToList();
            if (table.Count > 50000) throw new FormatException("点表不能超过 50000 个点");
            // 防止短初值在批量添加或导入后扩展出数十亿个元素。
            long allocated = 0;
            foreach (var p in table)
            {
                if (p.Length <= 0) continue;
                if (p.Type == "String") allocated += p.Length;
                else if (p.Type?.EndsWith("Array", StringComparison.Ordinal) == true)
                    allocated += (long)p.Length * Math.Max(2, Codec.Encode(p.Type[..^5], "0").Length);
            }
            if (allocated > 64L * 1024 * 1024) throw new FormatException("点表配置的字符串和数组总容量过大，请减少点位数量或长度");
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            var next = Catalog.NewProtocol(Device.Index);
            if (cpu != null) ((Siemens)next).Attach(cpu);
            var old = Device.Points;
            Device.Points = table;
            try
            {
                foreach (var p in table)
                {
                    if (!names.Add(p.Address)) throw new FormatException("重复地址 " + p.Address);
                    Validate(p);
                    next.Apply(Device, p);
                }
                protocol = next;
                Cpu = cpu;
            }
            catch { Device.Points = old; throw; }
        }
    }
    public static void Validate(PointValue p)
    {
        if (string.IsNullOrWhiteSpace(p.Address) || string.IsNullOrWhiteSpace(p.Type) || p.Value == null) throw new FormatException("请填写地址、类型及初始值");
        if (p.Mode is not ("手动" or "随机" or "递增" or "翻转" or "正弦")) throw new FormatException("不支持的变化方式");
        p.Value = p.FitValue(p.Value);
        if (p.Type.EndsWith("Array") && string.IsNullOrWhiteSpace(p.Value.Trim('[', ']'))) throw new FormatException("数组至少要有一个值");
        if (p.Mode != "手动" && (p.Type.EndsWith("Array") || p.Type == "String")) throw new FormatException("字符串和数组请使用手动方式");
        if (p.Mode != "手动" && (p.Maximum < p.Minimum || !double.IsFinite(p.Step))) throw new FormatException("请检查范围和步长");
        if (p.Mode == "翻转" && p.Type != "Bool") throw new FormatException("翻转仅适用于 Bool");
        if (p.Type == "Bool" && p.Mode is not ("手动" or "翻转" or "随机")) throw new FormatException("布尔点请选择手动、翻转或随机");
        if (p.Type != "String") _ = Codec.Encode(p.Type, p.Value);
        if (p.Mode != "手动" && p.Type != "Bool")
        {
            var inv = CultureInfo.InvariantCulture;
            _ = Codec.Encode(p.Type, p.Minimum.ToString(inv));
            _ = Codec.Encode(p.Type, p.Maximum.ToString(inv));
        }
    }
    public void Edit(PointValue point, PointValue changed)
    {
        if (Cpu != null && changed.Mode != "手动") throw new InvalidOperationException("程序模式下由 PLC 控制点位，请选择手动赋值");
        Validate(changed);
        lock (Device.Sync)
        {
            if (point.Address != changed.Address || point.Type != changed.Type || point.Length != changed.Length) throw new InvalidOperationException("地址、类型或长度变更需重建点表");
            var previous = point.Value;
            point.Value = changed.Value;
            try { protocol.Apply(Device, point); }
            catch { point.Value = previous; throw; }
            point.Mode = changed.Mode; point.Minimum = changed.Minimum; point.Maximum = changed.Maximum; point.Step = changed.Step;
        }
    }
    public void Refresh(int first = 0, int count = int.MaxValue)
    {
        lock (Device.Sync)
        {
            int end = first + Math.Min(count, Device.Points.Count - first);
            for (int i = first; i < end; i++)
            {
                var point = Device.Points[i];
                protocol.Refresh(Device, point);
                point.Observe();
            }
        }
    }
    public void DisconnectClients() { foreach (var c in clients.Keys) c.Dispose(); }

    public async Task StartAsync()
    {
        await lifecycle.WaitAsync();
        try
        {
            if (Running) return;
            stop?.Dispose();
            stop = new();
            Error = null;
            received = sent = 0;
            if (Device.Points.Count == 0) throw new FormatException("请先添加点位或载入示例");
            DropNext = false;
            if (Device.Interval < 10) throw new ArgumentOutOfRangeException("周期过短");
            if (!Profile.Modes.Contains(Device.Transport)) throw new ArgumentException("协议不支持此传输方式");
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            run = Task.Run(() => Run(ready, stop.Token));
            await ready.Task.ConfigureAwait(false);
        }
        finally { lifecycle.Release(); }
    }
    async Task Run(TaskCompletionSource ready, CancellationToken ct)
    {
        using var all = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = all.Token;
        var updates = Generate(token);
        try
        {
            Task worker = Device.Transport switch
            {
                "TCP" => Tcp(token),
                "UDP" => Udp(token),
                "COM" => Serial(token),
                _ => protocol.RunAsync(Device, token)
            };
            if (worker.IsCompleted) await worker;
            Device.Log("设备启动 · " + Profile.Name);
            ready.TrySetResult();
            await worker;
        }
        catch (Exception) when (ct.IsCancellationRequested) { ready.TrySetCanceled(ct); }
        catch (Exception e)
        {
            Error = e.GetBaseException().Message; Device.Log("运行失败 · " + Error);
            ready.TrySetException(e);
        }
        finally
        {
            all.Cancel();
            Cpu?.Stop();
            DisconnectClients();
            await Task.WhenAll(clients.Values);
            try { await updates; } catch (OperationCanceledException) { }
            ready.TrySetCanceled();
            Device.Log("设备已停止");
        }
    }
    public async Task StopAsync()
    {
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (stop != null) await stop.CancelAsync();
            if (run != null) await run.ConfigureAwait(false);
            stop?.Dispose(); stop = null; run = null;
        }
        finally { lifecycle.Release(); }
    }
    public async ValueTask DisposeAsync() { await StopAsync(); lifecycle.Dispose(); }

    async Task Tcp(CancellationToken ct)
    {
        using var listener = new TcpListener(IPAddress.Parse(Device.Host), Device.Port) { ExclusiveAddressUse = true };
        listener.Start(64);
        Device.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        while (!ct.IsCancellationRequested)
        {
            var client = await listener.AcceptTcpClientAsync(ct);
            if (clients.Count >= 64) { client.Dispose(); continue; }
            client.NoDelay = true;
            var task = Client(client, ct);
            clients[client] = task;
            _ = task.ContinueWith(t => clients.TryRemove(client, out _), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
    async Task Client(TcpClient client, CancellationToken ct)
    {
        try
        {
            var address = client.Client.RemoteEndPoint as IPEndPoint;
            Device.Log("接入 " + address);
            using var stream = new TraceStream(this, client.GetStream(), address);
            await protocol.ServeAsync(Device, stream, ct);
        }
        catch (Exception e) when (e is EndOfStreamException or ObjectDisposedException or OperationCanceledException) { }
        catch (Exception e) { Device.Log("连接结束 · " + e.Message); }
        finally { client.Dispose(); }
    }
    async Task Udp(CancellationToken ct)
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Parse(Device.Host), Device.Port));
        Device.Port = ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
        while (!ct.IsCancellationRequested)
        {
            var frame = await socket.ReceiveAsync(ct);
            Record(false, frame.Buffer);
            try
            {
                var result = protocol.Datagram(Device, frame.Buffer, frame.RemoteEndPoint);
                if (result == null || await Skip(ct)) continue;
                await socket.SendAsync(result, frame.RemoteEndPoint, ct);
                Record(true, result);
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { Device.Log("数据报丢弃 · " + e.Message); }
        }
    }
    async Task Serial(CancellationToken ct)
    {
        using var port = new SerialPort(Device.Host, Device.Port, Enum.Parse<Parity>(Device.Parity), Device.DataBits, Enum.Parse<StopBits>(Device.StopBits));
        port.Open();
        using var reg = ct.Register(port.Close);
        using var stream = new TraceStream(this, port.BaseStream, null);
        await protocol.ServeAsync(Device, stream, ct);
    }
    async Task<bool> Skip(CancellationToken ct)
    {
        if (DelayMs > 0) await Task.Delay(DelayMs, ct);
        if (!DropNext) return false;
        DropNext = false; Device.Log("模拟丢弃一次发送"); return true;
    }
    void Record(bool tx, ReadOnlySpan<byte> bytes)
    {
        if (tx) Interlocked.Add(ref sent, bytes.Length); else Interlocked.Add(ref received, bytes.Length);
        if (Trace && bytes.Length > 0) Device.Log($"{(tx ? "TX" : "RX")} {bytes.Length} B  {Convert.ToHexString(bytes[..Math.Min(96, bytes.Length)])}{(bytes.Length > 96 ? "…" : "")}");
    }
    sealed class TraceStream(Lab host, Stream inner, IPEndPoint? peer) : Stream, IPeerStream
    {
        public IPEndPoint? RemoteEndPoint => peer;
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Length => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
        public override Task<int> ReadAsync(byte[] b, int off, int n, CancellationToken ct) => ReadAsync(b.AsMemory(off, n), ct).AsTask();
        public override Task WriteAsync(byte[] b, int off, int n, CancellationToken ct) => WriteAsync(b.AsMemory(off, n), ct).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            int n = await inner.ReadAsync(buffer, ct).ConfigureAwait(false);
            host.Record(false, buffer.Span[..n]); return n;
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            if (await host.Skip(ct).ConfigureAwait(false)) return;
            await inner.WriteAsync(buffer, ct).ConfigureAwait(false);
            host.Record(true, buffer.Span);
        }
    }
    async Task Generate(CancellationToken ct)
    {
        if (Cpu is { } cpu)
        {
            await cpu.LoopAsync(ct);
            return;
        }
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Device.Interval));
        long tick = 0;
        while (await timer.WaitForNextTickAsync(ct))
        {
            lock (Device.Sync)
            {
                if (Hold) continue;
                tick++;
                foreach (var p in Device.Points)
                {
                    if (p.Mode == "手动") continue;
                    var previous = p.Value;
                    try
                    {
                        protocol.Refresh(Device, p);
                        p.Observe();
                        var inv = CultureInfo.InvariantCulture;
                        if (p.Type == "Bool") p.Value = (p.Mode == "随机" ? Random.Shared.Next(2) == 1 : !Codec.True(p.Value)).ToString();
                        else
                        {
                            double v = double.Parse(p.Value, inv), lo = p.Minimum, hi = p.Maximum;
                            v = p.Mode switch
                            {
                                "随机" => lo + (hi - lo) * Random.Shared.NextDouble(),
                                "正弦" => lo + (hi - lo) * (Math.Sin(tick * p.Step * Math.PI / 180) + 1) * .5,
                                "递增" when v + p.Step > hi => lo,
                                "递增" when v + p.Step < lo => hi,
                                "递增" => v + p.Step,
                                _ => throw new FormatException("未知模式")
                            };
                            p.Value = p.Type switch
                            {
                                "Float" => ((float)v).ToString("R", inv),
                                "Double" => v.ToString("R", inv),
                                _ => Math.Round(v).ToString("0", inv)
                            };
                        }
                        protocol.Apply(Device, p);
                        p.Observe();
                    }
                    catch (Exception e) { p.Value = previous; p.Mode = "手动"; Device.Log(p.Address + " 停止变化 · " + e.Message); }
                }
            }
        }
    }
}
