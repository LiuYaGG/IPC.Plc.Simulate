namespace Sim;

internal sealed partial class EtherNetIp
{
    // Standard Forward Open and Large Forward Open. Socket addresses never override
    // the TCP peer. Loopback uses a separate negotiated target socket.
    private static byte[] Forward(Device d, Session session, int service, byte[] body)
    {
        if (service == 0x4E)
        {
            if (body.Length < 10 || session.Channel == null || !body.AsSpan(2, 8).SequenceEqual(session.Channel.Serial))
                return Error(service, 1);
            session.Channel.Dispose();
            session.Channel = null;
            return Success(service, [.. body[2..10], 0, 0]);
        }
        bool large = service == 0x5B;
        int skip = large ? 2 : 0;
        int pathStart = 36 + 2 * skip;
        if (body.Length < pathStart || body.Length < pathStart + body[pathStart - 1] * 2 || session.Address == null)
            return Error(service, 0x13);
        int outputSize = Wire.U16(body, 26) & (large ? 0xFFFF : 0x1FF);
        int inputSize = Wire.U16(body, 32 + skip) & (large ? 0xFFFF : 0x1FF);
        int type = body[33 + skip * 2] & 0x60;
        if (type == 0x20 || inputSize > 4096 || outputSize > 4096) return Error(service, 1);
        uint outputRpi = Wire.U32(body, 22), inputRpi = Wire.U32(body, 28 + skip);
        int interval = Math.Clamp((int)(inputRpi / 1000), 1, 10000);
        int watchdog = Math.Clamp((int)(outputRpi / 1000), 1, 10000) * (4 << Math.Min((int)body[18], 7));
        List<int> points = [];
        for (int pos = pathStart; pos < body.Length;)
        {
            if (body[pos] == 0x34 && body[pos + 1] == 4) { pos += 10; continue; }
            if (body[pos] == 0x80) break;
            int kind = body[pos] & ~3;
            int value = Logical(body, ref pos);
            if (kind == 0x2C) points.Add(value);
        }
        if (points.Count != 2) return Error(service, 4);
        var input = ObjectPoint(d, 4, points[1], 3);
        var output = ObjectPoint(d, 4, points[0], 3);
        if (input == null || output == null) return Error(service, 5);
        int ih = inputSize - Codec.Encode(input.Type, input.Value).Length;
        int oh = outputSize - Codec.Encode(output.Type, output.Value).Length;
        if (ih is not (2 or 6) || oh is not (2 or 6)) return Error(service, 1);
        uint ot = Wire.U32(body, 2), to = Wire.U32(body, 6);
        if (ot == 0) ot = (uint)Interlocked.Increment(ref sequence);
        if (to == 0 || to == ot) to = (uint)Interlocked.Increment(ref sequence);
        try
        {
            session.Channel?.Dispose();
            session.Channel = new IoChannel(session, d, body[10..18], input, output, ot, to, interval, watchdog, inputSize, outputSize, ih, oh);
        }
        catch (SocketException e)
        {
            d.Log("I/O 端口无法绑定 " + e.Message);
            return Error(service, 1);
        }
        d.Log($"I/O 连接已建立，输出 {points[0]}，输入 {points[1]}，RPI {interval} ms");
        return Success(service, [.. Dword(ot), .. Dword(to), .. body[10..18], .. Dword(outputRpi), .. Dword(inputRpi), 0, 0]);
    }

    private sealed class IoChannel : IDisposable
    {
        private readonly CancellationTokenSource stop;
        private readonly UdpClient socket;
        public readonly byte[] Serial;
        public int LocalPort => ((IPEndPoint)socket.Client.LocalEndPoint!).Port;

        public IoChannel(Session session, Device d, byte[] serial, PointValue input, PointValue output,
            uint ot, uint to, int interval, int watchdog, int inputSize, int outputSize, int ih, int oh)
        {
            Serial = serial;
            IPAddress address = session.Address!.MapToIPv4();
            var endpoint = new IPEndPoint(address, 2222);
            // On the same host the scanner SDK owns 0.0.0.0:2222.
            bool local = IPAddress.IsLoopback(address);
            socket = new UdpClient(new IPEndPoint(local ? IPAddress.Loopback : IPAddress.Any, local ? 0 : 2222));
            stop = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
            long expiry = Environment.TickCount64 + Math.Max(5000, watchdog);
            _ = SendAsync(stop.Token);
            _ = ReceiveAsync(stop.Token);

            async Task SendAsync(CancellationToken ct)
            {
                try
                {
                    await Task.Delay(20, ct);
                    uint seq = 0;
                    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(interval));
                    do
                    {
                        byte[] bytes;
                        lock (d.Sync) bytes = Codec.Encode(input.Type, input.Value);
                        if (Environment.TickCount64 > Interlocked.Read(ref expiry))
                        {
                            d.Log("周期输出超时，I/O 连接已停止");
                            await stop.CancelAsync();
                            break;
                        }
                        if (bytes.Length != inputSize - ih) throw new InvalidDataException("输入 Assembly 长度改变");
                        seq++;
                        byte[] packet = [2,0,2,128,8,0,..Dword(to),..Dword(seq),0xB1,0,..Word(inputSize),
                                       ..Word((int)seq),..(ih==6?Dword(1):Array.Empty<byte>()),..bytes];
                        await socket.SendAsync(packet, endpoint, ct);
                    } while (await timer.WaitForNextTickAsync(ct));
                }
                catch (Exception e) { if (!ct.IsCancellationRequested) d.Log("I/O 输入发送停止 " + e.Message); }
            }

            async Task ReceiveAsync(CancellationToken ct)
            {
                try
                {
                    uint? last = null;
                    while (!ct.IsCancellationRequested)
                    {
                        var packet = await socket.ReceiveAsync(ct);
                        var b = packet.Buffer;
                        if (!packet.RemoteEndPoint.Address.Equals(address) || b.Length != outputSize + 18 ||
                            Wire.U16(b, 0) != 2 || Wire.U16(b, 2) != 0x8002 || Wire.U16(b, 4) != 8 ||
                            Wire.U32(b, 6) != ot || Wire.U16(b, 14) != 0xB1 || Wire.U16(b, 16) != outputSize) continue;
                        uint seq = Wire.U32(b, 10);
                        if (last.HasValue && unchecked((int)(seq - last.Value)) <= 0) continue;
                        last = seq;
                        Interlocked.Exchange(ref expiry, Environment.TickCount64 + Math.Max(watchdog, 250));
                        if (oh == 6 && (b[20] & 1) == 0) continue;
                        lock (d.Sync) output.Value = Codec.Decode(output.Type, b.AsSpan(18 + oh));
                    }
                }
                catch (Exception e) { if (!ct.IsCancellationRequested) d.Log("I/O 输出接收停止 " + e.Message); }
            }
        }

        public void Dispose()
        {
            stop.Cancel();
            socket.Dispose();
            stop.Dispose();
        }
    }
}
