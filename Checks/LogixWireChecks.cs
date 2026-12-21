using System.Net;
using System.Net.Sockets;
using Sim;

// Test the bytes seen by an external client. IPC.Plc.Core accepts both wrapped
// and unwrapped replies, so a successful Core round trip alone can hide a shift.
internal static class LogixWireChecks
{
    private static byte[] Hex(string hex) => Convert.FromHexString(hex);

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException("Logix: " + message);
    }

    public static async Task RunAsync()
    {
        await using var lab = Lab.Create(5);
        var d = lab.Device;
        d.Host = "127.0.0.1";
        d.Port = 0;
        await lab.StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = timeout.Token;
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, d.Port, ct);
        using var stream = client.GetStream();
        uint session = 0;

        async Task<byte[]> Exchange(int command, byte[] payload, int status = 0)
        {
            var header = new byte[24];
            Wire.U16(header, 0, command);
            Wire.U16(header, 2, payload.Length);
            Wire.U32(header, 4, session);
            await stream.WriteAsync(header.Concat(payload).ToArray(), ct);
            header = await Wire.ReadAsync(stream, 24, ct);
            Check(Wire.U16(header, 0) == command && Wire.U32(header, 8) == status, "封装状态异常");
            if (command == 0x65) session = Wire.U32(header, 4);
            Check(session != 0 && Wire.U32(header, 4) == session, "会话 ID 不匹配");
            return await Wire.ReadAsync(stream, Wire.U16(header, 2), ct);
        }

        async Task<byte[]> Send(byte[] cip)
        {
            byte[] cpf = [0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0xB2, 0, 0, 0, .. cip];
            Wire.U16(cpf, 14, cip.Length);
            var reply = await Exchange(0x6F, cpf);
            Check(Wire.U16(reply, 12) == 0xB2 && Wire.U16(reply, 14) == reply.Length - 16, "CPF 长度异常");
            return reply[16..];
        }

        async Task Routed(string request, string expected)
        {
            var data = Hex(request);
            byte[] message = [0x52, 2, 0x20, 6, 0x24, 1, 0x0A, 0xF0, 0, 0, .. data, .. new byte[data.Length & 1], 1, 0, 1, 0];
            Wire.U16(message, 8, data.Length);
            var reply = await Send(message);
            Check(reply.SequenceEqual(Hex(expected)), $"{request} 收到 {Convert.ToHexString(reply)}，应为 {expected}");
        }

        await Exchange(0x65, [1, 0, 0, 0]);
        const string speed = "0F911350726F6772616D3A4D61696E50726F6772616D009105537065656400";
        await Routed("4D" + speed + "CA0001001F85CD41", "CD000000");
        await Routed("4C" + speed + "0100", "CC000000CA001F85CD41");
        await Routed("5204910656616C756573050008000000", "D2000000C4001E0000002800000032000000"); // Values, offset 8
        await Routed("4C0591074D697373696E67000100", "CC000500"); // Missing
        await Routed("0A02200224010200060012004C04910553706565640001004C059107436F756E746572000100",
            "8A000000020006001000CC000000CA000000CC41CC000000C400D2040000");
        Check((await Send(Hex("5202200624010AF002004C00"))).SequenceEqual(Hex("D2000400")), "缺少路由仍返回成功");

        const string len = "0891074D6573736167650091034C454E00";
        const string data = "0991074D65737361676500910444415441";
        await Routed("4D" + len + "C400010003000000", "CD000000");
        await Routed("4D" + data + "2800C2000300E4B8AD00", "CD000000");
        Check(d.Get("Message") == "中", "STRING 未按字节长度更新");
        await Routed("4D" + len + "C400010053000000", "CD000900");
        await Routed("4C" + len + "0100", "CC000000C40003000000");
        await Routed("4D" + data + "2852C20001006100", "CD000500");
        await Routed("4D" + len + "C400010000000000", "CD000000");
        await Routed("4D" + data + "2800C2000000", "CD000000");
        Check(d.Get("Message") == "", "STRING 未清空");
        await Routed("4D" + data + "2801C20002004243", "CD000000");
        await Routed("4D" + data + "2800C20001004100", "CD000000");
        await Routed("4D" + len + "C400010003000000", "CD000000");
        Check(d.Get("Message") == "ABC", "分段写 DATA 后写 LEN 丢失数据");
        d.Set("Message", "Hello");
        await Routed("4C" + data + "28010400", "CC000000C200656C6C6F");

        var opened = await Send(Hex("5402200624010A05000000005D964069270409100B46A5C10700000001402000F44301402000F443A303010020022401"));
        Check(opened.Length >= 12 && opened[2] == 0, "Class 3 打开失败");
        byte[] connected = [.. Hex("0000000000000200A1000400"), .. opened[4..8],
            .. Hex("B100100034124C059107436F756E746572000100")];
        var response = await Exchange(0x70, connected);
        Check(response[12..16].SequenceEqual(opened[8..12]) &&
            response[16..].SequenceEqual(Hex("B1000C003412CC000000C400D2040000")), "有连接读取响应错误");
        var closed = await Send(Hex("4E02200624010A05270409100B46A5C10300010020022401"));
        Check(closed[2] == 0, "Class 3 关闭失败");
        await Exchange(0x70, connected, 3);
    }
}
