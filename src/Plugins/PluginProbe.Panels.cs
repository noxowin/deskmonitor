using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MonitorPlugin;

namespace deskmonitor
{
    internal static partial class PluginProbe
    {
        private enum PanelCommand : byte { Discover = 1, Configure = 2, Open = 3 }

        // UI thread only. A catalog rescan creates new InstalledPlugin objects even
        // when the file hasn't changed. Keep the same owner across those rescans.
        private static readonly Dictionary<string, PanelSession> Panels = new();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out int pid);

        // Only observe the broker. The desktop process is never terminated by PID.
        internal static Process StopPanel(string id)
        {
            if (!Panels.TryGetValue(id, out var session)) return null;
            Panels.Remove(id);
            try { return session.GetOwner(); }
            finally { session.Dispose(); }
        }

        internal static void SetEnabledPanels(IEnumerable<InstalledPlugin> enabled)
        {
            var current = enabled.Where(p => p.Manifest.DevicePanel || p.Manifest.PanelSettings || p.Manifest.OpenLabel != null)
                .ToDictionary(p => p.Manifest.Id);
            foreach (var pair in Panels.ToArray())
            {
                if (current.TryGetValue(pair.Key, out var plugin) && pair.Value.Plugin.SameFile(plugin)) continue;
                StopPanel(pair.Key)?.Dispose();
            }
            foreach (var pair in current)
                if (!Panels.ContainsKey(pair.Key)) Panels.Add(pair.Key, new PanelSession(pair.Value));
        }

        public static Task OpenAsync(InstalledPlugin plugin) => OpenPanelAsync(plugin, PanelCommand.Open);
        public static Task OpenPanelAsync(InstalledPlugin plugin) => OpenPanelAsync(plugin, PanelCommand.Discover);
        public static Task OpenSettingsPanelAsync(InstalledPlugin plugin) => OpenPanelAsync(plugin, PanelCommand.Configure);

        private static Task OpenPanelAsync(InstalledPlugin plugin, PanelCommand command)
        {
            if (!Panels.TryGetValue(plugin.Manifest.Id, out var session) || !session.Plugin.SameFile(plugin))
                throw new Failure("插件已停用或已更换。");
            return session.OpenAsync(command);
        }

        private sealed class PanelSession : IDisposable
        {
            private readonly SemaphoreSlim _requests = new(1, 1);
            private NamedPipeServerStream _pipe;
            private CancellationTokenSource _opening;
            private bool _stopped;

            internal PanelSession(InstalledPlugin plugin) => Plugin = plugin;
            internal InstalledPlugin Plugin { get; }

            internal Process GetOwner()
            {
                try
                {
                    if (_pipe?.IsConnected == true && GetNamedPipeClientProcessId(_pipe.SafePipeHandle, out int pid))
                        return Process.GetProcessById(pid);
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException || ex is IOException
                    || ex is Win32Exception) { }
                return null;
            }

            internal async Task OpenAsync(PanelCommand command)
            {
                // Both settings and discovery can launch the same singleton. Its
                // second invocation forwards the owner PID, so it must stay stable.
                await _requests.WaitAsync();
                try
                {
                    if (_stopped) throw new Failure("插件已停用。");
                    if (command == PanelCommand.Open)
                    {
                        // Guard the one-shot launch too. Once acknowledged, an
                        // independent window must be closed by its user.
                        using var opening = new CancellationTokenSource();
                        _opening = opening;
                        try { await InvokeAsync(Plugin.Exe, null, " open", opening.Token); }
                        finally { _opening = null; }
                        return;
                    }
                    // A failed second launch must not disconnect a running transfer.
                    DecodeReply(await ExchangeAsync(command));
                }
                finally { _requests.Release(); }
            }

            private async Task<byte[]> ExchangeAsync(PanelCommand command)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try
                {
                    bool start = _pipe == null;
                    string id = start ? Guid.NewGuid().ToString("N") : null;
                    var pipe = _pipe ??= CreatePipe(id);
                    using (deadline.Token.Register(pipe.Dispose))
                    {
                        if (start)
                        {
                            await StartBrokerAsync(id, Plugin.Exe, null, " panels", deadline.Token);
                            await pipe.WaitForConnectionAsync();
                        }
                        return await RequestPanelAsync(pipe, command);
                    }
                }
                catch
                {
                    Disconnect();
                    if (deadline.IsCancellationRequested) throw new Failure("插件面板启动超时。");
                    throw;
                }
            }

            private void Disconnect()
            {
                _pipe?.Dispose();
                _pipe = null;
            }

            public void Dispose()
            {
                _stopped = true;
                _opening?.Cancel();
                Disconnect();
            }
        }

        private static async Task<byte[]> RequestPanelAsync(Stream pipe, PanelCommand command)
        {
            await pipe.WriteAsync(new[] { (byte)command }, 0, 1).ConfigureAwait(false);
            // Unlike a one-shot poll, the broker stays connected after each reply.
            var header = new byte[HeaderSize];
            for (int offset = 0; offset < header.Length;)
            {
                int count = await pipe.ReadAsync(header, offset, header.Length - offset).ConfigureAwait(false);
                if (count == 0) throw new Failure("插件面板进程已断开。");
                offset += count;
            }
            return header;
        }

        // Desktop user, one fixed executable per pipe. Existing plugins already
        // shut down gracefully when their owner PID disappears. EOF ends just
        // this owner, including when the elevated host crashes during a launch.
        private static async Task<int> RunPanelBrokerAsync(Stream pipe, string path)
        {
            int owner;
            using (var self = Process.GetCurrentProcess()) owner = self.Id;
            var request = new byte[1];
            while (await pipe.ReadAsync(request, 0, 1).ConfigureAwait(false) != 0)
            {
                string command;
                switch ((PanelCommand)request[0])
                {
                    case PanelCommand.Discover: command = Protocol.PanelArgument; break;
                    case PanelCommand.Configure: command = Protocol.ConfigureArgument; break;
                    default: return 2;
                }
                try { StartPlugin(path, "", command + " " + owner).Dispose(); }
                catch (Win32Exception ex)
                {
                    await ReplyAsync(pipe, Status.LaunchFailed, ex.NativeErrorCode).ConfigureAwait(false);
                    continue;
                }
                await ReplyAsync(pipe, Status.Started).ConfigureAwait(false);
            }
            return 0;
        }
    }
}
