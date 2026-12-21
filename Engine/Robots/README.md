# 机器人及生产设备模拟器

在模拟器中启动设备，驱动主机填 127.0.0.1，双方端口一致。同一 IP 的同一 TCP 端口只能启动一台设备。安川使用 UDP，CFX 和 HSMS 自行管理连接，其余均监听 TCP。点表数组值用英文逗号分隔，扩展参数用分号分隔。仅在隔离测试环境使用测试账号。

| 设备 | 默认端口 | 配置与点位 |
|---|---:|---|
| ABB IRC5 RWS 1 | 80 | HTTP Digest。账号 Default User，密码 robotics。可改为 `user=sim;pass=sim`。读 `STATE`、`MODE`、`EXECUTION`、`ELOG/0/LATEST/Code`。 |
| ABB OmniCore RWS 2 | 443 | HTTPS Basic，账号同上。填 `pfx=证书路径;password=证书密码`，证书需匹配主机且受驱动信任。未指定时生成临时自签名证书，严格验证的客户端会拒绝。 |
| FANUC HMI | 18245 | SNPX 映射 `%R1` 至 `%R16384`。`%R1` 为 Int16，`%R4` 为 FloatArray，`%R12` 为 ASCII。数字按小端读写。 |
| KUKA VarProxy / C3 | 7000 | 分别为 Latin-1、UTF-16LE。读写 `PART_COUNT`，读 `$IN[1]`。C3 支持 32 项批读，未知变量返回逐项错误。 |
| KUKA EthernetKRL | 54600 | 周期 XML，读 `Robot/Pose/@X`、`Robot/Ready`。自定 `root=Robot` 时需同步点表和驱动 ekiRoot。 |
| UR RTDE v2 | 30004 | 默认输出配方，按协商的 1 至 125 Hz 推送。驱动 rtdeInputs 可填 `input_int_register_24,input_bit_register_64,input_double_register_24` 验证输入读回。 |
| JAKA | 10000 | 推送 UTF-8 JSON。读 `enabled`、`din`、`joint_actual_position/0`。支持用斜杠描述嵌套字段。 |
| Dobot Dashboard | 29999 | 读 `RobotMode`、`GetPose`，写 `OutputInt/0` 等输出寄存器。 |
| Dobot V4 / V3 反馈 | 30004 | 分别按两版偏移推送 1440 字节帧。读 `QActual`、`ToolVectorActual`，V4 读 `SafetyOIn`，V3 读 `VMain`。Dashboard 和反馈实例独立。 |
| 安川 HSES | 10040 | 读 `STATUS1`、`Running`、`IO/1/0`、`JOB/1/Name`、`POS/101/1`、`ALARM/1/Text`。读写 M、B、I、D、R、S、S32 变量。作业与告警编码用 `encoding=us-ascii`。 |
| MTConnect | 5000 | 支持 probe、current、sample，默认 HTTP。可用 `tls=true;pfx=证书路径;password=证书密码`。读 `part_count`、`execution@sequence`、`path_position`。保留 4096 条变化记录。 |
| Atlas Open Protocol | 4545 | 结果 MID 0061，报警状态 MID 0076，曲线 MID 0900 版本 001 至 003。驱动设置 alarms 为 On、traceTypes 为 `1,2`、traceFormat 为 Int16LE。可设 `format=Int16BE` 或 `rejectTraces=true;rejectAlarms=true`。曲线值乘 100 后编码，最多 40000 点。 |
| SECS-II / GEM | 5000 | 默认设备被动监听，驱动 hsmsMode 选 Active，设备 ID 为 0。模拟器填 `active;id=7` 时请先让网关以 Passive、设备 ID 7 监听，主机填网关 IP。 |
| IPC-CFX | 5672 | 驱动选 amqp、队列 ipc-gateway-cfx，来源 IPC.SIM.1。缺省匿名，多消息 gzip。可设 `queue=ipc-gateway-cfx;source=IPC.SIM.1;gzip=true;user=sim;pass=sim`。AMQPS 需 `tls=true` 和受信任的 PFX。读 `CFX.Production.WorkStarted#/MessageBody/Lane`。 |
| IPC-Hermes | 1248 | Supervisory 1.5 板件追踪。读 `BoardArrived#/BoardId`、`BoardDeparted#/DownstreamLaneId`、`Notification#/Description`。仅垂直监控。 |
| SCPI | 5025 | LF 结束。`*IDN?` 返回标识，`MEAS:VOLT:DC?` 返回数值，`FETC?` 返回 CSV，`TRAC:DATA?` 返回定长二进制块。可用查询命令新增点，ByteArray 和 UInt8Array 生成二进制块。 |

两个 ABB 版本均可将驱动 rwsSubscriptions 设为 `IO/Local/DRV_1/diReady,RAPID/T_ROB1/MainModule/count`，通过 `SUBSCRIPTION` 检查 WebSocket 状态。可写已配置的 RAPID 变量。事件日志使用点表模板，不模拟完整控制器权限、历史积累或运动逻辑。

SECS 支持 S1F13 建立通信、SV 和 EC 批读及资料查询、S2F15 和 S2F33/35/37 配置、S6F11 事件、S5F1 报警。读 `SV:100`、`SVINFO:100#/1`、`CEID:100#/Reports/0/1/0`、`ALID:1#/Active`。驱动开启相应白名单后，可写 `EC:100`，也可将 `RPT:2` 写为 `[100,101]`，`LINK:101` 写为 `[2]`，`EVENTENABLE:101` 写为 `true`。模拟器点表内报告与链接值用逗号分隔。仅处理本驱动所用消息，事件和报警按周期重发。CFX 为内置单队列消息源，不提供持久化或通用代理管理。

## 回环验证

`Checks/RobotChecks.cs` 的 `RobotChecks.RunAsync()` 使用本机动态端口。17 项走 IPC.Plc.Drivers 1.0.0 进行读取、写入或订阅。ABB RWS 2 使用仅信任本次测试证书的 HTTPS 客户端验证状态与 RAPID 写回，不修改系统信任库。另测 HSMS 设备主动连接、CFX PLAIN 登录，共 20 组。覆盖 C3 批内错误、RTDE 三类写回、MTConnect 变化订阅、Atlas 5000 点曲线分帧及 SCPI 二进制块。未连接真实设备，未验证厂商固件、生产证书链和长期运行表现。
