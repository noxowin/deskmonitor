using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace deskmonitor
{
    // One-way desktop input only. Never open the selected paths from the elevated host.
    internal sealed class ShareListener : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly string _name;
        private readonly PipeSecurity _security = new();

        internal ShareListener(Action<string[]> deliver) : this(deliver, null) { }

        internal ShareListener(Action<string[]> deliver, string testName)
        {
            using var process = Process.GetCurrentProcess();
            _name = testName ?? "DeskMonitor.Share." + process.SessionId;
            using var identity = WindowsIdentity.GetCurrent();
            _security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl, AccessControlType.Deny));
            _security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            if (testName == null)
            {
                var desktop = DesktopUserProcess.GetDesktopUser(System.Reflection.Assembly.GetExecutingAssembly().Location);
                _security.AddAccessRule(new PipeAccessRule(desktop, PipeAccessRights.Write, AccessControlType.Allow));
            }
            var first = Create();
            var stop = _stop.Token;
            // Arm the accept before publishing the verb. Explorer may write and close immediately.
            _ = Listen(first, deliver, stop);
        }

        private NamedPipeServerStream Create() => new(_name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 65536, 0, _security);

        private async Task Listen(NamedPipeServerStream server, Action<string[]> deliver, CancellationToken stop)
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    server ??= Create();
                    using (stop.Register(server.Dispose))
                    {
                        await server.WaitForConnectionAsync().ConfigureAwait(false);
                        using var timeout = new Timer(_ => ((Stream)_).Dispose(), server, 3000, Timeout.Infinite);
                        byte[] length = await Read(server, 4);
                        int size = BitConverter.ToInt32(length, 0);
                        if (size <= 0 || size > 1048576 || size % 2 != 0) continue;
                        string[] files = Decode(await Read(server, size));
                        if (!stop.IsCancellationRequested && files != null) deliver(files);
                    }
                }
                catch (Exception ex)
                {
                    if (!stop.IsCancellationRequested)
                    {
                        Logger.WarnOnce("explorer-pipe", "文件右键请求中断", ex);
                        await Task.Delay(250);
                    }
                }
                finally { server?.Dispose(); server = null; }
            }
            server?.Dispose();
        }

        private static async Task<byte[]> Read(Stream pipe, int size)
        {
            byte[] data = new byte[size];
            for (int offset = 0; offset < size;)
            {
                int count = await pipe.ReadAsync(data, offset, size - offset).ConfigureAwait(false);
                if (count == 0) throw new EndOfStreamException();
                offset += count;
            }
            return data;
        }

        internal static string[] Decode(byte[] data)
        {
            if (data == null || data.Length < 4 || data.Length > 1048576 || data.Length % 2 != 0) return null;
            string text = Encoding.Unicode.GetString(data);
            if (text[text.Length - 1] != '\0') return null;
            string[] paths = text.Substring(0, text.Length - 1).Split('\0');
            if (paths.Length > 4096) return null;
            foreach (string path in paths)
            {
                bool drive = path.Length > 3 && char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\';
                bool unc = path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal)
                    && !path.StartsWith(@"\\?\", StringComparison.Ordinal) && path.Count(c => c == '\\') >= 4;
                if ((!drive && !unc) || path.Length > 32767 || path.Any(char.IsControl)
                    || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.IndexOf(':', drive ? 2 : 0) != -1
                    || path.EndsWith("\\", StringComparison.Ordinal) || path.Contains(@"\..\")) return null;
            }
            return paths;
        }

        public void Dispose() => _stop.Cancel();
    }
}
