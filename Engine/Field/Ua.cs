using Opc.Ua;
using Opc.Ua.Configuration;
using Opc.Ua.Server;

namespace Sim;

sealed class Ua : Protocol
{
    public override void Seed(Device d)
    {
        d.Add("ns=2;s=Channel.Device.Tag", "Int32", "42");
        d.Add("ns=2;s=Temperature", "Double", "26.5");
        d.Add("ns=2;s=Motor.Run", "Bool", "True");
        d.Add("ns=2;s=Samples", "Int16Array", "10,20,30");
    }
    public override async Task RunAsync(Device d, CancellationToken ct)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IPC.Plc.Simulate", "pki");
        var telemetry = DefaultTelemetry.Create(_ => { });
        string url = $"opc.tcp://{d.Host}:{d.Port}/" + d.Parameter.Trim('/');
        var cfg = new ApplicationConfiguration
        {
            ApplicationName = "IPC.Plc.Simulate",
            ApplicationUri = $"urn:{System.Net.Dns.GetHostName()}:IPC.Plc.Simulate",
            ProductUri = "urn:IPC.Plc.Simulate",
            ApplicationType = ApplicationType.Server,
            SecurityConfiguration = new()
            {
                ApplicationCertificate = new() { StoreType = "Directory", StorePath = Path.Combine(root, "own"), SubjectName = "CN=IPC.Plc.Simulate" },
                TrustedPeerCertificates = new() { StoreType = "Directory", StorePath = Path.Combine(root, "trusted") },
                TrustedIssuerCertificates = new() { StoreType = "Directory", StorePath = Path.Combine(root, "issuers") },
                RejectedCertificateStore = new() { StoreType = "Directory", StorePath = Path.Combine(root, "rejected") },
                MinimumCertificateKeySize = 2048,
                AutoAcceptUntrustedCertificates = false
            },
            TransportQuotas = new TransportQuotas { OperationTimeout = 10000 },
            ServerConfiguration = new ServerConfiguration
            {
                BaseAddresses = new StringCollection { url },
                SecurityPolicies = new ServerSecurityPolicyCollection
                {
                    new(){SecurityMode=MessageSecurityMode.None,SecurityPolicyUri=SecurityPolicies.None},
                    new(){SecurityMode=MessageSecurityMode.Sign,SecurityPolicyUri=SecurityPolicies.Basic256Sha256},
                    new(){SecurityMode=MessageSecurityMode.SignAndEncrypt,SecurityPolicyUri=SecurityPolicies.Basic256Sha256}
                },
                UserTokenPolicies = new UserTokenPolicyCollection { new(UserTokenType.Anonymous) },
                MaxSessionCount = 50,
                MaxSubscriptionCount = 100,
                MaxMessageQueueSize = 100
            }
        };
        await cfg.ValidateAsync(ApplicationType.Server, ct);
        var app = new ApplicationInstance(cfg, telemetry);
        if (!await app.CheckApplicationInstanceCertificatesAsync(false, null, ct)) throw new InvalidOperationException("OPC UA 证书不可用");
        using var server = new UaServer(d);
        try
        {
            await app.StartAsync(server);
            d.Log("OPC UA " + url);
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Min(200, d.Interval)));
            while (await timer.WaitForNextTickAsync(ct)) server.Nodes?.Update();
        }
        finally { await app.StopAsync(); }
    }
    sealed class UaServer(Device d) : StandardServer
    {
        internal Nodes? Nodes;
        protected override MasterNodeManager CreateMasterNodeManager(IServerInternal server, ApplicationConfiguration config)
        {
            Nodes = new Nodes(server, config, d);
            return new MasterNodeManager(server, config, null, new INodeManager[] { Nodes });
        }
    }
    sealed class Nodes(IServerInternal server, ApplicationConfiguration cfg, Device d) : CustomNodeManager2(server, cfg, "urn:IPC.Plc.Simulate:Tags")
    {
        readonly List<(PointValue point, BaseDataVariableState node)> bindings = [];
        static object Read(PointValue p)
        {
            var t = p.Type.Replace("Array", "");
            Type type = t switch
            {
                "Bool" => typeof(bool),
                "Float" => typeof(float),
                "Int8" => typeof(sbyte),
                "UInt8" => typeof(byte),
                _ => Type.GetType("System." + t, true)!
            };
            object Parse(string s) => type == typeof(bool) ? Codec.True(s) : Convert.ChangeType(s, type, CultureInfo.InvariantCulture);
            if (!p.Type.EndsWith("Array")) return Parse(p.Value);
            var values = p.Value.Trim('[', ']').Split(',');
            var a = Array.CreateInstance(type, values.Length);
            for (int i = 0; i < a.Length; i++) a.SetValue(Parse(values[i]), i);
            return a;
        }
        public override void CreateAddressSpace(IDictionary<NodeId, IList<IReference>> external)
        {
            if (!external.TryGetValue(ObjectIds.ObjectsFolder, out var refs)) external[ObjectIds.ObjectsFolder] = refs = new List<IReference>();
            lock (d.Sync)
                foreach (var p in d.Points)
                {
                    var id = NodeId.Parse(p.Address);
                    if (id.NamespaceIndex != NamespaceIndex) throw new FormatException($"请使用 ns={NamespaceIndex} 的 NodeId");
                    var initial = Read(p);
                    var name = id.Identifier.ToString()!;
                    var node = new BaseDataVariableState(null)
                    {
                        NodeId = id,
                        SymbolicName = name,
                        BrowseName = new(name, NamespaceIndex),
                        DisplayName = name,
                        TypeDefinitionId = VariableTypeIds.BaseDataVariableType,
                        ReferenceTypeId = ReferenceTypeIds.Organizes,
                        AccessLevel = AccessLevels.CurrentReadOrWrite,
                        UserAccessLevel = AccessLevels.CurrentReadOrWrite,
                        DataType = TypeInfo.GetDataTypeId(initial),
                        ValueRank = initial is Array ? ValueRanks.OneDimension : ValueRanks.Scalar,
                        Value = initial,
                        StatusCode = StatusCodes.Good,
                        Timestamp = DateTime.UtcNow
                    };
                    node.AddReference(ReferenceTypeIds.Organizes, true, ObjectIds.ObjectsFolder);
                    refs.Add(new NodeStateReference(ReferenceTypeIds.Organizes, false, id));
                    node.OnWriteValue = (ISystemContext ctx, NodeState sender, NumericRange range, QualifiedName encoding, ref object value, ref StatusCode status, ref DateTime time) =>
                    {
                        if (!range.Equals(NumericRange.Empty))
                        {
                            object target = Utils.Clone(node.Value);
                            var result = range.UpdateRange(ref target, value);
                            if (ServiceResult.IsBad(result)) return result;
                            value = target;
                        }
                        if (value?.GetType() != initial.GetType()) return StatusCodes.BadTypeMismatch;
                        lock (d.Sync)
                        {
                            static string Text(object? v) => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
                            if (p.Length > 0 && value is Array array && array.Length != p.Length) return StatusCodes.BadOutOfRange;
                            var text = value is Array a ? string.Join(",", a.Cast<object>().Select(Text)) : Text(value);
                            try { p.Value = p.FitValue(text); }
                            catch (FormatException) { return StatusCodes.BadOutOfRange; }
                            time = DateTime.UtcNow; status = StatusCodes.Good;
                        }
                        return ServiceResult.Good;
                    };
                    AddPredefinedNode(SystemContext, node);
                    bindings.Add((p, node));
                }
        }
        public void Update()
        {
            lock (Lock) lock (d.Sync)
                foreach (var (p, node) in bindings)
                {
                    var v = Read(p);
                    if (Utils.IsEqual(node.Value, v)) continue;
                    node.Value = v; node.Timestamp = DateTime.UtcNow; node.ClearChangeMasks(SystemContext, false);
                }
        }
    }
}
