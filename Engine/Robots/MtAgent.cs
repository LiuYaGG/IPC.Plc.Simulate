using System.Xml.Linq;

namespace Sim;

internal sealed class MtAgent : RobotHttp
{
    private sealed record Observation(string Name, string Category, string Element, long Sequence, DateTime Time, string Value, string? Code);
    private readonly Queue<Observation> history = [];
    private readonly Dictionary<string, Observation> latest = [];
    private long instance = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private CancellationToken? session;
    private long sequence;
    private const int Capacity = 4096;

    public override void Seed(Device d)
    {
        d.Add("execution", "String", "ACTIVE");
        d.Add("spindle_speed", "Double", "3200");
        d.Add("part_count", "Int64", "42");
        d.Add("door_closed", "Bool", "true");
        d.Add("path_position", "DoubleArray", "42.1,25.8,13.2");
        d.Add("system", "String", "OK");
        d.Add("system@level", "String", "Normal");
        d.Add("system@nativeCode", "String", "0");
    }

    private static (string Category, string Element) Kind(Device d, PointValue p)
    {
        if (d.Find(p.Address + "@level") is { } level) return ("Condition", level.Value);
        return p.Address switch
        {
            "execution" => ("Events", "Execution"),
            "part_count" => ("Events", "PartCount"),
            "door_closed" => ("Events", "DoorState"),
            "spindle_speed" => ("Samples", "SpindleSpeed"),
            "path_position" => ("Samples", "PathPosition"),
            _ => p.Type == "String" ? ("Events", "Message") : ("Samples", "Value")
        };
    }

    public override void Apply(Device d, PointValue p)
    {
        if (p.Address.Contains('@'))
        {
            var owner = d.Find(p.Address.Split('@')[0]);
            if (owner == null) return;
            p = owner;
        }
        var (category, element) = Kind(d, p);
        var code = d.Find(p.Address + "@nativeCode")?.Value;
        var text = p.Type.EndsWith("Array", StringComparison.Ordinal) ? p.Value.Replace(',', ' ') : p.Value;
        if (latest.TryGetValue(p.Address, out var old) && old.Value == text && old.Element == element && old.Code == code) return;
        var entry = new Observation(p.Address, category, element, ++sequence, DateTime.UtcNow, text, code);
        latest[p.Address] = entry;
        history.Enqueue(entry);
        if (history.Count > Capacity) history.Dequeue();
    }

    private XElement Build(Device d, Request req)
    {
        var op = req.Path.Split('/')[^1];
        long first = history.TryPeek(out var item) ? item.Sequence : sequence + 1;
        long from = first;
        int count = 512;
        foreach (var pair in Request.Parse(req.Target.Split('?').ElementAtOrDefault(1) ?? ""))
        {
            if (pair.Key == "from" && long.TryParse(pair.Value, out var value)) from = value;
            if (pair.Key == "count" && int.TryParse(pair.Value, out var n)) count = Math.Clamp(n, 1, Capacity);
        }
        long next = sequence + 1;
        bool error = op == "sample" && (from < first || from > next);
        string root = error ? "MTConnectError" : op == "probe" ? "MTConnectDevices" : "MTConnectStreams";
        XNamespace ns = "urn:mtconnect.org:" + root + ":1.8";
        var head = new XElement(ns + "Header", new XAttribute("instanceId", instance), new XAttribute("bufferSize", Capacity),
            new XAttribute("creationTime", DateTime.UtcNow), new XAttribute("sender", "IPC"), new XAttribute("version", "1.8"));
        if (error) return new XElement(ns + root, head, new XElement(ns + "Errors",
            new XElement(ns + "Error", new XAttribute("errorCode", "OUT_OF_RANGE"), "Sequence out of range")));
        if (op == "probe")
        {
            var data = latest.Values.Select(p => new XElement(ns + "DataItem", new XAttribute("id", p.Name),
                new XAttribute("category", p.Category.TrimEnd('s').ToUpperInvariant()),
                new XAttribute("type", p.Category == "Condition" ? "SYSTEM" : p.Name.ToUpperInvariant())));
            return new XElement(ns + root, head, new XElement(ns + "Devices", new XElement(ns + "Device", new XAttribute("id", "d1"),
                new XAttribute("name", "IPC"), new XAttribute("uuid", "IPC-SIM"), new XElement(ns + "DataItems", data))));
        }
        IEnumerable<Observation> page = latest.Values.Where(p => d.Find(p.Name) != null);
        if (op == "sample")
        {
            page = history.Where(p => p.Sequence >= from).Take(count);
            next = Math.Min(next, from + count);
        }
        head.Add(new XAttribute("firstSequence", first), new XAttribute("lastSequence", sequence), new XAttribute("nextSequence", next));
        var component = new XElement(ns + "ComponentStream", new XAttribute("component", "Device"), new XAttribute("componentId", "d1"));
        foreach (var group in page.GroupBy(p => p.Category))
            component.Add(new XElement(ns + group.Key, group.Select(p => new XElement(ns + p.Element, new XAttribute("dataItemId", p.Name),
                new XAttribute("sequence", p.Sequence), new XAttribute("timestamp", p.Time),
                p.Code == null ? null : new XAttribute("nativeCode", p.Code), p.Value))));
        return new XElement(ns + root, head, new XElement(ns + "Streams", new XElement(ns + "DeviceStream",
            new XAttribute("name", "IPC"), new XAttribute("uuid", "IPC-SIM"), component)));
    }

    protected override async Task<bool> Respond(Device d, Stream stream, Request req, CancellationToken ct)
    {
        XElement? xml = null;
        if (req.Method == "GET" && req.Path.Split('/')[^1] is "probe" or "current" or "sample")
        {
            lock (d.Sync)
            {
                // Lab issues a new lifetime token on restart, shared by all connections of that run.
                if (session.HasValue && session.Value != ct)
                {
                    instance = Math.Max(instance + 1, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                    sequence = 0;
                    latest.Clear();
                    history.Clear();
                }
                session = ct;
                foreach (var p in d.Points.Where(p => !p.Address.Contains('@'))) Apply(d, p);
                xml = Build(d, req);
            }
        }
        await Reply(stream, xml == null ? 404 : 200, xml, ct);
        return true;
    }
}
