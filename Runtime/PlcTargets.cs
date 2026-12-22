using System.Collections.Concurrent;

namespace IPC.Plc.Runtime;

// Importers select a target ID. Only code registered by the host can implement a target.
// Project files never nominate a DLL, .NET type, command or script interpreter.
public interface IPlcProgram
{
    void Reset();
    void Scan(object[] values, int elapsedMs, bool startup);
}

public interface IPlcTarget
{
    string Id { get; }
    void Validate(PlcProject project);
    IPlcProgram Compile(PlcProject project);
}

public static class PlcTargets
{
    private static readonly ConcurrentDictionary<string,IPlcTarget> Targets = new(StringComparer.Ordinal);
    static PlcTargets() => Register(new SiemensTarget());

    public static void Register(IPlcTarget target)
    {
        if (string.IsNullOrWhiteSpace(target.Id) || !Targets.TryAdd(target.Id,target))
            throw new ArgumentException("目标标识为空或已注册：" + target.Id);
    }
    public static IPlcTarget Resolve(PlcProject project)
    {
        if (project.Target != null && Targets.TryGetValue(project.Target,out var target)) return target;
        throw new FormatException("没有安装对应的 PLC 运行时：" + project.Target);
    }

    private sealed class SiemensTarget : IPlcTarget
    {
        public string Id => "Siemens.S7";
        public void Validate(PlcProject project) => ProjectFile.ValidateS7(project);
        public IPlcProgram Compile(PlcProject project) => LogicProgram.Compile(project);
    }
}
