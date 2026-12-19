using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MonitorPlugin;

namespace deskmonitor
{
    public partial class App
    {
        private ShareListener _shareListener;
        private bool? _explorerEnabled;
        private Task _registration = Task.CompletedTask;

        private bool CanShareFromExplorer(InstalledPlugin plugin) =>
            plugin != null && plugin.AllowsExplorerShare(PreferenceFor(plugin.Manifest.Id))
            && _pluginLifecycle.IsRunning(plugin);

        private void SetExplorerSharing(bool enabled)
        {
            if (_explorerEnabled == enabled) return;
            if (!enabled)
            {
                _shareListener?.Dispose();
                _shareListener = null;
            }
            else
                _shareListener ??= new ShareListener(files =>
                    Dispatcher.BeginInvoke(new Action(() => ShareSelection(files))));
            _explorerEnabled = enabled;
            _registration = _registration.ContinueWith(_ =>
            {
                try
                {
                    string message = ExplorerRegistration.Configure(enabled);
                    if (message != null) Logger.Info(message);
                }
                catch (Exception ex)
                {
                    Logger.Warn("文件分享菜单更新失败", ex);
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_stopping || _explorerEnabled != enabled) return;
                        _explorerEnabled = null;
                        MessageBox.Show("文件右键菜单更新失败，请重新切换开关。\n" + ex.Message, "DeskMonitor");
                    }));
                }
            }, TaskScheduler.Default);
        }

        private void ShareSelection(string[] files)
        {
            if (_stopping || _explorerEnabled != true) return;
            var choices = _pluginGroups.Select(g => g.Selected).Where(CanShareFromExplorer).ToArray();
            if (choices.Length == 0) return;
            using var data = new MemoryStream();
            Protocol.Write(data, new PanelRequest { Action = "send", Files = files });
            if (data.Length >= PanelChannel.MaxRequestBytes)
            {
                MessageBox.Show("所选文件路径总长度超过插件单次传输限制，请分批分享。", "DeskMonitor");
                return;
            }
            void Open(InstalledPlugin plugin)
            {
                if (CanShareFromExplorer(plugin)) OpenShortcut(plugin.Manifest.Id, files: files);
            }
            if (choices.Length == 1) { Open(choices[0]); return; }
            EnsureTaskbarMenu();
            var menu = new ContextMenu { PlacementTarget = _menuHost,
                Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
            menu.SetResourceReference(FrameworkElement.StyleProperty, "DefaultContextMenuStyle");
            foreach (var plugin in choices)
            {
                var item = new MenuItem { Header = plugin.Name + "  ·  " + files.Length + " 个文件" };
                item.SetResourceReference(FrameworkElement.StyleProperty, "DefaultMenuItemStyle");
                item.Click += (_, __) => Open(plugin);
                menu.Items.Add(item);
            }
            _menuHost.Activate();
            menu.IsOpen = true;
        }
    }
}
