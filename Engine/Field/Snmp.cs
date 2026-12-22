using Lextm.SharpSnmpLib;
using Lextm.SharpSnmpLib.Messaging;
using Lextm.SharpSnmpLib.Security;
namespace Sim;

sealed class Snmp : Protocol
{
    const string Uptime = "1.3.6.1.2.1.1.3.0";
    readonly long birth = Environment.TickCount64;
    readonly OctetString engine = new(new byte[] { 0x80, 0, 0x13, 0x70, 5, 73, 80, 67, 1 });
    public override void Seed(Device d)
    {
        d.Add("1.3.6.1.2.1.1.1.0", "String", "IPC.Plc.Simulate");
        d.Add("1.3.6.1.2.1.1.5.0", "String", "Station-1");
        d.Add("1.3.6.1.4.1.4976.1.0", "Int32", "42");
    }
    static ISnmpData Value(PointValue p) => p.Type switch
    {
        "String" => new OctetString(p.Value),
        "Bool" => new Integer32(Codec.True(p.Value) ? 1 : 0),
        "UInt64" => new Counter64(ulong.Parse(p.Value)),
        "UInt32" => new Gauge32(uint.Parse(p.Value)),
        "Float" or "Double" => new OctetString(p.Value),
        _ => new Integer32(int.Parse(p.Value))
    };
    public override byte[]? Datagram(Device d, byte[] request, IPEndPoint remote)
    {
        var options = d.Parameter.Split(',');
        var name = new OctetString(options.ElementAtOrDefault(1) ?? "sim");
        var privacy = DefaultPrivacyProvider.DefaultPair;
        var users = new UserRegistry([new User(name, privacy)]);
        var m = MessageFactory.ParseMessages(request, 0, request.Length, users).Single();
        bool v3 = m.Version == VersionCode.V3;
        var community = m.Parameters.UserName;
        var id = m.RequestId();
        var header = new Header(new Integer32(v3 ? m.Header.MessageId : 0), new Integer32(65507), 0);
        SecurityParameters Params(OctetString user) => new(engine, new Integer32(1), new Integer32((int)((Environment.TickCount64 - birth) / 1000)), user, OctetString.Empty, OctetString.Empty);
        if (v3 && m.Parameters.EngineId!.GetRaw().Length == 0)
        {
            var report = new ReportPdu(id, ErrorCode.NoError, 0, [new(new ObjectIdentifier("1.3.6.1.6.3.15.1.1.4.0"), new Counter32(1))]);
            return new ReportMessage(VersionCode.V3, header, Params(OctetString.Empty), new Scope(engine, OctetString.Empty, report), privacy, null).ToBytes();
        }
        if (v3 ? (!community.Equals(name) || !m.Parameters.EngineId!.Equals(engine)) : community.ToString() != options[0]) return null;
        if (m.TypeCode() is not (SnmpType.GetRequestPdu or SnmpType.SetRequestPdu or SnmpType.GetNextRequestPdu)) return null;
        bool write = m.TypeCode() == SnmpType.SetRequestPdu;
        var error = ErrorCode.NoError;
        int index = 0;
        List<Variable> result = [];
        List<(PointValue Point, string Value)> updates = [];
        lock (d.Sync)
        {
            foreach (var v in m.Variables())
            {
                string key = v.Id.ToString();
                if (m.TypeCode() == SnmpType.GetNextRequestPdu)
                {
                    var next = d.Points.Select(p => new ObjectIdentifier(p.Address)).Append(new ObjectIdentifier(Uptime)).OrderBy(x => x).FirstOrDefault(x => x.CompareTo(v.Id) > 0);
                    if (next == null) { result.Add(new(v.Id, new EndOfMibView())); continue; }
                    key = next.ToString();
                }
                var oid = new ObjectIdentifier(key);
                var p = d.Find(key);
                if (key == Uptime && !write) result.Add(new(oid, new TimeTicks((uint)((Environment.TickCount64 - birth) / 10))));
                else if (p == null)
                {
                    if (m.Version == VersionCode.V1 || write) { error = ErrorCode.NoSuchName; index = result.Count + 1; break; }
                    result.Add(new(oid, new NoSuchObject()));
                }
                else if (write)
                {
                    try
                    {
                        var text = p.FitValue(v.Data.ToString()!);
                        if (p.Type != "String") _ = Codec.Encode(p.Type, text);
                        updates.Add((p, text)); result.Add(v);
                    }
                    catch { error = ErrorCode.BadValue; index = result.Count + 1; break; }
                }
                else result.Add(new(oid, Value(p)));
            }
            if (error == ErrorCode.NoError) foreach (var (point, text) in updates) point.Value = text;
            else result = [.. m.Variables()];
        }
        if (!v3) return new ResponseMessage(id, m.Version, community, error, index, result).ToBytes();
        var scope = new Scope(engine, m.Scope.ContextName ?? OctetString.Empty, new ResponsePdu(id, error, index, result));
        return new ResponseMessage(m.Version, header, Params(name), scope, privacy, false, null).ToBytes();
    }
}
