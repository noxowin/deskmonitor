using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;

namespace deskmonitor
{
    public partial class UpdateAvailableDialog : Window
    {
        public enum Choice { Later, Install, Ignore }
        private readonly OfficialReleases.Package _package;
        private bool _installing;

        public Choice Result { get; private set; } = Choice.Later;

        internal UpdateAvailableDialog(OfficialReleases.Package package)
        {
            _package = package;
            InitializeComponent();
            MessageText.Text = $"发现新版本 {package.Tag}，当前版本 {VersionInfo.Current}。下载验证通过后，DeskMonitor 会重启并安装更新。";
        }

        private async void Update_Click(object sender, RoutedEventArgs e)
        {
            _installing = true;
            Actions.IsEnabled = false;
            DownloadProgress.Visibility = Visibility.Visible;
            MessageText.Text = $"正在下载并验证 {_package.Tag}…";
            try
            {
                await Task.Run(() => AppUpdateInstaller.Prepare(_package));
                Result = Choice.Install;
            }
            catch (Exception ex)
            {
                Logger.Warn("准备应用更新失败", ex);
                MessageText.Text = "准备更新失败，可以重试。" + Environment.NewLine + ex.Message;
            }
            finally
            {
                _installing = false;
                Actions.IsEnabled = true;
                DownloadProgress.Visibility = Visibility.Collapsed;
            }
            if (Result == Choice.Install) Close();
        }

        private void Ignore_Click(object sender, RoutedEventArgs e)
        {
            Result = Choice.Ignore;
            Close();
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (_installing) e.Cancel = true;
        }
    }
}
