using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace deskmonitor
{
    public sealed partial class PluginManagerView
    {
        private void Removed_Checked(object sender, RoutedEventArgs e)
        {
            RemovedList.Visibility = RemovedToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            if (RemovedToggle.IsChecked == true)
            {
                ShowRemoved();
                Dispatcher.BeginInvoke(new Action(() => RemovedList.BringIntoView()));
            }
        }

        private void ShowRemoved()
        {
            RemovedList.Children.Clear();
            try
            {
                foreach (var file in _catalog.Removed())
                {
                    var row = new WrapPanel { Margin = new Thickness(0, 3, 0, 3) };
                    row.Children.Add(new TextBlock { Text = $"{file.Name}  v{file.Version}   {file.FileLength / 1048576d:F1} MiB",
                        ToolTip = file.Location, VerticalAlignment = VerticalAlignment.Center });
                    foreach (bool restore in new[] { true, false })
                    {
                        var button = new Button { Content = restore ? "恢复" : "清理…", Margin = new Thickness(8, 0, 0, 0) };
                        button.Click += async (_, __) => await ChangeRemoved(file, restore);
                        row.Children.Add(button);
                    }
                    RemovedList.Children.Add(row);
                }
                if (RemovedList.Children.Count == 0) RemovedList.Children.Add(new TextBlock { Text = "没有可验证的已移除备份。" });
            }
            catch (Exception ex) { SetOperation(ex.Message); }
        }

        private async System.Threading.Tasks.Task ChangeRemoved(InstalledPlugin file, bool restore)
        {
            if (_busy || _lifecycle.Busy) return;
            var group = _groups().FirstOrDefault(g => g.Id == file.Manifest.Id);
            string prompt = restore ? "恢复此插件？保留当前选中的版本，首次恢复后默认停用。" :
                "将这份备份移到回收站？清理后将无法在这里恢复。";
            if (!Confirm($"{prompt}\n{file.Name} v{file.Version}\n{file.FileName}")) return;
            SetBusy(true);
            try
            {
                await _lifecycle.ChangeAsync(file.Manifest.Id, new[] { file }, false,
                    () => _catalog.ChangeRemoved(file, group, restore), _apply, () =>
                    {
                        if (!restore) return;
                        var selected = group?.Selected;
                        var preference = Preference(selected ?? file, true);
                        if (selected == null) preference.Enabled = false;
                        PluginGroup.Select(preference, selected);
                        _persist();
                    });
                SetOperation(restore ? "已恢复，可在插件卡片中选择版本。" : "已清理备份。");
            }
            catch (Exception ex) { SetOperation(ex.Message); }
            finally { SetBusy(false); }
        }
    }
}
