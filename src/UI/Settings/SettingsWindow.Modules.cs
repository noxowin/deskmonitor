using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace deskmonitor
{
    public partial class SettingsWindow
    {
        private Func<int, string> _keyFor;
        private TaskbarOverlayManager _previewManager;
        private Func<BarDraft, bool> _applyBar;
        private Dictionary<string, ModulePreference> _modules;
        private bool _loadingModule;

        private static readonly string[] PluginStyles = { null, "Icon", "Value", "Both", "Hidden", "ColorRing", "SegmentedRing" };
        private static readonly string[] Symbols = { null, "★", "●", "◆", "⚡", "↑", "↓", "↑↓", "symbol:E7F4", "symbol:E83E", "symbol:E9D9" };
        private int EditedSlot => (ModulePicker.SelectedItem as MetricOrderItem)?.Slot ?? -1;
        private bool EditingDown => EditedSlot == 4 && MarkDirection.SelectedIndex == 1;
        private OverlayFrame _frame;
        private OverlayFrame _queuedFrame;
        private bool _closed;

        internal void ConfigureModules(TaskbarOverlayManager taskbars, Func<int, string> keyFor,
            Dictionary<string, ModulePreference> saved, Dictionary<int, ColumnPreference> columns, Func<BarDraft, bool> apply, List<BarProfile> profiles)
        {
            _keyFor = keyFor;
            _applyBar = apply;
            _previewManager = taskbars;
            _modules = ModuleLayout.CopyPreferences(saved);
            ConfigureColumns(columns);
            ConfigureTypography();
            ConfigurePersonalization(profiles);
            // Switch only the editor body. Keep the live preview, selected module and draft.
            BarSections.AddHandler(System.Windows.Controls.RadioButton.CheckedEvent,
                new RoutedEventHandler((_, __) => BarEditorScroll.ScrollToTop()));
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape || !ModulePreview.IsMouseCaptured) return;
                ModulePreview.ReleaseMouseCapture();
                e.Handled = true;
            };
            ModulePicker.SelectionChanged += (_, __) => LoadModule();
            MoveEarlier.Click += (_, __) => MoveModule(-1);
            MoveLater.Click += (_, __) => MoveModule(1);
            ModulePlacement.SelectionChanged += (_, __) => ChangePlacement();
            ModulePluginStyle.SelectionChanged += (_, __) => StorePluginStyle();
            ResetModule.Click += (_, __) => ResetCurrentModule();
            MarkDirection.SelectionChanged += (_, __) => { if (!_loadingModule) LoadMark(); };
            MarkPresets.ItemsSource = new[] { "常用符号", "★  星标", "●  圆点", "◆  菱形", "⚡  闪电", "↑  上传", "↓  下载", "↑↓  网络",
                "Symbol 屏幕", "Symbol 电源", "Symbol 信号" };
            MarkPresets.SelectedIndex = 0;
            MarkPresets.SelectionChanged += (_, __) =>
            {
                if (MarkPresets.SelectedIndex <= 0) return;
                string value = Symbols[MarkPresets.SelectedIndex];
                MarkPresets.SelectedIndex = 0;
                SetMark(value);
            };
            ApplyMark.Click += (_, __) => SetMark(MarkInput.Text.Trim());
            MarkInput.KeyDown += (_, e) => { if (e.Key == Key.Enter) { SetMark(MarkInput.Text.Trim()); e.Handled = true; } };
            ImportMark.Click += (_, __) => ImportSvg();
            ClearMark.Click += (_, __) => SetMark(null);
            RefreshModuleChoices();
            RefreshMetricDisplay();
            _baseline = MakeDraft();
            PreviewPage.IsVisibleChanged += (_, __) => RefreshDraft();
            RefreshDraft();
            Closed += (_, __) => { _closed = true; taskbars.SetPreview(null); };
        }

        private void QueueFrame(OverlayFrame frame)
        {
            if (Interlocked.Exchange(ref _queuedFrame, frame) != null) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                frame = Interlocked.Exchange(ref _queuedFrame, null);
                if (_closed || !PreviewPage.IsVisible || frame.Draft != (_fontPreview ?? _draft) || ModulePreview.IsMouseCaptured) return;
                if (frame.Pixels == null)
                {
                    PreviewStatus.Text = "预览暂不可用";
                    _frame = null;
                    ColumnCard.Visibility = Visibility.Collapsed;
                    ModulePreview.Source = null;
                    SelectionLayer.Children.Clear();
                    return;
                }
                _frame = frame;
                ModulePreview.Source = BitmapSource.Create(frame.Width, frame.Height, frame.Dpi, frame.Dpi,
                    PixelFormats.Pbgra32, null, frame.Pixels, frame.Stride);
                PreviewSurface.Background = frame.Light ? Brushes.WhiteSmoke : Brushes.Black;
                PreviewStatus.Text = $"{(StressMode.IsChecked == true ? "极限示例" : "实时预览")}   {frame.Width} × {frame.Height} px";
                ModulePlacement.IsEnabled = !frame.Vertical;
                RefreshColumns();
                UpdateHint();
                PaintSelection();
            }));
        }


        private void RefreshModuleChoices()
        {
            if (_keyFor == null) return;
            if (ModulePreview.IsMouseCaptured) ModulePreview.ReleaseMouseCapture();
            int slot = EditedSlot;
            ModulePicker.ItemsSource = _itemOrderItems.ToArray();
            ModulePicker.SelectedIndex = Math.Max(0, _itemOrderItems.FindIndex(m => m.Slot == slot));
        }

        private void MoveModule(int delta)
        {
            int index = ModulePicker.SelectedIndex;
            int target = index + delta;
            if (index < 0 || target < 0 || target >= _itemOrderItems.Count) return;
            MigratePairs();
            int[] order = CurrentItemOrder();
            (order[index], order[target]) = (order[target], order[index]);
            PopulateItemOrder(order);
            RefreshDraft();
        }

        private ModulePreference ReadModule(int slot)
        {
            return ModuleLayout.Preference(_modules, _keyFor(slot))?.Copy() ?? new ModulePreference();
        }

        private void LoadModule()
        {
            int slot = EditedSlot;
            if (slot < 0) return;
            _loadingModule = true;
            try
            {
                var option = ReadModule(slot);
                MoveEarlier.IsEnabled = ModulePicker.SelectedIndex > 0;
                MoveLater.IsEnabled = ModulePicker.SelectedIndex < _itemOrderItems.Count - 1;
                LoadPlacement(slot);
                var plugins = _snapshotProvider()?.Plugins;
                var section = PluginDisplayOrder.TryItem(_keyFor(slot), out string owner, out _)
                    ? plugins?.FindPlugin(owner) : plugins?.SectionFor(slot);
                PluginColorRing.Visibility = PluginSegmentedRing.Visibility =
                    section?.BatteryOptions != null ? Visibility.Visible : Visibility.Collapsed;
                ModulePluginStyle.SelectedIndex = Math.Max(0, Array.IndexOf(PluginStyles, option.PluginStyle));
                FollowModuleColumn(slot);
                ModuleLabelCard.Visibility = slot < 5 ? Visibility.Visible : Visibility.Collapsed;
                PluginStyleCard.Visibility = slot >= 5 ? Visibility.Visible : Visibility.Collapsed;
                MarkDirection.Visibility = slot == 4 ? Visibility.Visible : Visibility.Collapsed;
                MarkDirection.SelectedIndex = 0;
                LoadMetric(slot);
                LoadTypography(slot, option);
                LoadPersonalization(slot, option);
                LoadMark();
                UpdateHint();
            }
            finally { _loadingModule = false; }
            RefreshMetricDisplay();
            if (slot >= 5) UpdateEditorOptions();
            PaintSelection();
        }

        private Dictionary<int, string> LegacyPairs()
        {
            var plugins = _snapshotProvider()?.Plugins;
            int mask = _metricDisplay.VisibleMask(CurrentSamplingMask());
            return ModuleLayout.LegacyPairs(_itemOrderItems.Select(item => item.Slot).Where(slot =>
                slot < 5 ? (mask & (1 << slot)) != 0 :
                    (PluginDisplayOrder.IsItem(_keyFor(slot)) || plugins?.RowCount(slot) > 0) && ReadModule(slot).PluginStyle != "Hidden"),
                slot => ReadModule(slot).Placement);
        }

        private void MigratePairs()
        {
            var pairs = LegacyPairs();
            foreach (var item in _itemOrderItems)
            {
                var p = ReadModule(item.Slot);
                if (pairs.TryGetValue(item.Slot, out string mode)) p.Placement = mode;
                else if (p.Placement is "Stack" or "Side") p.Placement = p.Placement == "Stack" ? "Half" : "Solo";
                else continue;
                if (_keyFor(item.Slot) is string key) _modules[key] = p;
            }
        }

        private void LoadPlacement(int slot)
        {
            bool loading = _loadingModule;
            _loadingModule = true;
            try
            {
                string placement = LegacyPairs().TryGetValue(slot, out var mode) ? mode : ReadModule(slot).Placement;
                ModulePlacement.SelectedIndex = ModuleLayout.IsHalf(slot, placement,
                    (GpuTaskbarContent)GpuContentCombo.SelectedIndex) ? 1 : 0;
            }
            finally { _loadingModule = loading; }
        }

        private void ChangePlacement()
        {
            if (_loadingModule || EditedSlot < 0 || ModulePlacement.SelectedIndex < 0) return;
            MigratePairs();
            var option = ReadModule(EditedSlot);
            option.Placement = ModulePlacement.SelectedIndex == 0 ? "Solo" : "Half";
            StoreModule(EditedSlot, option);
            UpdateHint();
        }

        private void UpdateHint()
        {
            int slot = EditedSlot;
            if (slot < 0) return;
            UpdateMeasuredDimensions(slot);
            if (_frame?.Vertical == true) ModuleHint.Text = "竖直任务栏按可用宽度排列。列宽、列后间距和配对用于水平任务栏和悬浮窗。";
            else if (_frame != null && !_frame.Items.Any(r => r.Slot == slot))
                ModuleHint.Text = "当前模块未显示。可检查显示开关、模块启用状态或插件读数。";
            else if (slot == 3 && GpuContentCombo.SelectedIndex == 2 && _frame != null &&
                _frame.Dimensions.TryGetValue(slot, out var gpu))
                ModuleHint.Text = MeterMode.SelectedIndex == 1
                    ? "进度环表示使用率，数字显示温度。"
                    : gpu.Paired ? "与其他模块共列时，使用率和温度并排显示，中间用「·」分隔。"
                    : "GPU 独占一列，上方显示使用率，下方显示温度。";
            else if (ModulePlacement.SelectedIndex == 1)
                ModuleHint.Text = PluginDisplayOrder.IsItem(_keyFor(slot))
                    ? "同一插件的相邻半行项目优先上下排列，可在中间插入其他模块。"
                    : "相邻的两个半行模块上下排列。未配对时居中显示。";
            else ModuleHint.Text = "单行独占一格，内容垂直居中。";
            if (slot < 5) return;
            var plugins = _snapshotProvider()?.Plugins;
            var section = plugins?.SectionFor(slot);
            if (PluginDisplayOrder.IsItem(_keyFor(slot)))
            {
                PluginStyleCard.Description = "仅调整当前显示项在状态栏和悬浮窗中的样式";
                return;
            }
            PluginStyleCard.Description = section == null || section.OverlayRows == 0
                ? "暂无任务栏读数，偏好会在插件提供数据后生效" : "只调整任务栏和悬浮窗，隐藏后插件继续运行";
        }

        private void UpdateMeasuredDimensions(int slot)
        {
            if (_frame == null || !_frame.Dimensions.TryGetValue(slot, out var size))
            {
                IconSizeHint.Visibility = Visibility.Collapsed;
                IconSizeTitle.Text = "图标大小";
                return;
            }
            IconSizeTitle.Text = size.Ring ? "圆环直径" : "图标大小";
            bool show = size.IconLimit > 0 && IconSizing.Visibility == Visibility.Visible;
            IconSizeHint.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;

            // A short row constrains only this preview. Keep the saved preference for
            // taller taskbars and for a later move back to a full-height column.
            double limit = Math.Max(MarkSize.Minimum, Math.Floor(size.IconLimit));
            bool wasLoading = _loadingModule;
            _loadingModule = true;
            try
            {
                MarkSize.Maximum = limit;
                if (_frame.Draft == _draft) MarkSize.Value = _frame.Draft.Layout.For(slot).IconSize;
            }
            finally { _loadingModule = wasLoading; }
            string detail = size.Ring ? "环内图标同步缩放。" : "";
            IconSizeHint.Text = $"当前上限 {limit:0} DIP。{detail}" + (size.Paired ? "选「单行」可使用整行高度。" : "");
        }

        private void StorePluginStyle()
        {
            if (_loadingModule || EditedSlot < TaskbarWindow.FirstPluginSlot || ModulePluginStyle.SelectedIndex < 0) return;
            var option = ReadModule(EditedSlot);
            option.PluginStyle = PluginStyles[ModulePluginStyle.SelectedIndex];
            StoreModule(EditedSlot, option);
        }

        private void StoreModule(int slot, ModulePreference option)
        {
            string key = _keyFor(slot);
            if (key == null) return;
            if (option.Empty && !(PluginDisplayOrder.TryItem(key, out string owner, out _) && _modules.ContainsKey("plugin:" + owner))) _modules.Remove(key);
            else _modules[key] = option;
            if (slot == EditedSlot) UpdateEditorOptions();
            RefreshDraft();
        }

        private void ResetCurrentModule()
        {
            int slot = EditedSlot;
            if (slot < 0) return;
            MigratePairs();
            _restoring = true;
            try { StoreModule(slot, new ModulePreference()); }
            finally { _restoring = false; }
            if (slot < 5)
            {
                var options = _metricDisplay.ToSettings();
                options?.Remove(MetricDisplay.Keys[slot]);
                _metricDisplay = new MetricDisplay(options, CurrentSamplingMask());
            }
            LoadModule();
            RefreshDraft();
        }

        private void LoadMark()
        {
            var option = ReadModule(EditedSlot);
            string value = EditingDown ? option.DownloadMark : option.Mark;
            bool svg = value?.TrimStart().StartsWith("<", StringComparison.Ordinal) == true;
            MarkInput.Text = svg ? "" : value ?? "";
            MarkStatus.Text = svg ? "已使用单色 SVG 图标，清除后还原标签。" :
                value != null ? "自定义图标优先显示，清除后还原标签。" :
                "可输入 Unicode 字符、U+2605 或 Symbol:E7F4，也可导入单色 SVG。";
        }

        private void ClearMetricMarks(int slot, bool? download = null)
        {
            if (_keyFor == null) return;
            var p = ReadModule(slot);
            if (p.Mark == null && p.DownloadMark == null) return;
            if (download != true) p.Mark = null;
            if (download != false) p.DownloadMark = null;
            StoreModule(slot, p);
            if (slot == EditedSlot) LoadMark();
        }

        private void SetMark(string value)
        {
            if (EditedSlot < 0) return;
            if (value != null && ModuleMark.TryParse(value) == null)
            {
                MarkStatus.Text = "无法读取图标。请输入有效的单个符号，或导入不含变换和外部资源的简单 SVG。";
                return;
            }
            var p = ReadModule(EditedSlot);
            if (EditingDown) p.DownloadMark = value;
            else p.Mark = value;
            if (EditedSlot >= 5 && p.PluginStyle == "Value" && value != null)
            {
                p.PluginStyle = "Both";
                _loadingModule = true;
                try { ModulePluginStyle.SelectedIndex = 3; }
                finally { _loadingModule = false; }
            }
            StoreModule(EditedSlot, p);
            LoadMark();
        }

        private void ImportSvg()
        {
            var dialog = new OpenFileDialog { Filter = "SVG 图标 (*.svg)|*.svg", CheckFileExists = true };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                using var stream = File.OpenRead(dialog.FileName);
                if (stream.Length > 32768) { MarkStatus.Text = "请选择不超过 32 KB 的 SVG 文件。"; return; }
                using var reader = new StreamReader(stream, Encoding.UTF8, true);
                string svg = reader.ReadToEnd().Trim();
                if (!svg.StartsWith("<", StringComparison.Ordinal)) { MarkStatus.Text = "请选择有效的 SVG 文件。"; return; }
                SetMark(svg);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            { MarkStatus.Text = "无法读取所选文件，请检查文件权限。"; }
        }
    }
}
