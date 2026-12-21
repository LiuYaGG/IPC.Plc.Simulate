using System.Globalization;
using System.Net;
using System.Net.Sockets;
using IPC.Plc.Communication.Core;
using IPC.Plc.Drivers;
using Sim;

public static class NativeChecks
{
    public static async Task RunAsync()
    {
        var drivers = DriverCatalog.CreateAll();
        int cases = 0;
        foreach (var profile in Sim.Catalog.All.Where(x => x.Index is >= 10 and <= 16 or >= 18 and <= 27 or 31))
            foreach (string mode in profile.Modes)
                foreach (bool alternative in new[] { false, true })
                {
                    int id = profile.Index;
                    if (alternative && id is not (12 or 13 or 19 or 20 or 26 or 27)) continue;
                    await using var lab = Lab.Create(id);
                    var d = lab.Device;
                    d.Host = "127.0.0.1";
                    d.Transport = mode;
                    d.Interval = 50;
                    d.Port = 0;
                    if (id == 22)
                    {
                        using var temp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                        d.Port = ((IPEndPoint)temp.Client.LocalEndPoint!).Port;
                    }
                    if (alternative)
                    {
                        d.Station = id switch { 12 => 8, 19 => 16, 20 => 7, 26 => 15, 27 => 4, _ => 1 };
                        d.Parameter = id switch { 12 => "FP2", 13 => "008", _ => "" };
                    }
                    var driver = drivers.Single(x => x.DriverId == profile.DriverId);
                    var options = new PlcConnectionOptions
                    {
                        Host = d.Host,
                        Port = d.Port,
                        Rack = d.Station,
                        DriverId = driver.DriverId,
                        Protocol = driver.Protocol,
                        Transport = mode == "TCP" ? NetworkTransport.Tcp : NetworkTransport.Udp,
                        DriverOptionsJson = (id, alternative) switch
                        {
                            (22, _) => """{"exchangeId":"1"}""",
                            (12, true) => """{"datMode":"FP2-ET-LAN"}""",
                            (13, true) => """{"fp7Station":"8"}""",
                            (27, true) => """{"wireFormat":"ASCII"}""",
                            _ => "{}"
                        }
                    };
                    await lab.StartAsync();
                    options.Port = d.Port;
                    try
                    {
                        using var client = driver.CreateClient(options);
                        client.Connect();
                        var requests = new List<PlcBatchReadRequest>();
                        foreach (var p in d.Points.ToArray())
                        {
                            if (id == 22 && !p.Address.Contains(':')) continue;
                            int count = id == 22 && p.Type == "String" ? 20 : 1;
                            var type = Enum.Parse<PlcDataType>(p.Type);
                            string expected = type == PlcDataType.Bool ? Codec.True(p.Value).ToString() : p.Value;
                            Read(client, p.Address, type, expected, count);
                            requests.Add(new(p.Address, type, count, 0));
                        }
                        if (client is IPlcBatchReadClient batch)
                        {
                            var results = batch.ReadMany(requests);
                            if (results.Count != requests.Count) throw new InvalidDataException("批量读取返回数量错误");
                            foreach (var r in results)
                                if (!r.Success) throw new InvalidDataException($"{r.Request.Address} 批量读取失败 {r.ErrorMessage}");
                        }
                        TestWrites(client, lab);
                        client.Disconnect();
                        cases++;
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException($"{profile.Name} {options.Transport} 站号 {d.Station} 回环测试失败", ex);
                    }
                    finally { await lab.StopAsync(); }
                }
        Console.WriteLine($"原生 PLC 和 CPL 通过 {cases} 组回环测试");
        DaChecks.Run();
    }

    private static void Read(IPlcClient client, string address, PlcDataType type, string expected, int count = 1)
    {
        var result = client.Read(address, type, count, 0).Value;
        static string Text(object value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        string actual = result is Array values ? string.Join(",", values.Cast<object>().Select(Text)) : Text(result);
        if (actual != expected) throw new InvalidDataException($"{address} 读取 {actual}，预期 {expected}");
    }

    private static void TestWrites(IPlcClient client, Lab lab)
    {
        void Verify(string address, PlcDataType type, string value)
        {
            client.Write(address, type, value, 0);
            Read(client, address, type, value, value.Split(',').Length);
            lab.Refresh();
            if (lab.Device.Find(address) is { } p && p.Type == type.ToString() && p.Value != value)
                throw new InvalidDataException($"{address} 点表未同步");
        }
        void Bits(string a, int n) => Verify(a, PlcDataType.BoolArray, string.Join(",", Enumerable.Range(0, n).Select(x => x % 5 is 0 or 1)));
        void Words(string a, int n) => Verify(a, PlcDataType.Int16Array, string.Join(",", Enumerable.Range(0, n).Select(x => (short)(x * x - 1000))));
        switch (lab.Device.Index)
        {
            case 10: Verify("DM200", PlcDataType.Float, "-1.25"); Bits("R15", 300); Words("EM100", 260); break;
            case 11: Verify("DT102", PlcDataType.Float, "9.25"); Bits("R10F", 21); Words("FL100", 68); break;
            case 12:
                Verify("DT100", PlcDataType.UInt16, "65535");
                Verify("DT100.7", PlcDataType.Bool, "False");
                Read(client, "DT100", PlcDataType.UInt16, "65407");
                Bits("R10F", 65); Words("FL100", 2200);
                break;
            case 14:
                Verify("D100", PlcDataType.Int16, "0");
                Verify("UB400643", PlcDataType.Bool, "True");
                Read(client, "D100", PlcDataType.UInt16, "8");
                Bits("Y10", 2500); Words("R500", 240);
                break;
            case 15: Bits("M100", 1941); Words("D1234567", 260); break;
            case 18: Verify("D100", PlcDataType.Float, "-123.75"); Bits("M1024", 300); Words("R128", 140); break;
            case 19:
                Verify("D100.B", PlcDataType.Bool, "True");
                Read(client, "D100", PlcDataType.UInt16, "2064");
                Verify("C200", PlcDataType.Int32, "1234567");
                Verify("D9000", PlcDataType.UInt16, "4112");
                Read(client, "SD0", PlcDataType.UInt16, "4112");
                Bits("M100", 1300); Words("R500", 160);
                break;
            case 20: Verify("M10.0", PlcDataType.Double, "100.5"); Words("M3.1234567", 520); break;
            case 21:
                Verify("%M1", PlcDataType.Bool, "True");
                Bits("%M4", 1070);
                Read(client, "%M1", PlcDataType.Bool, "True");
                Words("%R1024", 512);
                break;
            case 23:
                Bits("%MX13", 40); Words("%DW500", 240);
                Verify("%DW100", PlcDataType.Int16, "1");
                Read(client, "%DX1600", PlcDataType.Bool, "True");
                break;
            case 24: Bits("M10F", 256); Words("D100", 64); break;
            case 25:
                Verify("P1-D0100", PlcDataType.Int16, "876");
                Read(client, "P2-D0100", PlcDataType.Int16, "234");
                Bits("P2-M0010", 150); Words("B0020", 530);
                break;
            case 26: Bits("COIL99", 1104); Words("HR1234", 1048); Verify("HR100", PlcDataType.Float, "13.625"); break;
            case 27: Bits("I1", 256); Words("D100", 64); Verify("Y201", PlcDataType.Bool, "True"); Verify("W1", PlcDataType.Float, "42.375"); break;
            case 31: Words("4096", 60); break;
        }
    }
}
