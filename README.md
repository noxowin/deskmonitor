# DeskMonitor

<img src="assets/deskmonitor-icon.png" width="112" alt="DeskMonitor 图标">

可扩展的 Windows 任务栏与桌面监测工具，基于 TaskMonitor。基础宿主显示 CPU、内存、磁盘、GPU 和网络。插件可以独立安装，通过统一接口在任务栏、悬浮窗和详情页显示数据。

## 界面预览

在任务栏查看系统指标和外设电量，点击任一项即可展开详情。

<img src="assets/screenshots/taskbar.png" alt="任务栏上的系统指标和外设电量进度环" width="329">

| CPU 详情 | 外设电量详情 |
| --- | --- |
| <img src="assets/screenshots/cpu-detail.png" alt="CPU 使用率历史、核心负载与进程列表" width="280"> | <img src="assets/screenshots/battery-detail.png" alt="无线键盘的当前电量和历史曲线" width="280"> |

**插件管理**

<img src="assets/screenshots/plugin-settings.png" alt="设置中的插件管理、官方仓库入口和已安装插件详情" width="840">

## 开始使用

1. 从 [GitHub Releases](https://github.com/noxowin/deskmonitor/releases/latest) 下载 `DeskMonitor.exe`，放到独立目录并运行。适用于 Windows 10 和 Windows 11，需要 .NET Framework 4.8。
2. 右键任务栏上的监测区域，打开 **设置 → 插件**。
3. 在 **官方仓库** 浏览、安装、更新或移除插件。手动下载的 `.plugin` 文件也可以通过 **导入插件** 或 **打开插件目录** 安装。已安装的旧版 ZIP 插件可以继续使用。
4. 点击任务栏中的插件读数，打开该插件的独立详情页。**设置 → 外观 → 项目顺序** 可以分别拖动每个插件。单个插件超过四个读数时用 `+N` 汇总，暂无数据的插件自动收起。

| 插件 | 显示内容 |
| --- | --- |
| 外设电量 | 鼠标、键盘、耳机和手柄的图标与电量 |
| 电脑电源 | 电脑电池电量、充电状态及 Windows 提供的剩余续航 |
| 今日进度 | 本地一天已经过去的比例和距离午夜的时间 |

安装 `peripheral-battery.plugin` 即可读取 Windows 上报的蓝牙电量和 BatteryHub 支持的 2.4 GHz 接收器电量。插件内置 BatteryHub（原名 Wireless Battery）和 HeadsetControl，安装后自动采集。[上游版本和随包源码](extensions/peripheral-battery/vendor/README.md)

外设电量详情页可选择设备查看电量、连接状态和 24 小时、7 天或 30 天历史。可修改选中设备的显示名称和低电量阈值，以及调整设备在任务栏上的显示和顺序。所有设备隐藏或暂无可用电量时，任务栏不留空。从 **设置 → 插件 → 外设电量** 可以重新勾选设备，并配置采集间隔、历史和充放电提醒。

使用 Kysona 协议的 2.4 GHz 鼠标（如 MpandaMouse 4K）偶尔读不到电量时，如果 USB 接收器仍在，插件会保留最近一次电量最多 30 分钟，并在详情标注「上次读数」及时间。接收器拔出后，下一次采集会清除该读数。

在 **设置 → 外观 → 强调色** 可跟随 Windows、从色板选色，或使用光谱、滑块和 Hex 输入预览并应用自定义色。**详细面板** 可调背景不透明度和面板宽度。左上角的侧栏按钮可展开或收起导航。

在 **设置 → 外观 → 单项居中** 可调整独占一格的单行项目。默认在水平任务栏和悬浮窗中上下居中，整格可点击。

支持交互的插件可在任务栏显示状态图标，悬停查看实时信息，点击打开设备面板。插件提供的设置会显示在 **设置 → 插件 → 已安装** 中。连接中断时可在当前页面重试。

在 **设置 → 关于 → 检查更新** 可下载并安装 DeskMonitor 的稳定版。安装会重启应用。

如果更新到 0.4.2 后 Windows 反复提示无法访问 `DeskMonitor.exe`，请退出主程序，从[最新稳定版](https://github.com/noxowin/deskmonitor/releases/latest)下载新版。将原目录中的旧程序改名备份，再把下载的 `DeskMonitor.exe` 复制到原目录并启动。保留 `settings.yaml`、`plugins` 和电量历史文件。

## 开发与编译

在 Windows 上安装 .NET SDK。宿主和示例目标框架为 .NET Framework 4.8。

```powershell
dotnet build DeskMonitor.sln -c Release
```

宿主输出为 `bin/Release/net48/DeskMonitor.exe`。各插件项目会在自己的 `bin/Release/net48/` 自动生成同名 `.plugin` 文件，上传和安装时只需分发这一个文件。也可用 `dotnet build extensions/<插件目录>/plugin.csproj -c Release` 单独构建插件。

插件以普通用户进程运行，通过标准输出返回 JSON。协议与安装包格式见 [插件 API](docs/plugin-api.md)。

在 Windows PowerShell 中运行以下命令，检查已构建的宿主对插件清单、面板重试、实时状态、管道超时以及更新和回滚权限的处理。检查使用模拟数据，无需安装插件。

```powershell
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /out:bin\HostChecks.exe tests\HostChecks.cs
& .\bin\HostChecks.exe .\bin\Release\net48\DeskMonitor.exe
```

在管理员 PowerShell 中给第二条命令追加 `--desktop-upgrade`，可单独检查旧版升级后的权限恢复。该检查要求资源管理器以普通用户身份运行，仅在临时目录中替换测试文件。

## 发布仓库

- [DeskMonitor 发布页](https://github.com/noxowin/deskmonitor/releases) 发布主程序、许可说明和校验文件。
- [官方插件发布页](https://github.com/noxowin/deskmonitor-plugins/releases) 单独发布新版 `.plugin` 安装包。

## 来源与许可

任务栏、悬浮窗和系统指标基于 LineSoft 的 TaskMonitor。DeskMonitor 增加了独立插件宿主、插件管理、外观设置以及三个可独立安装的插件。原项目的 Apache-2.0 许可和版权声明已保留。[上游项目](https://github.com/linesoft2/TaskMonitor) · [许可证](LICENSE) · [第三方组件声明](THIRD-PARTY-NOTICES.md)

界面使用由 iNKORE Studios 及其贡献者开发的 [iNKORE.UI.WPF.Modern](https://github.com/iNKORE-NET/UI.WPF.Modern)。
