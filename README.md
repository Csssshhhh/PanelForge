# PanelForge

在 Windows 上拖拽制作设备监控界面，离线调试后导出自包含的上位机 ZIP。设计器和运行端共用控件、点位模型与采集引擎。界面为中文，目标平台为 Windows 11 x64。

**预览版**　[下载 Windows 构建](https://github.com/Csssshhhh/PanelForge/releases)　[只下载演示上位机](https://github.com/Csssshhhh/PanelForge/releases/download/v0.3.0/Bench-demo-v0.3.0.zip)　[产品设计与验收目标](docs/PRD.md)　[已知限制与测试范围](docs/STATUS.md)

![设计器中的双设备试验台](docs/designer.png)

## 五分钟试用

只想看生成效果时，单独解压 Bench-demo-v0.3.0.zip 至空目录，双击 Host.exe。它会模拟两台设备，不打开真实通道。请将设计器和演示上位机分别解压到不同目录，避免破坏文件清单校验。

1. 从 Releases 下载 PanelForge-win-x64.zip，解压到一个新目录，打开 Studio.exe。请保留 runtime 文件夹。源码压缩包需要自行构建。
2. 默认工程包含串口采集板 A 与 Modbus TCP 仪表 B。点“模拟预览”或按 F5。在模拟环境调整目标温度至 26.5 °C，观察趋势。勾选 A 断线，确认 S1 仍然有效。
3. 选择“打开回放”，加载 samples/replay.csv。约 7 秒内可观察温度上升、报警、恢复、断线与校验错误。可暂停、单步或循环。模拟模式不会打开设备。
4. 关闭预览。选中控件后在右侧编辑属性。拖拽右下角改变大小。将点位拖到空白区后选择数值卡。多点绑定使用英文逗号，例如 T1,S1。按 Ctrl+Z 撤销，Ctrl+D 复制，方向键微调。
5. 点击“保存”，选择新建的空目录。点击“发布 ZIP”，核对版本、图标与发布提示，首次试用请选择模拟包。将生成的 ZIP 解压到另一个空目录，运行 Host.exe。现场电脑无需设计器或 .NET SDK。

![模拟采集与趋势](docs/runtime.png)

## 画布与诊断

控件库包含数值、指示灯、仪表盘、趋势、数据表、输入框、按钮、报警列表、连接状态、文本、图片和容器。将数据点拖至空白画布可选择兼容控件。仪表盘支持最小值、最大值、阈值、精度和颜色。点击底部“问题”查看可折叠列表，双击定位。历史页的“缺口”可以核对存储故障开始时间、最后缺失时间、数量和原因。

## 配置设备

打开“设备与点表”，双击设备或点位编辑。自定义帧用于只读主动上报。SerialFrame 使用串口，TcpFrame 作为 TCP 客户端。串口格式示例为 8N1。文本样本以 text: 开头，二进制样本用十六进制。帧头、结束符、长度字段和校验区间均按字节填写，偏移从 0 起，结束位置不含该字节。校验终点 -1 表示校验字段之前。

默认串口样本 AA 01 FD 00 56 中，偏移 2 处的小端有符号整数为 253，倍率 0.1 后为 25.3 °C。修改协议时同时更新样本和期望值。回放 CSV 每行依次填写相对毫秒、设备 ID、报文十六进制或 OFF、ON。按时间升序排列，可以拆帧或合帧。

ModbusRTU 和 ModbusTCP 支持 03、04 读寄存器和 06 写单个保持寄存器。请先核对设备手册中的地址基准。ABCD 为高字节在前，DCBA 为小端，CDAB 交换字，BADC 交换字内字节。先在“真机只读”预览确认读数。仅在核准的测试台上启用写入。配置步长、上下限、倍率和单位后，提交需要确认并等待回读。结果未知时先核对设备，不自动重发。

## 现场安装

- 现场包默认未连接。部署管理员预先配置 Windows 本地组 PanelForgeMaintainers，授权维护员加入该组，重新登录使组成员关系生效。为该工程预建 %ProgramData%\PanelForge\工程ID，授予维护组修改权限，普通操作员只读。工程 ID 见 project.json。设计器无需管理员权限。
- 维护员在“现场设置”测试并保存已开放的端点。运行包只读取单独的覆盖文件。更改端点前需断开。未验证的设备请保持只读。USB 转串口等硬件仍需配套驱动。
- 历史数据按账户写入 %LOCALAPPDATA%\PanelForge\工程ID，模拟与现场隔离。机器级命令记录和端点保存在上述 ProgramData 目录。请备份数据后升级。在新目录解压，退出旧版本后再启动。退回旧程序前核对工程 ID、覆盖配置与数据结构。
- 清单哈希用于检测文件变化，不提供发布者身份认证。仅运行来自可信来源的包。项目处于验证阶段，不用于安全联锁或无人值守控制。

## 源码构建

安装 .NET 10 SDK 和 PowerShell 7。在 Windows 仓库根目录运行以下命令。

```powershell
./build.ps1 -Zip
./artifacts/studio/Studio.exe
```

脚本还原 NuGet 包、发布 Host 和 Studio、执行 Checks，最后生成 artifacts/PanelForge-win-x64.zip。相同路径已有 ZIP 时不会覆盖。只开发 UI 可执行 dotnet run --project Studio。直接运行调试版时，发布功能需要在输出目录另备 runtime 子目录。

- Core 定义工程模型、帧解析、校验和表达式。
- Engine 负责通道调度、回放、命令、报警与 SQLite 存储。
- Controls 包含共享 WPF 控件、图表和运行窗口。
- Studio 负责工程管理、设计器和打包，Host 加载已发布工程。
- Checks 提供可执行的离线回归检查，并使用本地回环网络测试 Modbus TCP。

[模块接口与扩展示例](docs/EXTENDING.md) 介绍协议、物理通道和控件接入方法。

[测试方法与验收边界](docs/STATUS.md) 包括回环测试、界面检查和长稳测试命令。docs/windows-ci.yml 可用作 GitHub Actions 的 Windows 构建模板。

采用 MIT 许可证。第三方依赖与许可证见 licenses。
