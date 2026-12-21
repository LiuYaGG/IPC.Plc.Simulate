using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Sim;

internal sealed class JakaRobot : RobotFeed
{
    public override void Seed(Device d)
    {
        foreach (var a in new[] { "enabled", "powered_on", "inpos", "homed" }) d.Add(a, "Bool", "true");
        foreach (var a in new[] { "emergency_stop", "protective_stop", "paused" }) d.Add(a, "Bool", "false");
        d.Add("task_state", "Int32", "1");
        d.Add("errcode", "String", "0");
        d.Add("errmsg", "String", "OK");
        d.Add("din", "BoolArray", "true,false,true,false,true,false,true,false");
        d.Add("dout", "BoolArray", "false,true,true,false,false,true,true,false");
        d.Add("funcdi", "Int32Array", "1,2,3,4");
        d.Add("actual_position", "DoubleArray", "425,25,300,0,1.57,3.14");
        d.Add("joint_actual_position", "DoubleArray", "0.1,-0.8,1.2,0.5,0,1.2");
    }

    protected override byte[] Snapshot(Device d)
    {
        var root = new JsonObject();
        foreach (var p in d.Points) RobotProtocols.Put(root, p.Address, p);
        int size = 0;
        while (true)
        {
            root["len"] = size;
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(root);
            if (size == bytes.Length) return bytes;
            size = bytes.Length;
        }
    }
}

internal sealed class DobotConsole : Protocol
{
    public override void Seed(Device d)
    {
        d.Add("RobotMode", "Int32", "5");
        d.Add("GetAngle", "DoubleArray", "10,-30,70,0,90,0");
        d.Add("GetPose", "DoubleArray", "425,25,300,180,0,90");
        d.Add("GetErrorID", "String", "[[],[],[],[],[],[],[]]");
        foreach (string n in new[] { "Input", "Output" })
        {
            d.Add(n + "Bool/0", "Bool", "true");
            d.Add(n + "Int/0", "Int32", "42");
            d.Add(n + "Float/0", "Float", "12.5");
        }
    }

    private static string? Query(Device d, string cmd)
    {
        if (cmd is "RobotMode()" or "GetAngle()" or "GetPose()" or "GetErrorID()") return d.Get(cmd[..^2]);
        var m = Regex.Match(cmd, @"^(Get|Set)(Input|Output)(Bool|Int|Float)\(([0-9]{1,2})(?:,([^,()]+))?\)$");
        if (!m.Success) return null;
        string type = m.Groups[3].Value;
        int n = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
        if (n > (type == "Bool" ? 63 : 23)) return null;
        string key = m.Groups[2].Value + type + "/" + n;
        if (m.Groups[1].Value == "Set")
        {
            if (m.Groups[2].Value != "Output" || !m.Groups[5].Success) return null;
            string value = m.Groups[5].Value;
            if (type == "Bool" && value is not ("0" or "1")) return null;
            if (type == "Int" && !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) return null;
            if (type == "Float" && (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) || !float.IsFinite(f)))
                return null;
            if (type == "Bool") value = RobotProtocols.IsOn(value) ? "true" : "false";
            if (d.Find(key) == null) d.Add(key, type == "Int" ? "Int32" : type, value);
            else d.Set(key, value);
            return "";
        }
        return type == "Bool" ? (RobotProtocols.IsOn(d.Get(key)) ? "1" : "0") : d.Get(key);
    }

    public override async Task ServeAsync(Device d, Stream stream, CancellationToken ct)
    {
        while (true)
        {
            var cmd = (await RobotProtocols.ReadUntil(stream, ")", ct, 4096)).Trim();
            string? result;
            lock (d.Sync) result = Query(d, cmd);
            string status = result == null ? "-1" : "0";
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"{status},{{{result}}},{cmd};"), ct);
        }
    }
}

internal sealed class DobotStream(bool v3) : RobotFeed
{
    private readonly Dictionary<string, (int Offset, string Type, int Size)> fields = Schema(v3);

    private static Dictionary<string, (int, string, int)> Schema(bool old)
    {
        var map = new Dictionary<string, (int, string, int)>(StringComparer.OrdinalIgnoreCase);
        void Add(int pos, string type, int size, string names)
        {
            foreach (var n in names.Split(' ')) { map[n] = (pos, type, size); pos += size; }
        }
        Add(8, "UInt64", 8, "DigitalInputs DigitalOutputs RobotMode TimeStamp");
        Add(64, "Double", 8, "SpeedScaling");
        Add(88, "Double", 8, "VRobot IRobot");
        Add(192, "DoubleArray", 48, "QTarget QDTarget QDDTarget ITarget MTarget QActual QDActual IActual ActualTCPForce ToolVectorActual TCPSpeedActual TCPForce ToolVectorTarget TCPSpeedTarget MotorTemperatures JointModes VActual");
        Add(1008, "Int8Array", 4, "HandType");
        Add(1012, "Int8", 1, "User Tool RunQueuedCmd PauseCmdFlag VelocityRatio AccelerationRatio");
        Add(1019, "Int8", 1, "XYZVelocityRatio RVelocityRatio XYZAccelerationRatio RAccelerationRatio");
        Add(1025, "Int8", 1, "BrakeStatus EnableStatus DragStatus RunningStatus ErrorStatus JogStatus RobotType DragButtonSignal EnableButtonSignal RecordButtonSignal ReappearButtonSignal JawButtonSignal SixForceOnline");
        Add(1120, "DoubleArray", 48, "MActual");
        Add(1168, "Double", 8, "Load CenterX CenterY CenterZ");
        Add(1200, "DoubleArray", 48, "UserValue ToolValue");
        Add(1304, "DoubleArray", 48, "SixForceValue");
        Add(1352, "DoubleArray", 32, "TargetQuaternion ActualQuaternion");
        if (old)
        {
            Add(72, "Double", 8, "LinearMomentumNorm VMain");
            Add(120, "DoubleArray", 24, "ToolAccelerometerValues ElbowPosition ElbowVelocity");
            Add(1018, "Int8", 1, "JerkRatio");
            Add(1023, "Int8", 1, "XYZJerkRatio RJerkRatio");
            Add(1296, "Double", 8, "TraceIndex");
        }
        else
        {
            Add(40, "UInt64", 8, "RunTime");
            Add(104, "Double", 8, "ProgramState");
            Add(112, "UInt16", 2, "SafetyOIn SafetyOOut");
            Add(1038, "Int8", 1, "CollisionState ArmApproachState J4ApproachState J5ApproachState J6ApproachState");
            Add(1104, "Double", 8, "VibrationDisZ");
            Add(1112, "UInt64", 8, "CurrentCommandId");
            Add(1416, "UInt16", 2, "AutoManualMode ExportStatus");
            Add(1420, "Int8", 1, "SafetyState");
        }
        return map;
    }

    public override void Seed(Device d)
    {
        void Set(string name, string value) => d.Add(name, fields[name].Type, value);
        Set("RobotMode", "5");
        Set("SpeedScaling", "1");
        Set("QActual", "10,-30,70,0,90,0");
        Set("ToolVectorActual", "425,25,300,180,0,90");
        Set("HandType", "1,0,0,0");
        Set("DigitalInputs", "5");
        Set("DigitalOutputs", "3");
        Set("EnableStatus", "1");
        Set("RunningStatus", "1");
        Set("ErrorStatus", "0");
        Set(v3 ? "VMain" : "SafetyOIn", v3 ? "48" : "1");
    }

    protected override byte[] Snapshot(Device d)
    {
        byte[] frame = new byte[1440];
        if (v3) BinaryPrimitives.WriteUInt64LittleEndian(frame, 1440);
        else Wire.U16(frame, 0, 1440);
        BinaryPrimitives.WriteInt64LittleEndian(frame.AsSpan(32), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        BinaryPrimitives.WriteUInt64LittleEndian(frame.AsSpan(48), 0x0123456789abcdefUL);
        foreach (var p in d.Points)
        {
            if (!fields.TryGetValue(p.Address, out var field)) continue;
            var bytes = Codec.Encode(field.Type, p.Value);
            Array.Copy(bytes, 0, frame, field.Offset, Math.Min(field.Size, bytes.Length));
        }
        return frame;
    }
}
