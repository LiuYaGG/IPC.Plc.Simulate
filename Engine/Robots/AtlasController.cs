namespace Sim;

internal sealed class AtlasController : Protocol
{
    private static readonly string[] TraceNames = ["", "Angle", "Torque", "Current", "Gradient", "Stroke", "Force"];
    private static readonly (string Name, int Width, string Default)[] ResultFields =
    [
        ("CellId",4,"1"), ("ChannelId",2,"1"), ("Controller",25,"IPC"), ("Vin",25,"PART-001"), ("JobId",2,"1"),
        ("ParameterSetId",3,"1"), ("BatchSize",4,"10"), ("BatchCounter",4,"1"), ("Ok",1,"true"), ("TorqueStatus",1,"1"),
        ("AngleStatus",1,"1"), ("TorqueMin",6,"10"), ("TorqueMax",6,"15"), ("TorqueTarget",6,"12.5"), ("Torque",6,"12.55"),
        ("AngleMin",5,"70"), ("AngleMax",5,"100"), ("AngleTarget",5,"90"), ("Angle",5,"89"),
        ("Timestamp",19,""), ("ParameterTimestamp",19,""), ("BatchStatus",1,"1"), ("TighteningId",10,"1")
    ];
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public override void Seed(Device d)
    {
        d.Add("TighteningId", "UInt32", "1");
        d.Add("Ok", "Bool", "true");
        d.Add("Torque", "Double", "12.55");
        d.Add("Angle", "UInt32", "89");
        d.Add("Controller", "String", "IPC");
        d.Add("Vin", "String", "PART-001");
        d.Add("Alarm.Code", "String", "E001");
        d.Add("Alarm.Active", "Bool", "false");
        d.Add("Trace.Angle.Values", "DoubleArray", "0,5,10,20,35,50,80,89");
        d.Add("Trace.Torque.Values", "DoubleArray", "0,1,2.5,4,5.5,8.5,11,12.55");
    }

    private static async Task<string> Receive(Stream stream, CancellationToken ct)
    {
        var first = await Wire.ReadAsync(stream, 4, ct);
        int size = int.Parse(Encoding.ASCII.GetString(first), NumberStyles.None, Inv);
        if (size < 20) throw new InvalidDataException("Open Protocol 帧头无效");
        var body = await Wire.ReadAsync(stream, size - 3, ct);
        if (body[^1] != 0) throw new InvalidDataException("Open Protocol 帧尾无效");
        return Encoding.ASCII.GetString(body, 0, body.Length - 1);
    }

    private static byte[] Frame(string mid, string text = "", string revision = "001", string link = "  ")
    {
        string size = (20 + text.Length).ToString("D4", Inv);
        return Encoding.Latin1.GetBytes(size + mid + revision + "       " + link + text + (mid == "0900" ? "" : "\0"));
    }

    private static IEnumerable<byte[]> Push(Device d, bool alarms, List<int> traces, string revision)
    {
        string stamp = DateTime.Now.ToString("yyyy-MM-dd:HH:mm:ss", Inv);
        var result = new StringBuilder();
        int number = 0;
        foreach (var (name, width, fallback) in ResultFields)
        {
            string value = d.Get(name, fallback == "" ? stamp : fallback);
            if (name == "Ok") value = RobotProtocols.IsOn(value) ? "1" : "0";
            if (width == 6) value = Math.Round(double.Parse(value, Inv) * 100).ToString("0", Inv);
            value = width >= 19 ? value.PadRight(width)[..width] : value.PadLeft(width, '0')[^width..];
            result.Append((++number).ToString("D2", Inv)).Append(value);
        }
        yield return Frame("0061", result.ToString());
        if (alarms)
        {
            string Bit(string field, string fallback = "1") => RobotProtocols.IsOn(d.Get("Alarm." + field, fallback)) ? "1" : "0";
            yield return Frame("0076", "01" + Bit("Active", "0") + "02" + d.Get("Alarm.Code").PadRight(4)[..4] +
                "03" + Bit("ControllerReady") + "04" + Bit("ToolReady") + "05" + stamp);
        }
        foreach (int type in traces)
        {
            string name = $"Trace.{TraceNames[type]}.";
            string format = RobotProtocols.Option(d, "format", "Int16LE");
            bool be = format.EndsWith("BE", StringComparison.OrdinalIgnoreCase);
            bool unsigned = format.StartsWith("U", StringComparison.OrdinalIgnoreCase);
            double[] values = d.Get(name + "Values", "0,1,2,3,4,5,6,7").Split(',').Take(40000).Select(v => double.Parse(v, Inv)).ToArray();
            byte[] data = new byte[2 * values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                int raw = (int)Math.Clamp(Math.Round(100 * values[i]), unsigned ? 0 : short.MinValue, unsigned ? ushort.MaxValue : short.MaxValue);
                if (be) Wire.B16(data, 2 * i, raw);
                else Wire.U16(data, 2 * i, raw);
            }
            string meta = d.Get("TighteningId").PadLeft(10, '0')[^10..] + stamp +
                (revision == "003" ? "000110000" : "") + "000" + type.ToString("D2", Inv) +
                (revision == "003" ? "01" : "") + "01" + d.Get(name + "UnitCode", type == 2 ? "1" : "0").PadLeft(3, '0')[^3..] +
                (revision != "001" ? "0008" : "") +
                "001" + "02213" + "003" + "01" + "000" + "0000" + "100" + "000" + values.Length.ToString("D5", Inv) + "\0";
            string payload = meta + Encoding.Latin1.GetString(data);
            const int block = 9600;
            int chunks = (payload.Length + block - 1) / block;
            for (int i = 0; i < chunks; i++)
            {
                string piece = payload[(i * block)..Math.Min(payload.Length, (i + 1) * block)];
                yield return Frame("0900", piece, revision, chunks == 1 ? "  " : $"{chunks}{i + 1}");
            }
        }
    }

    public override async Task ServeAsync(Device d, Stream stream, CancellationToken ct)
    {
        bool alarms = false;
        List<int> traces = [];
        string revision = "001";
        Task? tick = null;
        var read = Receive(stream, ct);
        while (true)
        {
            if (tick != null && await Task.WhenAny(read, tick) == tick)
            {
                byte[][] frames;
                lock (d.Sync) frames = Push(d, alarms, traces, revision).ToArray();
                foreach (byte[] frame in frames) await stream.WriteAsync(frame, ct);
                tick = Task.Delay(Math.Max(1, d.Interval), ct);
                continue;
            }

            string req = await read;
            string mid = req[..4];
            string body = req[16..];
            byte[] reply;
            switch (mid)
            {
                case "0001": reply = Frame("0002", "010001020103IPC".PadRight(37)); break;
                case "0060":
                    reply = Frame("0005", mid);
                    tick = Task.Delay(Math.Min(100, Math.Max(1, d.Interval)), ct);
                    break;
                case "0070":
                    alarms = !RobotProtocols.IsOn(RobotProtocols.Option(d, "rejectAlarms"));
                    reply = alarms ? Frame("0005", mid) : Frame("0004", mid + "12");
                    break;
                case "0008" when body.StartsWith("0900", StringComparison.Ordinal) && body.Length >= 44:
                    revision = body[4..7];
                    traces.Clear();
                    if (!RobotProtocols.IsOn(RobotProtocols.Option(d, "rejectTraces")) && revision is "001" or "002" or "003")
                    {
                        for (int pos = 41; pos + 3 <= body.Length; pos += 3)
                            if (int.TryParse(body.AsSpan(pos, 3), out int id) && id is >= 1 and <= 6 && !traces.Contains(id)) traces.Add(id);
                    }
                    reply = traces.Count > 0 ? Frame("0005", "0900") : Frame("0004", "090012");
                    break;
                case "9999": reply = Frame(mid, "", "   "); break;
                case "0003": return;
                case "0005" or "0062" or "0072" or "0075" or "0077": reply = []; break;
                default: reply = Frame("0004", mid + "99"); break;
            }
            if (reply.Length > 0) await stream.WriteAsync(reply, ct);
            read = Receive(stream, ct);
        }
    }
}
