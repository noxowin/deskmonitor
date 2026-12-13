using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using iNKORE.UI.WPF.Modern.Controls;
using iNKORE.UI.WPF.Modern.Controls.Helpers;

namespace deskmonitor
{
    public partial class SettingsWindow
    {
        private MetricDisplay _metricDisplay = MetricDisplay.Default;
        private ToggleSwitch[] _samplingSwitches;

        internal void ConfigureMetricDisplay(MetricDisplay display)
        {
            _metricDisplay = display;
            _samplingSwitches = new[] { CpuSwitch, RamSwitch, DiskSwitch, GpuSwitch, NetSwitch };
            PathIcon Icon(int slot) => new PathIcon { Data = (slot == 4 ? MetricIcons.Network :
                MetricIcons.For(slot)).Layers[0].Shape };
            CpuGroup.HeaderIcon = Icon(0);
            RamGroup.HeaderIcon = Icon(1);
            DiskGroup.HeaderIcon = Icon(2);
            GpuGroup.HeaderIcon = Icon(3);
            NetGroup.HeaderIcon = Icon(4);
            for (int i = 0; i < _samplingSwitches.Length; i++)
                AutomationProperties.SetName(_samplingSwitches[i], "启用" + ItemOrderName(i));
            ModuleVisible.Toggled += (_, __) => EditMetric();
            ModuleLabel.SelectionChanged += (_, __) => EditMetric(true);
            ModuleText.TextChanged += (_, __) => EditMetric(true, false);
            ModuleDownText.TextChanged += (_, __) => EditMetric(true, true);
            RefreshMetricDisplay();
        }

        private int CurrentSamplingMask()
        {
            int mask = 0;
            for (int i = 0; i < _samplingSwitches.Length; i++)
                if (_samplingSwitches[i].IsOn) mask |= 1 << i;
            return mask;
        }

        // Keep both the running layout and pending layout reachable through the context menu.
        private void RefreshMetricDisplay()
        {
            int mask = CurrentSamplingMask();
            int pending = _metricDisplay.VisibleMask(mask);
            for (int i = 0; i < _samplingSwitches.Length; i++)
            {
                var toggle = _samplingSwitches[i];
                bool last = pending == (1 << i);
                toggle.IsEnabled = !last && _baseline?.Display.VisibleMask(mask) != (1 << i);
                toggle.ToolTip = last ? "请先显示另一个已启用的模块。" : toggle.IsEnabled ? null : "请先应用其他模块的显示更改。";
                System.Windows.Controls.ToolTipService.SetShowOnDisabled(toggle, true);
            }
            int slot = EditedSlot;
            if (slot < 0 || slot >= 5) return;
            ModuleVisible.IsEnabled = pending != (1 << slot);
            ModuleLabelCard.Description = !_samplingSwitches[slot].IsOn ? "在模块页启用后生效" :
                !ModuleVisible.IsEnabled ? "至少保留一个已启用且可见的模块" : "隐藏后仍会采样";
            UpdateEditorOptions();
        }

        private void LoadMetric(int slot)
        {
            if (slot >= 5) return;
            var labels = new List<string>();
            foreach (var style in new[] { MetricLabelStyle.Default, MetricLabelStyle.Chinese, MetricLabelStyle.English })
            {
                string title = style == MetricLabelStyle.Default ? "默认" : style == MetricLabelStyle.Chinese ? "中文" : "英文";
                string text = MetricDisplay.Preset(style, slot);
                if (slot == 4) text += " / " + MetricDisplay.Preset(style, slot, true);
                labels.Add(title + " · " + text);
            }
            if (slot != 4) labels.Add("图标");
            labels.Add("自定义文字");
            ModuleLabel.ItemsSource = labels;
            ModuleLabel.SelectedIndex = slot == 4 && _metricDisplay.Style(slot) == MetricLabelStyle.Custom
                ? 3 : (int)_metricDisplay.Style(slot);
            ModuleVisible.IsOn = (_metricDisplay.DisplayMask & (1 << slot)) != 0;
            ControlHelper.SetPlaceholderText(ModuleText, slot == 4 ? "上传" : "文字");
            ModuleText.Text = _metricDisplay.Custom(slot) ?? "";
            ModuleDownText.Text = slot == 4 ? _metricDisplay.Custom(4, true) ?? "" : "";
        }

        private void EditMetric(bool replaceMark = false, bool? download = null)
        {
            int slot = EditedSlot;
            if (_loadingModule || _restoring || slot < 0 || slot >= 5 || ModuleLabel.SelectedIndex < 0) return;
            if (replaceMark) ClearMetricMarks(slot, download);
            var options = _metricDisplay.ToSettings() ?? new Dictionary<string, MetricDisplayOption>();
            options[MetricDisplay.Keys[slot]] = new MetricDisplayOption
            {
                Hidden = !ModuleVisible.IsOn,
                Style = (slot == 4 && ModuleLabel.SelectedIndex == 3
                    ? MetricLabelStyle.Custom : (MetricLabelStyle)ModuleLabel.SelectedIndex).ToString(),
                Label = ModuleText.Text, DownloadLabel = ModuleDownText.Text
            };
            _metricDisplay = new MetricDisplay(options, CurrentSamplingMask());
            RefreshMetricDisplay();
            RefreshDraft();
        }
    }
}
