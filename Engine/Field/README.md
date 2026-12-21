# Modbus、仪表与工业互联

以下为本机联调的默认值。需要改地址或传输参数时，先停止当前设备，修改后重新启动。IP 默认 `127.0.0.1`。

## 寄存器和串口

- Modbus TCP 和 UDP 均使用 MBAP 头，端口 502，站号 1。保持寄存器 `40001` 与 `HR:0` 等价，输入寄存器 `30001`、线圈 `00001`、离散输入 `10001` 都从偏移 0 开始。客户端可写线圈和保持寄存器。支持功能码 01、02、03、04、05、06、0F、10、16、17（十六进制）。越界和不支持的功能码返回异常响应。
- 扩展参数默认 `ABCD,65536`，前项可选 ABCD、BADC、CDAB、DCBA，后项表示每个区的容量。设成 `ABCD,1000` 时，保持寄存器可读到 `41000`，可使用 `41001` 测试越界。客户端数值字序应与模拟器一致。
- Modbus RTU 使用 CRC，ASCII 使用 LRC。两者与三菱 FX、Q/L 默认 9600、8 数据位、无校验、1 停止位。三菱示例地址 `D0`、`M0`、`D10`，Q/L 默认站号 0。CANopen 通过 SLCAN，默认 115200，节点 1，示例 `1:0x6041:0`。支持心跳、基础 NMT 和 1 至 4 字节的加急 SDO，不含完整 CAN 总线仲裁与分段传输。
- 串口联调需预先准备配对的虚拟 COM 口或连接好的两个物理串口。例如客户端使用 COM1，模拟器使用配对的 COM2。模拟器不会安装虚拟串口驱动。自动测试只验证帧处理。

## 仪表和变频器

| 协议 | 默认传输 | 地址与说明 |
|---|---|---|
| DL/T 645-2007 | TCP 4001 | `DLT645:000000000001:00010000` 电量，`02010100` 电压，`02020100` 电流 |
| CJ/T 188-2004 | TCP 4001 | `CJ188:12345678901234:901F` |
| CJ/T 188-2018 | TCP 4001 | `CJ188-2018:12345678901234:901F` |
| 英威腾 GD350 输入流 | UDP 2222 | `StatusWord`、`ActualSpeed`、`ActualTorque`，按输入 Assembly 长度选择可见字段 |

三种仪表按点表提供指定数据标识的只读 BCD 数据。GD350 输入流为主动组播，扩展参数 `239.192.1.1,1,70,0` 依次指定组播地址、连接 ID、输入 Assembly 70 至 77、Run/Idle 头标志。回环联调选择发送网卡 `127.0.0.1`，组播 TTL 为 0。客户端选项可填 `{"group":"239.192.1.1","connectionId":"1","nic":"127.0.0.1"}`。显式消息见 [EtherNet/IP 说明](../Plc/README.md)。

## 工业互联

| 协议 | 配置与地址 |
|---|---|
| BACnet/IP | UDP 47808，站号对应 Device Instance。支持 Who-Is、属性读写及多属性读取。`analogInput:1` 为只读输入，`analogValue:1` 可写 |
| DNP3 | TCP 20000，默认从站 1024，扩展参数填主站 1。读取 `Analog:12`，操作输出 `AnalogOutput:0`。测试时使用明文 TCP |
| MQTT | 内置匿名测试 Broker，TCP 1883。订阅或发布 `line1/speed`。Sparkplug B 模式使用 `spBv1.0/Factory/DDATA/Edge/PLC\|Temperature`，竖线后为指标名。演示指标数据和命令，不含完整设备生命周期 |
| OPC UA | `opc.tcp://127.0.0.1:49320/`，匿名登录。节点 `ns=2;s=Channel.Device.Tag`、`ns=2;s=Temperature`。支持 None 和 Basic256Sha256 的签名、签名与加密。首次启动生成测试证书，目录为 `%LocalAppData%/IPC.Plc.Simulate/pki`，签名模式需配置信任 |
| SNMP | UDP 161，默认团体字 `public`。v3 用户默认 `sim`，扩展参数格式 `public,sim`。支持 v1、v2c 和 v3 的 noAuthNoPriv，测试 OID 为 `1.3.6.1.4.1.4976.1.0` |
| OPC DA | 请参阅 [进程外 COM 服务与临时注册说明](../Da/README.md) |

## DNP3 运行依赖

OpenDNP3 3.1.2 的 Windows x64 适配器需要相应的 Microsoft Visual C++ x64 运行库。其原生依赖从输出目录的 `Dnp3Runtime` 子目录按需加载。这个适配器依赖旧版 OpenSSL 1.1.1，限隔离环境测试，不应作为公网服务部署。保留 [OpenSSL 许可](OpenSSL-LICENSE.txt) 和下列声明。

This product includes software developed by the OpenSSL Project for use in the OpenSSL Toolkit (http://www.openssl.org/).

This product includes cryptographic software written by Eric Young (eay@cryptsoft.com).

This product includes software written by Tim Hudson (tjh@cryptsoft.com).
