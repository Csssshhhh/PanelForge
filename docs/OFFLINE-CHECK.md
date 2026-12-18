# 运行包离线核验

在获准的 Windows x64 电脑上使用 64 位 Windows PowerShell 5.1 或 PowerShell 7。脚本无需 SDK，不改执行策略、系统账户、设备配置或网络设置。若系统要求签名，请按现场批准的方式部署脚本。真实设备接线与操作须另行批准。

## 准备

1. 从可信来源取得 ZIP、校验文件和脚本。[v0.5.1 发布页](https://github.com/Csssshhhh/PanelForge/releases/tag/v0.5.1)提供 Windows 设计器、演示包和对应校验值。可沿用 [v0.5.0 配套核验工具](https://github.com/Csssshhhh/PanelForge/releases/download/v0.5.0/PanelForge-verification-v0.5.0.zip)。源码中的脚本位于 tools 目录。
2. 把工具包解压到独立目录。将待测 ZIP 放在旁边，在包含 Test-PanelForgePackage.ps1 的目录打开 PowerShell。下例使用源码发布时的原始 ZIP 文件名。目标目录必须尚不存在。脚本会保留完整解压目录。
3. 核对发布来源和发行哈希。文件哈希只能检查内容一致性。v0.5.1 未做发行者代码签名，任何被替换的 EXE 都可能在启动时执行代码。

## 验证设计器和模拟包

下方设计器的固定哈希只适用于 v0.5.1。核验其他版本时，请使用对应发布页的 SHA-256。每个版本需要单独的空目录。

以下命令中 ZIP 位于核验目录的上一级。使用者可按实际目录调整。带 `-Launch` 的测试会启动并关闭本次新建的应用窗口，测试期间无需点击。模拟 Host 可能在当前账户创建演示历史。请先关闭相同工程的其他实例。

```powershell
.\Test-PanelForgePackage.ps1 -Archive ..\PanelForge-win-x64.zip -Sha256 F69590E131537C9501C2746D099B4A58AD0C2031B1A9D22E2B00B74EB31178CA -Destination ..\Studio-Test -Launch
.\Test-PanelForgePackage.ps1 -Archive ..\Bench-demo-v0.5.1.zip -Sha256 FEAC0A73DAD6B4FBA1EDABC4A3161A662A20468565DE0614B0DAEFEDF0C5C44A -Destination ..\Demo-Test -Launch
```

成功时输出 JSON。可用 `| Out-File -Encoding utf8 -NoClobber .\result.json` 保存一份新记录，勿放入解压后的运行包目录。记录不含用户名、电脑名、工程目录及端点。失败时记录错误阶段，再按现场规定脱敏。

| 字段 | 如何判读 |
| --- | --- |
| Sha256、FileVersion | 与交付版本和发布页核对 |
| HostSelfCheck | Host 执行 `--check` 并返回 0 时为 true。设计器显示 null |
| CoreClrLoadedFromPackage | 在被测进程的模块列表中核对 coreclr.dll 确实来自解压目录 |
| ResponsiveWindowMs | 进程启动至检测到响应窗口的毫秒数，受缓存、杀毒扫描和抽样影响。需人工检查首页可操作性 |
| WindowExitedNormally | 本次创建的窗口正常响应关闭且进程返回 0。未使用启动选项时显示 null |

## 验证自己生成的现场包

先向发布者索取该 ZIP 的 SHA-256，再将实际值填入变量。脚本拒绝自动打开现场主窗口。常规检查仅执行 Host 的离线自检。涉及账户、真实端点或写入时，继续按[现场部署说明](DEPLOYMENT.md)单独验收。

```powershell
$trusted = Read-Host 'SHA-256'
.\Test-PanelForgePackage.ps1 -Archive ..\Field.zip -Sha256 $trusted -Destination ..\Field-Test
```

## 记录首次使用与现场结果

- 在无开发工具、无外网的授权参考机上记录系统版本、CPU、内存、屏幕和 DPI。首次启动时单独计时到首页可操作，目标不超过 5 秒。另测 1366×768、1920×1080 和 100%、150% 缩放。在窗口缩放和多屏切换后核对提交、取消和状态说明是否可达。
- 使用[离线任务说明](../samples/TRYOUT.md)和[匿名记录表](tryout-results.csv)，分别记录 5 名首次使用者的实际结果。保留求助和失败的任务，不能用自动化数据代填。目标为至少 4 人独立在 30 分钟内完成。
- 使用[设备矩阵](device-matrix.csv)逐行记录厂商与型号、固件、协议、驱动、地址基准、样本换算、断连恢复、角色检查和写入批准范围。未经批准的设备保持只读。不要把生产数据、个人账户、真实网络地址或原始日志上传到公开仓库。

## 核对构建依赖

[依赖清单](dependencies-v0.5.0.csv)来自两个发布程序的 deps.json 与相应 NuGet 元数据。SHA-512 对应还原后的 NuGet 包，ZIP 校验使用不同的 SHA-256。操作系统提供的 winsqlite3.dll 不随包分发。清单包含实际引入的包和运行时，不覆盖本机系统组件和硬件驱动。相关声明位于 licenses 目录。

在原构建机用 PowerShell 7 运行以下命令，可重新生成清单并对照包缓存摘要。若还原时单独指定了缓存，请使用 `-PackageCache` 指向相同目录。

```powershell
.\tools\Get-PanelForgeDependencies.ps1 -StudioDirectory .\artifacts\studio | Export-Csv -Encoding utf8 -NoClobber .\dependencies.csv
```
