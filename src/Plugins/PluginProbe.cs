using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MonitorPlugin;

namespace deskmonitor
{
    internal static class PluginProbe
    {
        public const string Argument = "--monitor-plugin-probe";
        private const int MaxResultBytes = 64 * 1024;
        private const string PipePrefix = "DeskMonitor.Plugin.";
        private const int HeaderSize = 5; // One status byte and a 32-bit Windows error or exit code.

        private enum Status : byte { Success, LaunchFailed, Timeout, MissingOutput, OutputTooLarge, ExitError, WorkerFailed, Started }

        internal sealed class Failure : Exception
        {
            public Failure(string message) : base(message) { }
        }

        public static Task<byte[]> ReadAsync(string path, string inputFile, CancellationToken cancellation) =>
            InvokeAsync(path, inputFile, "", cancellation);

        public static Task OpenAsync(InstalledPlugin plugin) =>
            InvokeAsync(plugin.Exe, null, " open", CancellationToken.None);

        public static Task OpenPanelAsync(InstalledPlugin plugin) =>
            InvokeAsync(plugin.Exe, null, " panel " + Process.GetCurrentProcess().Id, CancellationToken.None);

        public static Task OpenSettingsPanelAsync(InstalledPlugin plugin) =>
            InvokeAsync(plugin.Exe, null, " configure " + Process.GetCurrentProcess().Id, CancellationToken.None);

        private static async Task<byte[]> InvokeAsync(string path, string inputFile, string mode, CancellationToken cancellation)
        {
            string id = Guid.NewGuid().ToString("N");
            string broker = Assembly.GetExecutingAssembly().Location;
            SecurityIdentifier desktop;
            try { desktop = DesktopUserProcess.GetDesktopUser(broker); }
            catch (UnauthorizedAccessException)
            {
                throw new Failure("桌面用户无法读取或执行 DeskMonitor.exe，请检查主程序的文件权限。");
            }
            using (var identity = WindowsIdentity.GetCurrent())
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                var security = new PipeSecurity();
                security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
                security.AddAccessRule(new PipeAccessRule(desktop, PipeAccessRights.ReadWrite, AccessControlType.Allow));
                using (var pipe = new NamedPipeServerStream(PipePrefix + id, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, security))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(30));
                    cancellation.ThrowIfCancellationRequested();
                    string encodedPath = EncodeArgument(path);
                    string encodedInput = EncodeArgument(inputFile);
                    try
                    {
                        await DesktopUserProcess.StartAsync(broker,
                            $"{Argument} {id} {encodedPath} {encodedInput}{mode}", deadline.Token).ConfigureAwait(false);
                        return await ReceiveAsync(pipe, deadline.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                    {
                        throw new Failure("插件启动或通信超时，请检查主程序的访问权限。");
                    }
                }
            }
        }

        internal static async Task<byte[]> ReceiveAsync(NamedPipeServerStream pipe, CancellationToken cancellation)
        {
            // Only one cancellation path. On net48, registering both Dispose and
            // WaitForConnectionAsync(token) can race CancelIoEx against a closed handle
            // on the timer thread, outside the caller's exception boundary.
            using (cancellation.Register(pipe.Dispose))
            {
                try
                {
                    cancellation.ThrowIfCancellationRequested();
                    await pipe.WaitForConnectionAsync().ConfigureAwait(false);
                    var reply = await ReadBoundedAsync(pipe, MaxResultBytes + HeaderSize).ConfigureAwait(false);
                    cancellation.ThrowIfCancellationRequested();
                    return DecodeReply(reply);
                }
                catch (Exception ex) when (cancellation.IsCancellationRequested
                    && (ex is ObjectDisposedException || ex is IOException))
                {
                    throw new OperationCanceledException("插件通信已取消", ex, cancellation);
                }
            }
        }

        public static int RunWorker(string[] args)
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                    if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 2;
                string command;
                if (args.Length == 4) command = Protocol.PollArgument;
                else if (args.Length == 5 && args[4] == "open") command = Protocol.OpenArgument;
                else if (args.Length == 6 && (args[4] == "panel" || args[4] == "configure")
                    && int.TryParse(args[5], out int owner) && owner > 0)
                    command = (args[4] == "panel" ? Protocol.PanelArgument : Protocol.ConfigureArgument) + " " + owner;
                else return 2;
                if (!Guid.TryParseExact(args[1], "N", out var id)) return 2;

                string path = DecodeArgument(args[2]);
                string input = DecodeArgument(args[3]);
                if (!Path.IsPathRooted(path) || !File.Exists(path)
                    || (!PluginCatalog.IsSingleFile(path)
                        && !string.Equals(Path.GetFileName(path), PluginCatalog.Executable, StringComparison.OrdinalIgnoreCase)))
                    return 2;
                using (var pipe = new NamedPipeClientStream(".", PipePrefix + id.ToString("N"),
                    PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
                {
                    pipe.Connect(3000);
                    try { return RunPluginAsync(pipe, path, input, command).GetAwaiter().GetResult(); }
                    catch (Exception)
                    {
                        return ReplyAsync(pipe, Status.WorkerFailed).GetAwaiter().GetResult();
                    }
                }
            }
            catch (Exception) { return 1; }
        }

        private static async Task<int> RunPluginAsync(Stream pipe, string path, string input, string command)
        {
            bool open = command != Protocol.PollArgument;
            var start = new ProcessStartInfo
            {
                FileName = path,
                Arguments = command,
                WorkingDirectory = Path.GetDirectoryName(path),
                UseShellExecute = false,
                RedirectStandardOutput = !open,
                CreateNoWindow = true,
            };
            start.EnvironmentVariables.Remove(Protocol.InputFileVariable);
            if (input.Length != 0) start.EnvironmentVariables[Protocol.InputFileVariable] = input;
            Process plugin;
            try { plugin = Process.Start(start); }
            catch (Win32Exception ex) { return await ReplyAsync(pipe, Status.LaunchFailed, ex.NativeErrorCode).ConfigureAwait(false); }

            using (var process = plugin)
            using (var timer = new CancellationTokenSource())
            {
                if (open) return await ReplyAsync(pipe, Status.Started).ConfigureAwait(false);
                try
                {
                    Task<byte[]> output = ReadBoundedAsync(process.StandardOutput.BaseStream, MaxResultBytes);
                    // The parent never sends data. If it closes the pipe (switch off or app exit)
                    // bail out and clean up our child. Our own deadline also bounds a hung provider.
                    Task disconnected = pipe.ReadAsync(new byte[1], 0, 1);
                    Task timeout = Task.Delay(20000, timer.Token);
                    var completed = await Task.WhenAny(output, disconnected, timeout).ConfigureAwait(false);
                    if (completed == disconnected) return 1;
                    if (completed == timeout) return await ReplyAsync(pipe, Status.Timeout).ConfigureAwait(false);
                    byte[] bytes = await output.ConfigureAwait(false);
                    if (bytes == null) return await ReplyAsync(pipe, Status.OutputTooLarge).ConfigureAwait(false);
                    if (!process.WaitForExit(1000)) return await ReplyAsync(pipe, Status.Timeout).ConfigureAwait(false);
                    if (process.ExitCode != 0) return await ReplyAsync(pipe, Status.ExitError, process.ExitCode).ConfigureAwait(false);
                    if (bytes.Length == 0) return await ReplyAsync(pipe, Status.MissingOutput).ConfigureAwait(false);
                    await ReplyAsync(pipe, Status.Success).ConfigureAwait(false);
                    await pipe.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                    return 0;
                }
                finally
                {
                    timer.Cancel();
                    if (!process.HasExited)
                    {
                        try { process.Kill(); }
                        catch (InvalidOperationException) { }
                    }
                }
            }
        }

        private static string EncodeArgument(string value) =>
            "x" + Convert.ToBase64String(Encoding.UTF8.GetBytes(value ?? ""));

        private static string DecodeArgument(string value) =>
            Encoding.UTF8.GetString(Convert.FromBase64String(value.Substring(1)));

        private static async Task<int> ReplyAsync(Stream pipe, Status status, int error = 0)
        {
            var header = new byte[HeaderSize];
            header[0] = (byte)status;
            Buffer.BlockCopy(BitConverter.GetBytes(error), 0, header, 1, sizeof(int));
            await pipe.WriteAsync(header, 0, header.Length).ConfigureAwait(false);
            return status == Status.Success || status == Status.Started ? 0 : 1;
        }

        private static byte[] DecodeReply(byte[] reply)
        {
            if (reply == null || reply.Length < HeaderSize) throw new Failure("插件采集进程未返回有效状态");
            int error = BitConverter.ToInt32(reply, 1);
            switch ((Status)reply[0])
            {
                case Status.Started: return Array.Empty<byte>();
                case Status.Success:
                    if (reply.Length == HeaderSize) throw new Failure("插件未返回数据");
                    var result = new byte[reply.Length - HeaderSize];
                    Buffer.BlockCopy(reply, HeaderSize, result, 0, result.Length);
                    return result;
                case Status.LaunchFailed:
                    throw new Failure(error == 5 ? "Windows 拒绝启动插件（错误 5）" : $"插件启动失败（Windows 错误 {error}）");
                case Status.Timeout: throw new Failure("插件采集超时");
                case Status.MissingOutput: throw new Failure("插件运行后未返回数据");
                case Status.OutputTooLarge: throw new Failure("插件返回数据超过 64 KiB");
                case Status.ExitError: throw new Failure($"插件进程异常退出（代码 0x{error:X8}）");
                default: throw new Failure("插件采集进程发生错误");
            }
        }

        private static async Task<byte[]> ReadBoundedAsync(Stream stream, int limit)
        {
            using (var result = new MemoryStream())
            {
                var buffer = new byte[4096];
                for (int count; (count = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) != 0;)
                {
                    if (result.Length + count > limit) return null;
                    result.Write(buffer, 0, count);
                }
                return result.ToArray();
            }
        }
    }
}
