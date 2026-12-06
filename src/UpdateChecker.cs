using System;
using System.Net;
using System.Threading.Tasks;
using System.Windows;

namespace deskmonitor
{
    public static class UpdateChecker
    {
        private static bool _checking;

        public static void CheckOnce(AppSettings config, Action saveConfig)
        {
            if (config.UpdateCheckEnabled != false) _ = Check(config, saveConfig, null, manual: false, canRetry: true);
        }

        internal static Task CheckNow(AppSettings config, Action saveConfig, Window owner) =>
            Check(config, saveConfig, owner, manual: true, canRetry: false);

        private static async Task Check(AppSettings config, Action saveConfig, Window owner, bool manual, bool canRetry)
        {
            if (!manual && config.UpdateCheckEnabled == false) return;
            if (_checking)
            {
                if (manual) ShowMessage(owner, "正在检查或安装更新。", MessageBoxImage.Information);
                return;
            }

            _checking = true;
            bool retry = false;
            try
            {
                var release = await Task.Run(OfficialReleases.LatestApp);
                if (release.Version <= VersionInfo.CurrentVersion)
                {
                    Logger.Info($"DeskMonitor 更新：当前 {VersionInfo.Current}，官方发布 {release.Tag}");
                    if (manual) ShowMessage(owner, $"当前版本 {VersionInfo.Current} 已是最新。", MessageBoxImage.Information);
                    return;
                }
                if (!manual && (config.UpdateCheckEnabled == false
                    || string.Equals(config.IgnoredUpdateVersion, release.Tag, StringComparison.OrdinalIgnoreCase))) return;
                var dialog = new UpdateAvailableDialog(release);
                if (owner?.IsVisible == true)
                {
                    dialog.Owner = owner;
                    dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                }
                dialog.ShowDialog();
                if (dialog.Result == UpdateAvailableDialog.Choice.Ignore)
                {
                    config.IgnoredUpdateVersion = release.Tag;
                    saveConfig();
                }
                else if (dialog.Result == UpdateAvailableDialog.Choice.Install) Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                retry = canRetry && IsNetworkFailure(ex);
                Logger.Warn("检查 DeskMonitor 更新失败", ex);
                if (manual) ShowMessage(owner, "检查更新失败。" + Environment.NewLine + ex.Message, MessageBoxImage.Warning);
            }
            finally { _checking = false; }

            if (retry)
            {
                await Task.Delay(TimeSpan.FromMinutes(5));
                await Check(config, saveConfig, null, manual: false, canRetry: false);
            }
        }

        private static bool IsNetworkFailure(Exception error) => error is WebException web &&
            (web.Status == WebExceptionStatus.Timeout || web.Status == WebExceptionStatus.ConnectFailure
             || web.Status == WebExceptionStatus.NameResolutionFailure || web.Status == WebExceptionStatus.ProxyNameResolutionFailure
             || web.Status == WebExceptionStatus.ConnectionClosed || web.Status == WebExceptionStatus.SecureChannelFailure);

        private static void ShowMessage(Window owner, string message, MessageBoxImage icon)
        {
            if (owner?.IsVisible == true) MessageBox.Show(owner, message, "DeskMonitor 更新", MessageBoxButton.OK, icon);
            else MessageBox.Show(message, "DeskMonitor 更新", MessageBoxButton.OK, icon);
        }
    }
}
