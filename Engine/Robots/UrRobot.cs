namespace Sim;

internal sealed class UrRobot : Protocol
{
    private record Field(string Name, string Type, string Format, int Size);

    public override void Seed(Device d)
    {
        d.Add("timestamp", "Double", "1");
        d.Add("robot_mode", "Int32", "7");
        d.Add("actual_q", "DoubleArray", "0.1,-1.1,0.8,-1.5,0.5,1");
        d.Add("actual_TCP_pose", "DoubleArray", "0.425,0.025,0.3,0,0,1.57");
        d.Add("actual_TCP_speed", "DoubleArray", "0.01,0,0,0,0,0");
        d.Add("joint_temperatures", "DoubleArray", "40,42,41,40,37,36");
        d.Add("actual_digital_input_bits", "UInt64", "3");
        d.Add("actual_digital_output_bits", "UInt64", "5");
        d.Add("speed_scaling", "Double", "1");
        d.Add("tool_output_mode", "UInt8", "1");
        d.Add("robot_status_bits", "UInt32", "3");
        d.Add("joint_mode", "Int32Array", "253,253,253,253,253,253");
        d.Add("input_bit_register_64", "Bool", "false");
        d.Add("input_int_register_24", "Int32", "42");
        d.Add("input_double_register_24", "Double", "2.5");
    }

    private static Field Resolve(Device d, string name, bool write)
    {
        int split = name.LastIndexOf('_');
        string? register = split >= 0 && int.TryParse(name.AsSpan(split + 1), out int n) ? name[..split] switch
        {
            "input_bit_register" when n is >= 64 and <= 127 => "Bool",
            "input_int_register" when n is >= 24 and <= 47 => "Int32",
            "input_double_register" when n is >= 24 and <= 47 => "Double",
            _ => null
        } : null;
        var point = d.Find(name);
        string type = register ?? (write ? "" : point?.Type ?? "");
        (string format, int size) = type switch
        {
            "Bool" => ("BOOL", 1),
            "UInt8" => ("UINT8", 1),
            "Int32" => ("INT32", 4),
            "UInt32" => ("UINT32", 4),
            "UInt64" => ("UINT64", 8),
            "Double" => ("DOUBLE", 8),
            "DoubleArray" when point?.Value.Split(',').Length == 3 => ("VECTOR3D", 24),
            "DoubleArray" => ("VECTOR6D", 48),
            "Int32Array" => ("VECTOR6INT32", 24),
            "UInt32Array" => ("VECTOR6UINT32", 24),
            _ => ("NOT_FOUND", 0)
        };
        return new Field(name, type, format, size);
    }

    private static ValueTask Send(Stream stream, char op, byte[] body, CancellationToken ct)
    {
        byte[] frame = [0, 0, (byte)op, .. body];
        Wire.B16(frame, 0, frame.Length);
        return stream.WriteAsync(frame, ct);
    }

    private static async Task<(char Op, byte[] Body)> Receive(Stream stream, CancellationToken ct)
    {
        byte[] header = await Wire.ReadAsync(stream, 3, ct);
        int length = Wire.B16(header, 0);
        if (length is < 3 or > 16384) throw new InvalidDataException("RTDE 帧长无效");
        return ((char)header[2], await Wire.ReadAsync(stream, length - 3, ct));
    }

    public override async Task ServeAsync(Device d, Stream stream, CancellationToken ct)
    {
        Field[] output = [];
        Dictionary<byte, Field[]> inputs = [];
        var read = Receive(stream, ct);
        Task? tick = null;
        TimeSpan period = TimeSpan.FromMilliseconds(100);
        while (true)
        {
            if (tick != null && await Task.WhenAny(read, tick) == tick)
            {
                tick = Task.Delay(period, ct);
                byte[] values;
                lock (d.Sync)
                    values = [1, .. output.SelectMany(f => Codec.Encode(f.Type, d.Get(f.Name), true, f.Size))];
                await Send(stream, 'U', values, ct);
                continue;
            }
            var (op, body) = await read;
            switch (op)
            {
                case 'V':
                    await Send(stream, op, [body.Length == 2 && Wire.B16(body, 0) == 2 ? (byte)1 : (byte)0], ct);
                    break;
                case 'v':
                    byte[] version = new byte[16];
                    Wire.B32(version, 0, 5);
                    Wire.B32(version, 4, 13);
                    await Send(stream, op, version, ct);
                    break;
                case 'O':
                case 'I':
                    bool write = op == 'I';
                    if (!write)
                    {
                        double hz = BinaryPrimitives.ReadDoubleBigEndian(body);
                        if (!double.IsFinite(hz)) throw new InvalidDataException("RTDE 频率无效");
                        period = TimeSpan.FromSeconds(1 / Math.Clamp(hz, 1, 125));
                    }
                    var names = Encoding.ASCII.GetString(body.AsSpan(write ? 0 : 8)).Split(',', StringSplitOptions.TrimEntries);
                    Field[] fields;
                    lock (d.Sync) fields = names.Select(name => Resolve(d, name, write)).ToArray();
                    byte id = 0;
                    if (fields.Length <= 256 && fields.All(f => f.Size > 0))
                    {
                        if (!write) { id = 1; output = fields; }
                        else if (inputs.Count < 255) { id = (byte)(inputs.Count + 1); inputs[id] = fields; }
                    }
                    var types = string.Join(',', fields.Select(f => f.Format));
                    await Send(stream, op, [id, .. Encoding.ASCII.GetBytes(types)], ct);
                    break;
                case 'S':
                    if (output.Length > 0) tick = Task.CompletedTask;
                    await Send(stream, op, [output.Length > 0 ? (byte)1 : (byte)0], ct);
                    break;
                case 'P':
                    tick = null;
                    await Send(stream, op, [1], ct);
                    break;
                case 'U':
                    if (body.Length == 0 || !inputs.TryGetValue(body[0], out var recipe) || body.Length != 1 + recipe.Sum(f => f.Size))
                        throw new InvalidDataException("RTDE 输入配方不匹配");
                    lock (d.Sync)
                    {
                        int offset = 1;
                        foreach (var f in recipe)
                        {
                            string value = Codec.Decode(f.Type, body.AsSpan(offset, f.Size), true);
                            if (d.Find(f.Name) == null) d.Add(f.Name, f.Type, value);
                            else d.Set(f.Name, value);
                            offset += f.Size;
                        }
                    }
                    break;
                default: throw new InvalidDataException($"RTDE 未知操作 {op}");
            }
            read = Receive(stream, ct);
        }
    }
}
