using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace deskmonitor
{
    public partial class PeripheralBatterySettingsView : UserControl
    {
        private bool _loading = true;
        internal event Action<PeripheralBatteryOptions> OptionsChanged;

        public PeripheralBatterySettingsView() => InitializeComponent();

        internal void LoadOptions(PeripheralBatteryOptions options)
        {
            options = options ?? new PeripheralBatteryOptions();
            _loading = true;
            HistorySwitch.IsOn = options.RecordHistory;
            LevelSwitch.IsOn = options.ShowLevelBar;
            TaskbarStyleBox.SelectedValue = options.TaskbarStyle;
            if (TaskbarStyleBox.SelectedIndex < 0) TaskbarStyleBox.SelectedIndex = 0;
            LowSwitch.IsOn = options.LowBattery;
            RepeatSwitch.IsOn = options.RepeatLowBattery;
            FullSwitch.IsOn = options.FullBattery;
            EndOfDaySwitch.IsOn = options.WarnBeforeEndOfDay;
            SetChoice(IntervalBox, options.IntervalSeconds, 30);
            SetChoice(LowThresholdBox, options.LowThreshold, 15);
            SetChoice(ChargeTargetBox, options.ChargeTarget, 0);
            UpdateAvailability();
            _loading = false;
        }

        private static void SetChoice(ComboBox box, int value, int fallback)
        {
            box.SelectedValue = value.ToString(CultureInfo.InvariantCulture);
            if (box.SelectedIndex < 0) box.SelectedValue = fallback.ToString(CultureInfo.InvariantCulture);
        }

        private static int Choice(ComboBox box, int fallback) =>
            int.TryParse(box.SelectedValue as string, out int value) ? value : fallback;

        private void UpdateAvailability()
        {
            LowThresholdBox.IsEnabled = RepeatSwitch.IsEnabled = LowSwitch.IsOn;
            EndOfDaySwitch.IsEnabled = HistorySwitch.IsOn;
        }

        private void Switch_Changed(object sender, RoutedEventArgs args) => Save();
        private void Choice_Changed(object sender, SelectionChangedEventArgs args) => Save();

        private void Save()
        {
            if (_loading) return;
            UpdateAvailability();
            OptionsChanged?.Invoke(new PeripheralBatteryOptions
            {
                RecordHistory = HistorySwitch.IsOn,
                ShowLevelBar = LevelSwitch.IsOn,
                TaskbarStyle = TaskbarStyleBox.SelectedValue is BatteryTaskbarStyle style ? style : BatteryTaskbarStyle.IconAndPercent,
                LowBattery = LowSwitch.IsOn,
                LowThreshold = Choice(LowThresholdBox, 15),
                RepeatLowBattery = RepeatSwitch.IsOn,
                ChargeTarget = Choice(ChargeTargetBox, 0),
                FullBattery = FullSwitch.IsOn,
                WarnBeforeEndOfDay = EndOfDaySwitch.IsOn,
                IntervalSeconds = Choice(IntervalBox, 30),
            });
        }
    }
}
