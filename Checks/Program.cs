using Sim;
using IPC.Plc.Communication.Infrastructure;
using IPC.Plc.Communication.Core;
using IPC.Plc.Drivers;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Globalization;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
foreach (var driver in DriverCatalog.CreateAll()) PlcDriverPluginRegistry.RegisterBuiltIn(driver);
var profiles = Catalog.Families.SelectMany(g => g.Items).Order().ToArray();
if (!profiles.SequenceEqual(Enumerable.Range(0, 64))) throw new Exception("页签缺失或重复");
var registered = PlcDriverPluginRegistry.GetRegisteredDrivers();
var failures = new List<string>();
async Task Run(string group, Func<Task> test)
{
    try { await test().WaitAsync(TimeSpan.FromMinutes(2)); Console.WriteLine($"PASS {group}"); }
    catch (Exception e) { Console.WriteLine($"FAIL {group}  {e}"); failures.Add(group); }
}
bool Enabled(string name) => args.Length == 0 || args.Contains(name);
if (Enabled("catalog"))
    foreach (var i in profiles)
        await Run("Seed " + i, async () =>
        {
            var profile = Catalog.All[i];
            if (!registered.Any(d => d.DriverId == profile.DriverId)) throw new Exception(profile.DriverId);
            await using var lab = Lab.Create(i);
            if (lab.Device.Points.Count == 0) throw new Exception("无示例点");
            lab.Refresh();
            lab.Replace(lab.Device.Points);
        });
if (Enabled("field"))
{
    foreach (int i in new[] { 0, 1, 28, 29, 30, 34, 35, 36, 37, 38, 39 })
        await Run(Catalog.All[i].Name, () => Field(i, ""));
    await Run("SNMP v1", () => Field(39, "v1"));
    await Run("SNMP v3", () => Field(39, "v3"));
    await Run("Sparkplug", () => Field(37, "spark"));
    await Run("Serial frames", Serial);
    await Run("Modbus registers", Registers);
    await Run("动态点表和重连", Stress);
}
if (Enabled("length")) await Run("点位长度与旧点表", PointLengthChecks.RunAsync);
if (Enabled("plc")) await Run("PLC", PlcChecks.RunAsync);
if (Enabled("program")) await Run("PLC 程序运行与 S7 回环", ProgramChecks.RunAsync);
if (Enabled("native")) await Run("Native", NativeChecks.RunAsync);
if (Enabled("robots")) await Run("Robots", RobotChecks.RunAsync);
Console.WriteLine("失败数 " + failures.Count + "  " + string.Join(", ", failures));
return failures.Count > 0 ? 1 : 0;

static async Task Field(int i, string mode)
{
    await using var lab = Lab.Create(i);
    var d = lab.Device;
    d.Interval = 100;
    bool udp = i is 1 or 34 or 35 or 39;
    if (udp)
    {
        using var c = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        d.Port = ((IPEndPoint)c.Client.LocalEndPoint!).Port;
    }
    else
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(); d.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
    }
    try
    {
        await lab.StartAsync();
        var opt = new PlcConnectionOptions
        {
            DriverId = lab.Profile.DriverId,
            Host = d.Host,
            Port = d.Port,
            Rack = d.Station,
            TimeoutMilliseconds = 4000,
            Transport = udp ? NetworkTransport.Udp : NetworkTransport.Tcp,
            OpcUaAutoTrustServerCertificate = true,
            Protocol = Enum.Parse<PlcProtocol>(PlcDriverPluginRegistry.GetRegisteredDrivers().Single(x => x.DriverId == lab.Profile.DriverId).Protocol),
            DriverOptionsJson = i switch
            {
                34 => """{"group":"239.192.1.1","connectionId":"1","nic":"127.0.0.1"}""",
                39 when mode == "v1" => """{"snmpVersion":"V1"}""",
                39 when mode == "v3" => """{"snmpVersion":"V3","snmpUserName":"sim"}""",
                37 when mode == "spark" => """{"mqttPayloadMode":"SparkplugB"}""",
                _ => "{}"
            }
        };
        if (i == 38) for (int k = 0; k < 200 && lab.Running && !d.Messages.Any(s => s.Contains("opc.tcp://")); k++) await Task.Delay(50);
        if (!lab.Running) throw new Exception(lab.Error);
        using var client = PlcClientFactory.Create(opt);
        client.Connect();
        if (i is 36 or 37) await Task.Delay(600);
        var p = d.Points[i switch { 35 => 2, 36 => 5, 37 when mode == "spark" => 2, 39 => 2, _ => 0 }];
        var type = Enum.Parse<PlcDataType>(p.Type);
        double Read() => Convert.ToDouble(client.Read(p.Address, type, 1, 0).Value, CultureInfo.InvariantCulture);
        double initial = double.Parse(p.Value, CultureInfo.InvariantCulture);
        double actual = Read();
        if (Math.Abs(actual - initial) > .01) throw new Exception($"预期 {initial} 实际 {actual}");
        if (lab.Profile.Writable)
        {
            client.Write(p.Address, type, "49", 0);
            await Task.Delay(400);
            if (Math.Abs(Read() - 49) > .01) throw new Exception("写入回读不匹配");
            lab.Refresh();
            if (Math.Abs(double.Parse(p.Value, CultureInfo.InvariantCulture) - 49) > .01) throw new Exception("点表与客户端不一致");
        }
        client.Disconnect();
    }
    catch { foreach (var line in d.Messages.TakeLast(8)) Console.WriteLine(line); throw; }
}

static async Task Serial()
{
    static async Task Case(int index, byte[] frame, byte[] reply)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var tx = new TcpClient();
        await tx.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
        using var rx = await listener.AcceptTcpClientAsync();
        using var token = new CancellationTokenSource(2500);
        var proto = Catalog.NewProtocol(index);
        var d = new Device(index) { Station = index == 61 ? 0 : 1 };
        proto.Seed(d);
        foreach (var p in d.Points) proto.Apply(d, p);
        var server = proto.ServeAsync(d, rx.GetStream(), token.Token);
        await tx.GetStream().WriteAsync(frame, token.Token);
        var actual = await Wire.ReadAsync(tx.GetStream(), reply.Length, token.Token);
        if (!actual.SequenceEqual(reply)) throw new InvalidDataException(index + " 串口响应 " + Convert.ToHexString(actual));
        token.Cancel();
        try { await server; } catch (OperationCanceledException) { }
    }
    static byte[] Hex(string s) => Convert.FromHexString(s);
    static byte[] Text(string s) => Encoding.ASCII.GetBytes(s);
    await Case(58, Hex("010300000001840A"), Hex("010302007BF867"));
    await Case(59, Text(":010300000001FB\r\n"), Text(":010302007B7F\r\n"));
    static string Fx(string body) => "\u0002" + body + "\u0003" + body.Aggregate(3, (v, c) => v ^ c).ToString("X2");
    await Case(60, Text(Fx("RRD000001")), Text(Fx("002A")));
    static string Q(string body) => body + (body.Sum(c => c) & 255).ToString("X2");
    await Case(61, Text("\u0005" + Q("F90000FF0004010000D*0000000001")), Text("\u0002" + Q("F90000FF00002A\u0003")));
    await Case(62, Text("t60184041600000000000\r"), Text("t58184B41600027000000\r"));
}

static async Task Stress()
{
    foreach (var i in new[] { 0, 1, 2, 3, 4, 5, 6, 58, 59 })
    {
        await using var lab = Lab.Create(i);
        var d = lab.Device;
        lab.Replace(Samples.Stress(i));
        lab.Refresh();
        if (d.Points.Count != (i switch { 4 => 1500, 2 or 6 => 2000, _ => 1000 })) throw new Exception("动态点表数量错误");
        if (i is 58 or 59) continue;
        d.Interval = 100;
        d.Port = 0;
        string original = d.Points[1].Value;
        await lab.StartAsync();
        using var timeout = new CancellationTokenSource(3000);
        while (true)
        {
            await Task.Delay(40, timeout.Token);
            lock (d.Sync)
            {
                lab.Refresh(0, 3);
                if (original != d.Points[1].Value) break;
            }
        }
        lab.Hold = true;
        string held;
        lock (d.Sync) held = d.Points[1].Value;
        await Task.Delay(170);
        if (d.Points[1].Changes < 1 || d.Points[1].LastChange == default) throw new Exception($"点位没有记录变化 {i}");
        if (held != d.Points[1].Value || d.Messages.Any(x => x.Contains("停止变化"))) throw new Exception($"动态点表异常 {i}");
        await lab.StopAsync();
        await lab.StartAsync();
        if (!lab.Running) throw new Exception($"重启失败 {i}");
    }
}

static async Task Registers()
{
    await using var lab = Lab.Create(0);
    var d = lab.Device; d.Port = 0;
    await lab.StartAsync();
    using var a = new TcpClient(); using var b = new TcpClient();
    await a.ConnectAsync(IPAddress.Loopback, d.Port); await b.ConnectAsync(IPAddress.Loopback, d.Port);
    using var timeout = new CancellationTokenSource(3000);
    async Task Check(TcpClient client, string tx, string rx)
    {
        var expected = Convert.FromHexString(rx);
        await client.GetStream().WriteAsync(Convert.FromHexString(tx), timeout.Token);
        var reply = await Wire.ReadAsync(client.GetStream(), expected.Length, timeout.Token);
        if (!reply.SequenceEqual(expected)) throw new Exception(Convert.ToHexString(reply));
    }
    await Check(a, "003A0000000B0110000000020412345678", "003A00000006011000000002");
    await Check(b, "007D00000006010300000002", "007D0000000701030412345678");
    await Check(b, "007E000000060103FFFF0002", "007E00000003018302");
    await lab.StopAsync();
    await lab.StartAsync();
    using var c = new TcpClient(); await c.ConnectAsync(IPAddress.Loopback, d.Port);
    await Check(c, "007D00000006010300000002", "007D0000000701030412345678");
}
