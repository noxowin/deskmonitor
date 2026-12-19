using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace deskmonitor
{
    internal static class ExplorerRegistration
    {
        private const string Id = "{D74D6056-A0AA-43F5-B746-198F653BB521}";
        private const string Class = @"Software\Classes\CLSID\" + Id;
        private const string Verb = @"Software\Classes\*\shell\DeskMonitor.Share";
        private const string State = @"Software\DeskMonitor\FileSharing";
        private static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr first, IntPtr second);

        private static byte[] Resource(string name)
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                ?? throw new FileNotFoundException(name);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }

        private static void WriteOnce(string file, byte[] data)
        {
            if (File.Exists(file))
            {
                if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint) ||
                    !File.ReadAllBytes(file).SequenceEqual(data)) throw new IOException("文件分享组件校验失败。");
                return;
            }
            using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(data, 0, data.Length);
        }

        private static bool Package(string manifest, bool remove)
        {
            // Loose registration is for local developer machines only. Never enable developer mode.
            try
            {
                var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
                {
                    UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                    Arguments = "-NoProfile -NonInteractive -Command \"& { $ErrorActionPreference='Stop'; " +
                        (remove ? "Get-AppxPackage -Name DeskMonitor.LocalShare | Where-Object Publisher -eq 'CN=DeskMonitorLocal' | Remove-AppxPackage"
                            : "Add-AppxPackage -Register $env:DESK_SHARE_MANIFEST -ExternalLocation $env:DESK_SHARE_HOST") + " }\""
                };
                info.EnvironmentVariables["DESK_SHARE_MANIFEST"] = manifest ?? "";
                info.EnvironmentVariables["DESK_SHARE_HOST"] = Root;
                using var process = Process.Start(info);
                process.WaitForExit();
                return process.ExitCode == 0;
            }
            catch (Exception ex) { Logger.Warn("文件菜单应用身份注册不可用", ex); return false; }
        }

        internal static string Configure(bool enabled)
        {
            using var previous = Registry.CurrentUser.OpenSubKey(State);
            bool owned = string.Equals(previous?.GetValue("Owner") as string, Root, StringComparison.OrdinalIgnoreCase);
            bool packaged = owned && previous.GetValue("Modern") is int value && value == 1;
            if (!enabled)
            {
                if (!owned) return null;
                if (packaged && !Package(null, true)) throw new IOException("无法注销文件分享菜单。");
                Registry.CurrentUser.DeleteSubKeyTree(Verb, false);
                Registry.CurrentUser.DeleteSubKeyTree(Class, false);
                Registry.CurrentUser.DeleteSubKeyTree(State, false);
                SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
                return null;
            }
            if (!Environment.Is64BitProcess) throw new NotSupportedException("文件右键分享需要 x64 Windows。");
            byte[] dll = Resource("DeskMonitor.Share.dll");
            using var hash = SHA256.Create();
            string name = "Share-" + BitConverter.ToString(hash.ComputeHash(dll), 0, 8).Replace("-", "");
            string folder = Path.Combine(Root, name);
            Directory.CreateDirectory(folder);
            if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("分享组件目录不安全。");
            string binary = Path.Combine(folder, "ShareCommand.dll");
            WriteOnce(binary, dll);
            using var state = Registry.CurrentUser.CreateSubKey(State);
            state.SetValue("Owner", Root);
            using (var server = Registry.CurrentUser.CreateSubKey(Class + @"\InprocServer32"))
            {
                server.SetValue("", binary);
                server.SetValue("ThreadingModel", "Apartment");
            }
            using (var verb = Registry.CurrentUser.CreateSubKey(Verb))
            {
                verb.SetValue("MUIVerb", "通过 DeskMonitor 分享…");
                verb.SetValue("Icon", Path.Combine(Root, "DeskMonitor.exe"));
                verb.SetValue("MultiSelectModel", "Player");
                verb.SetValue("ExplorerCommandHandler", Id);
            }
            bool modern = int.TryParse(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion",
                "CurrentBuildNumber", "") as string, out int build) && build >= 22000;
            if (modern && Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock",
                "AllowDevelopmentWithoutDevLicense", 0) is int dev && dev == 1)
            {
                string manifest = Path.Combine(folder, "AppxManifest.xml");
                WriteOnce(manifest, Resource("Share.appxmanifest"));
                WriteOnce(Path.Combine(folder, "Share.png"), Resource("Share.png"));
                if (!packaged || !Equals(state.GetValue("Binary"), binary)) packaged = Package(manifest, false);
                state.SetValue("Modern", packaged ? 1 : 0);
                state.SetValue("Binary", binary);
            }
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
            return modern && !packaged ? "文件分享已加入“显示更多选项”。" : "文件分享菜单已注册。";
        }
    }
}
