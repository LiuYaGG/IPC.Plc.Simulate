# PLC 协议模拟说明

建议在本机 127.0.0.1 测试。共用默认端口的设备可分别修改端口，客户端同步修改。多字节整数和浮点数遵循各协议的数据顺序，数组值以逗号分隔。按地址访问的内存区初值为零。写入未列入界面的合法地址也可读回。需要观察某个地址时，在启动前把它加入点表。

| 协议 | 默认端口 | 示例和边界 |
|---|---|---|
| 三菱 MC 3E / 4E | TCP 或 UDP 5001 | 自动识别二进制和 ASCII，保留 4E 序号。D100、D100.0、M0、X10、W20。X/Y/B/W 按十六进制。支持 0401、1401 连续读写。 |
| 三菱 MC 1E | TCP 或 UDP 5001 | 1E 二进制命令 00–03，支持位、字和位掩码读改写。X/Y 默认八进制，扩展参数填 `hex` 可改为十六进制。 |
| 欧姆龙 FINS | TCP 或 UDP 9600 | D100、CIO100.00、W0、H0、E1_0。支持 TCP 节点协商、SID、0101/0102/0104。站号对应协商返回的服务端节点。数值按 ABCD，UDP 应答交换源和目标节点。 |
| 西门子 S7 | TCP 102 | 支持 COTP、PDU 协商、经典 S7 读写、分项错误。DB1.DBX0.0、DB1.DBD4、DB1.DBB20、MW10、I0.0、Q0.0。DB 由点表建立，不存在的块返回 0x0A。接受不同 TSAP，不模拟 CPU 的保护等级、程序下载或优化块。 |
| Logix | TCP 44818 | Program:MainProgram.Speed、Counter、Flags、Values、Message。先定义标签及类型，再按标签或一维索引读写。支持路由封装、多服务、内置 STRING 和 BOOL 掩码。BOOL 数组默认按 DWORD 打包，扩展参数 `nativeBool` 切换为每位一字节。未覆盖用户结构体和在线浏览。 |
| PCCC | TCP 44818 | N7:0、B3:0/1、F8:0、ST9:0、T4:0.ACC。支持 Execute PCCC 中的 A2、AA、AB。ST 字符串按 82 字节上限和字内倒序处理。 |
| 通用 EtherNet/IP | TCP 44818，周期 I/O 另用 UDP | 显式地址如 @0x01/1/7、@0x64/1/1、@0x04/100/3。身份属性只读，用户属性可整项写入。周期通信配置见下文。 |
| 倍福 ADS | TCP 48898 | 默认 MAIN.Counter、MAIN.Speed、MAIN.Message、MAIN.Values、0x4020:0。支持 ReadState、符号句柄、直接索引组、Sum Read/Write。连接断开后句柄失效。仅模拟基本路由请求，不提供完整 AMS 路由服务、类型上传或在线变更通知。 |
| 台达 AH / AS | TCP 44818 | D0、D0.0、M0、X0.3、HC0。X/SM/SR 只读。D 位对象在线路上占两字节，HC 字对象占四字节。 |
| RKC COM-ME-2 | TCP 44818 | DATA/0/1、MAP/0、INCOUNT/0、OUTCOUNT/0。INPUT 和 OUTPUT 只读。按槽位顺序取 DATA 的通道值生成 256 字节快照，空余补零。MAP 可读写，未实现现场模块的自动重映射。 |
| INVT GD350 显式 | TCP 44818 | 只读 Identity 和输入 Assembly 70–77。StatusWord 与 Fault、RunningForward 共享位。按客户端所选 Assembly 返回 4、6 或 24 字节，不执行启停或变频器控制。 |

## 罗克韦尔与 HslCommunication

Logix 支持非连接消息和 Class 3 显式连接，PCCC 支持通过 Class 3 执行文件读写。每条 TCP 会话可打开一条显式连接，断开后需要重新建立。以下示例用 HslCommunication 11.7.0 和模拟器自带点表在本机验证。

| 操作 | Hsl 客户端调用 | 预期结果 |
|---|---|---|
| 写入后回读 | `Write("Program:MainProgram.Speed", 25.69f)`，再调用 `ReadFloat("Program:MainProgram.Speed")` | 25.69 |
| 数组偏移读取 | `ReadInt32("Values[1]", 3)` | 20、30、40 |
| 默认 BOOL 数组 | `ReadBool("i=Flags[0]", 8)` | 依次为 1、0、1、0、0、1、0、1 |
| 读取字符串 | `ReadString("Message")` | Logix |
| PCCC 浮点读取 | 在 PCCC 页启动设备，用 `AllenBradleyPcccNet` 调用 `ReadFloat("F8:0")` | 25.5 |

Logix 的 `Message.LEN` 和 `Message.DATA[0]` 自动映射到同一个 STRING，无需另建成员。标准结构保留 82 字节的数据区，可在点位中设置更小的有效长度。中文按 UTF-8 字节数计算。读取单个 STRING 时元素数填 1。大数组请使用支持分片的单标签读取，避免在多地址批读中请求单项超过 4096 字节的数据。

## 字符串和相邻地址

新增 String 点位的长度默认 20 字节，按协议分配内存。三菱 MC、欧姆龙 FINS、西门子 S7、ADS 和 PCCC 的固定长度字符串使用 ASCII。三菱和欧姆龙的字符串按字节预留空间，分配寄存器时长度除以 2 后向上取整。未指定长度的旧点表仍预留 82 字节。ADS 还占一个结尾空字节。

西门子 STRING 使用两个头字节，分别保存最大长度与当前长度。点位长度可填 1–254，不含头字节。程序模式使用程序中声明的容量。未指定长度的旧点表默认最大长度 32，可通过扩展参数 `stringLength=64;DB1.DBB20=12` 将全局容量设为 64，单独将 DB1.DBB20 设为 12。相邻点会进一步限制自动容量。如果手动指定的长度与后面的点重叠，保存时会提示可用长度。界面编辑超限文本或客户端写入超过容量的完整 STRING 时会报错。客户端原始字节写入会直接修改 PLC 内存，需自行保证地址范围。

## 同机周期 I/O

默认 O→T 为 Assembly 100，T→O 为 101，均为 8 字节。IPC.Plc.Core 客户端使用下面的驱动选项。

```json
{"eipIoMode":"Implicit","eipInputDataOffset":0,"eipOutputLength":8,"eipInputLength":8,"eipRpiMilliseconds":50}
```

客户端读取 Input:0 和写入 Output:0。扫描端需可使用 UDP 2222。本机回环时模拟端通过 Forward Open 协商独立接收端口。支持单播，检查连接 ID、输出序号、Run/Idle 与周期超时。未验证多播、跨网段、硬实时或多主站。

## 回环验证

在解决方案目录执行 `dotnet run --project Checks -- plc`。用 IPC.Plc.Core 1.0.0 验证 MC 帧型与传输组合、FINS 多区、S7 字符串与异常、Logix 类型不符与批内坏点、PCCC、通用显式和周期 I/O、台达、RKC、GD350 70–77。ADS 在自动测试中使用随机端口和独立构造的 AMS/TCP 报文，以免依赖本机路由。另在本机 48898 端口使用 BeckhoffAdsClient、AMS Net ID `127.0.0.1.1.1`、ADS 端口 851 实测连接、符号读写与 Sum Read。若已有 TwinCAT 路由服务占用 48898，请使用独立测试环境。以上均为回环结果，未连接实体 PLC。

