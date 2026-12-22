using System.Runtime.InteropServices;
using static Sim.DaCom;

namespace Sim;

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class DaGroup : IOPCItemMgt, IOPCSyncIO
{
    private sealed record Item(PointValue Point, int Client, bool Active);
    private readonly Device d;
    private readonly CancellationToken token;
    private readonly Dictionary<int, Item> items = [];
    private int nextHandle;
    private bool closed;
    private static readonly int StateSize = Marshal.SizeOf<DaItemState>();
    private static readonly int DefSize = Marshal.SizeOf<DaItemDefinition>();
    private static readonly int ResultSize = Marshal.SizeOf<DaItemResult>();
    private static readonly int VariantSize = IntPtr.Size == 8 ? 24 : 16;
    internal string Name { get; }
    internal DaGroup(Device device, string name, CancellationToken token) => (d, Name, this.token) = (device, name, token);
    internal void Close() { closed = true; items.Clear(); }

    public int AddItems(int count, nint definitions, out nint results, out nint errors)
        => Define(true, count, definitions, out results, out errors);

    public int ValidateItems(int count, nint definitions, int blobs, out nint results, out nint errors)
        => Define(false, count, definitions, out results, out errors);

    private int Define(bool add, int count, nint definitions, out nint results, out nint errors)
    {
        results = errors = 0;
        if (count is < 1 or > 50000 || definitions == 0) return InvalidArg;
        lock (d.Sync)
        {
            if (closed || token.IsCancellationRequested) return Disconnected;
            if (add && items.Count + count > 100000) return InvalidArg;
            var points = d.Points.ToDictionary(p => p.Address, StringComparer.OrdinalIgnoreCase);
            results = Allocate(count, ResultSize);
            errors = Allocate(count, 4);
            int hr = 0;
            for (int i = 0; i < count; i++)
            {
                var def = Marshal.PtrToStructure<DaItemDefinition>(definitions + i * DefSize);
                string id = Marshal.PtrToStringUni(def.ItemId)?.Trim() ?? "";
                int problem = 0;
                if (!points.TryGetValue(id, out var p)) problem = UnknownId;
                else
                {
                    short code = DaValue.GetTypeCode(p.Type);
                    if (def.RequestedType != 0 && def.RequestedType != code) problem = BadType;
                    else
                    {
                        int key = add ? ++nextHandle : 0;
                        if (add) items[key] = new(p, def.ClientHandle, def.Active != 0);
                        var result = new DaItemResult { Handle = key, CanonicalType = code, Rights = 3 };
                        Marshal.StructureToPtr(result, results + i * ResultSize, false);
                    }
                }
                if (problem == 0) continue;
                Marshal.WriteInt32(errors, i * 4, problem);
                hr = 1; // S_FALSE, consult the per-item HRESULTs
            }
            return hr;
        }
    }

    private int Process(int count, nint handles, out nint errors, Func<int, int, Item, int> operation)
    {
        errors = 0;
        if (count is < 1 or > 50000 || handles == 0) return InvalidArg;
        lock (d.Sync)
        {
            if (closed || token.IsCancellationRequested) return Disconnected;
            errors = Allocate(count, 4);
            int hr = 0;
            for (int i = 0; i < count; i++)
            {
                int handle = Marshal.ReadInt32(handles, 4 * i);
                int problem;
                try { problem = items.TryGetValue(handle, out var item) ? operation(i, handle, item) : InvalidHandle; }
                catch (Exception ex) when (ex is ArgumentException or OverflowException or InvalidCastException or FormatException
                                              or InvalidOleVariantTypeException or SafeArrayTypeMismatchException)
                {
                    problem = BadType;
                }
                if (problem == 0) continue;
                Marshal.WriteInt32(errors, i * 4, problem);
                hr = 1;
            }
            return hr;
        }
    }

    public int RemoveItems(int count, nint handles, out nint errors)
        => Process(count, handles, out errors, (_, h, _) => { items.Remove(h); return 0; });
    public int SetActiveState(int count, nint handles, int active, out nint errors)
        => Process(count, handles, out errors, (_, h, item) => { items[h] = item with { Active = active != 0 }; return 0; });
    public int SetClientHandles(int count, nint handles, nint clients, out nint errors)
        => Process(count, handles, out errors, (i, h, item) =>
        {
            if (clients == 0) return InvalidArg;
            items[h] = item with { Client = Marshal.ReadInt32(clients, i * 4) };
            return 0;
        });
    public int SetDatatypes(int count, nint handles, nint requestedTypes, out nint errors)
        => Process(count, handles, out errors, (i, _, item) =>
        {
            if (requestedTypes == 0) return InvalidArg;
            int code = Marshal.ReadInt16(requestedTypes, 2 * i);
            return code == 0 || code == DaValue.GetTypeCode(item.Point.Type) ? 0 : BadType;
        });
    public int CreateEnumerator(in Guid iid, out nint enumerator) { enumerator = 0; return Unsupported; }

    public int Read(int source, int count, nint handles, out nint values, out nint errors)
    {
        values = errors = 0;
        if (source is not (1 or 2) || count is < 1 or > 50000 || handles == 0) return InvalidArg;
        var states = Allocate(count, StateSize);
        var timestamp = Now();
        int hr = Process(count, handles, out errors, (i, _, item) =>
        {
            var state = new DaItemState
            {
                ClientHandle = item.Client,
                Timestamp = timestamp,
                Quality = (short)(source == 1 && !item.Active ? 0x1c : 0xc0),
                Value = DaValue.Parse(item.Point)
            };
            Marshal.StructureToPtr(state, states + i * StateSize, false);
            return 0;
        });
        if (hr < 0) Marshal.FreeCoTaskMem(states);
        else values = states;
        return hr;
    }

    public int Write(int count, nint handles, nint values, out nint errors)
    {
        errors = 0;
        if (values == 0) return InvalidArg;
        int hr = Process(count, handles, out errors, (i, _, item) =>
        {
            object? value = Marshal.GetObjectForNativeVariant(values + i * VariantSize);
            item.Point.Value = item.Point.FitValue(DaValue.Format(item.Point, value));
            return 0;
        });
        if (hr >= 0) d.Log($"OPC DA 组 {Name} 写入 {count} 项" + (hr == 0 ? "" : "，部分失败"));
        return hr;
    }
}
