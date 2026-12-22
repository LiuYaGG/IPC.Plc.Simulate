using System.Text.Json.Serialization;

namespace IPC.Plc.Runtime;

// The portable project contains data and bounded PLC instructions, never native assemblies.
public sealed class PlcProject
{
    public int Version { get; set; } = 1;
    public string Target { get; set; } = "Siemens.S7";
    public string Name { get; set; } = "";
    public string Cpu { get; set; } = "S7-1500";
    public int CycleMs { get; set; } = 10;
    // Omit unused S7 options so ordinary projects remain readable on older hosts.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowMemoryAliases { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ClockByte { get => clockByte; set => clockByte = value == -1 ? null : value; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SystemByte { get => systemByte; set => systemByte = value == -1 ? null : value; }
    private int? clockByte, systemByte;
    public List<PlcTag> Tags { get; set; } = [];
    public List<PlcBlock> Blocks { get; set; } = [];
    public List<PlcInstance> Instances { get; set; } = [];
    public List<string> Notes { get; set; } = [];
}

public sealed class PlcTag
{
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string Type { get; set; } = "";
    public string Initial { get; set; } = "";
    public int Capacity { get; set; }
    public bool Simulated { get; set; }
}

public sealed class PlcBlock
{
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public int Number { get; set; }
    public string Source { get; set; } = "";
    public int Line { get; set; }
    public string Body { get; set; } = "";
    public string ReturnType { get; set; } = "";
    public List<PlcLocal> Locals { get; set; } = [];
}

public sealed class PlcLocal
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string Scope { get; set; } = "";
    public string Initial { get; set; } = "";
}

public sealed class PlcInstance
{
    public Dictionary<string,string> Initials { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string Name { get; set; } = "";
    public string Block { get; set; } = "";
    public int Number { get; set; }
}
