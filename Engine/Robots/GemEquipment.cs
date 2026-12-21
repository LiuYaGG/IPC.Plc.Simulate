using Secs4Net;
using static Secs4Net.Item;

namespace Sim;

internal sealed class GemEquipment : Protocol
{
    private sealed class Logger : ISecsGemLogger { }
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public override void Seed(Device d)
    {
        d.Add("SV:100", "Int32", "42");
        d.Add("SV:101", "Double", "24.5");
        d.Add("SV:102", "Int16Array", "10,20,30,40");
        d.Add("EC:100", "Int32", "1000");
        d.Add("EC:101", "Double", "25.5");
        d.Add("SVINFO:100", "String", "Part count");
        d.Add("ECINFO:100", "String", "Limit");
        d.Add("RPT:1", "String", "100,101");
        d.Add("LINK:100", "String", "1");
        d.Add("EVENTENABLE:100", "Bool", "true");
        d.Add("ALID:1", "Bool", "false");
        d.Add("ALID:1#/Text", "String", "Door open");
    }

    private static Item Value(PointValue? point)
    {
        if (point == null) return L();
        string type = point.Type.Replace("Array", "", StringComparison.Ordinal);
        if (type == "String") return A(point.Value);
        var v = point.Value.Trim('[', ']').Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return type switch
        {
            "Bool" => Item.Boolean(v.Select(Codec.True).ToArray()),
            "Byte" => B(v.Select(x => byte.Parse(x, Inv)).ToArray()),
            "UInt8" => U1(v.Select(x => byte.Parse(x, Inv)).ToArray()),
            "UInt16" => U2(v.Select(x => ushort.Parse(x, Inv)).ToArray()),
            "UInt32" => U4(v.Select(x => uint.Parse(x, Inv)).ToArray()),
            "UInt64" => U8(v.Select(x => ulong.Parse(x, Inv)).ToArray()),
            "Int8" => I1(v.Select(x => sbyte.Parse(x, Inv)).ToArray()),
            "Int16" => I2(v.Select(x => short.Parse(x, Inv)).ToArray()),
            "Int32" => I4(v.Select(x => int.Parse(x, Inv)).ToArray()),
            "Int64" => I8(v.Select(x => long.Parse(x, Inv)).ToArray()),
            "Float" => F4(v.Select(x => float.Parse(x, Inv)).ToArray()),
            "Double" => F8(v.Select(x => double.Parse(x, Inv)).ToArray()),
            _ => L()
        };
    }

    private static string Text(Item item)
    {
        string ListOf<T>() where T : unmanaged, IEquatable<T> => string.Join(',', item.GetMemory<T>().ToArray().Select(v => Convert.ToString(v, Inv)));
        return item.Format switch
        {
            SecsFormat.ASCII or SecsFormat.JIS8 => item.GetString(),
            SecsFormat.Boolean => ListOf<bool>(),
            SecsFormat.Binary or SecsFormat.U1 => ListOf<byte>(),
            SecsFormat.U2 => ListOf<ushort>(),
            SecsFormat.U4 => ListOf<uint>(),
            SecsFormat.U8 => ListOf<ulong>(),
            SecsFormat.I1 => ListOf<sbyte>(),
            SecsFormat.I2 => ListOf<short>(),
            SecsFormat.I4 => ListOf<int>(),
            SecsFormat.I8 => ListOf<long>(),
            SecsFormat.F4 => ListOf<float>(),
            SecsFormat.F8 => ListOf<double>(),
            _ => throw new InvalidDataException("SECS 编号或数值无效")
        };
    }

    private static Item Id(string id) => uint.TryParse(id, out var n) ? U4(n) : A(id);

    private static Item Query(Device d, Item request, string area, bool info)
    {
        Item Entry(string id, Item key)
        {
            var point = d.Find(area + ":" + id);
            if (!info || point == null) return Value(point);
            string name = d.Get(area + "INFO:" + id, area + id);
            return area == "SV" ? L(key, A(name), A("")) : L(key, A(name), A(""), A(""), Value(point), A(""));
        }
        return request.Count == 0
            ? L(d.Points.Where(p => p.Address.StartsWith(area + ":", StringComparison.Ordinal)).Select(p => p.Address[3..]).Select(s => Entry(s, Id(s))))
            : L(request.Items.Select(item => Entry(Text(item), item)));
    }

    private static Item Configure(Device d, Item data, byte function)
    {
        var changes = new Dictionary<string, string>();
        if (function == 37)
        {
            string state = Text(data[0]);
            foreach (var eventId in data[1].Items)
            {
                string id = Text(eventId);
                if (d.Find("LINK:" + id) == null) return B(1);
                changes["EVENTENABLE:" + id] = state;
            }
        }
        else foreach (var def in function == 15 ? data.Items : data[1].Items)
        {
            string id = Text(def[0]);
            if (function == 15)
            {
                if (d.Find("EC:" + id) is not { } point) return B(1);
                string value = Text(def[1]);
                try { _ = Codec.Encode(point.Type, value); }
                catch (Exception ex) when (ex is FormatException or OverflowException) { return B(3); }
                changes[point.Address] = value;
            }
            else
            {
                string[] refs = def[1].Items.Select(Text).ToArray();
                if (refs.Length > 100 || refs.Any(r => d.Find((function == 33 ? "SV:" : "RPT:") + r) == null)) return B(4);
                changes[(function == 33 ? "RPT:" : "LINK:") + id] = string.Join(',', refs);
            }
        }
        foreach (var (key, text) in changes)
        {
            if (key.StartsWith("EVENTENABLE:", StringComparison.Ordinal) && d.Find(key) == null) d.Add(key, "Bool", text);
            else d.Set(key, text);
        }
        return B(0);
    }

    private static Item? Respond(Device d, SecsMessage m) => (m.S, m.F) switch
    {
        (1, 1) => L(A("IPC-SIM"), A("1.0")),
        (1, 13) => L(B(0), L(A("IPC-SIM"), A("1.0"))),
        (1, 3 or 11) => Query(d, m.SecsItem!, "SV", m.F == 11),
        (2, 13 or 29) => Query(d, m.SecsItem!, "EC", m.F == 29),
        (2, 15 or 33 or 35 or 37) => Configure(d, m.SecsItem!, m.F),
        _ => null
    };

    private static IEnumerable<SecsMessage> Events(Device d, uint sequence)
    {
        string[] Refs(string key) => d.Get(key, "").Trim('[', ']').Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Item Report(string id) => L(Id(id), L(Refs("RPT:" + id).Select(vid => Value(d.Find("SV:" + vid)))));
        foreach (var point in d.Points)
        {
            if (point.Address.StartsWith("LINK:", StringComparison.Ordinal))
            {
                string id = point.Address[5..];
                if (RobotProtocols.IsOn(d.Get("EVENTENABLE:" + id)))
                    yield return new SecsMessage(6, 11) { SecsItem = L(U4(sequence), Id(id), L(Refs(point.Address).Select(Report))) };
            }
            if (point.Address.StartsWith("ALID:", StringComparison.Ordinal) && !point.Address.Contains('#'))
            {
                byte code = RobotProtocols.IsOn(point.Value) ? (byte)129 : (byte)1;
                yield return new SecsMessage(5, 1) { SecsItem = L(B(code), Id(point.Address[5..]), A(d.Get(point.Address + "#/Text", "Alarm"))) };
            }
        }
    }

    public override async Task RunAsync(Device d, CancellationToken ct)
    {
        var options = Microsoft.Extensions.Options.Options.Create(new SecsGemOptions
        {
            DeviceId = ushort.Parse(RobotProtocols.Option(d, "id", "0"), Inv),
            IsActive = RobotProtocols.IsOn(RobotProtocols.Option(d, "active")),
            IpAddress = IPAddress.Parse(d.Host).ToString(),
            Port = d.Port,
            T3 = 3000,
            T6 = 3000,
            T5 = 1000
        });
        var logger = new Logger();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await using var conn = new HsmsConnection(options, logger);
        using var gem = new SecsGem(options, conn, logger);
        int ready = 0;
        conn.ConnectionChanged += (_, state) =>
        {
            d.Log("HSMS " + state);
            if (state != ConnectionState.Selected) Interlocked.Exchange(ref ready, 0);
        };
        conn.Start(stop.Token);
        conn.LinkTestEnabled = true;

        async Task Publish()
        {
            uint sequence = 0;
            while (true)
            {
                await Task.Delay(Math.Max(50, d.Interval), stop.Token);
                if (Volatile.Read(ref ready) == 0) continue;
                try
                {
                    SecsMessage[] messages;
                    lock (d.Sync) messages = Events(d, ++sequence).ToArray();
                    try
                    {
                        foreach (var message in messages)
                        {
                            using var ack = await gem.SendAsync(message, stop.Token);
                            if (ack.F == 0) d.Log($"主机拒绝 S{message.S}F{message.F}");
                        }
                    }
                    finally { foreach (var m in messages) m.Dispose(); }
                }
                catch (Exception ex) when (!stop.IsCancellationRequested) { d.Log("SECS 事件 " + ex.Message); }
            }
        }

        var publisher = Publish();
        try
        {
            await foreach (var primary in gem.GetPrimaryMessageAsync(stop.Token))
            {
                using var message = primary.PrimaryMessage;
                Item? answer = null;
                try { lock (d.Sync) answer = Respond(d, message); }
                catch (Exception ex) { d.Log($"S{message.S}F{message.F} " + ex.Message); }
                using var secondary = new SecsMessage(message.S, answer == null ? (byte)0 : (byte)(message.F + 1), false) { SecsItem = answer };
                if (message.ReplyExpected) await primary.TryReplyAsync(secondary, stop.Token);
                if (message.S == 1 && message.F == 13) Interlocked.Exchange(ref ready, 1);
            }
        }
        finally
        {
            stop.Cancel();
            try { await publisher; } catch (OperationCanceledException) { }
        }
    }
}
