using Sim;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using IPC.Plc.Communication.Core;
using IPC.Plc.Communication.Cip;
using IPC.Plc.Communication.MitsubishiMc;
using IPC.Plc.Communication.MitsubishiMc1E;
using IPC.Plc.Communication.OmronFins;
using IPC.Plc.Communication.Pccc;
using IPC.Plc.Communication.SiemensS7;
using IPC.Plc.Drivers.Native.Delta;
using IPC.Plc.Drivers.Native.Invt;
using IPC.Plc.Drivers.Native.Rkc;
using T = IPC.Plc.Communication.Core.PlcDataType;

public static class PlcChecks
{
    private static void Check(bool value, string error)
    {
        if (!value) throw new InvalidDataException(error);
    }

    public static async Task RunAsync()
    {
        S7Capacity();
        await LogixWireChecks.RunAsync();
        foreach (int index in new[] { 2, 3, 4, 5, 6, 7, 8, 9, 17, 32, 33 })
        {
            if (index == 2)
            {
                foreach (string frame in new[] { "3E", "4E" })
                    foreach (string encoding in new[] { "Ascii", "Binary" })
                        foreach (bool udp in new[] { false, true })
                            await Case(index, udp, $"{{\"mcFrameType\":\"{frame}\",\"mcDataCode\":\"{encoding}\"}}");
            }
            else
            {
                await Case(index);
                if (index is 3 or 6) await Case(index, true);
                if (index == 8)
                    await Case(index, false, """{"eipIoMode":"Implicit","eipInputDataOffset":0,"eipOutputLength":8,"eipInputLength":8,"eipRpiMilliseconds":50}""");
                if (index == 33)
                    for (int k = 71; k <= 77; k++) await Case(index, false, $"{{\"inputAssembly\":\"{k}\"}}");
            }
            Console.WriteLine($"PLC {index} 回环通过");
        }
    }

    private static void S7Capacity()
    {
        var protocol = PlcProtocols.Create(4);
        var device = new Device(4) { Parameter = "stringLength=64;DB1.DBB0=12" };
        var p = device.Add("DB1.DBB0", "String", "test");
        var q = device.Add("DB1.DBW10", "Int16", "555");
        var max = device.Add("DB1.DBB0", "Byte", "0");
        protocol.Apply(device, q);
        protocol.Apply(device, p);
        protocol.Refresh(device, max);
        protocol.Refresh(device, q);
        Check(max.Value == "8" && q.Value == "555", "S7 STRING 容量必须为相邻点留出空间");
        device.Points.Remove(q);
        protocol.Apply(device, p);
        protocol.Refresh(device, max);
        Check(max.Value == "12", "S7 STRING 单点容量配置无效");
        device.Parameter = "stringLength=64";
        protocol.Apply(device, p);
        protocol.Refresh(device, max);
        Check(max.Value == "64", "S7 STRING 全局容量配置无效");
    }

    private static async Task Case(int index, bool udp = false, string options = "")
    {
        await using var lab = Lab.Create(index);
        var d = lab.Device;
        d.Host = "127.0.0.1";
        d.Transport = udp ? "UDP" : "TCP";
        d.Port = 0;
        await lab.StartAsync();
        var o = new PlcConnectionOptions
        {
            Host = d.Host,
            Port = d.Port,
            DriverOptionsJson = options,
            TimeoutMilliseconds = 3000,
            Transport = udp ? NetworkTransport.Udp : NetworkTransport.Tcp
        };
        if (index == 9)
        {
            await Ads(d.Port);
            return;
        }
        using IPlcClient client = index switch
        {
            2 => new McClient(o),
            3 => new FinsClient(o),
            4 => new S7Client(o),
            5 => new CipClient(o),
            6 => new Mc1EClient(o),
            7 => new PcccClient(o),
            8 => new EtherNetIpClient(o),
            17 => new DeltaRegisterDriver().CreateClient(o),
            32 => new RkcComMe2Driver().CreateClient(o),
            33 => new InvtGoodriveExplicitDriver().CreateClient(o),
            _ => throw new InvalidOperationException()
        };
        client.Connect();
        void Expect(string address, T type, string expected, int count = 1)
        {
            object value = client.Read(address, type, count, 0).Value;
            string? text = value is Array a ? string.Join(",", a.Cast<object>().Select(x => Convert.ToString(x, CultureInfo.InvariantCulture))) :
                Convert.ToString(value, CultureInfo.InvariantCulture);
            Check(string.Equals(text, expected, StringComparison.OrdinalIgnoreCase), $"{index} {address} 预期 {expected} 实际 {text}");
        }
        void Write(string address, T type, string value)
        {
            client.Write(address, type, value, 0);
            Expect(address, type, value, value.Split(',').Length);
        }
        void Reject(Action call)
        {
            try { call(); }
            catch (PlcProtocolException e) when (e.FailureScope == PlcReadFailureScope.Tag) { return; }
            throw new InvalidDataException($"{index} 应拒绝无效点操作");
        }
        void Batch(PlcBatchReadRequest a, PlcBatchReadRequest b, PlcBatchReadRequest c, bool middle = true)
        {
            var items = ((IPlcBatchReadClient)client).ReadMany([a, b, c]);
            Check(items.Count == 3 && items[0].Success && items[1].Success == middle && items[2].Success,
                $"{index} 批读失败 " + string.Join(",", items.Select(x => x.Request.Address + " " + x.ErrorMessage)));
        }
        switch (index)
        {
            case 2 or 6:
                Expect("D100", T.Int16, "1234");
                Expect("D102", T.Float, "23.5");
                Write("D100", T.Int16, "222");
                Write("D100.0", T.Bool, "true");
                Expect("D100", T.Int16, "223");
                Write("M0", T.BoolArray, "false,true,true,false,true");
                Write("D110", T.Int16Array, "1,2,3,4");
                break;
            case 3:
                Expect("D102", T.Float, "25.5");
                Write("D100", T.Int16, "-12");
                Write("CIO100.00", T.Bool, "false");
                Write("CIO100.15", T.BoolArray, "true,true,false");
                Expect("CIO100", T.UInt16, "32768");
                Batch(new("D100", T.Int16, 1, 0), new("W0", T.UInt16, 1, 0), new("E1_0", T.UInt16, 1, 0));
                break;
            case 4:
                Expect("DB1.DBB20", T.String, "S7 PLC", 32);
                var s7 = (S7Client)client;
                s7.Write("DB1.DBB20", T.String, "Accepted", 32, 0);
                Expect("DB1.DBB20", T.String, "Accepted", 32);
                Reject(() => s7.Write("DB1.DBB20", T.String, "Too wide", 254, 0));
                Expect("DB1.DBW54", T.Int16, "875");
                Expect("DB1.DBB20", T.String, "Accepted", 32);
                Reject(() => client.Write("DB99.DBW0", T.Int16, "10", 0));
                Write("DB1.DBW10", T.Int16Array, "11,22,33");
                Write("MW10", T.Int16, "-321");
                Write("I0.0", T.Bool, "false");
                Write("DB1.DBD4", T.Float, "34.5");
                Write("DB1.DBX0.0", T.Bool, "true");
                Write("Q0.0", T.Bool, "true");
                Batch(new("DB1.DBB0", T.Byte, 1, 0), new("DB99.DBW0", T.Int16, 1, 0), new("M0.0", T.Bool, 1, 0), false);
                break;
            case 5:
                Expect("Program:MainProgram.Speed", T.Float, "48.5");
                Write("Program:MainProgram.Speed", T.Float, "25.69");
                Write("Speed", T.Float, "12.25");
                Reject(() => client.Write("Speed", T.Int16, "12", 0));
                Expect("Speed", T.Float, "12.25");
                Write("Counter", T.Int32, "6543");
                Write("Values[1]", T.Int32Array, "11,22");
                Write("Flags", T.BoolArray, "true,true,false");
                Write("Message", T.String, "HELLO");
                Batch(new("Speed", T.Float, 1, 0), new("Missing", T.Int32, 1, 0), new("Running", T.Bool, 1, 0), false);
                break;
            case 7:
                Write("N7:0", T.Int16, "-53");
                Write("B3:0/1", T.Bool, "false");
                Write("F8:0", T.Float, "13.25");
                Write("ST9:0", T.String, "ABC");
                Write("T4:0.ACC", T.Int16, "15");
                break;
            case 8 when options.Contains("Implicit"):
                Expect("Input:0", T.ByteArray, "1,2,3,4,5,6,7,8", 8);
                client.Write("Output:0", T.ByteArray, "10,20,30,40,50,60,70,80", 0);
                for (int retry = 0; retry < 40 && d.Get("@0x04/100/3") != "10,20,30,40,50,60,70,80"; retry++)
                    await Task.Delay(50);
                Check(d.Get("@0x04/100/3") == "10,20,30,40,50,60,70,80", "周期输出未到达");
                break;
            case 8:
                Expect("@0x01/1/7", T.String, "EtherNet/IP Adapter");
                Write("@0x64/1/1", T.Int16, "333");
                Write("Assembly:100", T.ByteArray, "1,2,3,4,5,6,7,8");
                break;
            case 17:
                Write("D0", T.Int16, "999");
                Write("HC0", T.Int32, "-123456");
                Write("D0.0", T.Bool, "false");
                Expect("D0", T.Int16, "998");
                Batch(new("X0.3", T.Bool, 1, 0), new("D0", T.Int16, 1, 0), new("HC0", T.Int32, 1, 0));
                break;
            case 32:
                Write("DATA/0/1", T.Int16, "123");
                Write("MAP/0", T.UInt16, "456");
                Expect("INPUT", T.ByteArray, "123,0,2,1", 4);
                break;
            case 33:
                Expect("ActualSpeed", T.Int16, "1450");
                Expect("Fault", T.Bool, "false");
                Expect("ProductName", T.String, "GD350 Simulator");
                if (options.Contains("74") || options.Contains("75") || options.Contains("76") || options.Contains("77"))
                    Expect("PZD12", T.UInt16, "120");
                break;
        }
    }

    // Check AMS/TCP directly so that the suite needs no installed TwinCAT router.
    private static async Task Ads(int port)
    {
        using var client = new TcpClient();
        using var stop = new CancellationTokenSource(5000);
        await client.ConnectAsync(IPAddress.Loopback, port, stop.Token);
        var stream = client.GetStream();
        int invoke = 0;
        static byte[] U(uint n) => BitConverter.GetBytes(n);
        async Task<byte[]> Send(int command, byte[] data)
        {
            var h = new byte[38];
            Wire.U32(h, 2, data.Length + 32);
            h[6] = 127; h[9] = 1; h[10] = 1; h[11] = 1;
            Wire.U16(h, 12, 851);
            Wire.U16(h, 20, 30000);
            Wire.U16(h, 22, command);
            Wire.U16(h, 24, 4);
            Wire.U32(h, 26, data.Length);
            Wire.U32(h, 34, ++invoke);
            await stream.WriteAsync(h.Concat(data).ToArray(), stop.Token);
            var reply = await Wire.ReadAsync(stream, 38, stop.Token);
            Check(Wire.U32(reply, 34) == invoke && Wire.U16(reply, 12) == 30000 && Wire.U16(reply, 20) == 851, "AMS 路由或序号不匹配");
            return await Wire.ReadAsync(stream, (int)Wire.U32(reply, 26), stop.Token);
        }
        byte[] state = await Send(4, []);
        Check(Wire.U16(state, 4) == 5, "ADS 状态无效");
        byte[] name = Encoding.ASCII.GetBytes("MAIN.Counter\0");
        byte[] result = await Send(9, [.. U(0xF003), .. U(0), .. U(4), .. U((uint)name.Length), .. name]);
        uint handle = Wire.U32(result, 8);
        var write = await Send(3, [.. U(0xF005), .. U(handle), .. U(4), .. U(456)]);
        Check(Wire.U32(write, 0) == 0, "ADS 写失败");
        var sum = await Send(9, [.. U(0xF080), .. U(2), .. U(14), .. U(24), .. U(0xF005), .. U(handle), .. U(4), .. U(0x4020), .. U(0), .. U(2)]);
        Check(Wire.U32(sum, 16) == 456 && Wire.U16(sum, 20) == 100, "ADS Sum Read 失败");
        await Send(3, [.. U(0xF006), .. U(0), .. U(4), .. U(handle)]);
        var gone = await Send(2, [.. U(0xF005), .. U(handle), .. U(4)]);
        Check(Wire.U32(gone, 0) != 0, "ADS 释放后仍可读");
    }
}
