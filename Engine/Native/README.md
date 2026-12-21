# 原生 PLC 与 CPL 回环测试

使用本机回环地址 127.0.0.1。客户端和模拟器需选相同的传输方式、端口和站号。默认站号是 1，丰炜和富士为 0。客户端连接参数中站号对应 Rack。每个模拟实例保存独立内存，读未赋值的合法地址得到零。位和字使用同一存储区，导入点表时重叠部分以后面的值为准。数组值用逗号分隔。

|设备|默认端口|示例和注意事项|
|---|---|---|
|基恩士 KV|TCP/UDP 8501|R15 后继为 R100，DM100 为 16 位，DM200 为 Float|
|松下 COM|TCP/UDP 9094|DT100、R10F，X 只读。单帧 8 触点或 24 字|
|松下 DAT|TCP/UDP 8000|扩展参数 FP7 对应站 1，FP2 对应客户端 FP2-ET-LAN。R10F 与 WR10.15 指同一位|
|松下 FP7|TCP/UDP 32769|扩展参数为 EEE 或 001 至 999。只读 String，CPU.STATUS 的第 3 至 6 个字符分别表示系列和型号。按 MMRD:参数 定义单帧结果|
|汇川 Easy|TCP 5000|X/Y 八进制，D100.3 等同 UB400643，绝对地址用十六进制|
|信捷 XD/XL|TCP 502|D100、HD100、M100，X、ID、QD、SFD、HSCD 只读|
|维控 LX6|TCP 33818|只读七个 Identity 属性，Revision 为主版本.次版本，ProductName 用 ASCII|
|永宏 FACON|TCP/UDP 500|X0 只读，Y0、R0、D100 可写。支持混合读取和连续 256 位|
|丰炜 VS|TCP/UDP 1000|D100.B 为字内第 11 位，D9000 与 SD0 对应，C200 起为 32 位|
|富士 SPH|TCP 507|CPU 号 0 至 7，M1.1000、M3.1、M10.0|
|GE SRTP|TCP 18245|%M1、%R1 从 1 开始，%S 只读|
|GE EGD|UDP 18246|主动发送。接收端配置见下文|
|LS XGT|TCP 2004 / UDP 2005|%DW100 与 %DB200、%DD50、%DL25 共享首字节|
|CIMON|TCP 10260 / UDP 10262|D100、M10F，X 只读|
|TOYOPUC|TCP/UDP 1025|P1-D0100 与 P2-D0100 隔离，B0000 独立。X/Y 及 T/C 在各自程序内共用物理地址。报文无法区分 X 与 Y，X 写保护由客户端执行|
|安川 MEMOBUS|TCP/UDP 10001|COIL0、HR0 可写，INPUT0、IR0 只读|
|横河 FA-M3|TCP/UDP 12289|按实例选 CPU 1 至 4，自动识别 ASCII 或 Binary。X101、TS1、CS1 只读。X/Y 每次只能访问一个槽位|
|山武 CPL|TCP 1252|4096 与 0x1000 相同，单帧最多 28 字|

## GE EGD

模拟器地址填接收方 IPv4 或组播地址，端口填接收方监听端口。扩展参数是报文内的生产者 IPv4，客户端 Host 也填这个值。源 IP 由操作系统路由决定。默认生产者和接收端均为 127.0.0.1。客户端 DriverOptionsJson 需显式设置 {"exchangeId":"1"}，组播时补充 multicastGroup。默认发送周期为 500 ms，客户端超时应大于发送周期。

ExchangeId、Status、Signature 分别控制交换号、状态和签名。Sequence 表示下一帧序号，SequenceStep 设为 0 可模拟重复帧，设为 -1 可测试倒序。PayloadSize 决定有效载荷字节数，最大 1400。BIT:0.0 是首字节的最低位，BYTE:2 是偏移两字节的数值。字符串限 ASCII。

## 验证范围

Checks/NativeChecks.cs 在回环地址和临时端口执行 40 组现有驱动测试，涵盖示例点、批读、数组分帧、非对齐位写入、部分地址别名和非默认站号。只模拟当前驱动使用的命令。设备身份、量程、型号边界、错误码和扫描行为均需另行对照实际硬件。未连接真实设备或验证现场组播网络。
