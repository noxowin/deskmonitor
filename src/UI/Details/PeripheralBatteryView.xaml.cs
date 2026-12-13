using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace deskmonitor
{
    internal sealed class BatteryPanelActions
    {
        public Action<string> Refresh { get; set; }
        public Action<string, string[]> Reorder { get; set; }
        public Action<string, string, BatteryDevicePreference> SetDevice { get; set; }
        public Action<string, string> ClearHistory { get; set; }
    }

    public partial class PeripheralBatteryView : UserControl
    {
        private readonly ChartTipHost _tip = new ChartTipHost();
        private PluginSection _section;
        private PluginSection _pendingSection;
        private bool _hasPendingSection;
        private bool _refreshing;
        private bool _flyout;
        private bool _showOptions;
        private string _fixedDeviceId;
        private string _deviceId;
        private string _savedAlias;
        private int _savedThreshold;
        private bool _confirmClear;
        private Action<string, string, bool> _changeVisibility;
        private BatteryPanelActions _actions;

        public PeripheralBatteryView()
        {
            InitializeComponent();
            _tip.Attach(HistoryChart, HistoryChart.FindPoint, HistoryTip, HistoryTipText, HistoryChart.FormatPoint);
            UpdateSelection();
        }

        internal void Attach(BatteryPanelActions actions, Action<string, string, bool> changeVisibility)
        {
            _actions = actions;
            _changeVisibility = changeVisibility;
        }

        internal string FixedDeviceName { get; private set; }

        internal void ConfigureFlyout(string deviceId)
        {
            _flyout = true;
            _fixedDeviceId = deviceId;
            // SettingsExpander applies a SettingsCard style to each item. Move only
            // the card's content into the compact flyout before the view is loaded.
            var editor = DeviceOptionsCard.Content;
            DeviceOptionsCard.Content = null;
            FlyoutEditor.Content = editor;
            UpdateSelection();
        }

        internal void Refresh(PluginSection section)
        {
            if (ReferenceEquals(_section, section)) return;
            // Replacing ItemsSource closes or reselects items while the user is choosing a device.
            if (Devices.IsDropDownOpen)
            {
                _pendingSection = section;
                _hasPendingSection = true;
                return;
            }
            string selected = _fixedDeviceId ?? (Devices.SelectedItem as PluginRow)?.Id;
            _section = section;
            _refreshing = true;
            Devices.ItemsSource = section?.DetailRows;
            Devices.SelectedItem = section?.DetailRows.FirstOrDefault(row => string.Equals(row.Id, selected, StringComparison.OrdinalIgnoreCase))
                ?? (_fixedDeviceId == null ? section?.DetailRows.FirstOrDefault() : null);
            _refreshing = false;
            UpdateSelection();
        }

        private void DeviceMenu_Closed(object sender, EventArgs e)
        {
            if (!_hasPendingSection) return;
            var section = _pendingSection;
            _pendingSection = null;
            _hasPendingSection = false;
            Refresh(section);
        }

        internal void ApplyTheme() => HistoryChart.InvalidateVisual();

        private void Device_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_refreshing) UpdateSelection();
        }

        private void Range_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (HistoryChart != null && !_refreshing) UpdateSelection();
        }

        private void UpdateSelection()
        {
            if (DeviceOptions == null) return;
            var row = Devices.SelectedItem as PluginRow;
            bool hasDevice = row != null;
            bool offline = row?.IsHistoryOnly == true;
            if (_fixedDeviceId != null && hasDevice) FixedDeviceName = row.Label;
            Devices.Visibility = _fixedDeviceId == null && Devices.HasItems ? Visibility.Visible : Visibility.Collapsed;
            MissingDevice.Visibility = _fixedDeviceId != null && !hasDevice ? Visibility.Visible : Visibility.Collapsed;
            Summary.Visibility = hasDevice ? Visibility.Visible : Visibility.Collapsed;
            ShowSelected.IsEnabled = row?.OnTaskbar == true && row.Id.Length > 0;
            ShowSelected.IsChecked = hasDevice && _section.IsShown(row);
            MoveUp.IsEnabled = row?.Id.Length > 0 && !offline && Devices.SelectedIndex > 0;
            MoveDown.IsEnabled = row?.Id.Length > 0 && !offline && Devices.SelectedIndex < _section.Rows.Count - 1;
            UpdatePanelMode(row);
            if (!hasDevice)
            {
                HistoryPanel.Visibility = Visibility.Collapsed;
                return;
            }
            var report = _section.BatteryReport;
            var options = _section.BatteryOptions;
            LoadDeviceOptions(row.Id, options.Device(row.Id));
            DeviceName.Text = row.Label;
            DeviceName.Visibility = _fixedDeviceId == null ? Visibility.Visible : Visibility.Collapsed;
            DeviceValue.Text = row.Value;
            DeviceState.Text = row.Detail;
            LevelBar.Visibility = options.ShowLevelBar && row.BatteryPercent.HasValue ? Visibility.Visible : Visibility.Collapsed;
            LevelBar.Value = row.BatteryPercent ?? 0;
            LevelBar.SetResourceReference(ForegroundProperty, row.IsStale ? "TextFillColorSecondaryBrush"
                : row.IsCharging ? "AccentFillColorDefaultBrush" : row.BatteryPercent <= options.LowThreshold
                    ? "SystemFillColorCriticalBrush" : "SystemFillColorSuccessBrush");
            var now = report?.SampledUtc ?? DateTime.UtcNow;
            var points = report != null && report.History.TryGetValue(row.Id, out var saved) ? saved : Array.Empty<BatteryPoint>();
            LatestReading.Text = row.BatteryPercent.HasValue && !row.IsStale && report != null
                ? $"最近读取 {now.ToLocalTime():HH:mm:ss}" : "";
            if (offline && points.Length > 0)
                LatestReading.Text = $"上次读数 {points[points.Length - 1].Utc.ToLocalTime():M/d HH:mm}";
            if (report != null && report.Estimates.TryGetValue(row.Id, out var estimate))
                LatestReading.Text += $" · 预计剩余 {estimate.TotalHours:0.#} 小时";
            LatestReading.Visibility = LatestReading.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            HistoryPanel.Visibility = options.RecordHistory ? Visibility.Visible : Visibility.Collapsed;
            if (!options.RecordHistory) return;
            int days = TimeRange.SelectedIndex == 2 ? 30 : TimeRange.SelectedIndex == 1 ? 7 : 1;
            var duration = TimeSpan.FromDays(days);
            var history = points.Where(point => point.Utc <= now && now - point.Utc <= duration).ToArray();
            bool hasHistory = history.Length > 0;
            HistoryChart.SetHistory(history, now, duration);
            HistoryChart.Visibility = HistoryLabels.Visibility = hasHistory ? Visibility.Visible : Visibility.Collapsed;
            EmptyHistory.Visibility = hasHistory ? Visibility.Collapsed : Visibility.Visible;
            RangeStartText.Text = days == 1 ? "24 小时前" : $"{days} 天前";
            HistoryStats.Text = hasHistory ? $"最低 {history.Min(point => point.Percent)}% · 最高 {history.Max(point => point.Percent)}% · {history.Length} 次记录" : "";
            HistoryStats.Visibility = hasHistory ? Visibility.Visible : Visibility.Collapsed;
            _tip.Refresh();
        }

        private void UpdatePanelMode(PluginRow row)
        {
            bool canEdit = row?.Id.Length > 0;
            _showOptions = canEdit && _showOptions;
            OptionsButton.Visibility = _flyout && canEdit ? Visibility.Visible : Visibility.Collapsed;
            OptionsButton.Content = _showOptions ? "返回概览" : "设备选项";
            Overview.Visibility = _showOptions ? Visibility.Collapsed : Visibility.Visible;
            DeviceActions.Visibility = row != null && !row.IsHistoryOnly && (!_flyout || _showOptions)
                ? Visibility.Visible : Visibility.Collapsed;
            DeviceOptions.Visibility = !_flyout && canEdit ? Visibility.Visible : Visibility.Collapsed;
            FlyoutEditor.Visibility = _showOptions ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ToggleOptions_Click(object sender, RoutedEventArgs e)
        {
            _showOptions = !_showOptions;
            _confirmClear = false;
            ClearHistoryButton.Content = "清除历史";
            UpdatePanelMode(Devices.SelectedItem as PluginRow);
        }

        private void LoadDeviceOptions(string id, BatteryDevicePreference preference)
        {
            string alias = preference?.Alias ?? "";
            int threshold = preference?.LowThreshold ?? 0;
            if (id == _deviceId && alias == _savedAlias && threshold == _savedThreshold) return;
            _confirmClear = false;
            ClearHistoryButton.Content = "清除历史";
            _deviceId = id;
            _savedAlias = alias;
            _savedThreshold = threshold;
            AliasBox.Text = alias;
            DeviceThreshold.SelectedValue = threshold.ToString(CultureInfo.InvariantCulture);
            if (DeviceThreshold.SelectedIndex < 0) DeviceThreshold.SelectedIndex = 0;
        }

        private void ClearHistory_Click(object sender, RoutedEventArgs e)
        {
            if (_section == null || !(Devices.SelectedItem is PluginRow row) || row.Id.Length == 0) return;
            _confirmClear = !_confirmClear;
            ClearHistoryButton.Content = _confirmClear ? "确认清除" : "清除历史";
            if (!_confirmClear) _actions?.ClearHistory?.Invoke(_section.Id, row.Id);
        }

        private void SaveDevice_Click(object sender, RoutedEventArgs e)
        {
            if (_section == null || !(Devices.SelectedItem is PluginRow row) || row.Id.Length == 0) return;
            _actions?.SetDevice?.Invoke(_section.Id, row.Id, new BatteryDevicePreference
            {
                Alias = PluginRow.SingleLine(AliasBox.Text, 60),
                LowThreshold = int.TryParse(DeviceThreshold.SelectedValue as string, out int threshold) ? threshold : 0,
            });
        }

        private void ShowSelected_Click(object sender, RoutedEventArgs e)
        {
            if (_section != null && Devices.SelectedItem is PluginRow row)
                _changeVisibility?.Invoke(_section.Id, row.Id, ShowSelected.IsChecked == true);
        }

        private void Move_Click(object sender, RoutedEventArgs e)
        {
            if (_section == null || !(sender is Button button) || !int.TryParse(button.Tag as string, out int step)) return;
            int index = Devices.SelectedIndex, next = index + step;
            var order = _section.Rows.Select(row => row.Id).ToArray();
            if (index < 0 || index >= order.Length || next < 0 || next >= order.Length
                || order[index].Length == 0 || order[next].Length == 0) return;
            (order[index], order[next]) = (order[next], order[index]);
            _actions?.Reorder?.Invoke(_section.Id, order.Where(id => id.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        }

        private void Refresh_Click(object sender, RoutedEventArgs e) { if (_section != null) _actions?.Refresh?.Invoke(_section.Id); }
    }
}
