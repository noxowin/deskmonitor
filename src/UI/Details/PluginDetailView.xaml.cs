using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace deskmonitor
{
    public sealed partial class PluginDetailView : UserControl, IDetailView
    {
        private readonly OverlayDetailTarget _target;
        private readonly Action<string, string, bool> _changeVisibility;
        private readonly BatteryPanelActions _batteryActions;
        private PeripheralBatteryView _battery;
        private PluginSection _previous;
        private bool _hasSnapshot;

        internal PluginDetailView(OverlayDetailTarget target, Action<string, string, bool> changeVisibility, BatteryPanelActions batteryActions)
        {
            _target = target;
            _changeVisibility = changeVisibility;
            _batteryActions = batteryActions;
            InitializeComponent();
            Readings.RowVisibilityChanged += changeVisibility;
        }
        public ContentControl PinSlot => PinSlotHost;
        internal string DisplayTitle => TitleText.Text;
        public void ApplyTheme(bool dark) => _battery?.ApplyTheme();

        void IDetailView.Refresh(SystemSnapshot snapshot)
        {
            var section = snapshot.Plugins.SectionFor(_target.Slot);
            if (section?.Retired == true) section = null;
            if (_hasSnapshot && ReferenceEquals(section, _previous)) return;
            _hasSnapshot = true;
            _previous = section;
            bool devices = section?.Plugin.Manifest.DevicePanel == true;
            OpenPlugin.SetPlugin(devices ? null : section?.Plugin);
            PanelSettings.SetPlugin(devices ? section.Plugin : null);
            DevicePanel.Refresh(section);
            if (section?.BatteryOptions != null || (_battery != null && section == null))
            {
                if (_battery == null)
                {
                    _battery = new PeripheralBatteryView();
                    _battery.Attach(_batteryActions, _changeVisibility);
                    _battery.ConfigureFlyout(_target.ItemId);
                    BatteryHost.Content = _battery;
                }
                ReadingsScroll.Visibility = Visibility.Collapsed;
                BatteryHost.Visibility = Visibility.Visible;
                _battery.Refresh(section);
                TitleText.Text = _battery.FixedDeviceName ?? section?.Name ?? "外设电量";
            }
            else
            {
                BatteryHost.Visibility = Visibility.Collapsed;
                ReadingsScroll.Visibility = devices ? Visibility.Collapsed : Visibility.Visible;
                Readings.Refresh(devices ? null : section, _target.ItemId);
                if (section != null) TitleText.Text = section.Name;
            }
            string status = section?.Status;
            if (!devices && _battery == null && _target.ItemId != null
                && section?.Rows.Any(row => StringComparer.OrdinalIgnoreCase.Equals(row.Id, _target.ItemId)) != true)
                status = "当前显示项暂不可用";
            if (string.IsNullOrEmpty(status) && _target.ItemId == null && (section?.DetailRows.Count ?? 0) == 0) status = "暂无数据";
            StatusText.Text = status;
            StatusText.Visibility = devices || string.IsNullOrEmpty(status) ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
