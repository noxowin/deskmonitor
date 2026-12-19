# DeskMonitor

<img src="assets/deskmonitor-icon.png" width="112" alt="DeskMonitor 图标">

可扩展的 Windows 任务栏与桌面监测工具，基于 TaskMonitor。基础宿主显示 CPU、内存、磁盘、GPU 和网络。插件可以独立安装，通过统一接口在任务栏、悬浮窗和详情页显示数据。

## 界面预览

在任务栏查看系统指标和外设电量，点击任一项即可展开详情。

<img src="assets/screenshots/taskbar.png" alt="任务栏上的系统指标和外设电量进度环" width="329">

| CPU 详情 | 外设电量详情 |
| --- | --- |
| <img src="assets/screenshots/cpu-detail.png" alt="CPU 使用率历史、核心负载与进程列表" width="280"> | <img src="assets/screenshots/battery-detail.png" alt="无线键盘的当前电量和历史曲线" width="280"> |

## 开始使用

> 当前为 [DeskMonitor v0.5.1-preview.3](https://github.com/noxowin/deskmonitor/releases/tag/v0.5.1-preview.3) 的预览源码。预览版需手动下载，正式版仍可通过下方链接获取。

1. 从 [GitHub Releases](https://github.com/noxowin/deskmonitor/releases/latest) 下载 `DeskMonitor.exe`，放到独立目录并运行。适用于 Windows 10 和 Windows 11，需要 .NET Framework 4.8。
2. 右键任务栏上的监测区域，打开 **设置 → 模块**。
3. 在列表底部展开 **官方仓库**，浏览、安装、更新或移除插件。手动下载的 `.plugin` 文件也可以通过 **导入插件** 或 **打开插件目录** 安装。已安装的旧版 ZIP 插件可以继续使用。
4. 点击任务栏中的插件读数，打开该插件的独立详情页。**设置 → 外观 → 状态栏** 可以拖动整个插件，支持[独立显示项](docs/plugin-api.md#独立显示项)的插件还可逐项拖动。单个插件超过四个读数时用 `+N` 汇总，暂无数据的插件自动收起。

| 插件 | 显示内容 |
| --- | --- |
| 外设电量 | 鼠标、键盘、耳机和手柄的图标与电量 |
| [华为分享预览版](https://github.com/noxowin/deskmonitor-plugins/releases/tag/huawei-share-v0.1.11-preview.1) | 发现同一局域网内的兼容设备，确认收发文件 |
| [LocalSend 预览版](https://github.com/noxowin/deskmonitor-plugins/releases/tag/localsend-v0.2.1-preview.1) | 与局域网内的 LocalSend 客户端收发文件 |
| 电脑电源 | 电脑电池电量、充电状态及 Windows 提供的剩余续航 |
| 今日进度 | 本地一天已经过去的比例和距离午夜的时间 |

安装 `peripheral-battery.plugin` 即可读取 Windows 上报的蓝牙电量和 BatteryHub 支持的 2.4 GHz 接收器电量。插件内置 BatteryHub（原名 Wireless Battery）和 HeadsetControl，安装后自动采集。[上游版本和随包源码](https://github.com/noxowin/deskmonitor-plugins/blob/main/extensions/peripheral-battery/vendor/README.md)

外设电量详情页可选择设备查看电量、连接状态和 24 小时、7 天或 30 天历史。可修改选中设备的显示名称和低电量阈值，以及调整设备在任务栏上的显示和顺序。所有设备隐藏或暂无可用电量时，任务栏不留空。从 **设置 → 模块 → 外设电量** 可以重新勾选设备，并配置采集间隔、历史和充放电提醒。

使用 Kysona 协议的 2.4 GHz 鼠标（如 MpandaMouse 4K）偶尔读不到电量时，如果 USB 接收器仍在，插件会保留最近一次电量最多 30 分钟，并在详情标注「上次读数」及时间。接收器拔出后，下一次采集会清除该读数。

在 **设置 → 外观 → 主题 → 强调色** 可跟随 Windows、从色板选色，或使用光谱、滑块和 Hex 输入预览并应用自定义色。**外观 → 面板** 可调背景不透明度和面板宽度。左上角的侧栏按钮可展开或收起导航。

**设置 → 模块** 在同一页列出五个内置模块和所有已安装插件。可直接启用或停用模块，展开磁盘、GPU、网络或带拼图图标的插件卡片即可调整功能设置。

打开 **设置 → 外观 → 状态栏**，点击实时预览中的模块，选中框会标出它的位置。拖动时模块跟随指针，橙线指示插入位置，松开完成排序。可按 Esc 或在预览框外松开取消。隐藏项和暂时没有读数的插件可用下拉列表选择，再点 **前移** 或 **后移**。**恢复默认排序** 保留模块样式。

请先升级到 **DeskMonitor v0.5.0 或更高版本**，再通过官方仓库安装或更新[外设电量 v0.3.2](https://github.com/noxowin/deskmonitor-plugins/releases/tag/peripheral-battery-v0.3.2)。新版支持按设备单独选择、排序和设置样式。相邻的两个半行电量设备优先上下排列。将其他模块拖到两个设备之间的橙线即可插入。要独占末尾，拖到预览最右侧，选 **单行 · 独占一格**。

状态栏调整先在预览中显示。支持 **撤销**、**重做** 和 **全部放弃**，点击 **应用** 后保存。切换页面会保留草稿，关闭有改动的设置窗口会提示确认。采样开关和插件启停即时生效。

- 在 **排列与列宽** 预览标准、紧凑或纯图标方案，输入新名称可另存当前布局。勾选 **极限示例** 查看满载数字、长网速和多个插件示例。
- 在 **字体与图标** 先点选样式来源，再 Ctrl 点击其他项，勾选需要的属性并同步。颜色用 `#RRGGBB`，留空跟随主题。填入阈值后点 **更新预览**。独立设备可在 **读数与标签** 勾选离线占位。
- 在 **设置 → 模块** 展开插件，可隐藏状态栏入口、增加托盘图标或右键菜单。插件可以提供发现设备、打开接收文件夹等快捷操作。
- 只有当前版本声明支持文件分享的插件才显示 **文件右键分享** 开关。华为分享从 0.1.11、LocalSend 从 0.2.1 开始支持。开启后在资源管理器中选中文件，右键点 **通过 DeskMonitor 分享**，选择设备并确认发送。主程序需要保持运行。Windows 11 可从 **显示更多选项** 进入，已有开发者模式的本地环境还会尝试注册一级菜单。
- 在模块页点 **已移除** 查看、恢复或确认清理插件备份。

预览、模块选择和「应用」固定在上方。下方有四个分组，切换时保留当前模块和全部草稿。

| 分组 | 可调整的内容 |
| --- | --- |
| **排列与列宽** | 单行或半行、前移和后移、列宽与列后间距 |
| **读数与标签** | 模块显示、标签文字、进度环、GPU 读数与温度、插件显示方式 |
| **字体与图标** | 字体、读数和标签字号、图标大小、圆环直径、自定义图标 |
| **整体设置** | 整条状态栏和悬浮窗的紧凑模式与分割线 |

- 水平任务栏和悬浮窗支持 **单行** 和 **半行**。单行独占一格。相邻的两个半行模块上下排列，跳过隐藏项。落单的半行保持原位，上下居中。网络和 GPU 双读数配对时在各自行内并排。竖直任务栏根据可用宽度自动排列。
- **列宽和间距** 按从左到右的列号保存。点击预览中的任意一项会选中所在列，也可从列表选列。上下两项共用列宽和列后间距，末列没有后间距。拖到最左侧可收紧至当前内容的最小宽度，同列文字的左右边界保持对齐。切换字体或读数后，列宽不足时会临时加宽并保留原设定。「自动列宽」保留间距，「重置此列」同时清零间距。
- 自定义文字最多 4 个字符。网络默认用 ↑ 和 ↓，上传和下载可以分别设置。
- CPU、内存、磁盘和 GPU 使用率可以显示数字、图标进度环或两者。GPU 同时显示使用率和温度时，独占一列可上下显示两个数字，与其他模块共列则用 `100% · 85°C` 分隔。选择仅用进度环表示使用率时，数字只显示温度。网速保留上传和下载读数。
- 插件可跟随原样式、仅显示图标或读数、同时显示两者或隐藏。外设电量还可切换彩色环和分段环。调整显示不会启停插件。
- 拖动排序时，列设置留在原位置，字体和图标大小跟随各自的模块。字体列表和选中框直接用对应字体显示名称，优先显示中文名。鼠标悬停可在状态栏预览中试用，关闭列表即结束试用。点击选定后仍需「应用」。
- 可按模块调整字体、读数字号、标签字号和图标大小。电量环按 **圆环直径** 调整，环内图标同步缩放。插件图标的上限取决于当前行高，想放得更大可选 **单行**。
- **自定义图标** 支持常用符号、Unicode 字符、`U+2605` 和 `Symbol:E7F4` 等代码。可导入 32 KB 以内的简单单色 SVG，支持基本路径和形状，不支持外部资源、样式表或变换。清除后恢复原标签。

隐藏后，已固定的详情面板继续更新。要停止采样，请在 **设置 → 模块** 关闭对应的启用开关。至少需要保留一个正在采样的可见指标，以便右键打开菜单。**重置此项** 只恢复当前模块的显示和布局，保留启用状态与模块顺序。

支持交互的插件可在任务栏显示状态图标，悬停查看实时信息，点击打开设备面板。在 **设置 → 模块** 展开对应插件即可调整它提供的设置。连接中断时可在当前页面重试。

同一插件有多份文件时，展开卡片可查看文件名、版本和兼容状态，切换版本、恢复自动选择或清理其他副本。更新、切换或移除当前版本前会等待插件退出。若提示文件仍被占用，请关闭独立插件窗口后重试。详见[多份文件与版本选择](docs/plugin-api.md#多份文件与版本选择)。

在 **设置 → 关于 → 检查更新** 可下载并安装 DeskMonitor 的稳定版。安装会重启应用。

如果更新到 0.4.2 后 Windows 反复提示无法访问 `DeskMonitor.exe`，请退出主程序，从[最新稳定版](https://github.com/noxowin/deskmonitor/releases/latest)下载新版。将旧程序移到安装目录之外，再把下载的 `DeskMonitor.exe` 复制到原目录并启动。保留 `settings.yaml`、`plugins` 和电量历史文件。

### 本地安装和回滚

应用内更新和本地安装脚本共用回滚目录。安装在 `D:\Tools\DeskMonitor` 时，备份放在同级的 `D:\Tools\DeskMonitor.Backups`。每次成功更新后保留最近两个不同的旧程序，按文件内容区分同版本的不同构建。子目录以备份时的 UTC 时间开头。

从源码目录更新已有安装时，先结束文件传输，确认本机构建可信后运行以下命令。首次安装只需将主程序复制到空目录。

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\scripts\Install-Local.ps1 -Package .\bin\Release\net48\DeskMonitor.exe -Installation D:\Tools\DeskMonitor
```

脚本请求正常退出，替换主程序后重新启动。加上 `-NoStart` 可更新已停止的安装并保持停止。回滚也会触发旧备份清理，建议按以下顺序操作。

1. 退出 DeskMonitor。如需恢复旧配置，提前将选定备份的 `settings.yaml` 复制到临时位置。
2. 将 `-Package` 指向该备份里的 `DeskMonitor.exe`，加上 `-NoStart` 运行脚本。
3. 按需从临时位置恢复配置，再启动主程序。插件和电量历史始终保留在原位置。

## 开发与编译

在 Windows 上安装 .NET SDK 和 x64 MinGW-w64，确保 PATH 中有 `g++.exe`。宿主和示例目标框架为 .NET Framework 4.8。原生文件分享命令随宿主构建并嵌入主程序，用户无需安装编译器。

```powershell
dotnet build DeskMonitor.sln -c Release
```

宿主输出为 `bin/Release/net48/DeskMonitor.exe`。本仓库的 `extensions/` 包含共享协议和历史示例。要构建当前版本的官方插件，请在[独立插件仓库](https://github.com/noxowin/deskmonitor-plugins)运行 `dotnet build extensions/<插件目录>/plugin.csproj -c Release`，分发项目 `bin/Release/net48/` 生成的同名 `.plugin` 文件。

插件以普通用户进程运行，通过标准输出返回 JSON。协议与安装包格式见 [插件 API](docs/plugin-api.md)。

在普通权限的 Windows PowerShell 中运行以下命令，检查已构建的宿主对插件清单、面板重试与停用后文件释放、实时状态、管道超时以及更新和回滚权限的处理。检查使用模拟数据和临时插件，无需安装插件。

```powershell
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /out:bin\HostChecks.exe tests\HostChecks.cs
& .\bin\HostChecks.exe .\bin\Release\net48\DeskMonitor.exe
```

在管理员 PowerShell 中给第二条命令追加 `--desktop-upgrade`，可单独检查旧版升级后的权限恢复。该检查要求资源管理器以普通用户身份运行，仅在临时目录中替换测试文件。

## 发布仓库

主程序和官方插件分别在各自的 Git 工作目录中开发。先在本地开发分支保存改动，发布时再合入主分支。不要在临时发布目录或主程序的历史插件示例里维护独立插件。修改共享协议后，在两边核对 `extensions/contract/PluginContract.cs` 并分别构建。

- [DeskMonitor 发布页](https://github.com/noxowin/deskmonitor/releases) 发布主程序、许可说明和校验文件。
- [官方插件发布页](https://github.com/noxowin/deskmonitor-plugins/releases) 单独发布新版 `.plugin` 安装包。

## 来源与许可

任务栏、悬浮窗和系统指标基于 LineSoft 的 TaskMonitor。DeskMonitor 增加了独立插件宿主、插件管理、外观设置以及可独立安装的插件。原项目的 Apache-2.0 许可和版权声明已保留。[上游项目](https://github.com/linesoft2/TaskMonitor) · [许可证](LICENSE) · [第三方组件声明](THIRD-PARTY-NOTICES.md)

界面使用由 iNKORE Studios 及其贡献者开发的 [iNKORE.UI.WPF.Modern](https://github.com/iNKORE-NET/UI.WPF.Modern)。
