namespace Sim;

internal sealed partial class EtherNetIp
{
    // Class 3 explicit messaging lives only on its originating TCP session.
    private sealed record ExplicitLink(uint Ot, uint To, byte[] Serial);

    private static byte[] ForwardExplicit(Session session, int service, byte[] body)
    {
        if (service == 0x4E)
        {
            if (body.Length < 12 || body.Length != 12 + body[10] * 2) return Error(service, 0x13);
            if (session.Explicit is not { } link || !body.AsSpan(2, 8).SequenceEqual(link.Serial))
                return Error(service, 1);
            session.Explicit = null;
            return Success(service, [.. link.Serial, 0, 0]);
        }
        int parameterSize = service == 0x5B ? 4 : 2;
        int start = 32 + 2 * parameterSize;
        if (body.Length < start || body.Length != start + body[start - 1] * 2) return Error(service, 0x13);
        if ((body[start - 2] & 0x0F) != 3 || session.Explicit != null) return Error(service, 1);
        // Optional backplane routing, Message Router, optional connection point.
        var path = body.AsSpan(start);
        while (path.Length >= 2 && path[0] == 1) path = path[2..];
        if (path is not ([0x20, 2, 0x24, 1] or [0x20, 2, 0x24, 1, 0x2C, 1])) return Error(service, 4);
        uint ot = (uint)Interlocked.Increment(ref sequence), to = Wire.U32(body, 6);
        if (to == 0 || to == ot) to = (uint)Interlocked.Increment(ref sequence);
        session.Explicit = new ExplicitLink(ot, to, body[10..18]);
        return Success(service, [.. Dword(ot), .. Dword(to), .. session.Explicit.Serial,
            .. body[22..26], .. body[(26 + parameterSize)..(30 + parameterSize)], 0, 0]);
    }

    private byte[] ProcessConnected(Device d, Session session, byte[] q)
    {
        if (session.Explicit is not { } link || q.Length < 24 || Wire.U32(q, 0) != 0 || Wire.U16(q, 6) != 2 ||
            Wire.U16(q, 8) != 0xA1 || Wire.U16(q, 10) != 4 || Wire.U32(q, 12) != link.Ot ||
            Wire.U16(q, 16) != 0xB1 || Wire.U16(q, 18) != q.Length - 20)
            throw new InvalidDataException("CIP 显式连接或 CPF 无效");
        var answer = Service(d, session, q[22..], 1);
        if (answer.Length > 65513) answer = Error(q[22], 0x11);
        return [0, 0, 0, 0, 0, 0, 2, 0, 0xA1, 0, 4, 0, .. Dword(link.To),
            0xB1, 0, .. Word(answer.Length + 2), q[20], q[21], .. answer];
    }
}
