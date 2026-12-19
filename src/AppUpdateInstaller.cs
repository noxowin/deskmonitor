using System;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace deskmonitor
{
    internal static class AppUpdateInstaller
    {
        internal const string Argument = "--apply-official-update";
        internal const string CleanupArgument = "--finish-official-update";
        private const string FolderPrefix = ".deskmonitor-update-";
        private const string HelperName = "update-helper.exe";

        internal static void Prepare(OfficialReleases.Package package)
        {
            if (!VersionInfo.IsNewerStable(package.Version)) throw new InvalidOperationException("仅可安装较新的版本。");
            using (var current = Process.GetCurrentProcess())
            {
                string target = current.MainModule.FileName;
                string token = Guid.NewGuid().ToString("N");
                string staging = StagePath(Path.GetDirectoryName(target), token);
                Directory.CreateDirectory(staging, StagingSecurity());
                try
                {
                    string download = Path.Combine(staging, OfficialReleases.AppFileName);
                    string hash = package.Download(download);
                    ValidateApp(download, package.Version);
                    string helper = Path.Combine(staging, HelperName);
                    File.Copy(target, helper, overwrite: false);
                    using (var ready = new EventWaitHandle(false, EventResetMode.AutoReset, ReadyEvent(token)))
                    using (var worker = Start(helper, $"{Argument} {current.Id} {token} {hash} {package.Version}"))
                    {
                        if (!ready.WaitOne(TimeSpan.FromSeconds(10)))
                            throw new IOException("无法启动更新程序。请重试。");
                    }
                }
                catch
                {
                    CleanStage(staging);
                    throw;
                }
            }
        }

        internal static int Apply(string[] args)
        {
            if (args.Length != 5 || !int.TryParse(args[1], out int parentId) || !ValidToken(args[2])
                || !Version.TryParse(args[4], out var version) || !VersionInfo.IsNewerStable(version)) return 1;

            string token = args[2];
            string staging = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
            string parentFolder = Path.GetDirectoryName(staging);
            if (parentFolder == null || !SamePath(staging, StagePath(parentFolder, token))) return 1;

            string target;
            string download = Path.Combine(staging, OfficialReleases.AppFileName);
            try
            {
                using (var parent = Process.GetProcessById(parentId))
                {
                    // Hold the process object open across the handoff and wait for this exact instance.
                    if (parent.Handle == IntPtr.Zero) return 1;
                    target = parent.MainModule.FileName;
                    if (!SamePath(Path.GetDirectoryName(target), parentFolder)
                        || IsReparsePoint(staging) || IsReparsePoint(download) || IsReparsePoint(target)) return 1;
                    OfficialReleases.VerifySha256(download, args[3]);
                    ValidateApp(download, version);
                    using (var ready = EventWaitHandle.OpenExisting(ReadyEvent(token))) ready.Set();
                    if (!parent.WaitForExit(30000)) return 1;
                }
            }
            catch (Exception ex)
            {
                Logger.Error("应用更新程序未能就绪", ex);
                return 1;
            }

            // Immediate rollback stays on the same volume. The retained copy is independent
            // of the private staging ACL and never lives beside the running executable.
            string backup = Path.Combine(staging, "rollback.exe");
            string snapshot = null;
            byte[] access = null;
            bool replaced = false;
            try
            {
                OfficialReleases.VerifySha256(download, args[3]);
                access = CaptureAccess(target);
                snapshot = InstallBackups.Capture(parentFolder, target,
                    Path.Combine(parentFolder, "settings.yaml"), DateTime.UtcNow);
                File.Replace(download, target, backup);
                replaced = true;
                RestoreAccess(target, access);
                OfficialReleases.VerifySha256(target, args[3]);
                using (Start(target, $"{CleanupArgument} {token}")) { }
            }
            catch (Exception ex)
            {
                Logger.Error("应用更新失败，尝试恢复原版本", ex);
                try
                {
                    if (replaced || File.Exists(backup))
                    {
                        if (File.Exists(target)) File.Replace(backup, target, null);
                        else File.Move(backup, target);
                        if (access != null) RestoreAccess(target, access);
                    }
                    using (Start(target, $"{CleanupArgument} {token}")) { }
                    if (snapshot != null)
                    {
                        try { InstallBackups.Discard(parentFolder, snapshot); }
                        catch (Exception cleanup) { Logger.Warn("已恢复旧版本，保留额外回滚副本", cleanup); }
                    }
                }
                catch (Exception restore) { Logger.Error("应用更新恢复失败", restore); }
                System.Windows.MessageBox.Show("安装更新失败。" + Environment.NewLine + ex.Message,
                    "DeskMonitor 更新", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                return 1;
            }
            // A housekeeping error must never roll back a running successor.
            try { File.Delete(backup); }
            catch (Exception ex) { Logger.Warn("无法清除临时回滚程序", ex); }
            PruneBackups(parentFolder);
            return 0;
        }

        private static void PruneBackups(string folder)
        {
            try { InstallBackups.Prune(folder); }
            catch (Exception ex) { Logger.Warn("无法清理旧版程序备份", ex); }
        }

        // ReplaceFile can leave inherited ACEs from the private staging directory.
        // Reapply the original DACL at the destination, without copying owner or audit data.
        internal static byte[] CaptureAccess(string path) =>
            File.GetAccessControl(path, AccessControlSections.Access).GetSecurityDescriptorBinaryForm();

        internal static void RestoreAccess(string path, byte[] descriptor)
        {
            // SetAccessControl clears the modified flags. Rollback must use a fresh object.
            var access = new FileSecurity();
            access.SetSecurityDescriptorBinaryForm(descriptor, AccessControlSections.Access);
            File.SetAccessControl(path, access);
        }

        internal static void CleanAfterRestart(string token)
        {
            if (!ValidToken(token)) return;
            string staging = StagePath(AppDomain.CurrentDomain.BaseDirectory, token);
            // The first upgrade from older builds still runs their old helper.
            // Only refresh inheritance for the exact stale staging ACL on our own exe.
            try
            {
                if (Directory.Exists(staging) && !IsReparsePoint(staging))
                    RefreshStagingInheritance(typeof(AppUpdateInstaller).Assembly.Location);
            }
            catch (Exception ex) { Logger.Warn("更新后无法恢复主程序继承权限", ex); }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (Directory.Exists(staging) && !IsReparsePoint(staging))
                        ImportLegacyBackup(AppDomain.CurrentDomain.BaseDirectory, token);
                }
                catch (Exception ex) { Logger.Warn("无法归档旧更新程序生成的备份，原文件已保留", ex); }
                for (int i = 0; i < 10 && !CleanStage(staging); i++) Thread.Sleep(500);
            });
        }

        // Only the previous helper's exact token and target version qualify. Never sweep the install folder.
        internal static void ImportLegacyBackup(string folder, string token)
        {
            if (!ValidToken(token)) return;
            string old = Path.Combine(folder, $"DeskMonitor-before-{VersionInfo.CurrentVersion}-{token}.backup");
            if (!File.Exists(old) || IsReparsePoint(old)
                || System.Reflection.AssemblyName.GetAssemblyName(old).Name != "DeskMonitor") return;
            string snapshot = InstallBackups.Capture(folder, old, Path.Combine(folder, "settings.yaml"), DateTime.UtcNow);
            if (InstallBackups.Digest(old) != InstallBackups.Digest(Path.Combine(snapshot, OfficialReleases.AppFileName)))
                throw new IOException("旧更新备份已发生变化。");
            File.Delete(old);
            PruneBackups(folder);
        }

        internal static void RefreshStagingInheritance(string path)
        {
            if (IsReparsePoint(path)) return;
            var access = File.GetAccessControl(path, AccessControlSections.Access);
            RestoreStagingAccess(path, access);
        }

        private static void RestoreStagingAccess(string path, FileSecurity access)
        {
            if (access.AreAccessRulesProtected) return;
            var rules = access.GetAccessRules(true, true, typeof(SecurityIdentifier));
            if (rules.Count != 2) return;
            bool admins = false, system = false;
            foreach (FileSystemAccessRule rule in rules)
            {
                if (!rule.IsInherited || rule.AccessControlType != AccessControlType.Allow
                    || rule.FileSystemRights != FileSystemRights.FullControl) return;
                var sid = (SecurityIdentifier)rule.IdentityReference;
                admins |= sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
                system |= sid.IsWellKnown(WellKnownSidType.LocalSystemSid);
            }
            if (!admins || !system) return;
            access.SetAccessRuleProtection(false, false);
            File.SetAccessControl(path, access);
        }

        private static bool CleanStage(string staging)
        {
            try
            {
                if (!Directory.Exists(staging)) return true;
                if (IsReparsePoint(staging)) return true;
                File.Delete(Path.Combine(staging, OfficialReleases.AppFileName));
                File.Delete(Path.Combine(staging, HelperName));
                Directory.Delete(staging);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static void ValidateApp(string path, Version version)
        {
            var assembly = System.Reflection.AssemblyName.GetAssemblyName(path);
            if (assembly.Name != "DeskMonitor" || !Equals(assembly.Version, new Version(version.Major, version.Minor,
                Math.Max(0, version.Build), Math.Max(0, version.Revision))))
                throw new InvalidDataException("下载的主程序与发布版本不一致。");
        }

        private static string StagePath(string root, string token) => Path.Combine(root, FolderPrefix + token);
        private static DirectorySecurity StagingSecurity()
        {
            // The elevated worker and the verified payload live together until the swap.
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            security.SetOwner(admins);
            foreach (var identity in new[] { admins, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
                security.AddAccessRule(new FileSystemAccessRule(identity, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            return security;
        }

        private static bool ValidToken(string value) => Guid.TryParseExact(value, "N", out _);
        private static string ReadyEvent(string token) => @"Local\DeskMonitor.Update." + token;
        private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        private static bool IsReparsePoint(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

        private static Process Start(string executable, string arguments) => Process.Start(new ProcessStartInfo(executable, arguments)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable),
        }) ?? throw new IOException("无法启动 DeskMonitor。");
    }
}
