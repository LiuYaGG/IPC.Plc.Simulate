namespace Sim;

public sealed record Profile(int Index, string DriverId, string Name, string Transports, int Port, bool Writable)
{
    public override string ToString() => Name;
    public string[] Modes => Transports.Split(' ');
    public int DefaultPort(string transport) => (Index, transport) switch { (23, "UDP") => 2005, (24, "UDP") => 10262, _ => Port };
    public int DefaultStation => Index switch { 19 or 20 or 61 => 0, 36 => 1024, _ => 1 };
    public string DefaultParameter => Index switch
    {
        0 or 1 or 58 or 59 => "ABCD,65536",
        12 => "FP7",
        13 => "EEE",
        22 => "127.0.0.1",
        34 => "239.192.1.1,1,70,0",
        36 => "1",
        39 => "public",
        55 => "queue=ipc-gateway-cfx;gzip=true",
        _ => ""
    };
    public string TransportName => Index switch
    {
        22 => "UDP 发送",
        34 => "UDP 组播",
        35 => "UDP",
        36 => "TCP",
        37 => "MQTT",
        38 => "opc.tcp",
        54 => "HSMS",
        55 => "AMQP",
        63 => "COM 组件",
        _ => Modes[0]
    };
    public string Hint => Index switch
    {
        0 or 1 or 58 or 59 => "扩展参数为字序和容量，如 ABCD,2000。支持 ABCD / CDAB / BADC / DCBA。40001 对应保持寄存器偏移 0。",
        2 => "自动识别 3E / 4E 二进制和 ASCII 帧。设备地址如 D0、M0，X/Y 按十六进制解释。",
        6 => "1E 二进制帧，X/Y 默认八进制，可在扩展参数填写 hex 改为十六进制。",
        3 => "站号对应 FINS 节点号。示例 D100、CIO100.00。客户端传输方式应与这里相同。",
        4 => "按字节共享 DB 内存。添加 DB3.DBW0 即可建立 DB3，未建立的块返回错误。字符串容量可设 stringLength=32。",
        5 => "使用符号标签，如 Program:MainProgram.Speed。数组值以逗号分隔。扩展参数 nativeBool 可切换非打包 BOOL 数组。",
        8 => "显式消息使用 TCP，隐式 I/O 需额外的 UDP 通道。",
        9 => "ADS 通过符号名或索引组访问，客户端需正确配置本地及目标 AMS Net ID。",
        12 => "扩展参数可填 FP2 或 FP7。选择与客户端一致的模式和站号。",
        13 => "扩展参数为 FP7 站号，默认 EEE。",
        22 => "地址为接收端 IP，扩展参数为生产者 IPv4。启动后按周期主动发送 EGD 数据。",
        34 => "地址为本地网卡，扩展参数依次为组播 IP、连接 ID、Assembly 70–77、Run/Idle 头 0 或 1。",
        35 => "站号为 Device Instance。支持 Who-Is、Present Value 读写及多属性请求，输入对象只读。",
        36 => "站号为从站地址，扩展参数为主站地址。当前使用 OpenDNP3 x64 明文 TCP。",
        37 => "内置测试 Broker。普通点填写主题，Sparkplug B 使用 主题|指标。建议只监听本机。",
        38 => "匿名测试端点，根路径默认留空。地址使用 ns=2;s=Channel.Device.Tag，添加节点后重新启动。",
        39 => "扩展参数依次为团体字和 v3 用户，如 public,sim。支持 v1、v2c、v3 无认证无加密。",
        40 or 41 => "测试账户 Default User / robotics。RWS 2 可在扩展参数填写 pfx=路径;password=密码。",
        54 => "扩展参数可填 active;id=0，默认被动监听、设备号 0。",
        55 => "AMQP 队列名和压缩选项如 queue=ipc-gateway-cfx;gzip=true。",
        60 or 61 or 62 => "串口连接需配对虚拟 COM 口或串口线。两端分别选择不同端口，并保持波特率、校验位等一致。",
        63 => "ProgID 为 IPC.Plc.Simulate.DA。需要 OPC Core Components。仅在启动后注册当前用户的本地 COM 服务。",
        _ => Writable ? "示例地址已载入。写入测试请将目标点设为手动，避免自动变化覆盖写入值。" : "当前驱动为只读，修改模拟设备的点值后可在客户端读取。"
    };
}

public static class Catalog
{
    public static readonly (string Name, int[] Items)[] Families = [
        ("西门子",[4]),("三菱",[2,6,60,61]),("Modbus",[0,1,58,59]),("欧姆龙",[3]),
        ("罗克韦尔",[5,7,8]),("倍福",[9]),("国产 PLC",[14,15,16,17,18,19]),
        ("其他 PLC",[10,11,12,13,20,21,22,23,24,25,26,27]),("机器人",[40,41,42,43,44,45,46,47,48,49,50,51]),
        ("工业互联",[38,63,37,35,36,39,62]),("仪表与驱动",[30,28,29,31,32,33,34]),("生产设备",[52,53,54,55,56,57])
    ];
    public static readonly Profile[] All = [
        new(0, "builtin.modbus-tcp", "Modbus TCP", "TCP", 502, true),
        new(1, "builtin.modbus-udp", "Modbus UDP", "UDP", 502, true),
        new(2, "legacy.mitsubishi-mc", "三菱 MC 3E / 4E", "TCP UDP", 5001, true),
        new(3, "legacy.omron-fins", "欧姆龙 FINS", "TCP UDP", 9600, true),
        new(4, "legacy.siemens-s7", "西门子 S7", "TCP", 102, true),
        new(5, "legacy.rockwell-cip", "罗克韦尔 Logix CIP", "TCP", 44818, true),
        new(6, "legacy.mitsubishi-mc-1e", "三菱 MC 1E", "TCP UDP", 5001, true),
        new(7, "legacy.rockwell-pccc", "罗克韦尔 PCCC", "TCP", 44818, true),
        new(8, "legacy.ethernet-ip", "通用 EtherNet/IP", "TCP", 44818, true),
        new(9, "legacy.beckhoff-ads", "倍福 TwinCAT ADS", "TCP", 48898, true),
        new(10, "native.keyence-kv", "基恩士 KV Host Link", "TCP UDP", 8501, true),
        new(11, "native.panasonic-mewtocol", "松下 MEWTOCOL-COM", "TCP UDP", 9094, true),
        new(12, "native.panasonic-mewtocol-dat", "松下 MEWTOCOL-DAT", "TCP UDP", 8000, true),
        new(13, "native.panasonic-fp7", "松下 FP7 MEWTOCOL7", "TCP UDP", 32769, false),
        new(14, "native.inovance-easy", "汇川 Easy Ethernet", "TCP", 5000, true),
        new(15, "native.xinje-internal", "信捷 XD / XL Internal", "TCP", 502, true),
        new(16, "native.wecon-lx6-identity", "维控 LX6 系列 Identity", "TCP", 33818, false),
        new(17, "native.delta-cip-registers", "台达 AH / AS CIP", "TCP", 44818, true),
        new(18, "native.fatek-facon", "永宏 FACON", "TCP UDP", 500, true),
        new(19, "native.vigor-vs", "丰炜 Vigor VS", "TCP UDP", 1000, true),
        new(20, "native.fuji-sph", "富士 MICREX-SX SPH", "TCP", 507, true),
        new(21, "native.ge-srtp", "GE / Emerson SRTP", "TCP", 18245, true),
        new(22, "native.ge-egd", "GE EGD", "Custom", 18246, false),
        new(23, "native.ls-xgt", "LS XGT FEnet", "TCP UDP", 2004, true),
        new(24, "native.cimon-hmi", "CIMON HMI", "TCP UDP", 10260, true),
        new(25, "native.toyopuc-computerlink", "丰田工机 TOYOPUC", "TCP UDP", 1025, true),
        new(26, "native.yaskawa-memobus", "安川 Extended MEMOBUS", "TCP UDP", 10001, true),
        new(27, "native.yokogawa-fam3", "横河 FA-M3 PC Link", "TCP UDP", 12289, true),
        new(28, "builtin.cjt188-2004", "CJ/T 188-2004", "TCP", 4001, false),
        new(29, "builtin.cjt188-2018", "CJ/T 188-2018", "TCP", 4001, false),
        new(30, "builtin.dlt645-2007", "DL/T 645-2007", "TCP", 4001, false),
        new(31, "native.azbil-cpl", "山武 Azbil CPL", "TCP", 1252, true),
        new(32, "native.rkc-com-me2", "理化 RKC COM-ME-2", "TCP", 44818, true),
        new(33, "native.invt-gd350-explicit", "英威腾 GD350 显式", "TCP", 44818, false),
        new(34, "native.invt-gd350-input", "英威腾 GD350 输入流", "Custom", 2222, false),
        new(35, "legacy.bacnet-ip", "BACnet/IP", "Custom", 47808, true),
        new(36, "legacy.dnp3", "DNP3 TCP", "Custom", 20000, true),
        new(37, "legacy.mqtt-southbound", "MQTT / Sparkplug B", "Custom", 1883, true),
        new(38, "legacy.opc-ua", "OPC UA", "Custom", 49320, true),
        new(39, "legacy.snmp", "SNMP v1 / v2c / v3", "UDP", 161, true),
        new(40, "native.abb-rws1", "ABB IRC5 RWS 1", "TCP", 80, true),
        new(41, "native.abb-rws2", "ABB OmniCore RWS 2", "TCP", 443, true),
        new(42, "native.fanuc-hmi", "FANUC 机器人 HMI", "TCP", 18245, true),
        new(43, "native.kuka-varproxy", "KUKA KukavarProxy", "TCP", 7000, true),
        new(44, "native.kuka-c3", "KUKA C3 Bridge", "TCP", 7000, true),
        new(45, "native.kuka-ethernetkrl", "KUKA EthernetKRL", "TCP", 54600, false),
        new(46, "native.ur-rtde", "优傲 UR RTDE v2", "TCP", 30004, true),
        new(47, "native.jaka-status", "节卡 JAKA 状态流", "TCP", 10000, false),
        new(48, "native.dobot-dashboard", "越疆 Dobot Dashboard", "TCP", 29999, true),
        new(49, "native.dobot-feedback", "越疆 Dobot V4 反馈", "TCP", 30004, false),
        new(50, "native.dobot-feedback-v3", "越疆 Dobot V3 反馈", "TCP", 30004, false),
        new(51, "native.yaskawa-hses", "安川 Motoman HSES", "UDP", 10040, true),
        new(52, "native.mtconnect", "MTConnect Agent", "TCP", 5000, false),
        new(53, "native.atlas-openprotocol", "Atlas 拧紧控制器", "TCP", 4545, false),
        new(54, "equipment.secs-gem", "SECS-II / GEM", "Custom", 5000, true),
        new(55, "equipment.ipc-cfx", "IPC-CFX", "Custom", 5672, false),
        new(56, "equipment.hermes-supervisory", "IPC-Hermes 上位监控", "TCP", 1248, false),
        new(57, "equipment.scpi-socket", "SCPI Socket", "TCP", 5025, false),
        new(58, "legacy.modbus-rtu", "Modbus RTU", "COM", 9600, true),
        new(59, "legacy.modbus-ascii", "Modbus ASCII", "COM", 9600, true),
        new(60, "legacy.mitsubishi-serial", "三菱 FX 串口", "COM", 9600, true),
        new(61, "legacy.mitsubishi-ql-serial", "三菱 Q/L 串口", "COM", 9600, true),
        new(62, "legacy.canopen", "CANopen 经 SLCAN", "COM", 115200, true),
        new(63, "legacy.opc-da", "OPC DA", "Custom", 0, true),
    ];
    internal static Protocol NewProtocol(int index) => index switch
    {
        0 or 1 or 58 or 59 => new Modbus(),
        >= 2 and <= 9 or 17 or 32 or 33 => PlcProtocols.Create(index),
        >= 10 and <= 27 or 31 => NativeProtocols.Create(index),
        >= 28 and <= 30 => new Meter(),
        34 => new InvtStream(),
        35 => new Bacnet(),
        36 => new Dnp(),
        37 => new Mqtt(),
        38 => new Ua(),
        39 => new Snmp(),
        >= 40 and <= 57 => RobotProtocols.Create(index),
        60 or 61 => new MitsubishiSerial(),
        62 => new CanOpen(),
        63 => new Da(),
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };
}
