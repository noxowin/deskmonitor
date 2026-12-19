using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MonitorPlugin;

namespace deskmonitor
{
    public partial class App
    {
        private readonly Dictionary<string, PluginTray> _trays = new();
        private readonly Dictionary<string, PluginWindow> _panels = new();
        private readonly Dictionary<string, InstalledPlugin> _discover = new();
        private readonly List<MenuItem> _shortcuts = new();
        private PluginPreference PreferenceFor(string id) => _config.Plugins?.FirstOrDefault(p => p?.Id == id);

        private void ReconcileShortcuts(PluginActivation[] active)
        {
            // A shell registration or listener failure must not block panel cleanup and tray updates.
            try { SetExplorerSharing(active.Any(a => CanShareFromExplorer(a.Plugin))); }
            catch (Exception ex) { Logger.Warn("无法更新文件分享入口", ex); }
            try
            {
                foreach (var entry in _panels.ToArray())
                {
                    if (!_pluginLifecycle.IsRunning(entry.Value.File)) entry.Value.Close();
                    else if (!CanShareFromExplorer(entry.Value.File)) entry.Value.Devices.ClearExternalFiles();
                }
                foreach (string id in _trays.Keys.ToArray())
                    if (PreferenceFor(id)?.Tray != true || !active.Any(a => a.Plugin.Manifest.Id == id))
                    {
                        _trays[id].Dispose();
                        _trays.Remove(id);
                    }
                foreach (string id in _discover.Keys.ToArray())
                    if (PreferenceFor(id)?.AutoDiscover != true || !_pluginLifecycle.IsRunning(_discover[id])) _discover.Remove(id);
                foreach (var activation in active)
                {
                    var plugin = activation.Plugin;
                    string id = plugin.Manifest.Id;
                    var preference = PreferenceFor(id);
                    if (preference?.Tray == true && !_trays.ContainsKey(id))
                        _trays[id] = new PluginTray(plugin.Name, () => OpenShortcut(id), () => ShowShortcutMenu(id));
                    if (plugin.Manifest.DevicePanel && preference?.AutoDiscover == true && !_discover.ContainsKey(id))
                    {
                        _discover.Add(id, plugin);
                        RunShortcut(plugin, () => PluginProbe.OpenPanelAsync(plugin), true);
                    }
                }
            }
            catch (Exception ex) { Logger.Warn("无法更新插件快捷入口", ex); }
        }

        private void DisposeShortcuts()
        {
            foreach (var tray in _trays.Values) tray.Dispose();
            _trays.Clear();
            _shareListener?.Dispose();
        }

        private void RefreshShortcuts(PluginSnapshot snapshot)
        {
            if (_panels.Count == 0 && _trays.Count == 0) return;
            foreach (var section in snapshot.Sections)
            {
                if (section.Retired || !_pluginLifecycle.IsRunning(section.Plugin)) continue;
                if (_panels.TryGetValue(section.Id, out var window)) window.Update(section);
                if (_trays.TryGetValue(section.Id, out var tray)) tray.Update(section);
            }
        }

        private async void RunShortcut(InstalledPlugin plugin, Func<Task> action, bool silent = false)
        {
            if (_stopping || !_pluginLifecycle.IsRunning(plugin)) return;
            try { await action(); }
            catch (Exception ex)
            {
                Logger.Warn("插件操作失败 " + plugin.Name, ex);
                if (!silent && !_stopping) MessageBox.Show(ex.Message, plugin.Name);
            }
        }

        private void OpenShortcut(string id, bool choose = false, string[] files = null)
        {
            var section = _sampling.LatestSnapshot?.Plugins.FindPlugin(id);
            if (_stopping || section == null || section.Retired || !_pluginLifecycle.IsRunning(section.Plugin))
            {
                if (!_stopping) MessageBox.Show("插件尚未就绪，请稍后重试。", "DeskMonitor");
                return;
            }
            if (choose && !section.Plugin.SupportsFileShare) return;
            if (files != null && !CanShareFromExplorer(section.Plugin)) return;
            if (!_panels.TryGetValue(id, out var window))
            {
                _panels[id] = window = new PluginWindow(section.Plugin, ChangePluginRowVisibility);
                window.Closed += (_, __) => _panels.Remove(id);
                window.Update(section);
                window.Show();
            }
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
            if (files != null) window.Devices.SetFiles(files, true);
            else if (choose) window.Devices.ChooseFiles();
        }

        private void PopulateShortcuts(string only)
        {
            foreach (var previous in _shortcuts) _taskbarMenu.Items.Remove(previous);
            _shortcuts.Clear();
            foreach (var group in _pluginGroups)
            {
                string id = group.Id;
                var p = PreferenceFor(id);
                var plugin = group.Selected;
                if ((only != null ? only != id : p?.Shortcut != true) || plugin == null || !_pluginLifecycle.IsRunning(plugin)) continue;
                var parent = new MenuItem { Header = plugin.Name };
                parent.SetResourceReference(FrameworkElement.StyleProperty, "DefaultMenuItemStyle");
                void Insert(MenuItem item)
                {
                    if (only == null) parent.Items.Add(item);
                    else { _taskbarMenu.Items.Insert(_shortcuts.Count, item); _shortcuts.Add(item); }
                }
                void Command(string label, Action run, bool? check = null)
                {
                    var item = new MenuItem { Header = label, IsCheckable = check.HasValue, IsChecked = check == true };
                    item.SetResourceReference(FrameworkElement.StyleProperty, "DefaultMenuItemStyle");
                    item.Click += (_, __) => { if (_pluginLifecycle.IsRunning(plugin)) run(); };
                    Insert(item);
                }
                Command("打开" + plugin.Name, () => OpenShortcut(id));
                if (plugin.SupportsFileShare) Command("发送文件…", () => OpenShortcut(id, true));
                IEnumerable<PanelAction> Actions() => _sampling.LatestSnapshot?.Plugins.FindPlugin(id)
                    ?.ShortcutActions(plugin) ?? Array.Empty<PanelAction>();
                foreach (var action in Actions())
                {
                    Command(action.Label, () =>
                    {
                        if (!Actions().Any(a => a.Id == action.Id && a.Target == action.Target && a.Label == action.Label)) return;
                        RunShortcut(plugin, () => PanelChannel.SendAsync(id,
                            new PanelRequest { Action = action.Id, Device = action.Target }));
                    });
                }
                void Change(Action<PluginPreference> change)
                {
                    change(GetPluginPreference(id));
                    TrySaveConfig();
                    ApplyPluginSettings();
                    _settings?.ReloadPlugins();
                }
                Command("在状态栏常驻", () => Change(pref => pref.StatusMode = pref.StatusMode == null ? "Hidden" : null), p?.StatusMode == null);
                if (plugin.Manifest.DevicePanel)
                    Command("仅活动时显示", () => Change(pref => pref.StatusMode = pref.StatusMode == "Activity" ? null : "Activity"), p?.StatusMode == "Activity");
                Command("显示托盘图标", () => Change(pref => pref.Tray = pref.Tray == true ? null : (bool?)true), p?.Tray == true);
                Command("插件设置", () =>
                {
                    ShowSettings();
                    if (_settings != null) _settings.NavView.SelectedItem = _settings.NavModules;
                });
                if (only == null)
                {
                    _taskbarMenu.Items.Insert(_shortcuts.Count, parent);
                    _shortcuts.Add(parent);
                }
            }
        }
    }
}
