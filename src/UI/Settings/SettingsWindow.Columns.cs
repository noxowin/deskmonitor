using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace deskmonitor
{
    public partial class SettingsWindow
    {
        private Dictionary<int, ColumnPreference> _columns;
        private bool _loadingColumn;

        private void ConfigureColumns(Dictionary<int, ColumnPreference> saved)
        {
            _columns = ColumnPreference.Copy(saved);
            var legacy = _modules.Where(p => p.Value?.Width != null || p.Value?.Gap != null).ToArray();
            if (legacy.Length != 0 && saved == null)
                _columns = TaskbarWindow.ImportColumnSizes(CurrentItemOrder(), _keyFor, _modules,
                    _metricDisplay.VisibleMask(CurrentSamplingMask()), (GpuTaskbarContent)GpuContentCombo.SelectedIndex,
                    _snapshotProvider()?.Plugins ?? PluginSnapshot.Empty);

            // Settings can be closed without Apply. Never mutate the live module preferences.
            foreach (var pair in legacy)
            {
                var copy = pair.Value.Copy();
                copy.Width = copy.Gap = null;
                _modules[pair.Key] = copy;
            }

            ColumnPicker.SelectionChanged += (_, __) =>
            {
                if (_loadingColumn || _frame == null) return;
                int index = ColumnPicker.SelectedIndex;
                if (index < 0 || index >= _frame.Columns.Count) return;
                var col = _frame.Columns[index];
                if (EditedSlot != col.Top && EditedSlot != col.Bottom)
                {
                    int top = _itemOrderItems.FindIndex(item => item.Slot == col.Top);
                    if (top >= 0) ModulePicker.SelectedIndex = top;
                }
                LoadColumn();
            };
            ColumnWidthSlider.ValueChanged += (_, __) => StoreColumn((int)ColumnWidthSlider.Value);
            ColumnGapSlider.ValueChanged += (_, __) => StoreColumn(null);
            AutoColumnWidth.Click += (_, __) => StoreColumn(0);
            ResetColumn.Click += (_, __) =>
            {
                if (!ColumnCard.IsEnabled || !_columns.Remove(ColumnPicker.SelectedIndex + 1)) return;
                LoadColumn();
                RefreshDraft();
            };
        }

        private void FollowModuleColumn(int slot)
        {
            if (_loadingColumn) return;
            if (_frame == null || _frame.Columns.Count == 0 || slot < 0)
            {
                ColumnCard.IsEnabled = false;
                return;
            }
            int index = ColumnPicker.SelectedIndex;
            ColumnCard.IsEnabled = true;
            if (index >= 0 && index < _frame.Columns.Count &&
                (_frame.Columns[index].Top == slot || _frame.Columns[index].Bottom == slot)) return;
            int target = _frame.Columns.FindIndex(c => c.Top == slot || c.Bottom == slot);
            ColumnCard.IsEnabled = target >= 0;
            _loadingColumn = true;
            try { ColumnPicker.SelectedIndex = target; }
            finally { _loadingColumn = false; }
            LoadColumn();
        }

        private void RefreshColumns()
        {
            var columns = _frame.Columns;
            ColumnCard.Visibility = columns.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (columns.Count == 0) return;
            var names = columns.Select((c, i) =>
            {
                string name = ItemOrderName(c.Top);
                if (c.Bottom >= 0 && c.Bottom != c.Top) name += " / " + ItemOrderName(c.Bottom);
                return $"第 {i + 1} 列  ·  {name}";
            }).ToArray();
            if (!(ColumnPicker.ItemsSource is string[] existing) || !existing.SequenceEqual(names))
            {
                int previous = ColumnPicker.SelectedIndex;
                _loadingColumn = true;
                try
                {
                    ColumnPicker.ItemsSource = names;
                    ColumnPicker.SelectedIndex = Math.Max(0, Math.Min(previous, names.Length - 1));
                }
                finally { _loadingColumn = false; }
            }
            FollowModuleColumn(EditedSlot);
            LoadColumn();
        }

        private void LoadColumn()
        {
            int index = ColumnPicker.SelectedIndex;
            if (_frame == null || index < 0 || index >= _frame.Columns.Count) return;
            var col = _frame.Columns[index];
            bool last = index == _frame.Columns.Count - 1;
            _columns.TryGetValue(index + 1, out var saved);
            int width = saved?.Width ?? 0;
            _loadingColumn = true;
            try
            {
                // The left stop always means tightest. A temporarily wider GPU mode
                // must not overwrite the saved width when only the gap is edited.
                ColumnWidthSlider.Maximum = Math.Max(200, col.Minimum);
                ColumnWidthSlider.Minimum = col.Minimum;
                ColumnWidthSlider.Value = width == 0 ? col.Width : Math.Max(width, col.Minimum);
                AutoColumnWidth.IsEnabled = width > 0;
                ColumnGapSlider.Value = saved?.Gap ?? 0;
                ColumnGapSlider.IsEnabled = !last;
                ResetColumn.IsEnabled = saved != null;
                ColumnWidthText.Text = width == 0 ? "自动" : $"{Math.Max(width, col.Minimum)} DIP";
                ColumnGapText.Text = last ? "末列" : $"{saved?.Gap ?? 0} DIP";
                string note = width > 0 && width < col.Minimum
                    ? $"已保留原设定 {width} DIP，当前内容需要更宽的列。"
                    : "拖到最左侧可收紧此列。";
                DimensionHint.Text = $"实际 {col.Width} DIP  ·  最小 {col.Minimum} DIP。{note}";
            }
            finally { _loadingColumn = false; }
        }

        private void StoreColumn(int? requestedWidth)
        {
            int number = ColumnPicker.SelectedIndex + 1;
            if (!ColumnCard.IsEnabled || _loadingColumn || _frame == null || number <= 0 || number > _frame.Columns.Count) return;
            _columns.TryGetValue(number, out var previous);
            int width = requestedWidth ?? previous?.Width ?? 0;
            int gap = (int)ColumnGapSlider.Value;
            if (width == 0 && gap == 0) _columns.Remove(number);
            else _columns[number] = new ColumnPreference { Width = width, Gap = gap };
            LoadColumn();
            RefreshDraft();
        }
    }
}
