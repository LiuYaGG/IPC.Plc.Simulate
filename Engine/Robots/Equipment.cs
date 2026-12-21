using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using Amqp;
using Amqp.Framing;
using Amqp.Listener;

namespace Sim;

internal sealed class ScpiInstrument : Protocol
{
    public override void Seed(Device d)
    {
        d.Add("*IDN?", "String", "IPC,SimMeter,SIM0001,1.0");
        d.Add("*STB?", "UInt8", "0");
        d.Add("OUTP?", "Bool", "true");
        d.Add("MEAS:VOLT:DC?", "Double", "24.125");
        d.Add("MEAS:CURR:DC?", "Double", "1.25");
        d.Add("READ?", "Double", "24.125");
        d.Add("FETC?", "DoubleArray", "24.125,24.25,24.125,24");
        d.Add("TRAC:DATA?", "ByteArray", "0,1,2,3,10,13,127,255");
        d.Add("SYST:ERR?", "String", "0,\"No error\"");
    }

    private static byte[] Query(Device d, string text)
    {
        string key = text.TrimStart(':').ToUpperInvariant();
        var p = d.Find(key) ?? d.Find(key.Split(' ')[0]);
        if (p == null)
        {
            var abbreviated = key.Replace("MEASURE", "MEAS").Replace("VOLTAGE", "VOLT").Replace("CURRENT", "CURR")
                .Replace("FETCH", "FETC").Replace("OUTPUT", "OUTP").Replace("TRACE", "TRAC").Replace("SYSTEM", "SYST").Replace("ERROR", "ERR");
            p = d.Find(abbreviated) ?? d.Find(abbreviated.Split(' ')[0]);
        }
        if (p == null) return "-113,\"Undefined header\"\n"u8.ToArray();
        if (p.Type is "ByteArray" or "UInt8Array")
        {
            var data = Codec.Encode(p.Type, p.Value);
            string size = data.Length.ToString(CultureInfo.InvariantCulture);
            return [.. Encoding.ASCII.GetBytes($"#{size.Length}{size}"), .. data, 10];
        }
        string response = p.Type == "Bool" ? RobotProtocols.IsOn(p.Value) ? "1" : "0" : p.Value;
        return Encoding.ASCII.GetBytes(response.Replace("\r", "").Replace("\n", "") + "\n");
    }

    public override async Task ServeAsync(Device d, Stream stream, CancellationToken ct)
    {
        while (true)
        {
            string text = (await RobotProtocols.ReadUntil(stream, "\n", ct)).Trim();
            byte[] frame;
            lock (d.Sync) frame = Query(d, text);
            await stream.WriteAsync(frame, ct);
        }
    }
}

internal sealed class HermesEquipment : Protocol
{
    public override void Seed(Device d)
    {
        d.Add("SupervisoryServiceDescription#/SystemId", "String", "IPC-SIM");
        d.Add("BoardArrived#/BoardId", "String", "cf07adb0-b061-4d34-b2f3-000000000001");
        d.Add("BoardArrived#/UpstreamLaneId", "Int32", "1");
        d.Add("BoardArrived#/ProductTypeId", "String", "PCB-A");
        d.Add("BoardDeparted#/DownstreamLaneId", "Int32", "1");
        d.Add("Notification#/NotificationCode", "Int32", "1");
        d.Add("Notification#/Severity", "Int32", "4");
        d.Add("Notification#/Description", "String", "Simulation running");
    }

    private static async Task<XElement> Receive(Stream stream, CancellationToken ct)
    {
        var text = await RobotProtocols.ReadUntil(stream, "</Hermes>", ct);
        using var xml = XmlReader.Create(new StringReader(text.Trim()), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var frame = XElement.Load(xml);
        if (frame.Name != "Hermes") throw new InvalidDataException("Hermes 根元素无效");
        return frame.Elements().Single();
    }

    private static ValueTask Send(Device d, Stream stream, string kind, CancellationToken ct)
    {
        var body = new XElement(kind);
        lock (d.Sync)
        {
            if (kind == "SupervisoryServiceDescription")
            {
                body.SetAttributeValue("Version", "1.5");
                body.Add(new XElement("SupportedFeatures", new XElement("FeatureBoardTracking")));
            }
            if (kind == "BoardDeparted") body.SetAttributeValue("BoardId", d.Get("BoardArrived#/BoardId"));
            if (kind == "CheckAlive") body.SetAttributeValue("Type", "2");
            foreach (var p in d.Points)
            {
                if (!p.Address.StartsWith(kind + "#/", StringComparison.Ordinal)) continue;
                string attribute = p.Address[(kind.Length + 2)..];
                if (!attribute.Contains('/')) body.SetAttributeValue(attribute, p.Value);
            }
        }
        string frame = new XElement("Hermes", new XAttribute("Timestamp", DateTime.UtcNow), body).ToString(SaveOptions.DisableFormatting);
        return stream.WriteAsync(Encoding.UTF8.GetBytes(frame), ct);
    }

    public override async Task ServeAsync(Device d, Stream stream, CancellationToken ct)
    {
        if ((await Receive(stream, ct)).Name != "SupervisoryServiceDescription") return;
        await Send(d, stream, "SupervisoryServiceDescription", ct);
        var read = Receive(stream, ct);
        while (true)
        {
            foreach (string kind in new[] { "BoardArrived", "BoardDeparted", "Notification" })
            {
                await Send(d, stream, kind, ct);
                var delay = Task.Delay(Math.Max(1, d.Interval), ct);
                while (await Task.WhenAny(read, delay) == read)
                {
                    var cmd = await read;
                    if (cmd.Name == "CheckAlive" && (string?)cmd.Attribute("Type") != "2")
                        await Send(d, stream, "CheckAlive", ct);
                    read = Receive(stream, ct);
                }
                await delay;
            }
        }
    }
}

internal sealed class CfxEquipment : Protocol
{
    public override void Seed(Device d)
    {
        d.Add("CFX.Production.WorkStarted#/MessageBody/Lane", "Int32", "1");
        d.Add("CFX.Production.WorkStarted#/MessageBody/TransactionID", "String", "a9f84896-17ab-4c32-91c2-a552caf56904");
        d.Add("CFX.Production.WorkCompleted#/MessageBody/Lane", "Int32", "1");
        d.Add("CFX.Production.WorkCompleted#/MessageBody/Result", "String", "Completed");
    }

    public override async Task RunAsync(Device d, CancellationToken ct)
    {
        string queue = RobotProtocols.Option(d, "queue", "ipc-gateway-cfx");
        bool tls = RobotProtocols.IsOn(RobotProtocols.Option(d, "tls"));
        string username = RobotProtocols.Option(d, "user");
        using var certificate = tls ? RobotHttp.Certificate(d) : null;
        var address = new Address(d.Host, d.Port, null, null, "/", tls ? "amqps" : "amqp");
        var host = new ContainerHost(new[] { address }, certificate);
        if (username.Length > 0)
        {
            foreach (var listener in host.Listeners)
            {
                listener.SASL.EnableAnonymousMechanism = false;
                listener.SASL.EnablePlainMechanism(username, RobotProtocols.Option(d, "pass"));
            }
        }
        host.RegisterMessageSource(queue, new Source(d, ct));
        try
        {
            host.Open();
            d.Log($"CFX {address.Scheme} 队列 {queue} 已启动");
            await Task.Delay(Timeout.Infinite, ct);
        }
        finally { host.Close(); }
    }

    private sealed class Source(Device d, CancellationToken ct) : IMessageSource
    {
        private byte[] Payload()
        {
            JsonArray envelopes = [];
            lock (d.Sync)
            {
                foreach (var group in d.Points.Where(p => p.Address.StartsWith("CFX.", StringComparison.Ordinal)).GroupBy(p => p.Address.Split('#')[0]))
                {
                    JsonObject env = new()
                    {
                        ["MessageName"] = group.Key,
                        ["TimeStamp"] = DateTimeOffset.UtcNow,
                        ["Source"] = RobotProtocols.Option(d, "source", "IPC.SIM.1"),
                        ["UniqueID"] = Guid.NewGuid(),
                        ["Version"] = "1.7",
                        ["MessageBody"] = new JsonObject()
                    };
                    foreach (var p in group)
                    {
                        var parts = p.Address.Split('#', 2);
                        if (parts.Length == 2) RobotProtocols.Put(env, parts[1], p);
                        else env["MessageBody"] = JsonNode.Parse(p.Value);
                    }
                    envelopes.Add(env);
                }
            }
            return JsonSerializer.SerializeToUtf8Bytes(envelopes.Count == 1 ? envelopes[0] : envelopes);
        }

        public async Task<ReceiveContext> GetMessageAsync(ListenerLink link)
        {
            try
            {
                await Task.Delay(Math.Max(1, d.Interval), ct);
                if (link.IsClosed) return null!;
                byte[] data = Payload();
                Properties properties = new() { ContentType = "application/json" };
                if (RobotProtocols.IsOn(RobotProtocols.Option(d, "gzip")))
                {
                    using var buffer = new MemoryStream();
                    using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, true)) gzip.Write(data);
                    data = buffer.ToArray();
                    properties.ContentEncoding = "gzip";
                }
                return new ReceiveContext(link, new Message { Properties = properties, BodySection = new Data { Binary = data } });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return null!; }
            catch (Exception ex) { d.Log("CFX 生成失败 " + ex.Message); return null!; }
        }

        public void DisposeMessage(ReceiveContext receiveContext, DispositionContext dispositionContext)
        {
            if (dispositionContext.DeliveryState is Rejected) d.Log("CFX 消息被拒绝");
            receiveContext.Message.Dispose();
        }
    }
}
