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
        private readonly Action _save;
        private PluginSnapshot _snapshot = PluginSnapshot.Empty;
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
            _changeRowVisibility = changeRowVisibility;
            _batteryActions = batteryActions;
            Reload();
        }

        internal void ReloadCatalog() => Reload();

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

        private void Reload()
        {
            try
            {
                _installed = _catalog.List();
                var expanded = new HashSet<string>(PluginCards.Children.OfType<InstalledPluginCard>()
                    .Where(card => card.Group.IsExpanded).Select(card => card.Id));
                PluginCards.Children.Clear();
                foreach (var plugin in _installed)
                {
                    var card = new InstalledPluginCard(plugin, create => Preference(plugin, create), _save,
                        SetOperation, _batteryActions, _changeRowVisibility);
                    card.UpdateButton.Click += OfficialInstall_Click;
                    card.RemoveButton.Click += Remove_Click;
                    card.Group.IsExpanded = expanded.Contains(card.Id);
                    card.RefreshStatus(_snapshot);
                    PluginCards.Children.Add(card);
                }
                ShowRepository();
                SetBusy(_busy);
            }
            catch (Exception ex) { SetOperation(ex.Message); }
        }

        internal void RefreshStatus(PluginSnapshot snapshot)
        {
            _snapshot = snapshot;
            foreach (InstalledPluginCard card in PluginCards.Children) card.RefreshStatus(snapshot);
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
                Reload();
                SetOperation($"已安装 {plugin.Name}。");
            }
            catch (Exception ex) { SetOperation("安装失败：" + ex.Message); }
            finally { SetBusy(false); }
        }

        private async void ShowRepository_Checked(object sender, RoutedEventArgs e)
        {
            RepositoryPanel.Visibility = Visibility.Visible;
            // The toolbar can be at the very bottom of the shared viewport.
            // Reveal the first result while keeping the collapse control in reach.
            RevealRepository();
            if (!_repositoryLoaded) await RefreshRepository();
        }

        private void RevealRepository()
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
            {
                if (!RepositoryPanel.IsVisible || RepositoryToggle.IsChecked != true) return;
                RepositoryPanel.BringIntoView(new Rect(0, -50, RepositoryPanel.ActualWidth,
                    50 + Math.Min(220, RepositoryPanel.ActualHeight)));
            }));
        }

        private void HideRepository_Unchecked(object sender, RoutedEventArgs e)
            => RepositoryPanel.Visibility = Visibility.Collapsed;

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
                RepositoryStatus.Text = _official.Count == 0 ? "暂无可下载的官方插件。" : $"官方插件 · {_official.Count} 个";
                ShowRepository();
                if (RepositoryToggle.IsKeyboardFocusWithin) RevealRepository();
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
            foreach (InstalledPluginCard card in PluginCards.Children)
                card.SetUpdate(_official.FirstOrDefault(item => item.Id == card.Id));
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
                Reload();
                SetOperation($"已{(existing == null ? "安装" : "更新")}「{plugin.Name}」{plugin.Manifest.Version}。");
            }
            catch (Exception ex) { SetOperation("无法安装官方插件。" + Environment.NewLine + ex.Message); }
            finally { SetBusy(false); }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            InstallButton.IsEnabled = RepositoryRefresh.IsEnabled = OfficialList.IsEnabled = !busy;
            RepositoryToggle.IsEnabled = !busy || RepositoryToggle.IsChecked == true;
            foreach (InstalledPluginCard card in PluginCards.Children)
                card.RemoveButton.IsEnabled = card.UpdateButton.IsEnabled = !busy;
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

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var plugin = (sender as Button)?.Tag as InstalledPlugin;
            if (plugin == null || MessageBox.Show(Window.GetWindow(this), $"要移除「{plugin.Name}」吗？", "移除插件",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try
            {
                _catalog.Remove(plugin);
                _preferences.RemoveAll(item => item?.Id == plugin.Manifest.Id);
                if (_catalog.List().Any(installed => installed.Manifest.Id == plugin.Manifest.Id))
                    Preference(plugin, true).Enabled = false;
                _save();
                Reload();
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
