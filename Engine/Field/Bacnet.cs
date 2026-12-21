using System.IO.BACnet;
using static System.IO.BACnet.BacnetConfirmedServices;
using static System.IO.BACnet.BacnetPropertyIds;
namespace Sim;

sealed class Bacnet : Protocol
{
    public override void Seed(Device d)
    {
        d.Add("analogInput:1", "Float", "22.5");
        d.Add("binaryInput:1", "Bool", "True");
        d.Add("analogValue:1", "Float", "30.5");
        d.Add("binaryValue:1", "Bool", "False");
        d.Add("analogOutput:1", "Float", "2.75");
        d.Add("binaryOutput:1", "Bool", "False");
    }
    static string Key(BacnetObjectId o) => o.Type.ToString().Replace("OBJECT_", "").Replace("_", "") + ":" + o.Instance;
    static BacnetValue? Read(Device d, BacnetObjectId o, BacnetPropertyReference p)
    {
        string key = Key(o);
        var point = d.Find(key);
        if (point == null && (o.Type != BacnetObjectTypes.OBJECT_DEVICE || o.Instance != d.Station)) return null;
        return (BacnetPropertyIds)p.propertyIdentifier switch
        {
            PROP_OBJECT_NAME => new BacnetValue(key),
            PROP_OBJECT_IDENTIFIER => new BacnetValue(o),
            PROP_OBJECT_TYPE => new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_ENUMERATED, (uint)o.Type),
            PROP_PRESENT_VALUE when point?.Type == "Bool" => new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_ENUMERATED, Codec.True(point.Value) ? 1u : 0u),
            PROP_PRESENT_VALUE when point != null => new BacnetValue(float.Parse(point.Value, CultureInfo.InvariantCulture)),
            _ => null
        };
    }
    public override async Task RunAsync(Device d, CancellationToken ct)
    {
        using var client = new BacnetClient(new BacnetIpUdpProtocolTransport(d.Port, true, false, 1472, d.Host));
        void Unknown(BacnetAddress adr, BacnetConfirmedServices service, byte id) =>
            client.ErrorResponse(adr, service, id, BacnetErrorClasses.ERROR_CLASS_OBJECT, BacnetErrorCodes.ERROR_CODE_UNKNOWN_OBJECT);
        client.OnWhoIs += (c, a, lo, hi) => { if ((lo < 0 || lo <= d.Station) && (hi < 0 || hi >= d.Station)) c.Iam((uint)d.Station, BacnetSegmentations.SEGMENTATION_NONE, a); };
        client.OnReadPropertyRequest += (c, a, i, o, p, m) =>
        {
            if (Read(d, o, p) is { } value) c.ReadPropertyResponse(a, i, null, o, p, [value]);
            else Unknown(a, SERVICE_CONFIRMED_READ_PROPERTY, i);
        };
        client.OnReadPropertyMultipleRequest += (c, a, i, requests, m) =>
        {
            List<BacnetReadAccessResult> list = [];
            foreach (var item in requests)
            {
                List<BacnetPropertyValue> values = [];
                foreach (var prop in item.propertyReferences)
                {
                    if (Read(d, item.objectIdentifier, prop) is not { } v) { Unknown(a, SERVICE_CONFIRMED_READ_PROP_MULTIPLE, i); return; }
                    values.Add(new() { property = prop, value = new[] { v } });
                }
                list.Add(new(item.objectIdentifier, values));
            }
            c.ReadPropertyMultipleResponse(a, i, null, list);
        };
        void Write(BacnetAddress a, byte i, BacnetObjectId o, ICollection<BacnetPropertyValue> list, BacnetConfirmedServices service)
        {
            var p = d.Find(Key(o));
            if (p == null) { Unknown(a, service, i); return; }
            if (Key(o).Contains("INPUT") || list.Count != 1 || list.First().property.propertyIdentifier != (uint)PROP_PRESENT_VALUE || list.First().value.Count != 1)
            { client.ErrorResponse(a, service, i, BacnetErrorClasses.ERROR_CLASS_PROPERTY, BacnetErrorCodes.ERROR_CODE_WRITE_ACCESS_DENIED); return; }
            try
            {
                object v = list.First().value[0].Value;
                lock (d.Sync) p.Value = p.Type == "Bool" ? Codec.True(v.ToString()!).ToString() : Convert.ToSingle(v, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                client.SimpleAckResponse(a, service, i);
            }
            catch { Unknown(a, service, i); }
        }
        client.OnWritePropertyRequest += (c, a, i, o, p, m) => Write(a, i, o, [p], SERVICE_CONFIRMED_WRITE_PROPERTY);
        client.OnWritePropertyMultipleRequest += (c, a, i, o, p, m) => Write(a, i, o, p, SERVICE_CONFIRMED_WRITE_PROP_MULTIPLE);
        client.Start();
        await Task.Delay(Timeout.Infinite, ct);
    }
}
