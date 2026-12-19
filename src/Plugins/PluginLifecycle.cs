using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MonitorPlugin;

namespace deskmonitor
{
    // The UI thread owns the desired configuration, running generations and pending
    // changes. Only immutable file lists cross to the release / filesystem workers.
    internal sealed class PluginLifecycle : IDisposable
    {
        private sealed class Running
        {
            internal InstalledPlugin File;
            internal readonly CancellationTokenSource Stop = new();
        }

        private readonly Dictionary<string, Running> _running = new();
        private readonly Dictionary<string, Task> _draining = new();
        private readonly Dictionary<string, string> _errors = new();
        private readonly Action _refresh;
        private string _paused;
        private bool _disposed;

        internal PluginLifecycle(Action refresh) => _refresh = refresh;
        internal bool Busy { get; private set; }
        internal string Status(string id) => _draining.ContainsKey(id) ? "正在等待插件退出…"
            : _errors.TryGetValue(id, out string message) ? message
            : _paused == id ? "正在变更插件…" : null;
        internal bool Failed(string id) => _errors.ContainsKey(id);
        internal bool IsRunning(InstalledPlugin file) => _running.TryGetValue(file.Manifest.Id, out var entry)
            && entry.File.SameFile(file);

        internal static bool Transferring(InstalledPlugin file)
        {
            if (file?.Manifest.LiveStatus != true) return false;
            return !LiveReadingPublisher.TryRead(file.Manifest.Id, out var status)
                || status?.State == "sending" || status?.State == "receiving";
        }

        // A new file arriving through Explorer has no confirmation dialog. Keep
        // an active transfer on the original file until the publisher is idle.
        internal void DeferTransfers(PluginGroup[] groups)
        {
            foreach (var group in groups)
            {
                if (_paused == group.Id || !_running.TryGetValue(group.Id, out var entry)
                    || entry.File.SameFile(group.Selected)) continue;
                var previous = group.Files.FirstOrDefault(entry.File.SameFile);
                if (previous != null && Transferring(previous)) group.DeferSwitch(previous);
            }
        }

        internal PluginActivation[] Reconcile(PluginActivation[] desired)
        {
            if (_disposed) return Array.Empty<PluginActivation>();
            foreach (var pair in _running.ToArray())
            {
                if (_paused != pair.Key && desired.Any(a => pair.Value.File.SameFile(a.Plugin))) continue;
                _running.Remove(pair.Key);
                pair.Value.Stop.Cancel();
                pair.Value.Stop.Dispose();
                var owner = PluginProbe.StopPanel(pair.Key);
                Drain(pair.Value.File, owner);
            }

            var active = new List<PluginActivation>();
            foreach (var activation in desired)
            {
                var file = activation.Plugin;
                string id = file.Manifest.Id;
                if (Status(id) != null) continue;
                if (!_running.TryGetValue(id, out var entry))
                {
                    // A previous host may have exited less than one owner tick ago.
                    // Never let a singleton forward the new PID into that old window.
                    if (HasPublisher(file))
                    {
                        Drain(file, null);
                        continue;
                    }
                    _running.Add(id, entry = new Running { File = file });
                    Logger.Info($"启用插件 {id} v{file.Manifest.Version}（{file.FileName}）");
                }
                activation.Lifetime = entry.Stop.Token;
                active.Add(activation);
            }
            PluginProbe.SetEnabledPanels(active.Select(a => a.Plugin));
            return active.ToArray();
        }

        private static bool HasPublisher(InstalledPlugin file) =>
            (file.Manifest.DevicePanel || file.Manifest.PanelSettings)
            && (!LiveReadingPublisher.TryRead(file.Manifest.Id, out var status) || status != null);

        private void Drain(InstalledPlugin file, Process owner)
        {
            string id = file.Manifest.Id;
            var task = WaitForReleaseAsync(new[] { file }, owner, true);
            _draining.Add(id, task);
            ObserveAsync(id, task);
        }

        private async void ObserveAsync(string id, Task task)
        {
            // Never reenter ApplyPluginSettings while it is reconciling a catalog.
            await Task.Yield();
            try
            {
                await task;
                Logger.Info($"插件文件已释放 {id}");
            }
            catch (Exception ex)
            {
                _errors[id] = ex.Message;
                Logger.Warn("等待插件退出失败 " + id, ex);
            }
            _draining.Remove(id);
            if (!_disposed && _paused != id) _refresh();
        }

        internal void Retry(InstalledPlugin file)
        {
            if (!_errors.Remove(file.Manifest.Id)) return;
            Drain(file, null);
            _refresh();
        }

        // One mutation at a time, even if the settings window closes and reopens.
        // While suspended, neither a watcher rescan nor a stale view can restart the ID.
        internal async Task ChangeAsync(string id, InstalledPlugin[] files, bool stopCurrent,
            Action change, Action apply, Action finish)
        {
            if (Busy || _disposed) throw new InvalidOperationException("请等待当前插件操作完成。");
            Busy = true;
            try
            {
                if (stopCurrent)
                {
                    _paused = id;
                    apply();
                    if (_draining.TryGetValue(id, out var draining)) await draining;
                }
                await WaitForReleaseAsync(files, null, stopCurrent);
                if (_disposed) throw new OperationCanceledException();
                await Task.Run(change);
                if (stopCurrent) _errors.Remove(id);
                finish();
            }
            finally
            {
                _paused = null;
                Busy = false;
                if (!_disposed) _refresh();
            }
        }

        internal static Task WaitForReleaseAsync(InstalledPlugin[] files, Process owner, bool checkPublisher) =>
            Task.Run(async () =>
            {
                using (owner)
                {
                    var clock = Stopwatch.StartNew();
                    string held = null;
                    int clear = 0;
                    do
                    {
                        held = owner != null && !owner.HasExited ? "面板托管进程" : null;
                        foreach (var file in files)
                        {
                            if (held != null) break;
                            if ((checkPublisher && HasPublisher(file)) || !Released(file.Exe))
                                held = file.FileName;
                        }
                        // Account for a broker that got the launch just before EOF.
                        if (held == null && ++clear >= 2) return;
                        if (held != null) clear = 0;
                        await Task.Delay(120).ConfigureAwait(false);
                    } while (clock.Elapsed < TimeSpan.FromSeconds(10));
                    throw new IOException($"「{held}」仍被占用，请关闭独立插件窗口或正在使用它的程序后重试。");
                }
            });

        private static bool Released(string path)
        {
            try
            {
                // Opening an image for write (never truncating it) detects Windows'
                // executable image lock even when a read-only open would succeed.
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0) return false;
                var access = (attributes & FileAttributes.ReadOnly) != 0 ? FileAccess.Read : FileAccess.ReadWrite;
                using (File.Open(path, FileMode.Open, access, FileShare.None)) return true;
            }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public void Dispose()
        {
            _disposed = true;
            foreach (var entry in _running.Values)
            {
                entry.Stop.Cancel();
                entry.Stop.Dispose();
            }
            _running.Clear();
            PluginProbe.SetEnabledPanels(Array.Empty<InstalledPlugin>());
        }
    }
}
