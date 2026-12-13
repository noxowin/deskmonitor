using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace deskmonitor
{
    // Each expanded section owns its input picker, panel channel and device controls.
    public sealed partial class InstalledPluginCard : UserControl
    {
        private readonly InstalledPlugin _plugin;
        private readonly Func<bool, PluginPreference> _preference;
        private readonly Action _save;
        private readonly Action<string> _report;
        private readonly PeripheralBatteryView _battery;
        private readonly PluginReadingsView _readings;
        private PluginSnapshot _snapshot = PluginSnapshot.Empty;
        internal string Id => _plugin.Manifest.Id;

        internal InstalledPluginCard(InstalledPlugin plugin, Func<bool, PluginPreference> preference,
            Action save, Action<string> report, BatteryPanelActions actions, Action<string, string, bool> changeVisibility)
        {
            _plugin = plugin;
            _preference = preference;
            _save = save;
            _report = report;
            InitializeComponent();
            Group.Header = plugin.Name;
            DescriptionText.Text = plugin.Manifest.Description ?? "";
            RemoveButton.Tag = plugin;
            var saved = preference(false);
            EnabledSwitch.IsOn = saved?.Enabled ?? plugin.SingleFile;
            AutomationProperties.SetName(EnabledSwitch, "启用" + plugin.Name);
            EnabledSwitch.Toggled += (_, __) =>
            {
                preference(true).Enabled = EnabledSwitch.IsOn;
                save();
                RefreshEnabled();
            };
            InputPanel.Visibility = plugin.Manifest.InputFileName == null ? Visibility.Collapsed : Visibility.Visible;
            InputLabel.Text = plugin.Manifest.InputFileLabel ?? "输入文件（可选）";
            UpdateInput();
            if (plugin.Manifest.BatteryPanel)
            {
                _battery = new PeripheralBatteryView();
                _battery.Attach(actions, changeVisibility);
                var settings = new PeripheralBatterySettingsView();
                settings.LoadOptions(saved?.Battery);
                settings.OptionsChanged += options =>
                {
                    var current = preference(true);
                    options.Devices = current.Battery?.Devices;
                    options.TaskbarStyle = current.Battery?.TaskbarStyle ?? BatteryTaskbarStyle.IconAndPercent;
                    current.Battery = options;
                    save();
                };
                Details.Children.Add(_battery);
                Details.Children.Add(settings);
            }
            else
            {
                _readings = new PluginReadingsView();
                _readings.RowVisibilityChanged += changeVisibility;
                Details.Children.Add(_readings);
            }
            RefreshEnabled();
        }

        internal void SetUpdate(OfficialReleases.Plugin remote)
        {
            UpdateButton.Tag = remote;
            UpdateButton.Visibility = remote != null && remote.Package.Version > Version.Parse(_plugin.Manifest.Version)
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RefreshEnabled()
        {
            OpenPlugin.SetPlugin(EnabledSwitch.IsOn ? _plugin : null);
            RefreshStatus(_snapshot);
        }

        internal void RefreshStatus(PluginSnapshot snapshot)
        {
            _snapshot = snapshot;
            bool enabled = EnabledSwitch.IsOn;
            var section = enabled ? snapshot.Sections.FirstOrDefault(item => item.Id == Id && item.Plugin.SameFile(_plugin)) : null;
            string status = !enabled ? "已停用" : section == null ? "等待读取…"
                : section.Status.Length > 0 ? section.Status : $"已读取 {section.Rows.Count} 项";
            string description = $"v{_plugin.Manifest.Version}  ·  {status}";
            if (!Equals(Group.Description, description)) Group.Description = description;
            PanelSettings.Refresh(enabled ? _plugin : null, section?.DevicePanel?.Settings);
            if (_battery != null)
            {
                _battery.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
                _battery.Refresh(section);
            }
            if (_readings != null)
            {
                _readings.Refresh(section);
                _readings.Visibility = section?.Rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void UpdateInput()
        {
            string path = _preference(false)?.InputFile;
            InputPathText.Text = path ?? "尚未选择";
            ClearInputButton.IsEnabled = path != null;
        }

        private void SetInput(string path)
        {
            _preference(true).InputFile = path;
            _save();
            UpdateInput();
            _report("");
        }

        private void ClearInput_Click(object sender, RoutedEventArgs e) => SetInput(null);

        private void ChooseInput_Click(object sender, RoutedEventArgs e)
        {
            string name = _plugin.Manifest.InputFileName;
            if (name == null) return;
            var picker = new OpenFileDialog { FileName = name, Filter = $"{name}|{name}", CheckFileExists = true };
            if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
            if (!string.Equals(System.IO.Path.GetFileName(picker.FileName), name, StringComparison.OrdinalIgnoreCase))
            {
                _report($"请选择 {name}。");
                return;
            }
            SetInput(picker.FileName);
        }
    }
}
