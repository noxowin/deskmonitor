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
        private readonly PluginGroup _group;
        private readonly PluginLifecycle _lifecycle;
        private readonly Func<bool, PluginPreference> _preference;
        private readonly Action _save;
        private readonly Action<string> _report;
        private readonly PeripheralBatteryView _battery;
        private readonly PluginReadingsView _readings;
        private PluginSnapshot _snapshot = PluginSnapshot.Empty;
        internal string Id => _plugin.Manifest.Id;

        internal InstalledPluginCard(PluginGroup group, PluginLifecycle lifecycle, Func<bool, PluginPreference> preference,
            Action save, Action<string> report, BatteryPanelActions actions, Action<string, string, bool> changeVisibility)
        {
            _group = group;
            _lifecycle = lifecycle;
            var plugin = group.Display;
            _plugin = plugin;
            _preference = preference;
            _save = save;
            _report = report;
            InitializeComponent();
            Group.Header = plugin.Name;
            DescriptionText.Text = plugin.Manifest.Description ?? "";
            RemoveButton.Tag = plugin;
            var saved = preference(false);
            DiscoveryChoice.Visibility = ActivityMode.Visibility =
                plugin.Manifest.DevicePanel ? Visibility.Visible : Visibility.Collapsed;
            ExplorerChoice.Visibility = plugin.SupportsFileShare ? Visibility.Visible : Visibility.Collapsed;
            StatusMode.SelectedIndex = saved?.StatusMode == "Hidden" ? 1 : saved?.StatusMode == "Activity" ? 2 : 0;
            TrayChoice.IsChecked = saved?.Tray == true;
            ShortcutChoice.IsChecked = saved?.Shortcut == true;
            DiscoveryChoice.IsChecked = saved?.AutoDiscover == true;
            ExplorerChoice.IsChecked = plugin.SupportsFileShare && saved?.Explorer == true;
            StatusMode.SelectionChanged += (_, __) =>
            {
                preference(true).StatusMode = StatusMode.SelectedIndex switch { 1 => "Hidden", 2 => "Activity", _ => null };
                save();
            };
            void Bind(CheckBox box, Action<PluginPreference, bool?> set)
            {
                box.Click += (_, __) =>
                {
                    set(preference(true), box.IsChecked == true ? true : (bool?)null);
                    save();
                };
            }
            Bind(TrayChoice, (p, on) => p.Tray = on);
            Bind(ShortcutChoice, (p, on) => p.Shortcut = on);
            Bind(DiscoveryChoice, (p, on) => p.AutoDiscover = on);
            if (plugin.SupportsFileShare) Bind(ExplorerChoice, (p, on) => p.Explorer = on);
            EnabledSwitch.IsEnabled = group.Selected != null;
            EnabledSwitch.IsOn = group.Selected != null && (saved?.Enabled ?? plugin.SingleFile);
            AutomationProperties.SetName(EnabledSwitch, "启用" + plugin.Name);
            EnabledSwitch.Toggled += (_, __) =>
            {
                if (!EnabledSwitch.IsOn && !PluginManagerView.ConfirmStop(this, plugin))
                {
                    EnabledSwitch.IsOn = true;
                    return;
                }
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

        internal void ShowVersions(Action<InstalledPlugin> select, Action<InstalledPlugin[]> remove)
        {
            bool multiple = _group.Files.Length > 1;
            RetryButton.Visibility = _lifecycle.Failed(Id) ? Visibility.Visible : Visibility.Collapsed;
            RetryButton.Click += (_, __) => _lifecycle.Retry(_plugin);
            AutomaticButton.Visibility = _group.IsPinned ? Visibility.Visible : Visibility.Collapsed;
            AutomaticButton.Click += (_, __) => select(null);
            CleanButton.Visibility = multiple && _group.Selected != null ? Visibility.Visible : Visibility.Collapsed;
            CleanButton.Click += (_, __) => remove(_group.Files.Where(p => p != _plugin).ToArray());
            if (multiple) RemoveButton.Content = "移除全部版本…";
            foreach (var file in _group.Files)
            {
                bool selected = file == _group.Selected;
                string label = file == _group.Pending ? "传输结束后切换" :
                    selected ? (_group.Pending != null ? "正在使用" : _group.IsPinned ? "已指定" : "自动选择") :
                    file.Incompatible != null ? "不兼容" : file.Version == _plugin.Version ? "同版本副本" : "未选用";
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var buttons = new StackPanel { Orientation = Orientation.Horizontal };
                DockPanel.SetDock(buttons, Dock.Right);
                row.Children.Add(buttons);
                void AddButton(string text, Action click)
                {
                    var button = new Button { Content = text, Margin = new Thickness(6, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center };
                    AutomationProperties.SetName(button, text + " " + file.FileName);
                    button.Click += (_, __) => click();
                    buttons.Children.Add(button);
                }
                if (multiple && !selected && file.Incompatible == null) AddButton("切换", () => select(file));
                if (multiple) AddButton("移除此项", () => remove(new[] { file }));
                var info = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                    Text = $"v{file.Manifest.Version}  ·  {label}  ·  {file.FileName}" +
                           (file.Incompatible == null ? "" : Environment.NewLine + file.Incompatible) };
                info.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
                row.Children.Add(info);
                Versions.Children.Add(row);
            }
        }

        internal void SetUpdate(OfficialReleases.Plugin remote)
        {
            UpdateButton.Tag = remote;
            UpdateButton.Visibility = remote != null && (_group.Automatic == null || remote.Package.Version > _group.Automatic.Version)
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RefreshEnabled()
        {
            RefreshStatus(_snapshot);
        }

        internal void RefreshStatus(PluginSnapshot snapshot)
        {
            _snapshot = snapshot;
            bool enabled = EnabledSwitch.IsOn && _lifecycle.IsRunning(_plugin);
            OpenPlugin.SetPlugin(enabled ? _plugin : null);
            var section = enabled ? snapshot.Sections.FirstOrDefault(item => !item.Retired && item.Id == Id && item.Plugin.SameFile(_plugin)) : null;
            string status = _lifecycle.Status(Id) ?? (_group.Selected == null ? "无兼容版本" :
                !EnabledSwitch.IsOn ? "已停用" : section == null ? "等待读取…"
                : section.Status.Length > 0 ? section.Status : $"已读取 {section.Rows.Count} 项");
            string description = $"v{_plugin.Manifest.Version}  ·  {status}" +
                (_group.Files.Length > 1 ? $"  ·  共 {_group.Files.Length} 份" : "");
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
