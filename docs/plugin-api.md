# DeskMonitor 插件 API v1

每个插件是一个可以独立构建和安装的 Windows 命令行程序。把 `.plugin` 放到 `DeskMonitor.exe` 同目录的 `plugins/`，或在 **设置 → 插件** 中导入。新增单文件默认启用，停用状态按插件 ID 保存。

## 安装包

将示例复制为新目录，修改 `manifest.json`，然后执行 `dotnet build extensions/<插件目录>/plugin.csproj -c Release`。共享 MSBuild 目标会自动生成可直接上传的 `bin/Release/net48/<插件目录>.plugin`。

单文件布局为 Windows EXE 字节、UTF-8 清单、四字节小端清单长度、ASCII 标记 `DeskMonitorPlugin1`。宿主读取末尾的清单后再按需启动该程序。插件发布时可使用任意文件名，显示名称、排序和停用状态以清单内的 ID 为准。同一个 ID 同时存在多个文件时，宿主优先选择单文件插件，再按版本选择。

旧 ZIP 及已解压的 `plugin-<id>/` 安装仍可使用。

```json
{
  "apiVersion": 1,
  "id": "example.clock",
  "name": "时钟",
  "version": "0.1.0",
  "description": "显示本机时间。",
  "intervalSeconds": 60
}
```

- `id` 是稳定的小写点分 ID，使用字母、数字和连字符，总长最多 64 字符。
- 可选 `minHostVersion` 指定最低宿主数字版本，如 `"0.4.2"`。预览版按数字部分比较。
- 可选 `requiredCapabilities` 为必需功能名称数组，如 `["liveStatus", "panelSettings"]`。当前识别 `openLabel`、`iconOnly`、`liveStatus`、`devicePanel`、`panelSettings`、`deviceSymbols`。这些声明用于检查兼容性，仍需按下文启用相应功能。
- 自 0.4.2 正式版起，宿主在导入、更新和扫描时检查上述两项。无法满足时拒绝安装或跳过加载，已安装的兼容版本可继续使用。早期宿主会忽略新字段，插件仍需为早期宿主保留基本读数或单独说明使用要求。
- `intervalSeconds` 的范围为 5 至 3600 秒。宿主按此间隔调度，插件每次采集完成后退出。
- 可选 `inputFileName` 指定由用户选择的文件名，`inputFileLabel` 指定设置页标签。宿主将所选绝对路径传给环境变量 `MONITOR_PLUGIN_INPUT_FILE`，也可能省略该变量。
- 可选 `openLabel` 指定插件窗口入口的按钮文字，最多 60 字符。支持此字段的宿主在已启用插件的设置页和详情页显示入口。
- 可选 `liveStatus` 允许宿主读取插件发布的实时状态，适用于打开了交互窗口的插件。
- 可选 `devicePanel` 为任务栏详情启用设备选择面板，同时使用 `liveStatus`、`openLabel` 和下面的交互约定。
- 可选 `panelSettings` 为已安装插件的详情显示插件提供的设置卡片。`devicePanel` 和 `panelSettings` 均要求 `liveStatus: true`，并需要能匹配实时读数的 `iconOnly` 项。
- 清单最大 16 KiB，程序最大 100 MiB。可使用任何能产出独立 Windows EXE 的语言。

## 读取结果

宿主以普通用户身份启动插件并传入 `--poll`，等待进程退出并解析标准输出中的一个 UTF-8 JSON 对象。每次最多返回 64 条记录和 64 KiB 输出，进程采集限时 20 秒。出错可返回非零退出码。插件进程拥有普通桌面应用的用户权限。

```json
{
  "readings": [
    {
      "id": "local-clock",
      "label": "当前时间",
      "value": "09:42",
      "detail": "本地时间",
      "icon": "time",
      "showOnTaskbar": true
    }
  ]
}
```

- `label` 和 `value` 必填。任务栏建议使用不超过五个窄字符的数值；较长信息放入 `detail`。
- 可选 `id` 使用户能够在详情页控制该条读数的任务栏可见性。ID 在同一个插件内应当唯一，最长 240 字符，匹配时忽略大小写。对同一设备的 ID 应在多轮采集间保持稳定。
- `icon` 支持 `battery`、`keyboard`、`mouse`、`headphones`、`gamepad`、`time`、`power`。其他值使用通用图标。
- `iconOnly: true` 让任务栏读数只绘制图标，详情仍可显示 `value` 和 `detail`。可选 `symbol` 提供最多四层自定义矢量图形。每层包含 `path`（48×48 坐标内的闭合 SVG 填充路径，支持 M、L、C、Q、Z）和 `opacity`（大于 0 且不超过 1）。扩散动效按从内到外的图层顺序绘制。
- `showOnTaskbar` 默认启用，设为 `false` 可仅在详情页显示该条。用户的可见性偏好作用于允许显示在任务栏且有 ID 的条目。
- 可选 `battery` 对象包含 `percent`（0–100，未知时省略）、`charging` 和 `stale`（布尔值，默认 `false`）。官方外设电量插件用它标记真实采样与缓存读数。早期宿主会忽略此对象。
- 暂无数据时返回 `{"readings":[],"message":"暂无数据"}`。宿主在管理界面显示消息，有可见数据时才分配该插件的任务栏空间。

## 打开插件窗口

用户点击入口后，宿主以普通桌面用户身份运行同一个插件程序并传入 `--open`。插件可在该进程内维护自己的窗口和操作状态。宿主仅等待进程启动，`--poll` 继续独立返回读数。更新或移除正在运行的插件之前需关闭插件窗口。

采用已有接口的插件可以独立发布和更新。插件通过清单声明入口，其功能和依赖随自己的 `.plugin` 分发。只实现轮询的旧宿主仍可读取此类插件的读数。

## 图标状态

声明 `liveStatus: true` 的插件可在交互进程使用 `LiveReadingPublisher` 发布一条实时读数，`id` 对应已有的 `iconOnly` 读数。发布可覆盖详情的 `value` 和 `detail`，还可设置：

- `state` 支持 `ready`、`sending`、`receiving`、`error`，省略时显示中性图标。收发中的矢量图标支持分层动效，并遵循 Windows 动画设置。
- `badge` 省略时隐藏角标，0 显示红点，正数显示计数，超过 9 显示 `9+`。
- 可选 `bytesPerSecond` 用于调整传输动效的颜色强度。具体读数通过 `value` 展示。

宿主随系统采样读取该状态。识别到收发状态后，采样间隔超过 500 毫秒时，宿主还会在两次采样之间每 500 毫秒检查传输变化。关闭交互进程后，该读数回到 `--poll` 的默认状态。

## 设备面板

用户首次点击设备面板时，宿主以普通桌面用户身份启动插件的 `--panel <宿主进程 ID>` 模式。插件在后台发现设备并通过实时读数的 `panel` 发布设备与按钮。宿主的设置按钮仍使用 `--open`，可由插件转交给现有会话。

- `devices` 的每条记录提供 `id`、`name`、`kind`（`phone`、`tablet` 或 `computer`）、可选描述 `detail` 和是否可以发送的 `canSend`。
- 可选的 `symbols` 对象按 `phone`、`tablet`、`computer` 提供设备头像的单色图标路径。`computer` 也用于雷达中心。路径沿用前述 `symbol` 的坐标和命令限制，缺少可用路径时按设备类型显示默认图标。
- `actions` 提供 `id`、`label`、可选 `primary` 和对应操作目标 `target`。涉及传输确认或取消时，用 `target` 标识当前请求，防止过期操作影响后续传输。
- `discovering` 控制雷达探索动效。雷达中的位置用于摆放设备，当前设备以同一局域网内的发现结果为准。

交互进程可在本地用户命名管道上接收 `PanelChannel` 请求。选好文件后点击设备头像，或点击「发送」，宿主发送 `send`、设备 ID 和文件路径。面板按钮发送对应的操作 ID 和目标。插件负责再次检查设备和请求状态。

启用 `panelSettings` 后，宿主按需用 `--configure <宿主进程 ID>` 启动插件读取设置。
插件应保持窗口隐藏，仅通过 `panel.settings` 发布卡片并监听命名管道。
卡片提供 `title` 和可选 `description`、`locked`，以及 `choices` 或 `actions`。
选择项用 `id`、`label` 描述，卡片的 `selected` 表示当前项。修改选项时，卡片 ID 作为 `action`，所选项 ID 作为 `device`。
按钮使用现有面板操作格式。设置操作可带 `ownerWindow`，供插件将文件夹选择器等对话框关联到宿主窗口。

插件项目位于 `extensions/`，C# 项目共用 `extensions/contract/PluginContract.cs`。
