using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using IPC.Plc.Communication.Core;
using IPC.Plc.Drivers;
using Sim;
using T = IPC.Plc.Communication.Core.PlcDataType;

public static class RobotChecks
{
    public static async Task RunAsync()
    {
        var drivers = DriverCatalog.CreateAll();
        foreach (var test in Enumerable.Range(40, 18).Concat(new[] { 154, 155 }))
        {
            int index = test % 100;
            await using var lab = Lab.Create(index);
            var d = lab.Device;
            d.Host = "127.0.0.1";
            d.Interval = 80;
            d.Port = 0;
            if (test == 154) d.Parameter = "active;id=7";
            if (test == 155) d.Parameter = "queue=ipc-gateway-cfx;user=sim;pass=sim";
            if (test == 53) d.Set("Trace.Angle.Values", string.Join(',', Enumerable.Repeat("77.5", 5000)));
            if (d.Transport == "Custom")
            {
                using var temp = new TcpListener(IPAddress.Loopback, 0);
                temp.Start();
                d.Port = ((IPEndPoint)temp.LocalEndpoint).Port;
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                if (index == 41) await TestHttps(lab, timeout.Token);
                else
                {
                    if (test != 154) await lab.StartAsync();
                    var driver = drivers.Single(x => x.DriverId == lab.Profile.DriverId);
                    await Verify(driver, lab, test >= 100, timeout.Token);
                }
                Console.WriteLine($"通过 {index} {lab.Profile.DriverId}" + (test == 154 ? " 主动" : test == 155 ? " PLAIN" : ""));
            }
            catch (Exception e)
            {
                throw new InvalidOperationException($"{index} {lab.Profile.DriverId} {e.Message}\n" + string.Join("\n", d.Messages.TakeLast(8)), e);
            }
        }
    }

    // Only this test client pins this temporary PFX. The machine's trusted certificate store is not changed.
    private static async Task TestHttps(Lab lab, CancellationToken ct)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-2), DateTimeOffset.UtcNow.AddHours(1));
        string path = Path.GetTempFileName();
        string pass = Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllBytesAsync(path, cert.Export(X509ContentType.Pfx, pass), ct);
            lab.Device.Parameter = $"pfx={path};password={pass}";
            await lab.StartAsync();
            using var client = new HttpClient(new HttpClientHandler
            {
                UseProxy = false,
                Credentials = new NetworkCredential("Default User", "robotics"),
                ServerCertificateCustomValidationCallback = (_, peer, _, _) => peer != null && peer.RawData.AsSpan().SequenceEqual(cert.RawData)
            })
            { BaseAddress = new Uri($"https://127.0.0.1:{lab.Device.Port}/") };
            string state = await client.GetStringAsync("rw/panel/ctrl-state", ct);
            if (!state.Contains("motoron")) throw new InvalidDataException(state);
            const string uri = "rw/rapid/symbol/RAPID/T_ROB1/MainModule/count/data";
            using var post = await client.PostAsync(uri + "?mastership=implicit", new FormUrlEncodedContent(new Dictionary<string, string> { { "value", "72" } }), ct);
            if (post.StatusCode != HttpStatusCode.NoContent || !(await client.GetStringAsync(uri, ct)).Contains(">72<"))
                throw new InvalidDataException("RWS 2 写回失败");
        }
        finally { File.Delete(path); }
    }

    private static async Task Verify(IProtocolDriver driver, Lab lab, bool alternative, CancellationToken ct)
    {
        var d = lab.Device;
        var cfg = new PlcConnectionOptions
        {
            Protocol = driver.Protocol,
            DriverId = driver.DriverId,
            Host = d.Host,
            Port = d.Port,
            Rack = d.Index == 54 && alternative ? 7 : 0,
            TimeoutMilliseconds = 5000,
            Transport = d.Transport == "UDP" ? NetworkTransport.Udp : NetworkTransport.Tcp,
            Username = d.Index == 40 ? "Default User" : d.Index == 55 && alternative ? "sim" : "",
            Password = d.Index == 40 ? "robotics" : d.Index == 55 && alternative ? "sim" : "",
            DriverOptionsJson = d.Index switch
            {
                40 => """{"rwsSubscriptions":"IO/Local/DRV_1/diReady,RAPID/T_ROB1/MainModule/count"}""",
                46 => """{"rtdeInputs":"input_int_register_24,input_bit_register_64,input_double_register_24"}""",
                52 => """{"readMode":"Sample"}""",
                53 => """{"alarms":"On","traceTypes":"1,2","traceRevision":"003","traceFormat":"Int16LE"}""",
                54 => $$"""{"hsmsMode":"{{(alternative ? "Passive" : "Active")}}","writableEcids":"100","managedRptids":"2","managedCeids":"101","managedVids":"100,101"}""",
                55 => """{"queue":"ipc-gateway-cfx","source":"IPC.SIM.1","cfxTransport":"amqp"}""",
                _ => "{}"
            }
        };
        using var client = driver.CreateClient(cfg);
        var session = (IAsyncPlcClient)client;
        if (alternative && d.Index == 54)
        {
            // Start the passive host first so that the equipment can actively open the HSMS socket.
            var accepting = session.ConnectAsync(ct).AsTask();
            await Task.Delay(150, ct);
            await lab.StartAsync();
            await accepting;
        }
        else await session.ConnectAsync(ct);
        async Task Check(string name, T type, string expected, int count = 1, int offset = 0)
        {
            object? result = (await session.ReadAsync(name, type, count, offset, ct)).Value;
            string Text(object? obj) => Convert.ToString(obj, CultureInfo.InvariantCulture) ?? "";
            string value = result is Array a ? string.Join(',', a.Cast<object>().Select(Text)) : Text(result);
            if (value != expected) throw new InvalidDataException($"{name} 返回 {value}，预期 {expected}");
        }
        async Task Write(string name, T type, string value, int count = 1)
        {
            await session.WriteAsync(name, type, value, 0, ct);
            await Check(name, type, value, count);
        }
        async Task Eventually(Func<Task> check)
        {
            for (int n = 0; ; n++)
                try { await check(); return; }
                catch (Exception) when (n < 50 && !ct.IsCancellationRequested) { await Task.Delay(60, ct); }
        }

        switch (d.Index)
        {
            case 40:
                await Check("STATE", T.String, "motoron");
                await Check("ELOG/0/LATEST/Code", T.Int32, "10010");
                await Eventually(() => Check("SUBSCRIPTION", T.String, "Subscribed (2)"));
                d.Set("IO/Local/DRV_1/diReady", "false");
                await Eventually(() => Check("IO/Local/DRV_1/diReady", T.Bool, "False"));
                await Write("RAPID/T_ROB1/MainModule/count", T.Int32, "83");
                break;
            case 42:
                await Check("%R12", T.String, "FANUC", 8);
                await Write("%R1", T.Int16, "-42");
                await Write("%R4", T.FloatArray, "3.5,4.5,5.5,6.5", 4);
                break;
            case 43 or 44:
                await Check("$IN[1]", T.Bool, "True");
                await Write("PART_COUNT", T.Int32, "74");
                if (d.Index == 44)
                {
                    await Write("$POS_ACT", T.String, "坐标");
                    var batch = await ((IAsyncPlcBatchReadClient)client).ReadManyAsync([new("PART_COUNT", T.Int32, 1, 0),
                        new("UNKNOWN", T.Int32, 1, 0), new("$IN[1]", T.Bool, 1, 0)], ct);
                    if (!batch[0].Success || batch[1].Success || !batch[2].Success) throw new InvalidDataException("C3 逐项状态错误");
                }
                break;
            case 45:
                await Check("Robot/Pose/@X", T.Double, "425.25");
                await Check("Robot/Ready", T.Bool, "True");
                break;
            case 46:
                await Check("actual_q", T.DoubleArray, "-1.1,0.8", 2, 1);
                await Write("input_int_register_24", T.Int32, "200");
                await Write("input_bit_register_64", T.Bool, "True");
                await Write("input_double_register_24", T.Double, "-3.25");
                break;
            case 47:
                await Check("joint_actual_position/0", T.Double, "0.1");
                await Check("din", T.BoolArray, "False,True", 2, 1);
                break;
            case 48:
                await Check("GetPose", T.DoubleArray, "425,25,300", 3);
                await Write("OutputInt/4", T.Int32, "72");
                break;
            case 49 or 50:
                await Check("RobotMode", T.UInt64, "5");
                await Check("QActual", T.DoubleArray, "-30,70", 2, 1);
                if (d.Index == 49) await Check("SafetyOIn", T.UInt16, "1");
                else await Check("VMain", T.Double, "48");
                break;
            case 51:
                await Check("Running", T.Bool, "True");
                await Check("JOB/1/Name", T.String, "WELD_A");
                await Check("POS/101/1", T.Int32, "425000");
                await Write("D0", T.Int32, "-70000");
                await Write("S32/1", T.String, "TEST");
                break;
            case 52:
                await Check("path_position", T.DoubleArray, "42.1,25.8,13.2", 3);
                var got = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using (await ((IAsyncPlcSubscriptionClient)client).SubscribeAsync([new("count", "part_count", T.Int64, 1, 0)],
                    new PlcSubscriptionOptions { PublishingIntervalMs = 100 }, update =>
                    {
                        if (update.Result?.Value is 77L) got.TrySetResult();
                        return ValueTask.CompletedTask;
                    }, ct))
                {
                    d.Set("part_count", "77");
                    await got.Task.WaitAsync(ct);
                }
                break;
            case 53:
                await Eventually(() => Check("Torque", T.Double, "12.55"));
                await Eventually(() => Check("Trace.Torque.Values", T.DoubleArray, "11,12.55", 2, 6));
                await Check("Trace.Angle.Values", T.DoubleArray, "77.5,77.5", 2, 4998);
                await Check("Alarm.Code", T.String, "E001");
                break;
            case 54:
                await Check("SV:100", T.Int32, "42");
                await Check("SV:102", T.Int16Array, "20,30", 2, 1);
                await Check("SVINFO:100#/1", T.String, "Part count");
                await Write("EC:100", T.Int32, "999");
                await session.WriteAsync("RPT:2", T.String, "[100,101]", 0, ct);
                await session.WriteAsync("LINK:101", T.String, "[2]", 0, ct);
                await session.WriteAsync("EVENTENABLE:101", T.String, "true", 0, ct);
                await Eventually(() => Check("CEID:101#/Reports/0/1/0", T.Int32, "42"));
                await Eventually(() => Check("ALID:1#/Active", T.Bool, "False"));
                break;
            case 55:
                await Eventually(() => Check("CFX.Production.WorkStarted#/MessageBody/Lane", T.Int32, "1"));
                await Check("CFX.Production.WorkCompleted#/MessageBody/Result", T.String, "Completed");
                break;
            case 56:
                await Eventually(() => Check("BoardArrived#/UpstreamLaneId", T.Int32, "1"));
                await Eventually(() => Check("BoardDeparted#/DownstreamLaneId", T.Int32, "1"));
                break;
            case 57:
                await Check("MEAS:VOLT:DC?", T.Double, "24.125");
                await Check("FETC?", T.DoubleArray, "24.125,24.25", 2);
                await Check("TRAC:DATA?", T.ByteArray, "10,13,127,255", 4, 4);
                break;
        }
        await session.DisconnectAsync(ct);
    }
}
