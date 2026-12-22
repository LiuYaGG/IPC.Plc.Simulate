using System.Text.RegularExpressions;

namespace Sim;

internal sealed partial class EtherNetIp
{
    private static readonly string[] IdentityNames =
        ["", "VendorId", "DeviceType", "ProductCode", "Revision", "Status", "SerialNumber", "ProductName"];
    private static byte[] Identity(Device d, int attr)
    {
        if (attr is < 1 or > 7) return [];
        string value = d.Get(IdentityNames[attr], attr switch
        {
            1 => "1",
            2 => d.Index == 33 ? "2" : "14",
            3 => "100",
            4 => "1.0",
            5 => "0",
            6 => "12345678",
            _ => "IPC Simulator"
        });
        switch (attr)
        {
            case 4:
                var parts = value.Split('.');
                return [byte.Parse(parts[0]), parts.Length > 1 ? byte.Parse(parts[1]) : (byte)0];
            case 6: return Dword(uint.Parse(value));
            case 7:
                var name = Encoding.ASCII.GetBytes(value[..Math.Min(value.Length, 255)]);
                return [(byte)name.Length, .. name];
            default: return Word(ushort.Parse(value));
        }
    }

    private static byte[] Identity(Device d) => Enumerable.Range(1, 7).SelectMany(i => Identity(d, i)).ToArray();
    private static byte[] ListIdentity(Device d)
    {
        byte[] info = new byte[18];
        info[0] = 1;
        Wire.B16(info, 2, 2);
        Wire.B16(info, 4, d.Port);
        if (IPAddress.TryParse(d.Host, out var ip)) ip.MapToIPv4().GetAddressBytes().CopyTo(info, 6);
        var id = Identity(d);
        return [1, 0, 12, 0, .. Word(info.Length + id.Length + 1), .. info, .. id, 3];
    }

    private static PointValue? ObjectPoint(Device d, int cls, int instance, int attr, int member = -1)
    {
        static int Id(string t) => t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? Convert.ToInt32(t, 16) : int.TryParse(t, out var i) ? i : -1;
        return d.Points.Find(p =>
        {
            if (!p.Address.StartsWith('@')) return false;
            var parts = p.Address[1..].Split('/');
            return parts.Length == (member < 0 ? 3 : 4) && Id(parts[0]) == cls && Id(parts[1]) == instance &&
                Id(parts[2]) == attr && (member < 0 || Id(parts[3]) == member);
        });
    }

    private byte[] Attribute(Device d, int service, int cls, int instance, int attr, byte[] data, int member)
    {
        bool write = service == 0x10;
        if (cls == 1 && instance == 1 && member < 0)
        {
            if (write) return Error(service, 0x0E);
            var identity = Identity(d, attr);
            return identity.Length > 0 ? Success(service, identity) : Error(service, 0x14);
        }
        if (d.Index == 17 && cls is >= 0x350 and <= 0x359) return Delta(service, cls, instance, attr, data);
        if (d.Index == 32) return Rkc(d, service, cls, instance, attr, data);
        if (d.Index == 33 && cls == 4 && attr == 3 && instance is >= 70 and <= 77)
        {
            if (write) return Error(service, 0x0E);
            var image = Memory.Bytes(4, 0, instance <= 71 ? 4 : instance <= 73 ? 6 : 24);
            if (instance is 74 or 75) image[4] = image[5] = 0;
            return Success(service, image);
        }
        if (d.Index is not (5 or 8)) return Error(service, 5);
        var point = ObjectPoint(d, cls, instance, attr, member);
        if (point == null)
        {
            if (cls == 4 && attr == 4 && ObjectPoint(d, 4, instance, 3) is { } assembly)
                return write ? Error(service, 0x0E) : Success(service, Word(Codec.MemoryBytes(assembly).Length));
            return Error(service, 0x14);
        }
        bool text = point.Type.Equals("String", StringComparison.OrdinalIgnoreCase);
        var raw = Codec.Encode(point.Type, point.Value);
        if (!write) return Success(service, text ? [.. Word(raw.Length), .. raw] : raw);
        if (text && point.Length > 0 && data.Length - 2 > point.Length) return Error(service, 0x15);
        if (text && data.Length >= 2 && Wire.U16(data, 0) == data.Length - 2) point.Value = point.FitValue(Encoding.UTF8.GetString(data, 2, data.Length - 2));
        else if (!text && raw.Length == data.Length) point.Value = Codec.Decode(point.Type, data);
        else return Error(service, 0x13);
        return Success(service);
    }

    private static readonly string[] DeltaAreas = ["X", "Y", "D", "M", "S", "T", "C", "HC", "SM", "SR"];
    private static int DeltaArea(int cls, bool bit) => bit && cls is >= 0x355 and <= 0x357 ? cls + 0x100 : cls;
    private void SyncDelta(PointValue p, bool write)
    {
        var m = Regex.Match(p.Address.Trim().ToUpperInvariant(), @"^([A-Z]+)(\d+)(?:\.(\d+))?$");
        int cls = 0x350 + Array.IndexOf(DeltaAreas, m.Groups[1].Value);
        if (cls < 0x350) throw new FormatException("台达地址无效");
        int n = ushort.Parse(m.Groups[2].Value);
        bool bit = p.Type.StartsWith("Bool", StringComparison.OrdinalIgnoreCase);
        if (m.Groups[3].Success)
        {
            int b = byte.Parse(m.Groups[3].Value);
            if (b > 15 || !bit || cls > 0x352) throw new FormatException("台达位地址无效");
            n = checked((ushort)(n * 16 + b));
        }
        Memory.Sync(p, write, DeltaArea(cls, bit), bit ? n : n * (cls == 0x357 ? 32 : 16));
    }

    private byte[] Delta(int service, int cls, int instance, int attr, byte[] data)
    {
        bool write = service == 0x10, bit = instance == 1 && cls != 0x359;
        if (attr is < 0 or > 65535 || instance is not (1 or 2) ||
            instance == 2 && cls is 0x353 or 0x354 or 0x358 or 0x359) return Error(service, 5);
        if (write && cls is 0x350 or 0x358 or 0x359) return Error(service, 0x0E);
        int width = bit ? (cls == 0x352 ? 2 : 1) : cls == 0x357 ? 4 : 2;
        if (write && data.Length != width) return Error(service, 0x13);
        byte[] value;
        if (bit)
        {
            var bits = Memory.Bits(DeltaArea(cls, true), attr, 1, write ? [(byte)(data.Any(x => x != 0) ? 1 : 0)] : null);
            value = width == 1 ? bits : [bits[0], 0];
        }
        else value = Memory.Bytes(cls, attr * width, width, write ? data : null);
        return Success(service, write ? [] : value);
    }

    private static readonly string[] InvtBits = ["FAULT", "OVERLOAD", "RUNNINGFORWARD", "RUNNINGREVERSE", "NOTREADY", "REMOTECONTROL", "REMOTEREFERENCE", "ATREFERENCE"];
    private void SyncInvt(PointValue p, bool write)
    {
        string name = p.Address.ToUpperInvariant();
        int bit = name switch
        {
            "STATUSWORD" => 0,
            "ACTUALSPEED" => 16,
            "ACTUALTORQUE" => 32,
            _ when name.StartsWith("PZD") && int.TryParse(name.AsSpan(3), out var k) && k is >= 4 and <= 12 => (k - 1) * 16,
            _ => Array.IndexOf(InvtBits, name)
        };
        if (bit < 0) throw new FormatException("GD350 地址无效");
        Memory.Sync(p, write, 4, bit);
    }

    private static byte[] Rkc(Device d, int service, int cls, int instance, int attr, byte[] data)
    {
        bool write = service == 0x10;
        if (cls == 4 && attr == 3 && instance is 100 or 101)
        {
            if (write) return Error(service, 0x0E);
            byte[] image = new byte[256];
            int pos = 0;
            for (int slot = 0; slot < 50 && pos < 256; slot++)
            {
                int n = byte.Parse(d.Get((instance == 100 ? "INCOUNT/" : "OUTCOUNT/") + slot));
                for (int j = 1; j <= n && pos < 256; j++, pos += 2)
                    Wire.U16(image, pos, int.Parse(d.Get($"DATA/{slot}/{j}")));
            }
            return Success(service, image);
        }
        if (cls == 0x47 && instance == 1 && attr is 1 or 2)
            return write ? Error(service, 0x0E) : Success(service, [byte.Parse(d.Get(attr == 1 ? "DLRTopology" : "DLRStatus"))]);
        if (attr is < 100 or > 149 || instance is < 1 or > 255 || cls != 0x64 && instance != 1) return Error(service, 5);
        int s = attr - 100;
        string key = cls switch
        {
            0x64 => $"DATA/{s}/{instance}",
            0xC5 => $"MAP/{s}",
            0xC6 => $"INCOUNT/{s}",
            0xC7 => $"OUTCOUNT/{s}",
            _ => ""
        };
        if (key == "") return Error(service, 5);
        int width = cls is 0xC6 or 0xC7 ? 1 : 2;
        if (!write)
        {
            int value = int.Parse(d.Get(key));
            return Success(service, width == 1 ? [(byte)value] : Word(value));
        }
        if (data.Length != width) return Error(service, 0x13);
        if (width == 1 && data[0] > (cls == 0xC6 ? 128 : 127)) return Error(service, 9);
        var point = d.Find(key);
        if (point == null && d.Points.Count < 50000) point = d.Add(key, width == 1 ? "UInt8" : cls == 0x64 ? "Int16" : "UInt16", "0");
        if (point == null) return Error(service, 2);
        point.Value = Codec.Decode(point.Type, data);
        return Success(service);
    }
}
