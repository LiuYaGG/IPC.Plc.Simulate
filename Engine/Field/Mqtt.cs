using IPC.Plc.Drivers.Mqtt.Sparkplug;
using MQTTnet;
using MQTTnet.Server;
namespace Sim;

sealed class Mqtt : Protocol
{
    public override void Seed(Device d)
    {
        d.Add("line1/speed", "Int32", "1200");
        d.Add("line1/running", "Bool", "True");
        d.Add("spBv1.0/Factory/DDATA/Edge/PLC|Temperature", "Float", "26.5");
    }
    public override async Task RunAsync(Device d, CancellationToken ct)
    {
        var options = new MqttServerOptionsBuilder().WithDefaultEndpoint().WithDefaultEndpointPort(d.Port)
            .WithDefaultEndpointBoundIPAddress(IPAddress.Parse(d.Host)).WithDefaultEndpointBoundIPV6Address(IPAddress.None).Build();
        using var server = new MqttFactory().CreateMqttServer(options);
        server.ClientConnectedAsync += e => { d.Log("MQTT 接入 " + e.ClientId); return Task.CompletedTask; };
        server.InterceptingPublishAsync += e =>
        {
            if (e.ClientId == "IPC-sim") return Task.CompletedTask;
            var m = e.ApplicationMessage;
            var data = m.PayloadSegment.AsSpan();
            try
            {
                lock (d.Sync)
                {
                    if (m.Topic.StartsWith("spBv1.0/"))
                    {
                        var topic = m.Topic.Replace("/DCMD/", "/DDATA/").Replace("/NCMD/", "/NDATA/");
                        foreach (var metric in SparkplugPayloadDecoder.Decode(data).Metrics)
                            if (d.Find(topic + "|" + metric.Name) is { } p) p.Value = p.FitValue(Convert.ToString(metric.Value, CultureInfo.InvariantCulture) ?? "");
                    }
                    else if (d.Find(m.Topic) is { } point)
                    {
                        var value = point.FitValue(Encoding.UTF8.GetString(data));
                        if (point.Type != "String") _ = Codec.Encode(point.Type, value);
                        point.Value = value;
                    }
                }
            }
            catch (Exception ex) { e.ProcessPublish = false; d.Log("载荷错误 · " + ex.Message); }
            return Task.CompletedTask;
        };
        await server.StartAsync();
        try
        {
            byte seq = 0;
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(d.Interval));
            do
            {
                List<MqttApplicationMessage> pending = [];
                lock (d.Sync)
                    foreach (var group in d.Points.GroupBy(p => p.Address.Split('|')[0]))
                    {
                        var msg = new MqttApplicationMessageBuilder().WithTopic(group.Key);
                        if (group.First().Address.Contains('|'))
                        {
                            var payload = new SparkplugPayload { Sequence = seq++ };
                            foreach (var p in group) payload.Metrics.Add(SparkplugMetric.FromText(p.Address.Split('|', 2)[1], p.Type, p.Value));
                            msg.WithPayload(SparkplugPayloadEncoder.Encode(payload));
                        }
                        else msg.WithPayload(group.First().Value).WithRetainFlag();
                        pending.Add(msg.Build());
                    }
                foreach (var m in pending) await server.InjectApplicationMessage(new InjectedMqttApplicationMessage(m) { SenderClientId = "IPC-sim" }, ct);
            } while (await timer.WaitForNextTickAsync(ct));
        }
        finally { await server.StopAsync(); }
    }
}
