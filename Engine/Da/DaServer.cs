using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using static Sim.DaCom;

namespace Sim;

internal static class DaCom
{
    internal const int InvalidArg = unchecked((int)0x80070057), Unsupported = unchecked((int)0x80004001),
        Disconnected = unchecked((int)0x80010108), InvalidHandle = unchecked((int)0xC0040001),
        BadType = unchecked((int)0xC0040004), UnknownId = unchecked((int)0xC0040007),
        DuplicateName = unchecked((int)0xC004000C);

    internal static int Query(object instance, in Guid iid, out nint result)
    {
        var unk = Marshal.GetIUnknownForObject(instance);
        try { return Marshal.QueryInterface(unk, in iid, out result); }
        finally { Marshal.Release(unk); }
    }

    internal static FILETIME Now()
    {
        long ticks = DateTime.UtcNow.ToFileTimeUtc();
        return new() { dwLowDateTime = (int)ticks, dwHighDateTime = (int)(ticks >> 32) };
    }

    internal static nint Allocate(int count, int stride)
    {
        int length = checked(count * stride);
        var address = Marshal.AllocCoTaskMem(length);
        Marshal.Copy(new byte[length], 0, address, length);
        return address;
    }
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class DaClassFactory : IDaClassFactory
{
    private readonly Device device;
    private readonly CancellationToken token;
    internal DaClassFactory(Device device, CancellationToken token) => (this.device, this.token) = (device, token);

    public int CreateInstance(nint outer, in Guid iid, out nint instance)
    {
        instance = 0;
        if (outer != 0) return unchecked((int)0x80040110); // CLASS_E_NOAGGREGATION
        if (token.IsCancellationRequested) return Disconnected;
        device.Log("OPC DA 客户端连接");
        return Query(new DaServer(device, token), iid, out instance);
    }

    public int LockServer(int locked) => 0;
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class DaServer : IOPCServer, IOPCBrowseServerAddressSpace
{
    private readonly Device d;
    private readonly CancellationToken token;
    private readonly Dictionary<int, DaGroup> groups = [];
    private readonly FILETIME start = Now();
    private int serial;
    internal DaServer(Device device, CancellationToken token) => (d, this.token) = (device, token);

    public int AddGroup(string name, int active, int requestedRate, int clientHandle, nint timeBias, nint deadband,
        int locale, out int handle, out int revisedRate, in Guid iid, out nint group)
    {
        handle = 0;
        revisedRate = Math.Clamp(requestedRate, 50, 60000);
        group = 0;
        lock (d.Sync)
        {
            if (token.IsCancellationRequested) return Disconnected;
            if (groups.Count >= 1024) return InvalidArg;
            int next = ++serial;
            if (string.IsNullOrEmpty(name)) name = $"Group{next}";
            if (groups.Values.Any(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return DuplicateName;
            var entry = new DaGroup(d, name, token);
            int hr = Query(entry, iid, out group);
            if (hr < 0) return hr;
            groups[handle = next] = entry;
            d.Log($"OPC DA 添加组 {name}");
            return 0;
        }
    }

    public int GetErrorString(int error, int locale, out nint text)
    {
        text = Marshal.StringToCoTaskMemUni(error switch
        {
            UnknownId => "Unknown ItemID",
            InvalidHandle => "Invalid handle",
            BadType => "Invalid data type",
            DuplicateName => "Duplicate group name",
            _ => $"HRESULT 0x{error:X8}"
        });
        return 0;
    }

    public int GetGroupByName(string name, in Guid iid, out nint group)
    {
        group = 0;
        lock (d.Sync)
        {
            if (token.IsCancellationRequested) return Disconnected;
            var item = groups.Values.FirstOrDefault(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            return item == null ? InvalidArg : Query(item, iid, out group);
        }
    }

    public int GetStatus(out nint status)
    {
        status = 0;
        lock (d.Sync)
        {
            if (token.IsCancellationRequested) return Disconnected;
            var current = Now();
            var value = new DaStatus
            {
                Start = start,
                LastUpdate = current,
                Current = current,
                State = 1,
                Groups = groups.Count,
                Bandwidth = -1,
                Major = 1,
                Vendor = Marshal.StringToCoTaskMemUni(Da.ProgId)
            };
            status = Allocate(1, Marshal.SizeOf<DaStatus>());
            Marshal.StructureToPtr(value, status, false);
            return 0;
        }
    }

    public int RemoveGroup(int handle, int force)
    {
        lock (d.Sync)
        {
            if (!groups.Remove(handle, out var entry)) return InvalidHandle;
            entry.Close();
            return 0;
        }
    }

    public int CreateGroupEnumerator(int scope, in Guid iid, out nint enumerator)
    {
        lock (d.Sync) return Query(new DaNames(groups.Values.Select(g => g.Name).ToArray()), iid, out enumerator);
    }

    public int QueryOrganization(out int organization) { organization = 2; return 0; }
    public int ChangeBrowsePosition(int direction, string path) => Unsupported;
    public int BrowseOPCItemIDs(int filter, string criteria, short type, int rights, out nint enumerator)
    {
        enumerator = 0;
        lock (d.Sync)
        {
            if (token.IsCancellationRequested) return Disconnected;
            if (filter is < 1 or > 3) return InvalidArg;
            string[] names = filter == 1 ? [] : d.Points
                .Where(p => type == 0 || DaValue.GetTypeCode(p.Type) == type)
                .Where(p => string.IsNullOrEmpty(criteria) || System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(criteria, p.Address))
                .Select(p => p.Address).ToArray();
            return Query(new DaNames(names), typeof(IEnumString).GUID, out enumerator);
        }
    }

    public int GetItemID(string name, out nint id)
    {
        id = 0;
        if (token.IsCancellationRequested) return Disconnected;
        var point = d.Find(name);
        if (point == null) return UnknownId;
        id = Marshal.StringToCoTaskMemUni(point.Address);
        return 0;
    }

    public int BrowseAccessPaths(string id, out nint enumerator)
        => Query(new DaNames([]), typeof(IEnumString).GUID, out enumerator);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class DaNames : IEnumString
{
    private readonly string[] entries;
    private int index;
    internal DaNames(string[] entries, int start = 0) => (this.entries, index) = (entries, start);

    public int Next(int count, string[] values, nint fetched)
    {
        if (count < 0 || count > values.Length || count != 1 && fetched == 0) return InvalidArg;
        lock (entries)
        {
            int n = Math.Min(count, entries.Length - index);
            Array.Copy(entries, index, values, 0, n);
            index += n;
            if (fetched != 0) Marshal.WriteInt32(fetched, n);
            return n == count ? 0 : 1;
        }
    }

    public int Skip(int count)
    {
        if (count < 0) return InvalidArg;
        lock (entries)
        {
            int n = Math.Min(count, entries.Length - index);
            index += n;
            return n == count ? 0 : 1;
        }
    }
    public void Reset() { lock (entries) index = 0; }
    public void Clone(out IEnumString clone) { lock (entries) clone = new DaNames(entries, index); }
}
