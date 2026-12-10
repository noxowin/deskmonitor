using System;
using System.Windows;
using System.Windows.Controls;

namespace deskmonitor
{
    public sealed partial class PluginOpenView : UserControl
    {
        private InstalledPlugin _plugin;

        public PluginOpenView() => InitializeComponent();

        internal void SetPlugin(InstalledPlugin plugin)
        {
            if (ReferenceEquals(plugin, _plugin)) return;
            _plugin = plugin;
            OpenButton.Content = plugin?.Manifest.OpenLabel;
            OpenButton.IsEnabled = true;
            ErrorText.Visibility = Visibility.Collapsed;
            Visibility = OpenButton.Content == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void Open_Click(object sender, RoutedEventArgs e)
        {
            var plugin = _plugin;
            if (plugin == null) return;
            OpenButton.IsEnabled = false;
            ErrorText.Visibility = Visibility.Collapsed;
            try { await PluginProbe.OpenAsync(plugin); }
            catch (Exception ex)
            {
                Logger.WarnOnce(plugin.Exe + ":open", "无法打开插件窗口", ex);
                if (ReferenceEquals(plugin, _plugin))
                {
                    ErrorText.Text = "无法打开插件：" + ex.Message;
                    ErrorText.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                if (ReferenceEquals(plugin, _plugin)) OpenButton.IsEnabled = true;
            }
        }
    }
}
