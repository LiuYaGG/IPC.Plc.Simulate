using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace Sim;

// Keep the complete vtable for each OPC DA 2.0 interface, including unsupported methods.
// Native arrays are passed by pointer. The caller releases all returned buffers via CoTaskMemFree.
[ComVisible(true), Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IDaClassFactory
{
    [PreserveSig] int CreateInstance(nint outer, in Guid iid, out nint instance);
    [PreserveSig] int LockServer(int locked);
}

[ComVisible(true), Guid("39C13A4D-011E-11D0-9675-0020AFD8ADB3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOPCServer
{
    [PreserveSig]
    int AddGroup([MarshalAs(UnmanagedType.LPWStr)] string name, int active, int requestedRate,
        int clientHandle, nint timeBias, nint deadband, int locale, out int handle,
        out int revisedRate, in Guid iid, out nint group);
    [PreserveSig] int GetErrorString(int error, int locale, out nint text);
    [PreserveSig] int GetGroupByName([MarshalAs(UnmanagedType.LPWStr)] string name, in Guid iid, out nint group);
    [PreserveSig] int GetStatus(out nint status);
    [PreserveSig] int RemoveGroup(int handle, int force);
    [PreserveSig] int CreateGroupEnumerator(int scope, in Guid iid, out nint enumerator);
}

[ComVisible(true), Guid("39C13A4F-011E-11D0-9675-0020AFD8ADB3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOPCBrowseServerAddressSpace
{
    [PreserveSig] int QueryOrganization(out int organization);
    [PreserveSig] int ChangeBrowsePosition(int direction, [MarshalAs(UnmanagedType.LPWStr)] string path);
    [PreserveSig]
    int BrowseOPCItemIDs(int filter, [MarshalAs(UnmanagedType.LPWStr)] string criteria,
        short type, int rights, out nint enumerator);
    [PreserveSig] int GetItemID([MarshalAs(UnmanagedType.LPWStr)] string name, out nint id);
    [PreserveSig] int BrowseAccessPaths([MarshalAs(UnmanagedType.LPWStr)] string id, out nint enumerator);
}

[ComVisible(true), Guid("39C13A54-011E-11D0-9675-0020AFD8ADB3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOPCItemMgt
{
    [PreserveSig] int AddItems(int count, nint definitions, out nint results, out nint errors);
    [PreserveSig] int ValidateItems(int count, nint definitions, int blobs, out nint results, out nint errors);
    [PreserveSig] int RemoveItems(int count, nint handles, out nint errors);
    [PreserveSig] int SetActiveState(int count, nint handles, int active, out nint errors);
    [PreserveSig] int SetClientHandles(int count, nint handles, nint clients, out nint errors);
    [PreserveSig] int SetDatatypes(int count, nint handles, nint requestedTypes, out nint errors);
    [PreserveSig] int CreateEnumerator(in Guid iid, out nint enumerator);
}

[ComVisible(true), Guid("39C13A52-011E-11D0-9675-0020AFD8ADB3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOPCSyncIO
{
    [PreserveSig] int Read(int source, int count, nint handles, out nint values, out nint errors);
    [PreserveSig] int Write(int count, nint handles, nint values, out nint errors);
}

[StructLayout(LayoutKind.Sequential)]
internal struct DaItemDefinition
{
    public nint AccessPath, ItemId;
    public int Active, ClientHandle, BlobSize;
    public nint Blob;
    public short RequestedType, Reserved;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DaItemResult
{
    public int Handle;
    public short CanonicalType, Reserved;
    public int Rights, BlobSize;
    public nint Blob;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DaItemState
{
    public int ClientHandle;
    public FILETIME Timestamp;
    public short Quality, Reserved;
    [MarshalAs(UnmanagedType.Struct)] public object? Value;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DaStatus
{
    public FILETIME Start, Current, LastUpdate;
    public int State, Groups, Bandwidth;
    public short Major, Minor, Build, Reserved;
    public nint Vendor;
}
