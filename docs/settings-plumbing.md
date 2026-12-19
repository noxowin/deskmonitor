# Settings plumbing

Every settings.yaml key reaches its sampler through the SAME chain. Learn the pattern
once and each section below only lists that setting's **differences** — do not re-derive
the chain per setting.

## The chain

```
AppSettings (settings.yaml, YamlDotNet)
  → App reads it at startup and on every settings-page change
  → TaskbarOverlayManager (layout broadcast) and/or SamplingController (one sampler setting)
  → SystemSampler volatile field         (single writer = UI thread, reader = sampling thread)
  → per-tick hand-off to the sampler     (SystemSampler.Sample)
  → re-applied only when the controller reconstructs a failed sampler
```

Conventions that hold for all of them:

- **null = the default**, and only the non-default state is written to yaml. A missing
  key must behave exactly like the documented default.
- **Re-apply belongs to the owner.** New overlays inherit layout state from the manager;
  only a sampler failure makes the controller replay sampler configuration. Overlay/Explorer
  rebuilds no longer construct a fresh `SystemSampler`.
- **`WM_APP_SET_METRICS` for layout changes** including sampling (§2), GPU 任务栏显示
  (§4), item order (§12) and visibility (§18).
  Sampler-only settings take effect on the next tick. A pure rendering change may instead
  reuse `WM_APP_SNAPSHOT` for an immediate redraw (§13), but must not invoke the layout/re-sample path.
- Each sampler's calibration/derivation lives at its own code site; this file only
  records the wiring. Field-by-field yaml semantics are in `src/AppSettings.cs`.

---

## 1. 外观 → 面板 → 合并相同程序 — `MergeSamePathProcesses` (null = on)

| | |
|---|---|
| Setter | `App.OnMergeSamePathChanged` → `TaskbarOverlayManager.SetMergeSamePathProcesses` → `SamplingController.SetMergeByPath` |
| Sampler state | `SystemSampler.SetMergeByPath` (volatile, next tick) |
| WM_APP | **no** — the overlay layout does not change |

Handed each tick to the five per-process samplers, which merge same-exe-path rows
(`ProcessListMerger.MergeByPath`) **before** their top-N cut. Semantics and the svchost
exemption: [`gotchas.md` §26](gotchas.md#26-合并相同程序-merges-before-the-top-8-cut).

## 2. 采样 (per-metric switches) — `{Cpu,Ram,Disk,Gpu,Net}SamplingEnabled` (null = enabled)

| | |
|---|---|
| Setter | `TaskbarOverlayManager.SetMetricSamplingMask(int)` → `SamplingController.SetEnabledMask` |
| Sampler state | `SystemSampler._enabledMask` (volatile, next tick) |
| WM_APP | **YES — `WM_APP_SET_METRICS`**: the slot is hidden and the overlay re-lays-out/resizes |

App converts the nullable booleans to/from one int mask (`SamplingMaskOf`). Bit order
matches the overlay hit slots. See §18 for the last-visible-item guard. A hand-edited
all-off sampling config falls back to CPU. This mask is
**separate** from `TaskbarWindow._clickDisabledTargets` (pinned-window press suppression) —
unpinning must never re-enable a sampling-disabled slot. Details, including the re-enable
baseline priming: [`gotchas.md` §25](gotchas.md#25-per-metric-sampling-switches-use-a-mask-separate-from-the-pinned-window-click-mask).

## 3. 磁盘 / GPU 使用率计算方式 — `DiskDisplay` + `DiskDisplayIndex`, `GpuDisplay` + `GpuDisplayIndex`

| | |
|---|---|
| Setter | `TaskbarWindow.SetDiskDisplay(mode, index)` / `SetGpuDisplay(mode, index)` |
| Sampler state | `SystemSampler` volatile mode+index pairs |
| WM_APP | **no** — the layout does not change |

Per-tick hand-off to `DiskSampler.Sample(mode, index)` / `GpuSampler.Sample(mode, index,
tempIndex, pdhEngines)` (the last argument is ProcessGpuSampler's per-(adapter, engine) PDH
map — the Win10 utilization/name fallback, gated by `GpuSampler.NeedsPdhEngineData`,
gotchas §12; `tempIndex` belongs to §4 below). The samplers query every device each tick
regardless; the mode only selects the headline,
and a mode/index change **clears the history** so the chart never mixes semantics. Defaults
and the missing-device fallback: [`gotchas.md` §28](gotchas.md#28-磁盘gpu-显示方式).

## 4. GPU 温度（任务栏显示 / 温度来源 / 温度单位）— `GpuTaskbarContent` + `GpuTempIndex` + `GpuTempUnit`

| | |
|---|---|
| Setter | Select GPU in 外观 → 状态栏 → 读数与标签 to edit pending `GpuBarOptions`. `App.ApplyBarDraft` → `TaskbarOverlayManager.SetGpuTempDisplay` → `SamplingController.SetGpuTempConfig`. The preview reads the per-adapter temperatures in the published snapshot. |
| Sampler state | `SystemSampler` volatile index+unit; the CONTENT is TaskbarWindow layout state (`_gpuTaskbarContent`, read by every `ComputeLayout`) |
| WM_APP | `WM_APP_SET_METRICS` recomputes the layout. Usage and temperature can share a single inline row in 半行 mode (§19). |

Temperature itself is already sampled every tick for every adapter (DXCore
`AdapterTemperatureCelsius`, driver-gated — the detail popup has always shown it); this
chain only adds the numeric headline (`GpuSample.TempValid/TempCelsius`, always Celsius)
and the taskbar row. `tempIndex` = -1/`null` picks the HOTTEST adapter (mirroring the
utilization default). If the chosen adapter has no reading, the maximum valid reading is used. The unit is display-side only.
`GpuTempText.Format` is the ONE formatter for the taskbar row and the detail popup's
per-adapter texts alike. Orthogonal to: `GpuSamplingEnabled` (采样 gates the data, this
gates the row) and `GpuDisplay` (显示方式 still picks the utilization headline). Layout
consequences (5 packed positions, 4 groups, both rows are hit slot 3):
`TaskbarWindow.ComputeLayout` and its ASCII table.

## 5. 网络适配器 — `NetAdapterId` + `NetAdapterName` (null = 自动)

| | |
|---|---|
| Setter | `TaskbarWindow.SetNetAdapter(id)` |
| Sampler state | `SystemSampler` volatile id |
| WM_APP | **no** |

Per-tick `NetSampler.Sample(id)`. The picker's items are enumerated by App when the
settings window opens (`App.EnumerateNetAdapters`, non-loopback, sorted) — a one-time
~275ms cost that must stay off the per-tick path. Pinned-adapter semantics:
[`gotchas.md` §29](gotchas.md#29-网络适配器).

## 6. 公网 IP — `PublicIpEnabled` (null = on, 仅写关闭态)

| | |
|---|---|
| Setter | `TaskbarWindow.SetPublicIpLookup(bool)` |
| Sampler state | `SystemSampler` volatile → per-tick `NetInfoSampler.PublicIpLookupEnabled` |
| WM_APP | **no** |

Gates the what-is-my-ip HTTP lookups and the 公网延迟 ICMP probe. Off drops the cached
address and resets the next-try timestamp; re-enabling fetches immediately rather than
waiting out the cadence. [`gotchas.md` §30](gotchas.md#30-公网-ip-开关).

## 7. Clash/Mihomo — `ClashEnabled` (null = on) + `ClashApiAddress` + `ClashApiSecret`

| | |
|---|---|
| Setter | `TaskbarWindow.SetClashApi(enabled, address, secret)` |
| Sampler state | `SystemSampler` volatile triple |
| WM_APP | **no** |

Per-tick `ClashSampler.SetEndpoint(...)`. **`null` on the sampler means "off"**, and BOTH
the switch being off and network sampling being off call `SetEndpoint(null)` so the poll
thread sleeps completely. A null/empty address is replaced by `ClashSampler.DefaultAddress`
(127.0.0.1:9090) at the SystemSampler hand-off, so a stock core works with no setup.

Settings card behavior: the switch reports immediately; the two TextBoxes report through a
500ms single-shot debounce (a yaml write + sampler retarget must not fire per keystroke);
**测试连接** is a separate one-shot `GET /version` probe on `Task.Run` (never the UI
thread). Full design: [`gotchas.md` §31](gotchas.md#31-clashmihomo-代理流量).

## 8. DeskMonitor 更新

设置 → 关于 saves `updateCheckEnabled` (null enables the startup check). The manual
check also works with the startup check off. 不再提醒 saves `ignoredUpdateVersion` for
that exact release. See [gotchas §33](gotchas.md#33-更新检测) for the installer handoff.

## 9. 悬浮模式 — `FloatingMode` + home + topmost/out-of-bounds/edge/fullscreen/opacity

Not a sampler chain. `TaskbarOverlayManager` stores the complete floating configuration and
applies it to the SINGLE floating entry; entering floating removes all embedded entries first.

| | |
|---|---|
| Setter | `TaskbarOverlayManager.SetFloatingMode(on, int? x, int? y)` and the other `SetFloatingXxx` |
| Window state | `_floating` / `_floatingHomeValid` / `_floatingX`/`_floatingY` / `_floatingAllowOutOfBounds` / the existing topmost, edge, fullscreen, dark and opacity fields |
| WM_APP | `WM_APP_SET_FLOATING` (creation-time form flip), `WM_APP_UPDATE_FLOATING` (live style), `WM_APP_SET_FLOAT_KEEPOUT`, `WM_APP_SET_FLOAT_EDGE_HIDE`, `WM_APP_SET_FLOAT_FULLSCREEN_HIDE`, `WM_APP_SET_FLOAT_OUT_OF_BOUNDS` |

- **`FloatingMode`** (null = off): the manager closes every embedded overlay and creates one
  floating window; turning it off recreates exactly the selected embedded set.
- **`FloatingX`/`FloatingY`** (null = never dragged): a nullable coordinate PAIR, not a `-1`
  sentinel. Negative values are valid on left/top monitors and for out-of-bounds homes. Start
  chooses the work area nearest the saved home rather than always using the primary taskbar.
  Drag end and disabling out-of-bounds report home through `FloatingPositionChanged`; a dodge
  or slide never writes it.
- **`FloatingTopmost`** (null = on): live; changes the topmost and (for the ordinary non-topmost
  form) activation bits, with the tick re-asserting the band.
- **`FloatingAllowOutOfBounds`** (null = off): live through
  `SetFloatingAllowOutOfBounds` → `WM_APP_SET_FLOAT_OUT_OF_BOUNDS`. ON skips the ordinary
  creation/drag/reposition `ClampFloatingToWorkArea`; OFF clamps immediately and normalizes
  live position, home and YAML once. DetailWindow keeps its own work-area clamp, and the
  edge-hide/peek derived positions remain edge-relative.
- **`FloatingEdgeHide`** (null = off): only left/right/top, using ABSOLUTE distance ≤8 DIP, so
  a far out-of-bounds negative coordinate cannot masquerade as an edge drop. The 8-DIP strip,
  slide/peek ownership and arming rules remain unchanged (gotchas §38).
- **`FloatingFullscreenHide`** (null = on): visibility only, using the fullscreen window on the
  widget's own monitor; it never owns or clamps position (gotchas §39).
- **`FloatingOpacity`** (null = 1.0; 0.2–1.0): brush alpha for the self-drawn card, not layered
  window alpha. Applied live per slider step; App debounces only the YAML write.
- **`FloatingDark`** is effective APP theme state, not a yaml key. Embedded overlays follow the
  taskbar's system theme instead.

Full mechanism and the creation-time rules: [`gotchas.md` §36](gotchas.md#36-悬浮模式--the-same-window-detached).

## 10. 紧凑模式 — `CompactLayout` (null = off)

A TaskbarWindow-layout chain, not a sampler one — like §4's content, the value is read by
every `ComputeLayout` call (it threads through `ComputeTargetSize`, Draw, HitTest and the
UI-thread layout accessors as the trailing `compact` argument):

| | |
|---|---|
| Setter | `TaskbarWindow.SetCompactLayout(bool)` |
| Taskbar state | `_compactLayout` (volatile; **no sampler state** — pure geometry) |
| WM_APP | **YES — `WM_APP_SET_METRICS`**: the item pitch changes with it, so the window resizes + redraws at once (`ResizeForLayout` reuses the 采样-toggle dance) |

Tightens the item pitch of EVERY form — taskbar overlay and floating widget alike:
horizontal cells 70/84 → 65/78 DIP (row inset 5 → 3), vertical multi-column grid row
24 → 18 DIP, two-line block 44 → 40 (its pad 4 → 2), and — inside the multi-row strip
blocks — GPU(两者)'s three lines and 网络's ↑/↓ four stack at natural line heights as a
centred cluster instead of span-derived bands (row gaps ~8–10 → ~1.2 DIP; the plain
two-line blocks keep the derived pair). The single-column one-line strip keeps its
16-DIP pitch (already the compact form). The floors of those values are text-fit
measurements at 13px Segoe UI (the widest row is 内存 + 100% = 57.7 DIP; the widest net
value a 10-Gbit NIC's "1192.1 MB/s" ≈ 71.3 DIP) — derivation and constants: the compact
block at the top of `TaskbarWindow`'s layout constants. Settings edits follow §19.
The right-click shortcut still calls `App.OnCompactLayoutChanged` immediately.

## 11. 任务栏显示器 — `TaskbarDisplays`

Not a sampler setting. `TaskbarDisplayCatalog` enumerates every active monitor with
`EnumDisplayMonitors` + `MONITORINFOEX`, obtains its interface ID/name with
`EnumDisplayDevicesW`, and associates current primary/secondary taskbar HWNDs through
`MonitorFromWindow`.

- **Yaml shape:** a list of `{ id, name }`; never an enum index, HWND, HMONITOR or rect. null =
  legacy/default “current primary”. A user change saves the COMPLETE checked set. Disconnected
  entries remain visible in settings and are not deleted; they become active again on return.
- **UI:** `SettingsWindow` builds one `SettingsCard` + `CheckBox` per display (plus disconnected
  saved entries). The last checked item cannot be unchecked. `CatalogChanged` → `RefreshDisplays`
  rebuilds that list live on hotplug/taskbar changes without writing config or resetting selection.
  **Assign a NEW `Items` list, never Clear/Add the old one**: `SettingsExpander`'s `ItemsRepeater`
  only observes replacement, not plain `List<object>` mutations. Cards without a current taskbar
  explain the Windows prerequisite; floating mode disables the expander.
- **Runtime:** `App.OnTaskbarDisplaysChanged` → `TaskbarOverlayManager.SetDisplaySelection` →
  reconcile. Every valid selected target gets its own STA/HWND/render pipeline and the same
  layout/snapshot. If no selected target is currently usable, primary is used temporarily WITHOUT
  rewriting the saved set. A selected secondary never falls back to primary individually.
- **Topology:** `SystemEvents.DisplaySettingsChanged` is only a debounced hint; the 2s catalog
  rescan also covers delayed secondary taskbars and Explorer changes. Entries are compared by
  stable ID and current HWND/HMONITOR association, cancelled entries cannot restart, and every
  fresh entry inherits the manager's complete visual configuration.

## 12. 项目顺序 — `DisplayOrder` (null = built-ins then installed plugins)

A TaskbarWindow-layout chain shared by the taskbar and floating forms; no sampler state.

| | |
|---|---|
| Setter | `App.ApplyBarDraft` → `TaskbarOverlayManager.SetItemOrder` → `TaskbarWindow.SetItemOrder` |
| Window state | `_itemOrder`, an immutable runtime slot order with a distinct slot for each plugin |
| WM_APP | **YES — `WM_APP_SET_METRICS`**: drawing, hit-testing, popup anchors and target size all recompute at once |

- The preview handles dragging. The picker and 前移 / 后移 also support hidden modules.
  恢复默认排序 resets only order. The pointer moves the cropped cells, then release commits a single draft reorder.
- **YAML** uses built-in names, `plugin:<id>` and `item:<plugin-id>:<reading-id>`, or null for default order.
  Legacy `ItemOrder` and grouped plugin keys expand in place. An item inherits its provider's
  style until customized. Saved positions survive temporary disconnection. A provider-local
  reorder preserves other providers' positions. Preview.7 `battery:` keys migrate in memory
  when the previous battery provider is unambiguous and persist on the next settings save.
  If a single saved battery profile identifies that provider, this migration also copies
  the old history file without overwriting existing provider data.
- **Runtime:** App saves, closes the transient detail popup and broadcasts to every current overlay;
  `ConfigureWindow` gives rebuilt/new overlays the same order. See §19 for packing.

## 13. 显示分割线 — `ShowSeparators` (null = on)

A pure TaskbarWindow-rendering chain shared by the horizontal/vertical taskbar forms and the
floating widget; no sampler state and no geometry change.

| | |
|---|---|
| Setter | `App.ApplyBarDraft` → `TaskbarOverlayManager.SetShowSeparators` → `TaskbarWindow.SetShowSeparators` |
| Window state | `_showSeparators` (volatile, default true) |
| WM_APP | **`WM_APP_SNAPSHOT`** — reuses the existing redraw path immediately; no resize or re-sample |

Off skips only the horizontal/vertical separator passes; text, hover/selection fills, card outline,
layout and hit-testing are unchanged. App writes only the off state (`showSeparators: false`) and
logs the change. `ConfigureWindow` replays the setting to every new/rebuilt overlay, and the startup
geometry log includes `分割线=True/False`.

## 14. 插件 — `Plugins`

设置 → 模块 lists all installed plugin cards after the five built-ins. Each
`InstalledPluginCard` owns its enable switch, panel and input controls. The repository
is requested only when explicitly opened or refreshed. Catalog reloads preserve the
expanded cards by plugin ID. Each card lists the files for its ID. A manual selection
persists `preferredFile` (basename) and `preferredVersion` in the ID's preference.
Automatic selection clears both. Only [catalog candidates](plugin-api.md#多份文件与版本选择)
can become active. The lifecycle token distinguishes rapid restarts of the same file,
so retired polls and stale panel snapshots cannot carry over to the next activation.
App resolves the current catalog to an activation list. SamplingController reapplies that list
on rebuild. Disabling a plugin cancels its pending poll and closes its [panel session](architecture.md).
The retired `pluginDisplayEnabled`
key is ignored when loading old settings.

The `explorer` preference is per ID and defaults to off. The current compatible file
must opt in through [fileShare](plugin-api.md#宿主入口和官方仓库) before the checkbox
appears. Switching to an older file preserves the preference but suppresses the
entry and delivery. The tray and taskbar menu preferences are independent.

The plugin details checkbox calls `App.ChangePluginRowVisibility` and saves the row ID
in that plugin's `hiddenRows` list. The next sampling tick reapplies the preference to the
current readings without waiting for another plugin process. The taskbar and floating widget use
the visible rows to calculate layout. Details retain every reading.

Each provider declaring `batteryPanel` also saves `rowOrder` and `battery` under its plugin ID. The latter holds the poll interval,
history, level bar, `taskbarStyle`, reminder switches and device preferences. The taskbar and floating
widget read the style from the shared snapshot. Ring-only horizontal groups and ring rows in the
two-line side strip use a smaller pitch. Drawing and hit testing share that layout.
Manual refresh advances a runtime
counter, making the same poll due after any in-flight request. The battery worker stores up to 30
days of fresh samples in `battery-history.<plugin-id>.json` next to the host. Turning history off
pauses recording and hides the chart. Existing samples remain available when it is re-enabled.
The panel lists recorded devices after the currently detected devices, with their last reading time.
Taskbar layout and reminders continue to use the device reports from the collector.

## 15. 强调色 — `AccentColor` (null = system)

The appearance picker saves `#RRGGBB`. Existing preset IDs still resolve to their original
colors. The system button clears the setting. The spectrum, sliders, and Hex field share
one preview color and commit it through the Apply button. App sets `ThemeManager.AccentColor`,
where null follows the Windows accent. iNKORE updates the control brushes. App observes
`ThemeManager.ActualAccentColorProperty` to refresh the palette of open metric details
when the effective accent changes. The About waveform uses the shared accent brush.

## 16. 详细面板外观

设置 → 外观 → 详细面板 saves `detailBackgroundOpacity` as a percent and `detailPanelWidth`
in DIPs. Defaults are omitted from YAML. App applies both settings to open detail windows
and passes them to new windows. Opacity slider writes share the existing appearance debounce.
Width follows the configured preset and is limited by the anchor monitor's work area.

## 17. 单项居中

Horizontal and floating layouts center each unpaired row in the full cell for rendering
and hit testing. Legacy `centerSingleRows` is ignored and cleared on status bar apply.

## 18. 指标显示 — `MetricDisplay` (null = original labels and visibility)

设置 → 模块 owns the sampling switches (§2) and sampler options.
Only 外观 → 状态栏 edits visibility and labels. `SettingsWindow.MetricDisplay.cs` replaces
the selected entry in the draft using the stable keys in §12.
`App.ApplyBarDraft` saves overrides and broadcasts them through
`TaskbarOverlayManager.SetMetricDisplay`. New overlays receive the current preferences too.
Label edits redraw through `WM_APP_SNAPSHOT`. A visibility change that affects a sampled
slot triggers `WM_APP_SET_METRICS`. Only the intersection of display and sampling masks
participates in built-in layout and hit testing. Hiding preserves the sampler and pinned
panels. The last visible sampled item keeps both switches locked so the menu stays
reachable. If saved preferences conflict, the first sampled metric becomes visible.

## 19. 外观 → 状态栏 — `BarDraft` and `Modules`

The appearance editor owns the controls in §18. Its module picker
and preview share §12's order, including hidden and inactive entries. Per-module
`modules` overrides use the same stable keys. App resolves keys to runtime slots on
catalog changes and broadcasts an immutable `ModuleLayout` through the overlay manager.
Each module may override the font family, label size, value size and icon size.
CPU, RAM, disk and GPU utilization also support an icon ring, optionally with a value.
GPU temperature has a numeric reading unless the module uses the icon-only override.

排列与列宽, 读数与标签, 字体与图标 and 整体设置 share one preview, module picker and
draft. Switching sections changes only the visible controls and scroll position.
The editor retains its baseline across page changes and reconciles pending order with
catalog refreshes. Apply saves the whole draft on a copy of AppSettings before publishing
to live overlays. Failure keeps the draft and the previous running state. 全部放弃 restores
the baseline. Closing a dirty settings window prompts before discarding edits. Sampling switches, plugin installation and
the separate placement, floating, panel and theme controls retain their own lifecycles.

BarHistory groups one slider drag and records completed drops. Hover previews and
the synthetic StressExample use separate render state. The example substitutes its own
snapshot, GPU mode and three synthetic plugin cells. Their slots never enter saved order.
BarProfile serializes stable keys, module options, columns, labels and GPU display choices.
Profiles are replaced as a list on save/delete and committed with the bar draft.
Ctrl-click adds targets. Batch sync copies only checked styling fields from the primary item.
Colors are #RRGGBB. Comparisons are strict and use percent, Celsius and MiB/s.
Explicit plugin battery percentages qualify. Missing or stale values keep the base color.
A per-item keepOffline flag creates an overlay-only dash for missing or stale readings
under an enabled multi-item provider. Hidden rows and disabled plugins leave no gap.

Horizontal and floating layouts use Solo (single) and Half. Two adjacent visible half
modules share one visible column. `columns` is keyed by one-based horizontal position.
A single width (zero for auto) and trailing gap apply to that position after packing.
Rows still supply content fit constraints. The last gap is ignored until a column follows it.
Reordering or hiding modules leaves column preferences in place. Resetting a module does
not reset a column. Preview.9 row widths and gaps are folded using the old packing rule
when opening the editor. Apply writes the column map and retires the old module fields.
The column picker uses the actual packed preview, including plugin item slots.
The slider's left stop is the current content floor. 自动列宽 clears only the width.
Changing the gap preserves even a width temporarily below the floor. MetricSizing measures
labels and reference readings at draft/apply time. Horizontal preview and overlay share
these scalar measurements so live samples never change the column width. A two-value
GPU reserves the larger reading when stacked and both readings plus the separator when paired.
`MeasureGroups` also fixes one horizontal text inset per column. Both rows use the
smaller available inset, keeping label and reading edges aligned as the column narrows.
The font list loads system families on first open. Each name uses its own typeface
in the list and selection box. Search and sorting use the displayed Chinese name when
available. Drafts, DirectWrite and YAML retain the family source name. Hover publishes a temporary draft
and closing the list restores the selected font. Neither operation writes live settings.
For plugins, `iconSize` controls the outer icon or ring, bounded by the available row height.
Changing rows or editing a different font property preserves the original size preference.
Legacy Stack and Side resolve into pairs of
Half or Solo before a reorder. Network and dual GPU default to Solo, other modules to Half.
Side-docked taskbars retain their thickness-driven layout. Plugin display overrides
affect only the rows already supplied by the plugin. Icon sources are validated on
the UI thread and shared as frozen paths or plain text. See architecture.md for preview ownership.

## Not in settings.yaml at all

**开机自启动** — the scheduled task itself is the state (`src/StartupTask.cs`). Never add a
key for it.
