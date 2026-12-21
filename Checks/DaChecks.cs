using System.Runtime.InteropServices;
using Sim;

// Exercise the COM vtables entirely in process. Never publish a real ProgID in automated checks.
internal static class DaChecks
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Create(nint self, nint outer, in Guid iid, out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Group(nint self, [MarshalAs(UnmanagedType.LPWStr)] string name, int active, int rate,
        int client, nint bias, nint deadband, int locale, out int handle, out int revisedRate, in Guid iid, out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Add(nint self, int count, nint definitions, out nint results, out nint errors);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Read(nint self, int source, int count, nint handles, out nint values, out nint errors);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Write(nint self, int count, nint handles, nint values, out nint errors);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Browse(nint self, int filter, [MarshalAs(UnmanagedType.LPWStr)] string criteria,
        short type, int rights, out nint names);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Next(nint self, int count, out nint name, out int fetched);

    private static T Method<T>(nint value, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(value), slot * IntPtr.Size));

    private static void Require(bool ok)
    {
        if (!ok) throw new InvalidDataException("OPC DA 进程内调用结果有误");
    }

    public static void Run()
    {
        var d = new Device(63);
        new Da().Seed(d);
        using var stop = new CancellationTokenSource();
        nint factory = 0, server = 0, group = 0, sync = 0, browser = 0, names = 0;
        try
        {
            Marshal.ThrowExceptionForHR(DaCom.Query(new DaClassFactory(d, stop.Token), typeof(IDaClassFactory).GUID, out factory));
            Marshal.ThrowExceptionForHR(Method<Create>(factory, 3)(factory, 0, typeof(IOPCServer).GUID, out server));
            Marshal.ThrowExceptionForHR(Method<Group>(server, 3)(server, "IPC", 1, 100, 1, 0, 0, 0,
                out int handle, out int rate, typeof(IOPCItemMgt).GUID, out group));
            Require(handle > 0 && rate == 100);
            Guid syncId = typeof(IOPCSyncIO).GUID, browserId = typeof(IOPCBrowseServerAddressSpace).GUID;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(group, in syncId, out sync));
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(server, in browserId, out browser));
            Marshal.ThrowExceptionForHR(Method<Browse>(browser, 5)(browser, 3, "", 0, 0, out names));
            Require(Method<Next>(names, 3)(names, 1, out var name, out int count) == 0 && count == 1);
            try { Require(Marshal.PtrToStringUni(name) == d.Points[0].Address); }
            finally { Marshal.FreeCoTaskMem(name); }
            CheckItems(d, group, sync);
            stop.Cancel();
            Require(Method<Create>(factory, 3)(factory, 0, typeof(IOPCServer).GUID, out _) == DaCom.Disconnected);
            Console.WriteLine("OPC DA 进程内 COM 接口测试通过");
        }
        finally
        {
            foreach (var p in new[] { names, browser, sync, group, server, factory }) if (p != 0) Marshal.Release(p);
        }
    }

    private static void CheckItems(Device d, nint group, nint sync)
    {
        int n = d.Points.Count;
        int defSize = Marshal.SizeOf<DaItemDefinition>(), resultSize = Marshal.SizeOf<DaItemResult>(), stateSize = Marshal.SizeOf<DaItemState>();
        var defs = DaCom.Allocate(n + 1, defSize);
        var handles = DaCom.Allocate(n, 4);
        var ids = d.Points.Select(x => Marshal.StringToCoTaskMemUni(x.Address)).Append(Marshal.StringToCoTaskMemUni("missing")).ToArray();
        try
        {
            for (int i = 0; i <= n; i++)
                Marshal.StructureToPtr(new DaItemDefinition { ItemId = ids[i], Active = 1, ClientHandle = i + 1 }, defs + defSize * i, false);
            int hr = Method<Add>(group, 3)(group, n + 1, defs, out var results, out var errors);
            try
            {
                Require(hr == 1 && Marshal.ReadInt32(errors, 4 * n) == DaCom.UnknownId);
                for (int i = 0; i < n; i++)
                {
                    var result = Marshal.PtrToStructure<DaItemResult>(results + i * resultSize);
                    Require(result.Handle != 0 && result.CanonicalType == DaValue.GetTypeCode(d.Points[i].Type));
                    Marshal.WriteInt32(handles, 4 * i, result.Handle);
                }
            }
            finally { Marshal.FreeCoTaskMem(errors); Marshal.FreeCoTaskMem(results); }
            int variantSize = IntPtr.Size == 8 ? 24 : 16;
            var variants = DaCom.Allocate(n, variantSize);
            object[] updated = [32.25f, -30, false, "更新", new short[] { 4, 3, 2, 1 }];
            try
            {
                for (int i = 0; i < n; i++) Marshal.GetNativeVariantForObject(updated[i], variants + i * variantSize);
                hr = Method<Write>(sync, 4)(sync, n, handles, variants, out errors);
                try { Require(hr == 0); }
                finally { Marshal.FreeCoTaskMem(errors); }
            }
            finally
            {
                for (int i = 0; i < n; i++) VariantClear(variants + i * variantSize);
                Marshal.FreeCoTaskMem(variants);
            }
            hr = Method<Read>(sync, 3)(sync, 2, n, handles, out var states, out errors);
            try
            {
                Require(hr == 0);
                for (int i = 0; i < n; i++)
                {
                    var state = Marshal.PtrToStructure<DaItemState>(states + i * stateSize);
                    Require(state.Quality == 0xc0 && state.ClientHandle == i + 1 && state.Timestamp.dwHighDateTime != 0);
                    Require(System.Collections.StructuralComparisons.StructuralEqualityComparer.Equals(updated[i], state.Value));
                }
            }
            finally
            {
                if (states != 0)
                    for (int i = 0; i < n; i++) Marshal.DestroyStructure<DaItemState>(states + i * stateSize);
                Marshal.FreeCoTaskMem(errors);
                Marshal.FreeCoTaskMem(states);
            }
        }
        finally
        {
            foreach (nint ptr in ids) Marshal.FreeCoTaskMem(ptr);
            Marshal.FreeCoTaskMem(handles);
            Marshal.FreeCoTaskMem(defs);
        }
    }

    [DllImport("oleaut32.dll")] private static extern int VariantClear(nint value);
}
