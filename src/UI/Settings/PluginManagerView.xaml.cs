using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace deskmonitor
{
    public sealed partial class PluginManagerView : UserControl
    {
        private readonly PluginCatalog _catalog;
        private readonly List<PluginPreference> _preferences;
        private readonly Action<string, string, bool> _changeRowVisibility;
        private readonly BatteryPanelActions _batteryActions;
        private PeripheralBatteryView _battery;
        private readonly Action _save;
        private PluginSnapshot _snapshot = PluginSnapshot.Empty;
        private bool _updating;
        private bool _busy;
        private bool _repositoryLoaded;
        private IReadOnlyList<OfficialReleases.Plugin> _official = Array.Empty<OfficialReleases.Plugin>();
        private IReadOnlyList<InstalledPlugin> _installed = Array.Empty<InstalledPlugin>();

        internal PluginManagerView(PluginCatalog catalog, List<PluginPreference> preferences, Action save,
            Action<string, string, bool> changeRowVisibility, BatteryPanelActions batteryActions)
        {
            _catalog = catalog;
            _preferences = preferences;
            _save = save;
            InitializeComponent();
            PivotNavButtonFix.Apply(PluginTabs);
            PluginReadings.RowVisibilityChanged += changeRowVisibility;
            _changeRowVisibility = changeRowVisibility;
            _batteryActions = batteryActions;
            BatterySettings.OptionsChanged += options =>
            {
                if (Selected?.Manifest.Id != PeripheralBatteryOptions.PluginId) return;
                var preference = Preference(Selected, true);
                options.Devices = preference.Battery?.Devices;
                preference.Battery = options;
                _save();
            };
            Reload();
        }

        private InstalledPlugin Selected => PluginList?.SelectedItem as InstalledPlugin;

        internal void ReloadCatalog() => Reload(Selected?.Manifest.Id);
        internal void ApplyTheme() => PivotNavButtonFix.Reapply(PluginTabs);

        private bool IsPluginEnabled(InstalledPlugin plugin) => Preference(plugin)?.Enabled ?? plugin.SingleFile;

        private PluginPreference Preference(InstalledPlugin plugin, bool create = false)
        {
            var saved = _preferences.Find(item => item?.Id == plugin.Manifest.Id);
            if (saved == null && create)
            {
                saved = new PluginPreference { Id = plugin.Manifest.Id, Enabled = IsPluginEnabled(plugin) };
                _preferences.Add(saved);
            }
            return saved;
        }

        private void Reload(string selected = null)
        {
            try
            {
                var plugins = _catalog.List();
                _installed = plugins;
                PluginList.ItemsSource = plugins;
                EmptyText.Visibility = plugins.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                InstalledPlugins.Visibility = plugins.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
                PluginList.Visibility = InstalledPlugins.Visibility;
                PluginList.SelectedItem = plugins.FirstOrDefault(plugin => plugin.Manifest.Id == selected)
                    ?? plugins.FirstOrDefault();
                ShowSelection();
                ShowRepository();
            }
            catch (Exception ex) { SetOperation(ex.Message); }
        }

        private void PluginList_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowSelection();

        private void ShowSelection()
        {
            var plugin = Selected;
            PluginInfo.Visibility = plugin == null ? Visibility.Collapsed : Visibility.Visible;
            OpenPlugin.SetPlugin(plugin != null && IsPluginEnabled(plugin) ? plugin : null);
            if (plugin == null)
            {
                PanelSettings.Refresh(null, null);
                PluginReadings.Refresh(null);
                return;
            }
            var saved = Preference(plugin);
            NameText.Text = plugin.Name;
            VersionText.Text = $"版本 {plugin.Manifest.Version}";
            DescriptionText.Text = plugin.Manifest.Description ?? "";
            _updating = true;
            EnabledSwitch.IsOn = IsPluginEnabled(plugin);
            _updating = false;
            InputPanel.Visibility = plugin.Manifest.InputFileName == null ? Visibility.Collapsed : Visibility.Visible;
            InputLabel.Text = plugin.Manifest.InputFileLabel ?? "输入文件（可选）";
            InputPathText.Text = saved?.InputFile ?? "尚未选择";
            ClearInputButton.IsEnabled = saved?.InputFile != null;
            bool isBattery = plugin.Manifest.Id == PeripheralBatteryOptions.PluginId;
            BatterySettings.Visibility = isBattery ? Visibility.Visible : Visibility.Collapsed;
            if (isBattery) BatterySettings.LoadOptions(saved?.Battery);
            var available = _official.FirstOrDefault(item => item.Id == plugin.Manifest.Id);
            SelectedUpdateButton.Tag = available;
            SelectedUpdateButton.Visibility = available != null && available.Package.Version > Version.Parse(plugin.Manifest.Version)
                ? Visibility.Visible : Visibility.Collapsed;
            RefreshStatus(_snapshot);
        }

        internal void RefreshStatus(PluginSnapshot snapshot)
        {
            _snapshot = snapshot;
            var plugin = Selected;
            if (plugin == null)
            {
                PanelSettings.Refresh(null, null);
                return;
            }
            bool enabled = IsPluginEnabled(plugin);
            var section = enabled ? snapshot.Sections.FirstOrDefault(item => item.Id == plugin.Manifest.Id
                && item.Plugin.SameFile(plugin)) : null;
            PanelSettings.Refresh(enabled ? plugin : null, section?.DevicePanel?.Settings);
            string status = !enabled ? "已停用"
                : section == null ? "等待读取…"
                : section.Status.Length > 0 ? section.Status : $"已读取 {section.Rows.Count} 项";
            if (StatusText.Text != status) StatusText.Text = status;
            bool showBattery = enabled && plugin.Manifest.Id == PeripheralBatteryOptions.PluginId;
            if (showBattery && _battery == null)
            {
                _battery = new PeripheralBatteryView();
                _battery.Attach(_batteryActions, _changeRowVisibility);
                BatteryReadings.Content = _battery;
            }
            BatteryReadings.Visibility = showBattery ? Visibility.Visible : Visibility.Collapsed;
            _battery?.Refresh(showBattery ? section : null);
            PluginReadings.Refresh(showBattery ? null : section);
            PluginReadings.Visibility = !showBattery && section?.Rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void Install_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var picker = new OpenFileDialog
            {
                Filter = "DeskMonitor 插件 (*.plugin;*.zip)|*.plugin;*.zip", CheckFileExists = true,
            };
            if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
            SetBusy(true);
            try
            {
                var plugin = await Task.Run(() => _catalog.Install(picker.FileName));
                Preference(plugin, true).Enabled = true;
                _save();
                Reload(plugin.Manifest.Id);
                SetOperation($"已安装 {plugin.Name}。");
            }
            catch (Exception ex) { SetOperation("安装失败：" + ex.Message); }
            finally { SetBusy(false); }
        }

        private async void PluginTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.Source, PluginTabs) || OfficialTab == null || PluginTabs.SelectedItem != OfficialTab || _repositoryLoaded) return;
            await RefreshRepository();
        }

        private async void RepositoryRefresh_Click(object sender, RoutedEventArgs e) => await RefreshRepository();

        private async Task RefreshRepository()
        {
            if (_busy) return;
            SetBusy(true);
            RepositoryStatus.Text = "正在读取官方仓库…";
            try
            {
                _official = await Task.Run(OfficialReleases.LatestPlugins);
                _repositoryLoaded = true;
                RepositoryStatus.Text = _official.Count == 0 ? "暂无可下载的官方插件。" : "";
                ShowRepository();
                ShowSelection();
            }
            catch (Exception ex)
            {
                Logger.Warn("读取官方插件仓库失败", ex);
                RepositoryStatus.Text = "读取官方仓库失败。请刷新重试。";
            }
            finally { SetBusy(false); }
        }

        private void ShowRepository()
        {
            OfficialList.ItemsSource = _official.Select(plugin => new RepositoryRow(plugin,
                _installed.FirstOrDefault(local => local.Manifest.Id == plugin.Id))).ToArray();
        }

        private async void OfficialInstall_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || !(sender is Button button) || !(button.Tag is OfficialReleases.Plugin remote)) return;
            var existing = _installed.FirstOrDefault(plugin => plugin.Manifest.Id == remote.Id);
            if (existing != null && Version.Parse(existing.Manifest.Version) >= remote.Package.Version) return;
            SetBusy(true);
            SetOperation($"正在下载并验证「{remote.Name}」…");
            try
            {
                var plugin = await Task.Run(() =>
                {
                    _catalog.EnsureRoot();
                    string download = Path.Combine(_catalog.Root, ".download-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        string hash = remote.Package.Download(download);
                        return _catalog.InstallOfficial(download, remote.Id, remote.Package.Version, hash);
                    }
                    finally
                    {
                        try { File.Delete(download); }
                        catch (IOException ex) { Logger.Warn("无法清理插件下载临时文件", ex); }
                        catch (UnauthorizedAccessException ex) { Logger.Warn("无法清理插件下载临时文件", ex); }
                    }
                });
                if (Preference(plugin) == null || existing == null)
                {
                    bool enabled = existing == null || IsPluginEnabled(existing);
                    Preference(plugin, true).Enabled = enabled;
                }
                _save();
                Reload(plugin.Manifest.Id);
                SetOperation($"已{(existing == null ? "安装" : "更新")}「{plugin.Name}」{plugin.Manifest.Version}。");
            }
            catch (Exception ex) { SetOperation("无法安装官方插件。" + Environment.NewLine + ex.Message); }
            finally { SetBusy(false); }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            InstallButton.IsEnabled = RemoveButton.IsEnabled = RepositoryRefresh.IsEnabled =
                SelectedUpdateButton.IsEnabled = OfficialList.IsEnabled = !busy;
        }

        private void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _catalog.EnsureRoot();
                Process.Start(new ProcessStartInfo(_catalog.Root)
                {
                    UseShellExecute = true,
                })?.Dispose();
            }
            catch (Exception ex) { SetOperation("无法打开插件目录：" + ex.Message); }
        }

        private void Enabled_Toggled(object sender, RoutedEventArgs e)
        {
            if (_updating || Selected == null) return;
            Preference(Selected, true).Enabled = EnabledSwitch.IsOn;
            _save();
            ShowSelection();
        }

        private void ChooseInput_Click(object sender, RoutedEventArgs e)
        {
            var plugin = Selected;
            string name = plugin?.Manifest.InputFileName;
            if (name == null) return;
            var picker = new OpenFileDialog { FileName = name, Filter = $"{name}|{name}", CheckFileExists = true };
            if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
            if (!string.Equals(Path.GetFileName(picker.FileName), name, StringComparison.OrdinalIgnoreCase))
            {
                SetOperation($"请选择 {name}。");
                return;
            }
            Preference(plugin, true).InputFile = picker.FileName;
            _save();
            SetOperation("");
            ShowSelection();
        }

        private void ClearInput_Click(object sender, RoutedEventArgs e)
        {
            if (Selected == null) return;
            Preference(Selected, true).InputFile = null;
            _save();
            ShowSelection();
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var plugin = (sender as Button)?.Tag as InstalledPlugin ?? Selected;
            if (plugin == null || MessageBox.Show(Window.GetWindow(this), $"要移除「{plugin.Name}」吗？", "移除插件",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try
            {
                _catalog.Remove(plugin);
                _preferences.RemoveAll(item => item?.Id == plugin.Manifest.Id);
                if (_catalog.List().Any(installed => installed.Manifest.Id == plugin.Manifest.Id))
                    Preference(plugin, true).Enabled = false;
                _save();
                Reload(Selected?.Manifest.Id);
                SetOperation($"已移除 {plugin.Name}。");
            }
            catch (Exception ex) { SetOperation("移除失败：" + ex.Message); }
        }

        private void SetOperation(string text)
        {
            OperationText.Text = text;
            OperationText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private sealed class RepositoryRow
        {
            public RepositoryRow(OfficialReleases.Plugin plugin, InstalledPlugin installed)
            {
                Plugin = plugin;
                Installed = installed;
            }

            public OfficialReleases.Plugin Plugin { get; }
            public InstalledPlugin Installed { get; }
            public string Name => Installed?.Name ?? Plugin.Name;
            public string Description => Plugin.Description;
            public string VersionText => Installed == null ? $"可安装 {Plugin.Package.Version}"
                : $"已安装 {Installed.Manifest.Version} · 仓库版本 {Plugin.Package.Version}";
            public string ActionText => Installed == null ? "安装" : "更新";
            public Visibility RemoveVisibility => Installed == null ? Visibility.Collapsed : Visibility.Visible;
            public Visibility InstallVisibility => Installed == null || Version.Parse(Installed.Manifest.Version) < Plugin.Package.Version
                ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
