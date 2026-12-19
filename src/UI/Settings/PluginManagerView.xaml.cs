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
        private readonly PluginLifecycle _lifecycle;
        private readonly Func<PluginGroup[]> _groups;
        private readonly Action _apply;
        private readonly Action _persist;
        private readonly List<PluginPreference> _preferences;
        private readonly Action<string, string, bool> _changeRowVisibility;
        private readonly BatteryPanelActions _batteryActions;
        private readonly Action _save;
        private PluginSnapshot _snapshot = PluginSnapshot.Empty;
        private bool _busy;
        private bool _repositoryLoaded;
        private IReadOnlyList<OfficialReleases.Plugin> _official = Array.Empty<OfficialReleases.Plugin>();
        private IReadOnlyList<InstalledPlugin> _installed = Array.Empty<InstalledPlugin>();

        internal PluginManagerView(PluginCatalog catalog, List<PluginPreference> preferences,
            PluginLifecycle lifecycle, Func<PluginGroup[]> groups, Action apply, Action persist, Action save,
            Action<string, string, bool> changeRowVisibility, BatteryPanelActions batteryActions)
        {
            _catalog = catalog;
            _lifecycle = lifecycle;
            _groups = groups;
            _apply = apply;
            _persist = persist;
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
                var groups = _groups();
                _installed = groups.Select(group => group.Automatic).Where(p => p != null).ToArray();
                var expanded = new HashSet<string>(PluginCards.Children.OfType<InstalledPluginCard>()
                    .Where(card => card.Group.IsExpanded).Select(card => card.Id));
                PluginCards.Children.Clear();
                foreach (var group in groups)
                {
                    var plugin = group.Display;
                    var card = new InstalledPluginCard(group, _lifecycle, create => Preference(plugin, create), _save,
                        SetOperation, _batteryActions, _changeRowVisibility);
                    card.ShowVersions(file => Switch(group, file), files => Remove(group, files));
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
            await InstallAsync(picker.FileName, null);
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
                RepositoryStatus.Text = _official.Count != 0 ? "连接失败，保留上次读取的仓库资料。" :
                    _installed.Count > 0 ? "连接失败，以下仅展示本机插件资料。" : "读取官方仓库失败。请刷新重试。";
                if (_official.Count == 0)
                    OfficialList.ItemsSource = _installed.Select(local => new RepositoryRow(null, local)).ToArray();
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
            if (!_busy && (sender as Button)?.Tag is OfficialReleases.Plugin remote)
                await InstallAsync(null, remote);
        }

        internal static bool ConfirmStop(DependencyObject source, InstalledPlugin file)
        {
            if (!PluginLifecycle.Transferring(file)) return true;
            return MessageBox.Show(Window.GetWindow(source), $"「{file.Name}」可能正在传输文件。继续将中断传输，确定继续吗？",
                "停止插件", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        }

        private bool Confirm(string text) => MessageBox.Show(Window.GetWindow(this), text, "插件管理",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

        private async Task InstallAsync(string source, OfficialReleases.Plugin official)
        {
            if (_busy || _lifecycle.Busy) return;
            SetBusy(true);
            SetOperation(official == null ? "正在检查插件…" : $"正在下载并验证「{official.Name}」…");
            try
            {
                using var package = await Task.Run(() => _catalog.Prepare(source, official));
                var manifest = package.Manifest;
                var group = _groups().FirstOrDefault(g => g.Id == manifest.Id);
                var current = group?.Selected;
                if (group?.Files.Any(p => p.Version == package.Version) == true)
                {
                    SetOperation($"「{manifest.Name}」v{manifest.Version} 已安装。可在插件卡片中选择版本。");
                    return;
                }
                if (official != null && group?.Automatic != null && package.Version <= group.Automatic.Version)
                    throw new InvalidOperationException("已安装相同或更新的兼容版本。");
                if (current != null && package.Version < current.Version &&
                    !Confirm($"将「{current.Name}」从 v{current.Manifest.Version} 降级到 v{manifest.Version}？原文件将备份，设置会保留。"))
                {
                    SetOperation("已取消降级。");
                    return;
                }
                if (!ConfirmStop(this, current)) { SetOperation("已取消安装。"); return; }
                SetOperation("正在释放插件文件并安装…");
                InstalledPlugin installed = null;
                bool enabled = current == null ? _preferences.Find(p => p?.Id == manifest.Id)?.Enabled ?? true
                    : IsPluginEnabled(current);
                await _lifecycle.ChangeAsync(manifest.Id, current == null ? Array.Empty<InstalledPlugin>() : new[] { current }, true,
                    () => installed = _catalog.Commit(package, group), _apply, () =>
                    {
                        var saved = Preference(installed, true);
                        saved.Enabled = enabled;
                        bool needsPin = group != null && group.Files.Any(p => p.Incompatible == null
                            && p.Version > installed.Version && (p != current || p.SingleFile != installed.SingleFile));
                        PluginGroup.Select(saved, needsPin ? installed : null);
                        _persist();
                    });
                SetOperation($"已安装「{manifest.Name}」v{manifest.Version}。");
            }
            catch (Exception ex) { SetOperation("安装失败：" + ex.Message); }
            finally { SetBusy(false); }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            bool available = !busy && !_lifecycle.Busy;
            InstallButton.IsEnabled = RepositoryRefresh.IsEnabled = OfficialList.IsEnabled = available;
            RepositoryToggle.IsEnabled = !busy || RepositoryToggle.IsChecked == true;
            PluginCards.IsEnabled = RemovedList.IsEnabled = RemovedToggle.IsEnabled = available;
            if (available && RemovedToggle.IsChecked == true) ShowRemoved();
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
            if ((sender as Button)?.Tag is InstalledPlugin plugin)
            {
                var group = _groups().FirstOrDefault(g => g.Id == plugin.Manifest.Id);
                if (group != null) Remove(group, group.Files);
            }
        }

        private async void Switch(PluginGroup group, InstalledPlugin choice)
        {
            if (_busy || _lifecycle.Busy) return;
            var target = choice ?? group.Automatic;
            if (target == null || group.Selected == null) return;
            bool switching = !target.SameFile(group.Selected);
            if (target.Version < group.Selected.Version &&
                !Confirm($"要将「{target.Name}」从 v{group.Selected.Manifest.Version} 切换到较早的 v{target.Manifest.Version} 吗？")) return;
            if (switching && !ConfirmStop(this, group.Selected)) return;
            SetBusy(true);
            SetOperation("正在切换插件版本…");
            try
            {
                await _lifecycle.ChangeAsync(group.Id, switching ? new[] { group.Selected, target } : Array.Empty<InstalledPlugin>(),
                    switching, () => _catalog.Validate(group), _apply, () =>
                    {
                        PluginGroup.Select(Preference(group.Selected, true), choice);
                        _persist();
                    });
                SetOperation($"「{target.Name}」已选择 v{target.Manifest.Version}（{target.FileName}）。");
            }
            catch (Exception ex) { SetOperation("切换失败：" + ex.Message); }
            finally { SetBusy(false); }
        }

        private async void Remove(PluginGroup group, InstalledPlugin[] files)
        {
            if (_busy || _lifecycle.Busy) return;
            var remaining = group.Files.Except(files).ToArray();
            var fallback = remaining.FirstOrDefault(p => p.Incompatible == null);
            bool stop = files.Contains(group.Selected);
            string consequence = remaining.Length == 0 ? "将移除全部版本及此插件的模块设置。" :
                stop && fallback != null ? $"将自动选择 v{fallback.Manifest.Version}，保留启停状态和设置。" :
                stop ? "移除后没有可用的兼容版本。" : "其余文件和设置将保留。";
            string names = string.Join(Environment.NewLine, files.Take(6).Select(p => $"v{p.Manifest.Version}  {p.FileName}"));
            if (files.Length > 6) names += $"\n…共 {files.Length} 份";
            if (!Confirm($"移除「{group.Display.Name}」的以下文件？\n\n{names}\n\n{consequence}文件会保留在插件目录的 .removed- 备份中。")
                || (stop && !ConfirmStop(this, group.Selected))) return;

            SetBusy(true);
            SetOperation("正在等待文件释放…");
            try
            {
                await _lifecycle.ChangeAsync(group.Id, files, stop, () => _catalog.RemoveFiles(group, files), _apply, () =>
                {
                    if (remaining.Length == 0) _preferences.RemoveAll(p => p?.Id == group.Id);
                    else if (stop) PluginGroup.Select(Preference(group.Selected, true), null);
                    _persist();
                });
                SetOperation($"已移除「{group.Display.Name}」的 {files.Length} 份文件。");
            }
            catch (Exception ex) { SetOperation("移除失败：" + ex.Message); }
            finally { SetBusy(false); }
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
            public string Description => string.IsNullOrWhiteSpace(Plugin?.Description) ? Installed?.Manifest.Description ?? "" : Plugin.Description;
            public string VersionText => Plugin == null ? $"本机版本 {Installed.Manifest.Version}" : Installed == null ? $"可安装 {Plugin.Package.Version}"
                : $"已安装 {Installed.Manifest.Version} · 仓库版本 {Plugin.Package.Version}";
            public string ActionText => Installed == null ? "安装" : "更新";
            public Visibility RemoveVisibility => Plugin == null || Installed == null ? Visibility.Collapsed : Visibility.Visible;
            public Visibility InstallVisibility => Plugin != null && (Installed == null || Version.Parse(Installed.Manifest.Version) < Plugin.Package.Version)
                ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
