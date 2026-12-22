namespace Sim;

// One encapsulation session per TCP client. Unconnected Send may carry an MSP
// or a single service. The same object handlers serve both request forms.
internal sealed partial class EtherNetIp : MemoryProtocol
{
    private static int sequence;
    private sealed class Session(IPAddress? address, CancellationToken ct) : IDisposable
    {
        public IPAddress? Address { get; } = address;
        public CancellationToken Token { get; } = ct;
        public uint Handle;
        public IoChannel? Channel;
        public ExplicitLink? Explicit;
        public void Dispose() => Channel?.Dispose();
    }

    private static byte[] Word(int value) => [(byte)value, (byte)(value >> 8)];
    private static byte[] Dword(uint value) => [(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)];
    private static byte[] Success(int service, byte[]? data = null) => [(byte)(service | 128), 0, 0, 0, .. data ?? []];
    private static byte[] Error(int service, int code) => [(byte)(service | 128), 0, (byte)code, 0];

    public override void Seed(Device d)
    {
        switch (d.Index)
        {
            case 5:
                d.Add("Program:MainProgram.Speed", "Float", "48.5");
                d.Add("Speed", "Float", "25.5");
                d.Add("Counter", "Int32", "1234");
                d.Add("Running", "Bool", "true");
                d.Add("Message", "String", "Logix");
                d.Add("Values", "Int32Array", "10,20,30,40,50");
                d.Add("Flags", "BoolArray", "true,false,true,false,false,true,false,true");
                break;
            case 7:
                d.Add("N7:0", "Int16", "1234");
                d.Add("B3:0/1", "Bool", "true");
                d.Add("F8:0", "Float", "25.5");
                d.Add("ST9:0", "String", "SLC");
                d.Add("T4:0.ACC", "Int16", "5");
                d.Add("T4:0.PRE", "Int16", "100");
                d.Add("T4:0.EN", "Bool", "true");
                break;
            case 8:
                d.Add("@0x04/100/3", "ByteArray", "0,0,0,0,0,0,0,0");
                d.Add("@0x04/101/3", "ByteArray", "1,2,3,4,5,6,7,8");
                d.Add("@0x64/1/1", "Int16", "100");
                break;
            case 17:
                d.Add("D0", "Int16", "1234");
                d.Add("D100", "Int16Array", "10,20,30,40");
                d.Add("HC0", "Int32", "100000");
                d.Add("M0", "Bool", "true");
                d.Add("X0.3", "Bool", "true");
                d.Add("Y0.0", "Bool", "false");
                d.Add("SM0", "Bool", "true");
                d.Add("SR0", "Int16", "10");
                break;
            case 32:
                d.Add("DATA/0/1", "Int16", "235");
                d.Add("DATA/0/2", "Int16", "258");
                d.Add("MAP/0", "UInt16", "1");
                d.Add("INCOUNT/0", "UInt8", "2");
                d.Add("OUTCOUNT/0", "UInt8", "1");
                d.Add("DLRTopology", "UInt8", "0");
                d.Add("DLRStatus", "UInt8", "0");
                break;
            case 33:
                d.Add("StatusWord", "UInt16", "4");
                d.Add("Fault", "Bool", "false");
                d.Add("RunningForward", "Bool", "true");
                d.Add("ActualSpeed", "Int16", "1450");
                d.Add("ActualTorque", "Int16", "51");
                for (int j = 4; j <= 12; j++) d.Add("PZD" + j, "UInt16", (j * 10).ToString());
                break;
        }
        d.Add("ProductName", "String", d.Index switch
        {
            5 => "Logix Simulator",
            7 => "SLC Simulator",
            17 => "Delta AH/AS Simulator",
            32 => "COM-ME-2 Simulator",
            33 => "GD350 Simulator",
            _ => "EtherNet/IP Adapter"
        });
        d.Add("VendorId", "UInt16", "1");
        d.Add("SerialNumber", "UInt32", "12345678");
    }

    protected override void Sync(Device d, PointValue p, bool write)
    {
        if (IdentityNames.Contains(p.Address, StringComparer.OrdinalIgnoreCase)) return;
        switch (d.Index)
        {
            case 5 when write && p.Type == "String" && !p.Address.StartsWith('@'):
                if (p.Length > StringCapacity) throw new FormatException($"Logix STRING 最多 {StringCapacity} 字节");
                break;
            case 7: SyncPccc(p, write); break;
            case 17: SyncDelta(p, write); break;
            case 33: SyncInvt(p, write); break;
        }
    }

    public override async Task ServeAsync(Device d, Stream stream, CancellationToken ct)
    {
        var peer = stream is IPeerStream s ? s.RemoteEndPoint?.Address : (stream as NetworkStream)?.Socket.RemoteEndPoint is IPEndPoint ep ? ep.Address : null;
        using var session = new Session(peer, ct);
        while (true)
        {
            byte[] head = await Wire.ReadAsync(stream, 24, ct);
            byte[] q = await Wire.ReadAsync(stream, Wire.U16(head, 2), ct);
            int command = Wire.U16(head, 0);
            if (command == 0x66) return;
            if (command == 0) continue;
            byte[] data = [];
            int status = 0;
            lock (d.Sync)
            {
                switch (command)
                {
                    case 0x63:
                        data = ListIdentity(d);
                        break;
                    case 0x64:
                        data = [0, 0];
                        break;
                    case 0x04:
                        data = [1, 0, 0, 1, 20, 0, 1, 0, 0x20, 1, .. Encoding.ASCII.GetBytes("Communications".PadRight(16, '\0'))];
                        break;
                    case 0x65:
                        if (q.Length != 4 || Wire.U16(q, 0) != 1 || session.Handle != 0) { status = 0x69; break; }
                        session.Handle = unchecked((uint)Interlocked.Increment(ref sequence));
                        Wire.U32(head, 4, session.Handle);
                        data = q;
                        break;
                    case 0x6F:
                    case 0x70 when d.Index is 5 or 7:
                        if (session.Handle == 0 || session.Handle != Wire.U32(head, 4)) { status = 0x64; break; }
                        try { data = command == 0x70 ? ProcessConnected(d, session, q) : ProcessCpf(d, session, q); }
                        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException or IndexOutOfRangeException or InvalidDataException)
                        {
                            d.Log("CIP 请求错误 " + e.Message);
                            status = 3;
                        }
                        break;
                    default: status = 1; break;
                }
            }
            Wire.U32(head, 8, status);
            Wire.U16(head, 2, data.Length);
            await stream.WriteAsync(head.Concat(data).ToArray(), ct);
        }
    }

    private byte[] ProcessCpf(Device d, Session session, byte[] q)
    {
        int count = Wire.U16(q, 6), offset = 8;
        byte[]? message = null;
        for (int i = 0; i < count; i++)
        {
            int id = Wire.U16(q, offset), size = Wire.U16(q, offset + 2);
            offset += 4;
            if (id == 0xB2) message = q[offset..(offset + size)];
            offset += size;
        }
        if (offset != q.Length || message is null || message.Length < 2) throw new InvalidDataException("CPF 长度错误");
        var answer = Service(d, session, message, 0);
        if (answer.Length > 65519) answer = Error(message[0], 0x11);
        // EEIP.NetStandard takes the target port from CPF socket item 0x8001.
        // On loopback this prevents the scanner receiving its own O→T packets.
        if (message[0] is 0x54 or 0x5B && answer[2] == 0 && session.Channel is { } channel &&
            session.Address != null && IPAddress.IsLoopback(session.Address.MapToIPv4()))
        {
            byte[] socketInfo = new byte[20];
            Wire.U16(socketInfo, 0, 0x8001);
            Wire.U16(socketInfo, 2, 16);
            Wire.B16(socketInfo, 4, 2);
            Wire.B16(socketInfo, 6, channel.LocalPort);
            if (IPAddress.TryParse(d.Host, out var host)) host.MapToIPv4().GetAddressBytes().CopyTo(socketInfo, 8);
            return [0, 0, 0, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0xB2, 0, .. Word(answer.Length), .. answer, .. socketInfo];
        }
        return [0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0xB2, 0, .. Word(answer.Length), .. answer];
    }

    private byte[] Service(Device d, Session session, byte[] message, int depth)
    {
        if (message.Length < 2) return Error(0, 0x13);
        int service = message[0], end = 2 + message[1] * 2;
        if (depth > 3 || end > message.Length) return Error(service, 4);
        var path = message[2..end];
        var body = message[end..];
        try
        {
            if (d.Index == 5 && path.Length > 0 && path[0] == 0x91)
                return Logix(d, service, path, body);
            int cls = -1, instance = -1, attr = -1, member = -1;
            for (int p = 0; p < path.Length;)
            {
                int segment = path[p];
                int value = Logical(path, ref p);
                switch (segment & ~3)
                {
                    case 0x20: cls = value; break;
                    case 0x24: instance = value; break;
                    case 0x30: attr = value; break;
                    case 0x28: member = value; break;
                    default: return Error(service, 4);
                }
            }
            if (cls == 6 && instance == 1)
            {
                if (service == 0x52)
                {
                    if (body.Length < 4) return Error(service, 0x13);
                    int n = Wire.U16(body, 2);
                    int route = 4 + n + (n & 1);
                    if (n < 2 || route + 2 > body.Length || route + 2 + body[route] * 2 != body.Length) return Error(service, 4);
                    var inner = Service(d, session, body[4..(4 + n)], depth + 1);
                    // A successful Rockwell Unconnected Send returns the target reply directly,
                    // including its status. A fragmented tag read can itself have service 0xD2.
                    return d.Index is 5 or 7 or 8 ? inner : Success(service, inner);
                }
                if (d.Index is 5 or 7 && depth == 0 && service is 0x54 or 0x5B or 0x4E)
                    return ForwardExplicit(session, service, body);
                if (d.Index == 8 && depth == 0 && service is 0x54 or 0x5B or 0x4E)
                    return Forward(d, session, service, body);
            }
            if (service == 0x0A && cls == 2 && instance == 1) return Multiple(d, session, body, depth);
            if (service == 0x4B && cls == 0x67 && instance == 1 && d.Index == 7) return Pccc(body);
            if (service == 1 && cls == 1 && instance == 1) return Success(service, Identity(d));
            if (service is 0x0E or 0x10) return Attribute(d, service, cls, instance, attr, body, member);
            return Error(service, 8);
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or OverflowException or FormatException)
        {
            return Error(service, 0x13);
        }
    }

    private static int Logical(byte[] b, ref int pos)
    {
        int code = b[pos] & 3;
        int value = code switch
        {
            0 => b[pos + 1],
            1 => Wire.U16(b, pos + 2),
            2 => checked((int)Wire.U32(b, pos + 2)),
            _ => throw new FormatException()
        };
        pos += 2 + code * 2;
        return value;
    }

    private byte[] Multiple(Device d, Session session, byte[] body, int depth)
    {
        int count = Wire.U16(body, 0);
        if (count is < 1 or > 256 || body.Length < 2 + count * 2) return Error(10, 0x13);
        var table = new byte[2 + count * 2];
        Wire.U16(table, 0, count);
        var replies = new List<byte>();
        bool error = false;
        for (int i = 0; i < count; i++)
        {
            int start = Wire.U16(body, 2 + 2 * i), end = i == count - 1 ? body.Length : Wire.U16(body, 4 + 2 * i);
            if (start < table.Length || start >= end || end > body.Length) return Error(10, 0x13);
            var reply = Service(d, session, body[start..end], depth + 1);
            if (reply[2] != 0) error = true;
            Wire.U16(table, 2 + 2 * i, table.Length + replies.Count);
            replies.AddRange(reply);
            if (replies.Count + table.Length > 65000) return Error(10, 0x11);
        }
        return [0x8A, 0, (byte)(error ? 0x1E : 0), 0, .. table, .. replies];
    }
}

