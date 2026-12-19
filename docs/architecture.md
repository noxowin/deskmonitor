# Architecture — the part that spans files

Loaded on demand from [`AGENTS.md`](../AGENTS.md). The rules an agent must not break stay in
AGENTS.md's gotcha index; this file carries the unwinding behind them, plus the startup,
packaging and layout facts that would otherwise sit in the map. When this file and the code
disagree, the code wins — fix this file.

## One process: UI + sampling + N overlay threads

- **SamplingController** — a dedicated STA thread owns the only `SystemSampler` and the latest
  snapshot. It never belongs to an overlay HWND, so display changes and Explorer restarts do not
  re-register SRUM or reset sampling history. It is retired only after a sampling failure or on exit.
- **TaskbarOverlayManager** — reconciles the selected displays into one `TaskbarWindow` + STA
  thread + native HWND per target. `TaskbarDisplayCatalog` maps stable monitor interface IDs to
  the current `Shell_TrayWnd` / `Shell_SecondaryTrayWnd`; display events plus a low-frequency rescan
  cover hotplug, primary changes and shell changes. A selected secondary never silently falls back
  to primary; only an entirely unusable selection gets the temporary primary fallback.
- **Taskbar overlay** — each target has a native Win32 window rendered with DirectN and embedded
  into ITS taskbar via `SetParent`. `Start(target)` re-resolves the display's current taskbar on
  every rebuild. Slots 0–4 identify CPU/内存/磁盘/GPU/网络. Each installed plugin gets a
  distinct runtime slot from 5 upward; `WndProc`
  does the 2D hit-test (left-click toggles a popup, right-click the menu). Slot geometry is
  DYNAMIC (`ComputeModuleLayout` from `VisibleMetricMask`, module preferences and display order). Metrics pack into
  the two-row grid in the user's order (设置 → 外观 → 状态栏). Each plugin adds rows
  when its current snapshot contains visible readings.
  Horizontal packing preserves visible order and prefers adjacent half-height items from
  the same provider. Unmatched modules keep their own column. Vertical columns keep each
  two-row block together. The [plugin API](plugin-api.md) defines grouping and overflow.
  On the UI thread, `PluginDisplayOrder.Observe` allocates editor slots by plugin and reading ID.
  Overlay STAs resolve those IDs against their current snapshot. `BindItems` restores the
  original plugin slot and row for hit testing and details. `EditorSlotAt` supplies the
  separate identity for styling, preview selection and drag ordering.
  Empty groups free their width and the window shrinks (`ResizeForLayout`; slot IDs stay stable).
  Horizontal pairing uses `PackModules` in TaskbarWindow.Modules.cs. Stacked pairs
  put both readings of 网络 or GPU on one line. All forms, hit-testing and popup anchors
  consume the resulting geometry. The horizontal layout cache includes the monitor's
  logical band height. Icon columns reserve the fitted extent plus padding, so a size
  exceeding the available height cannot create extra whitespace.

  While 状态栏 is visible the first selected overlay renders the current draft into a
  separate Direct2D target after Present. A short-lived render state borrows the same
  snapshot and STA resources. It restores the live target and layout cache on every exit.
  Draft and live text formats are cached separately and released with the overlay's factory.
  The dispatcher receives a coalesced frame with pixels, DPI, hit rectangles, packed
  columns, size limits and the draft identity. It ignores stale frames and freezes the drag geometry until pointer release.
  **Two taskbar families**, detected per
  `Start()` run (TrafficMonitor's `CheckWindows11Taskbar`: Win11 version AND the XAML
  `DesktopWindowContentBridge` child — anything else, Windows 10 or an ExplorerPatcher-restored
  classic taskbar on Win11, is "classical"):
  - **Win11**: parent = `Shell_TrayWnd`; placement left of the tray (default) or the left side —
    far-left corner / snapped left of Start, honored only while the taskbar is centre-aligned
    (comments at `CalcPosition`), TrafficMonitor's Win11 path including the 160px Widgets reserve.
  - **Classical (Win10)**: parent = `ReBarWindow32` (`WorkerW` fallback); no free anchor — the
    `MSTaskSwWClass` band is SHRUNK/SHIFTED to carve out the slot (`ClassicalReposition`),
    re-checked on a 100ms timer, and RESTORED on exit (`RestoreMinWindow`; invariants: gotchas
    §1). 靠左显示 picks the band's Start-side end vs tray-side end; `overlaySnapToStart` is
    Win11-only (the settings page hides it there).
  - **Orientation is orthogonal to the family**: a **side-docked (vertical) taskbar** — the
    classical one since Win10, and on Win11 26H2 the native 设置 → 任务栏位置 左侧/右侧 — transposes
    EITHER family's overlay into a COLUMN GRID (`ComputeVerticalLayout` / `DrawVertical` /
    `HitTestDetail`); the probe is the taskbar rect's aspect, never `classical` (getting that wrong
    is the "覆盖层盖满整条任务栏、任务栏点不动" incident — gotchas §44). The bar's THICKNESS picks the
    form: one ~48-DIP column below `STRIP_TWO_LINE_MIN_W` becomes padded label-over-value blocks
    (44 DIP per row; the padding is what keeps a label with its own value — gotchas §44), a
    70–139-DIP bar keeps one one-line column, and 26H2's WIDENED vertical bar (320px @200% =
    160 DIP) flows the packed rows into two or more 70/84-DIP columns (the row flow is
    `ComputeVerticalLayout`; arithmetic, rounding and the 2026-10-17 incident: gotchas §44).
    紧凑模式 (设置 → 外观, `CompactLayout`) tightens every form's pitch from the horizontal
    cells to these row heights — one `compact` argument threaded through every
    `ComputeLayout`/`ComputeTargetSize` call, values and their text-fit floors documented at
    the constants block in `TaskbarWindow` (plumbing: settings-plumbing §10). The
    Win11 family anchors along the taskbar's axis (`CalcPositionVertical`: tray end by default,
    the top corner / above Start when 靠左显示) since it has no band to shrink. `DetailWindow`
    anchors its popup to the taskbar's screen edge (`GetTaskbarEdge`), and an orientation flip
    re-docks live at runtime (`ReconfigureOrientation`).
  - Lifetime: `Start()` waits for the target taskbar (cancellable). ANY return makes the manager's
    per-target loop re-resolve and re-enter after 2s; deselected/superseded entries cannot revive
    themselves (gotchas §2). Exit stops and joins every overlay before stopping the sampler.
  - **悬浮模式 (设置 → 外观)**: ONE window class instance, layout, drawing and shared snapshot,
    but NOT reparented — a top-level, draggable, topmost-by-default desktop widget whose body is
    its OWN drawn card (the detail popup's tint, no blur: the accent material could only be
    shaped by the DWM frame that carries the drop shadow), and the taskbar keeps no copy. The
    form is creation-time state, so flipping the switch rebuilds the window (fast restart);
    `GetTaskbarEdge` gives the detached widget its own popup side. Derivation, probe measurements
    and the six verification-found rules: gotchas §36; the shell's mechanism (frame off + rounded
    window region) lives at `WindowBackdropInterop`.
- **WPF UI thread** — on-demand `DetailWindow`s (one transient + any pinned), the right-click
  `ContextMenu`, and `SettingsWindow` (at most one, re-activated). Startup **pre-warms the WPF
  stack** with one throwaway `DetailWindow.Prewarm()` — the overlay is native, so the first popup
  would otherwise eat the whole cold-start tax (rationale in App.xaml.cs). The right-click menu
  host stays **lazily created** at first right-click — creating it at startup regressed the menu.

## Plugin shortcuts and shell delivery

The UI owns per-ID notification icons, menus and optional PluginWindow instances.
App.Shortcuts reconciles them against the active lifecycle set. All panel starts reuse
PluginProbe sessions. Hiding overlay rows leaves the sampler and plugin session running.
A retired version cannot handle subsequent menu commands. The menus read explicit
shortcuts from the active plugin's unlocked settings and check them again on click.
Explorer registration and delivery share the same check for the current file, its
declared capability and the user's preference. Revoking access clears pending Explorer
selections. Disabling the last handler removes the per-user verb. Exiting the app
disposes the listener and all tray icons.

The x64 Explorer command is a native resource built from src/Shell. Opt-in registration
extracts a content-addressed DLL beside the host. Explorer never loads a .plugin. The
classic HKCU verb passes one bounded UTF-16 selection to a session-local named pipe.
The listener arms before the verb is registered, rejects network clients and accepts
file paths only. It never reads selected files or accepts device IDs or actions.
The panel requires an explicit send for these selections. On Windows 11 the local
development manifest can also register a surrogate COM server through the existing
developer mode. Registration failures leave the classic verb available.

## Cross-thread contract

`App` owns the controller and manager; UI callbacks hop through `Dispatcher.BeginInvoke`:

- Overlay→UI: `Action<TaskbarWindow,int> ToggleCallback` (the CLICKED source + slot),
  `RightClickRequested`, floating position/drag callbacks, and `AnchorRemoved`. The source is
  captured per entry; stale entries are ignored.
- Sampling→overlays/UI: controller publishes one `SnapshotChanged`. The manager calls
  `PublishSnapshot` for every overlay (each applies it on its own HWND thread over
  `WM_APP_SNAPSHOT`), while App refreshes the detail/settings views exactly once.
- UI→manager: visual/layout settings are broadcast to every overlay; sampler settings go to the
  controller once. Floating settings go only to the single floating entry. Pin click masks are
  broadcast, while select/deselect and popup placement use the clicked source.
- Per-window native state remains in `RenderState` (`GWLP_USERDATA`). Guarded foreign-window
  calls have per-calling-thread channels; CrashTrace steps/message rings are also per native
  thread. `SetParent` remains inline on the owning overlay thread (gotchas §43).

## Single source of truth (push, not poll)

`SamplingController` owns the **only** `SystemSampler` (1s default, configurable 0.5/1/2s).
`SystemSnapshot` is published by reference with `SampleIntervalMs` stamped on it; detail windows
read the controller, never run their own sampling timer. A metric switched off skips its samplers,
hides every overlay's corresponding slot and primes baselines when re-enabled. Initial overlays
render a safe empty snapshot if the first sample has not arrived; they never sample on their own.

The UI thread watches the plugin directory and reconciles additions and removals after a short debounce.
Settings hosts the plugin manager inline and receives the catalog and status updates on the same UI thread.
Each plugin has its own layout slot and order. The UI thread publishes an immutable `MetricDisplay`
through TaskbarOverlayManager. Every overlay retains its own DirectWrite measurements and uses
the same built-in label choices. See settings-plumbing §18 for visibility and replay.
Plugin sampling queues one background request per enabled plugin with a process-wide limit of
three. Before asking Explorer to start the one-shot broker, the host checks read and execute
access on its own executable using the desktop token. An access denial goes to the plugin
status without triggering Explorer's modal error on each retry. The broker
runs before WPF and the elevation gate. A per-query pipe returns the bounded JSON response and
signals cancellation. The broker also reports launch, timeout and exit failures over that pipe,
so settings can distinguish Windows denying execution from the plugin finding no devices.
An explicit Open click uses that broker to start an independently owned interactive plugin process
under the same desktop account. Its pipe acknowledges process launch, and the plugin owns its window
and operation lifetime.
Device and settings panels share one desktop broker per active plugin file. The UI thread
reconciles these sessions in `PluginProbe.SetEnabledPanels` and starts the broker lazily.
The broker's PID is the panel owner. Its pipe accepts only discovery and configuration
requests for that file, with a fixed-size reply per launch. Closing the pipe ends the
broker and lets the plugin clean up through its existing owner-exit path. Closing a view
or rescanning an unchanged file leaves the session intact.

`PluginCatalog.Inventory` groups compatible and incompatible files by manifest ID. App
shares the resolved groups with settings and the sampler. `PluginLifecycle` owns the UI
thread's active files, cancellation sources and release tasks. Replacing an active file
or disabling its ID immediately cancels its polls and closes its panel pipe. Before
the next activation, a background worker waits for the broker, live publisher and
executable lock to clear. A timeout blocks the handoff and exposes a retry in settings.
Independent windows remain user-owned. A directory rescan defers a switch during an
active transfer if the original file is still available.

Imports and downloads stage outside discovery. `ChangeAsync` serializes filesystem changes
across settings windows, suspends the affected ID when needed and refreshes the catalog
on completion. `PluginCatalog.Changes` rechecks the inventory before publication, verifies
the result and restores backups on failure. Removing inactive copies leaves the current
session running. See [version selection](plugin-api.md#多份文件与版本选择).

The [plugin API](plugin-api.md) describes the executable contract. The official catalog in settings
reads stable plugin release assets. Installation checks the asset checksum, API version, plugin ID
and version before upgrading the local file and reloading the sampler’s configuration.
Plugins supply the reading labels, values, icons and detail text. The taskbar, flyout and
settings consume the same snapshot. Each provider declaring `batteryPanel` has a separate
history monitor, alert state and manual refresh counter.
Opt-in interactive status uses a bounded, session-local read-only mapping at the sampling layer.
Each poll caches the last decoded payload. The reader closes the mapping after every read and
checks both sequence and bytes because a restarted publisher can reuse a sequence number.
When there is no publisher, the reader checks for a mapping without raising a managed exception
on every tick. A missing mapping clears the decoded payload and its buffers.
During a transfer, the same STA checks active publishers between regular samples. Changes
publish a shallow copy of the last snapshot with only the plugin data replaced. These updates
skip the system detail views, history buffers and About waveform. They never start a poll or
move the next full sample deadline.
Each overlay owns its vector resources and animation timer. The timer is armed only while a visible
plugin icon is active and Windows animations are enabled.
Live icon hover text uses a tracking tooltip on the overlay thread. Desktop plugin processes can
opt into the host's device panel for discovery data and user-selected actions.
The WPF thread renders the snapshots and shows the alerts once per report.

Sampling and every overlay have independent `LastTickTickCount` heartbeats. App's watchdog checks
each expected thread, excluding cancelled entries and those legitimately waiting for a taskbar.
`SystemSampler.Timed` still names slow sampler steps; `CrashTrace` and native stacks identify the
specific stalled thread. SRUM unregistration belongs to sampler retirement, never HWND teardown.

## DetailWindow = shell + per-metric view

Each window gets a `SamplingController` for data/Wi-Fi and an optional `TaskbarWindow` anchor for
placement and selection. Prewarm has no anchor. Removing a display closes its transient flyout;
a pinned window remains live on controller data but detaches the dead anchor and disables pinning.

A borderless acrylic shell (FluentWpfCore `WindowMaterial`, `UseWindowComposition=True`) hosting
one `IDetailView` (Cpu/Ram/Disk/Gpu/Net/Plugin). Fresh window+view per open, destroyed on dismiss (never
hidden-and-reused — born active, no acrylic flash). Closes on focus loss. Placed **next to the
taskbar's screen edge** (`PositionNearTaskbar`: above a bottom taskbar, below a top one, beside a
side-docked one, centred on the column via `ColumnCenter`/`ColumnCenterY`) — anchored off the
OVERLAY's rect, not the taskbar's, so the overlay's reserved-band bottom-alignment (`TaskbarBand`;
gotchas §2) automatically keeps the popup hugging the VISIBLE taskbar when a taskbar-height mod
inflates `Shell_TrayWnd`. Unpinned on a bottom taskbar, the flyout's **bottom edge stays anchored**
(`SizeChanged` shifts `Top`; other edges grow downward from a fixed Top; mechanism + the pin-band
exemption in DetailWindow comments).

## Pinned-mode invariants

Implementation in `DetailWindow`, comments at the sites:

- The shell owns the single pin `ToggleButton`, parked in each fresh view's `PinSlot`; it never
  moves on screen across the transition.
- Pinning grows a `TitleBarBand` out of the top (composed from `TitleBarButton`, NOT iNKORE's
  `TitleBarControl` — standalone it NREs; the ✕ works only because DetailWindow's ctor registers
  the `SystemCommands.CloseWindowCommand` binding). Unpin restores the saved pre-pin position.
- A pinned detail target is **press-disabled on every overlay** and deselected on its anchor.
  Unpin restores the click and the highlight. Each independent plugin item has its own target. Other
  metrics and plugin dashboards use the layout slot. Each target has at most one pinned window
  across displays. The selection belongs to an individual opening, so closing it only clears
  that opening's highlight.

## Startup: worker dispatch → elevation gate → single-instance guard → first-run guide

`Program` dispatches the plugin brokers and application-update helper before WPF.
The update helper completes the executable replacement described in [gotchas §33](gotchas.md#33-更新检测).

**The app always runs elevated, self-managed** (manifest `asInvoker`): `App.RunElevationGate`
(src/App.xaml.cs) runs at the top of `OnStartup`, BEFORE the single-instance mutex — an exiting
unelevated launcher must never hold the mutex, or the elevated child takes itself for a second
instance. Unelevated + consented → `runas` self-relaunch; never asked → `ConsentDialog` (允许
persists `elevationConsent: true`); 不允许/UAC-cancel exits — the process never runs degraded
(SRUM per-process net needs admin). Consent persists to **`settings.yaml` in the exe directory**
(`AppSettings`, YamlDotNet — the single store for ALL settings; the file + `.tmp`/`.bad` siblings
are runtime artifacts). The manifest declares PerMonitorV2 and `App`'s static constructor
enables WPF's per-window DPI scaling before any window exists (the release ships no `.config`),
so `SettingsWindow` and every `DetailWindow` follow their own monitor.
Each native overlay STA also explicitly opts into PerMonitorV2 for its `TaskbarWindow.Start`
lifetime, keeping D2D text, monitor rects and physical-pixel coordinates correct on mixed-DPI
displays. Exercising the consent dialog needs an unelevated launch (`explorer.exe
"...DeskMonitor.exe"`); the UAC prompt lives on the secure desktop and cannot be automated.

**Single-instance:** a named `Global\` mutex right after the gate
(`Global\Monitor.PluginEdition__<guid>`, un-owned, existence test only; `Global\` so the guard holds
across sessions — reachable only elevated, so `SeCreateGlobalPrivilege` is in hand). The matching
auto-reset event is created BEFORE the mutex, closing the startup race: any second process that can
see the mutex can signal the running instance without losing the notification. The second process
then exits; the first shows one `AlreadyRunningDialog` (repeat signals re-activate it) listing each
overlay's live display, placement and screen coordinates. Floating locations resolve their display
from the home point, so an edge-hidden widget is not attributed to its neighbour; hidden/rebuilding
states are labelled rather than guessed. A consented second launch still UAC-prompts first —
inherent to the design.

**First-run guide:** after the mutex/sentinel guard and BEFORE `StartTaskbar`,
`StartupGuideWindow` (iNKORE modern window + Mica) lets a new user choose 悬浮窗 or 任务栏窗口,
then the taskbar's 最左端 / 开始按钮旁 / 靠近系统托盘 anchor. The cards' diagrams are XAML
vector shapes and follow the app theme; 开始按钮旁 is disabled when `SupportsSnapToStart` finds
no compatible Win11 taskbar. Completing writes the existing `floatingMode` / `overlayOnLeft` /
`overlaySnapToStart` keys before the first overlay is created; skipping keeps the defaults, and
both paths write `startupGuideCompleted: true`. `AppSettings.IsNewInstall` is runtime-only and
true when no/empty settings file existed at load. A fresh unelevated consent writes
`startupGuideCompleted: false` so the elevated relaunch still shows the guide; an existing
(legacy) config with no such key never gets a surprise guide after an upgrade.

**The sentinel** is the default way to stop a running instance: this agent shell may be unelevated
while the app is elevated, and then `taskkill` fails with Access denied (UIPI) — file I/O is not
gated that way, which is exactly why the hook exists (mechanism: `ConsumeShutdownSentinel`,
TaskbarWindow.cs). Relaunching from an **unelevated** shell pops a UAC prompt on the secure
desktop — that one step is the user's; an elevated shell inherits elevation and skips it.

## Packages & the single-exe build

`iNKORE.UI.WPF` + `iNKORE.UI.WPF.Modern` (control theming, merged in App.xaml), `DirectN` (overlay
rendering), `FluentWpfCore` (popup acrylic + `SmoothScrollViewer`), `YamlDotNet`, framework
`System.Drawing` (icon fallback only). Build-only: `Fody` + `Costura.Fody` — the build emits ONE
exe (~6.1 MB), all managed DLLs woven in as compressed resources. **Costura, not ILRepack,
deliberately** — ILRepack merges assemblies and would break the cross-assembly `pack://` URIs
(rationale in DeskMonitor.csproj comments and the FodyWeavers.xml header).

## Project layout (layered, under src/)

All source lives under `src/`, grouped **by layer**; everything else (csproj, slnx, bin/, obj/,
FodyWeavers.xml) stays at the repo root. `assets/` contains DeskMonitor's executable icon and the
image used on the 关于 page and README. Host files share the single
`deskmonitor` namespace — folders are
physical only, so XAML `x:Class`/`xmlns:local` never reference a folder.

```
docs/            gotchas.md · architecture.md · settings-plumbing.md · scroll-stack.md
src/
  App.xaml(.cs)    entry: elevation gate → mutex → first-run guide → controller/manager; prewarm; menu host; idle GC
  Logger.cs        file log — logs/deskmonitor-yyyy-MM-dd.log next to the exe (gotchas §5)
  AppSettings.cs   settings.yaml store — every key documented per-property in the file
  VersionInfo.cs   版本号读取口（读 SDK 按 csproj `<Version>` 生成的 AssemblyInformationalVersion）
  UpdateChecker.cs 启动时检查更新（gotchas §33）
  StartupTask.cs   开机自启动 logon task (schtasks /XML) — the task itself is the state (gotchas §21)
  Sampling/        per-metric samplers + SystemSampler facade + SamplingController (unique owner) + ServiceHostMap
  Interop/         P/Invoke boundary per native API (each file's header says what it covers)
  UI/
    TaskbarWindow.cs        one overlay + WndProc + per-HWND RenderState (no sampler ownership)
    TaskbarOverlayManager.cs selected-display entries, rebuild, settings broadcast, exit joins
    TaskbarDisplayCatalog.cs monitor IDs ↔ current taskbar HWNDs
    DetailWindow.xaml(.cs)  acrylic shell hosting one IDetailView
    ConsentDialog           first-run UAC-consent prompt (iNKORE modern window, unelevated)
    AlreadyRunningDialog    二次启动通知（iNKORE modern window — 各覆盖层的实时位置）
    StartupGuideWindow      first-run display-mode/placement cards with vector diagrams (iNKORE + Mica)
    UpdateAvailableDialog   发现新版本提醒 (iNKORE modern window — 下载并重启/不再提醒/稍后)
    Common/                 formatters · ProcessListTip · ProcessKillMenu (the process lists' right-click 结束进程: list-level menu + confirm card, same rebind-proof pattern as ProcessListTip) · ProcessIconCache (the shared per-exe icon cache) · ChartTipHost/ChartPalette (the shared chart hover tip + colors) · PivotNavButtonFix · FollowTagPanel · the scroll stack
    Details/                the metric IDetailViews
    Charts/                 hand-drawn DrawingContext charts
    Settings/               SettingsWindow (通用 / 外观 / 模块 + pane-footer 关于), with one list for built-ins and installed plugins
```

**App.xaml under `src/`** needs the explicit `<Page Remove>` + `<ApplicationDefinition Include>`
pair in the csproj — it must stay, or the build loses `Main`.

**Adding a metric:** new `XxxSampler` (Sampling/) + `XxxDetailView` (UI/Details/), wired into
`SystemSampler.Sample` / `DetailWindow.ShowColumn` — plus a `Mask*` bit + settings.yaml key + a
采样 card for its sampling switch (SettingsExpander only if the metric has sub-settings — CPU/内存
are plain cards), and one row in [`settings-plumbing.md`](settings-plumbing.md).
