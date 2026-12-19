using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;

namespace deskmonitor
{
    public partial class SettingsWindow
    {
        private readonly BarHistory _history = new();
        private readonly HashSet<int> _selected = new();
        private List<BarProfile> _profiles;
        private object _sliderGesture;
        private static readonly string[] Presets = { "标准", "紧凑", "纯图标" };

        internal bool CanDiscardLayout() => !_dirty ||
            MessageBox.Show(this, "放弃尚未应用的状态栏更改？选择“否”可继续编辑。", "DeskMonitor",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

        private void ResetHistory()
        {
            _draft = null;
            _history.Clear();
        }

        private void ConfigurePersonalization(List<BarProfile> saved)
        {
            _profiles = saved?.Where(p => !string.IsNullOrWhiteSpace(p?.Name)).ToList();
            AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, e) => _sliderGesture = e.OriginalSource), true);
            AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, __) =>
            {
                _sliderGesture = null;
                _history.EndGesture();
            }), true);
            void Step(bool redo)
            {
                var value = _history.Step(_draft, redo);
                _draft = null;
                RestoreDraft(value);
            }
            UndoStep.Click += (_, __) => Step(false);
            RedoStep.Click += (_, __) => Step(true);
            StressMode.Click += (_, __) => RefreshDraft();
            UpdateProfiles();
            LoadProfile.Click += (_, __) =>
            {
                int index = ProfileList.SelectedIndex;
                if (index < 0) return;
                var profile = index >= Presets.Length ? _profiles[index - Presets.Length] :
                    new BarProfile { Compact = index != 0, Separators = index == 0 };
                if (index == 2)
                {
                    profile.Modules = new();
                    foreach (int slot in _defaultItemOrder)
                    {
                        string key = _keyFor(slot);
                        if (key != null) profile.Modules[key] = slot < 5 ? new ModulePreference { IconOnly = true }
                            : new ModulePreference { PluginStyle = "Icon" };
                    }
                }
                var draft = profile.Restore(_defaultItemOrder.ToArray(), _keyFor, CurrentSamplingMask());
                draft.Profiles = _profiles;
                RestoreDraft(draft);
            };
            ProfileList.SelectionChanged += (_, __) => RemoveProfile.IsEnabled = ProfileList.SelectedIndex >= Presets.Length;
            SaveProfile.Click += (_, __) =>
            {
                string name = ProfileName.Text.Trim();
                if (name.Length == 0 || ProfileList.Items.Cast<string>().Contains(name, StringComparer.OrdinalIgnoreCase))
                { DraftStatus.Text = "请填写不重复的名称"; return; }
                _profiles = new List<BarProfile>(_profiles ?? new()) { BarProfile.Capture(name, MakeDraft(), _keyFor) };
                ProfileName.Clear();
                UpdateProfiles(name);
                RefreshDraft();
            };
            RemoveProfile.Click += (_, __) =>
            {
                int i = ProfileList.SelectedIndex - Presets.Length;
                if (i < 0 || _profiles == null) return;
                _profiles = _profiles.Where((_, n) => n != i).ToList();
                if (_profiles.Count == 0) _profiles = null;
                UpdateProfiles();
                RefreshDraft();
            };
            BatchCopy.Click += (_, __) =>
            {
                if (EditedSlot < 0) return;
                var source = ReadModule(EditedSlot);
                foreach (int slot in _selected.Where(i => i != EditedSlot && CurrentItemOrder().Contains(i)))
                {
                    var target = ReadModule(slot);
                    var before = target.Copy();
                    target.Sync(source, BatchFont.IsChecked == true, BatchSize.IsChecked == true,
                        BatchIcon.IsChecked == true, BatchColor.IsChecked == true);
                    if (!before.SameAs(target)) _modules[_keyFor(slot)] = target;
                }
                RefreshDraft();
            };
            OfflineChoice.Click += (_, __) =>
            {
                var option = ReadModule(EditedSlot);
                option.KeepOffline = OfflineChoice.IsChecked == true ? true : (bool?)null;
                StoreModule(EditedSlot, option);
            };
            OnlyIcon.Click += (_, __) =>
            {
                var option = ReadModule(EditedSlot);
                option.IconOnly = OnlyIcon.IsChecked == true ? true : (bool?)null;
                StoreModule(EditedSlot, option);
            };
            SetInk.Click += (_, __) => StoreInk();
        }

        private void UpdateProfiles(string name = null)
        {
            name ??= ProfileList.SelectedItem as string;
            var names = Presets.Concat((_profiles ?? new()).Select(p => p.Name)).ToArray();
            ProfileList.ItemsSource = names;
            ProfileList.SelectedIndex = Math.Max(0, Array.IndexOf(names, name));
            RemoveProfile.IsEnabled = ProfileList.SelectedIndex >= Presets.Length;
        }

        private void UpdateSelection()
        {
            if (EditedSlot < 0) return;
            _selected.RemoveWhere(i => i == EditedSlot || !_itemOrderItems.Any(m => m.Slot == i));
            BatchCopy.IsEnabled = _selected.Count > 0;
            BatchHelp.Text = _selected.Count == 0 ? "先点选样式来源，再按住 Ctrl 点击其他预览项。" :
                $"将 {ItemOrderName(EditedSlot)} 的勾选属性复制给另外 {_selected.Count} 项。";
            PaintSelection();
        }

        private void LoadPersonalization(int slot, ModulePreference option)
        {
            UpdateSelection();
            OfflineCard.Visibility = PluginDisplayOrder.IsItem(_keyFor(slot)) ? Visibility.Visible : Visibility.Collapsed;
            OfflineChoice.IsChecked = option.KeepOffline == true;
            OnlyIcon.Visibility = slot < 5 ? Visibility.Visible : Visibility.Collapsed;
            OnlyIcon.IsChecked = option.IconOnly == true;
            NormalInk.Text = option.Color ?? "";
            AlertInk.Text = option.AlertColor ?? "";
            RuleUnit.Text = slot == 4 ? "MiB/s · 上传和下载分别判断" : "%";
            RuleRow.Visibility = slot < 5 || PluginColorRing.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
            HeatRow.Visibility = slot == 3 ? Visibility.Visible : Visibility.Collapsed;
            Direction.SelectedIndex = option.Below == true ? 1 : 0;
            HeatDirection.SelectedIndex = option.HeatBelow == true ? 1 : 0;
            LimitValue.Text = option.Threshold?.ToString(CultureInfo.InvariantCulture) ?? "";
            HeatValue.Text = option.HeatThreshold?.ToString(CultureInfo.InvariantCulture) ?? "";
        }

        private void StoreInk()
        {
            if (EditedSlot < 0) return;
            string Ink(string text)
            {
                string color = text.Trim().ToUpperInvariant();
                if (color.Length == 0) return null;
                if (!ModuleStyle.ParseColor(color).HasValue) throw new FormatException();
                return color;
            }
            double? Limit(string text)
            {
                if (string.IsNullOrWhiteSpace(text)) return null;
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
                    || double.IsNaN(n) || double.IsInfinity(n)) throw new FormatException();
                return n;
            }
            try
            {
                var p = ReadModule(EditedSlot);
                p.Color = Ink(NormalInk.Text);
                p.AlertColor = Ink(AlertInk.Text);
                p.Threshold = Limit(LimitValue.Text);
                p.HeatThreshold = Limit(HeatValue.Text);
                p.Below = p.Threshold.HasValue && Direction.SelectedIndex == 1 ? true : (bool?)null;
                p.HeatBelow = p.HeatThreshold.HasValue && HeatDirection.SelectedIndex == 1 ? true : (bool?)null;
                StoreModule(EditedSlot, p);
            }
            catch (FormatException) { DraftStatus.Text = "请检查颜色和数值"; }
        }
    }
}
