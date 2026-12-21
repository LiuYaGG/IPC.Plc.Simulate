using System.Text.Json.Nodes;

namespace Sim;

public static class RobotProtocols
{
    public static Protocol Create(int index) => index switch
    {
        40 or 41 => new AbbRobot(index == 41),
        42 => new FanucRobot(),
        43 or 44 => new KukaVariables(index == 44),
        45 => new KukaXml(),
        46 => new UrRobot(),
        47 => new JakaRobot(),
        48 => new DobotConsole(),
        49 or 50 => new DobotStream(index == 50),
        51 => new Motoman(),
        52 => new MtAgent(),
        53 => new AtlasController(),
        54 => new GemEquipment(),
        55 => new CfxEquipment(),
        56 => new HermesEquipment(),
        57 => new ScpiInstrument(),
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    internal static string Option(Device d, string key, string fallback = "")
    {
        foreach (var part in d.Parameter.Split(';', StringSplitOptions.TrimEntries))
        {
            string[] kv = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (kv[0].Equals(key, StringComparison.OrdinalIgnoreCase)) return kv.Length == 2 ? kv[1] : "true";
        }
        return fallback;
    }

    internal static bool IsOn(string value) => value.Trim().ToLowerInvariant() is "1" or "true" or "on" or "是";

    internal static async Task<string> ReadUntil(Stream stream, string suffix, CancellationToken ct, int limit = 65536)
    {
        var buffer = new byte[1];
        using var data = new MemoryStream();
        var end = Encoding.ASCII.GetBytes(suffix);
        while (data.Length < limit)
        {
            await stream.ReadExactlyAsync(buffer, ct);
            data.WriteByte(buffer[0]);
            if (buffer[0] == end[^1] && data.GetBuffer().AsSpan(0, (int)data.Length).EndsWith(end))
                return Encoding.UTF8.GetString(data.GetBuffer(), 0, (int)data.Length);
        }
        throw new InvalidDataException("报文过长");
    }

    // JSON paths support nested names and zero-based array indexes.
    internal static void Put(JsonObject root, string address, PointValue point)
    {
        var keys = address.TrimStart('/').Split('/').Select(k => k.Replace("~1", "/").Replace("~0", "~")).ToArray();
        if (keys.Length > 32) throw new InvalidDataException("JSON 字段层级超过 32");
        JsonNode parent = root;
        JsonNode Scalar(string s) => point.Type switch
        {
            "String" => JsonValue.Create(s),
            "Bool" or "BoolArray" => JsonValue.Create(IsOn(s)),
            "Float" or "FloatArray" or "Double" or "DoubleArray" => JsonValue.Create(double.Parse(s, CultureInfo.InvariantCulture)),
            _ => JsonValue.Create(decimal.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture))
        };
        for (int i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            bool leaf = i + 1 == keys.Length;
            JsonNode NewNode() => leaf
                ? point.Type.EndsWith("Array", StringComparison.Ordinal) ? new JsonArray(point.Value.Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Scalar).ToArray()) : Scalar(point.Value)
                : int.TryParse(keys[i + 1], out _) ? new JsonArray() : new JsonObject();
            if (parent is JsonArray a)
            {
                if (!int.TryParse(key, out int j) || j is < 0 or > 4095) throw new InvalidDataException(address);
                while (a.Count <= j) a.Add(null);
                if (leaf || a[j] == null) a[j] = NewNode();
                parent = a[j]!;
            }
            else
            {
                if (leaf || parent[key] == null) parent[key] = NewNode();
                parent = parent[key]!;
            }
        }
    }
}

internal abstract class RobotFeed : Protocol
{
    protected abstract byte[] Snapshot(Device d);

    public override async Task ServeAsync(Device d, Stream stream, CancellationToken ct)
    {
        while (true)
        {
            byte[] frame;
            lock (d.Sync) frame = Snapshot(d);
            await stream.WriteAsync(frame, ct);
            await Task.Delay(Math.Max(1, d.Interval), ct);
        }
    }
}
