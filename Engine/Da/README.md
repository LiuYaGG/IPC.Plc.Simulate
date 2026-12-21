# OPC DA 本机模拟服务

在 Windows x64 上先确认已安装 OPC Core Components。模拟器与客户端请在同一用户会话、相同权限级别运行。手动启动 OPC DA 后，客户端 Host 填 127.0.0.1 或 localhost，ProgID 填 IPC.Plc.Simulate.DA。无需配置端口。

|ItemID|数据类型|初始值|
|---|---|---|
|Channel1.Device1.Temperature|Float|23.75|
|Channel1.Device1.Counter|Int32|100|
|Channel1.Device1.Run|Bool|True|
|Channel1.Device1.Name|String|DA 模拟设备|
|Channel1.Device1.Values|Int16Array|10,20,30,40|

ItemID 不区分大小写。可通过点表增加或更换标签。支持平铺浏览、分组、逐项或批量注册以及 OPC DA 同步读写。缓存与设备读取共享当前值。读出附带 UTC 时间和质量，非活动项的 Cache 读取返回未连接质量。数组需要一次写入全部元素。未实现异步订阅、远程 DCOM、OPCEnum 服务发现或历史记录。

## 注册与停止

启动时检查所需 COM 代理并向 Windows [注册运行中的类工厂](https://learn.microsoft.com/en-us/windows/win32/api/combaseapi/nf-combaseapi-coregisterclassobject)。程序仅在当前用户 HKCU\Software\Classes\IPC.Plc.Simulate.DA 下创建临时 ProgID 和 CLSID 映射。已有同名注册会阻止启动。程序不会写入自动启动命令，不改动系统级注册和 DCOM 权限。正常停止时撤销类工厂并清理本次创建的映射。请先停止服务再退出程序。如果进程被强制终止，临时键可能保留到[用户的注册表配置单元卸载](https://learn.microsoft.com/en-us/windows/win32/api/winreg/nf-winreg-regcreatekeyexw)。

## 验证范围

Checks/DaChecks.cs 从 COM 虚函数表调用工厂、分组、浏览、添加标签和同步批量读写，覆盖整数、浮点、布尔、Unicode 字符串、SAFEARRAY、缺失标签和取消后的访问。测试不启动注册过程，未验证实际用户注册、系统代理、跨进程激活和清理。正式联调时建议在独立 Windows 测试环境验证启动、浏览、同步读写和正常停止。
