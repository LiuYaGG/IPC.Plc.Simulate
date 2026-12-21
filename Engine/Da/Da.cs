using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Sim;

internal sealed class Da : Protocol
{
    internal const string ProgId = "IPC.Plc.Simulate.DA";

    public override void Seed(Device d)
    {
        d.Add("Channel1.Device1.Temperature", "Float", "23.75");
        d.Add("Channel1.Device1.Counter", "Int32", "100");
        d.Add("Channel1.Device1.Run", "Bool", "True");
        d.Add("Channel1.Device1.Name", "String", "DA 模拟设备");
        d.Add("Channel1.Device1.Values", "Int16Array", "10,20,30,40");
    }

    public override void Apply(Device d, PointValue p) => _ = DaValue.Parse(p);

    public override Task RunAsync(Device d, CancellationToken ct)
    {
        // CoRegisterClassObject and CoRevokeClassObject must share a live apartment.
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                Serve(d, ct, ready);
                done.SetResult();
            }
            catch (Exception ex)
            {
                if (ready.TrySetException(ex)) done.SetResult();
                else done.SetException(ex);
            }
        })
        { IsBackground = true, Name = "OPC DA local server" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        ready.Task.GetAwaiter().GetResult();
        return done.Task;
    }

    private static void Serve(Device d, CancellationToken ct, TaskCompletionSource ready)
    {
        ct.ThrowIfCancellationRequested();
        Marshal.ThrowExceptionForHR(CoInitializeEx(0, 0));
        try
        {
            foreach (Type type in new[] { typeof(IOPCServer), typeof(IOPCItemMgt), typeof(IOPCSyncIO) })
            {
                if (CoGetPSClsid(type.GUID, out _) < 0)
                    throw new InvalidOperationException($"未找到 {type.Name} 的 COM 代理。请确认本机已安装 x64 OPC Core Components。");
            }
            var clsid = Guid.NewGuid();
            var factory = new DaClassFactory(d, ct);
            const uint localServer = 4, multipleUse = 1;
            Marshal.ThrowExceptionForHR(CoRegisterClassObject(clsid, factory, localServer, multipleUse, out uint cookie));
            try
            {
                using var registration = new TemporaryProgId(clsid);
                d.Log("已发布当前用户的本机 OPC DA 服务 " + ProgId);
                ready.SetResult();
                ct.WaitHandle.WaitOne();
            }
            finally
            {
                Marshal.ThrowExceptionForHR(CoRevokeClassObject(cookie));
                GC.KeepAlive(factory);
            }
            d.Log("已撤销本机 OPC DA 服务与临时 ProgID");
        }
        finally { CoUninitialize(); }
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint mode);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("ole32.dll")] private static extern int CoGetPSClsid(in Guid iid, out Guid clsid);
    [DllImport("ole32.dll")]
    private static extern int CoRegisterClassObject(in Guid clsid,
        [MarshalAs(UnmanagedType.IUnknown)] object factory, uint context, uint flags, out uint cookie);
    [DllImport("ole32.dll")] private static extern int CoRevokeClassObject(uint cookie);

    // Only publish the ProgID -> live class mapping. No LocalServer32 auto-launch command,
    // DCOM configuration change, installer or machine-wide registration.
    private sealed class TemporaryProgId : IDisposable
    {
        private const string Classes = @"Software\Classes";
        private readonly string clsid;
        private bool createdRoot, markedRoot, createdLink;

        internal TemporaryProgId(Guid id)
        {
            clsid = id.ToString("B").ToUpperInvariant();
            using var existing = Registry.ClassesRoot.OpenSubKey(ProgId);
            if (existing != null) throw new InvalidOperationException($"ProgID {ProgId} 已存在，未覆盖。");
            try
            {
                using var classes = Registry.CurrentUser.OpenSubKey(Classes, true)
                    ?? throw new InvalidOperationException("当前用户的 Software\\Classes 不可写。");
                using var root = CreateVolatile(classes, ProgId);
                createdRoot = true;
                root.SetValue("SimulationOwner", clsid);
                markedRoot = true;
                using var link = CreateVolatile(root, "CLSID");
                createdLink = true;
                link.SetValue("", clsid);
            }
            catch { Dispose(); throw; }
        }

        private static RegistryKey CreateVolatile(RegistryKey parent, string name)
        {
            const uint volatileKey = 1, readWrite = 0x2001f, newKey = 1;
            int rc = RegCreateKeyExW(parent.Handle, name, 0, 0, volatileKey, readWrite, 0, out var handle, out var disposition);
            if (rc != 0) throw new Win32Exception(rc);
            if (disposition == newKey) return RegistryKey.FromHandle(handle);
            handle.Dispose();
            throw new InvalidOperationException($"注册表项 {name} 已存在，未覆盖。");
        }

        public void Dispose()
        {
            if (!createdRoot) return;
            using var classes = Registry.CurrentUser.OpenSubKey(Classes, true);
            using var root = classes?.OpenSubKey(ProgId, true);
            if (root == null || markedRoot && root.GetValue("SimulationOwner") as string != clsid) return;
            if (createdLink)
            {
                using var link = root.OpenSubKey("CLSID");
                if (link != null && link.SubKeyCount == 0 &&
                    (link.ValueCount == 0 || link.ValueCount == 1 && link.GetValue("") as string == clsid))
                    root.DeleteSubKey("CLSID", false);
            }
            if (root.SubKeyCount == 0 && (root.ValueCount == 0 ||
                root.ValueCount == 1 && root.GetValue("SimulationOwner") as string == clsid))
                classes!.DeleteSubKey(ProgId, false);
            createdRoot = false;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int RegCreateKeyExW(SafeRegistryHandle parent, string subKey, uint reserved, nint keyClass,
            uint options, uint access, nint security, out SafeRegistryHandle result, out uint disposition);
    }
}
