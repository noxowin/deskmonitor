using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace deskmonitor
{
    // Also compiled by the Windows PowerShell deployment tool. Keep this file C# 5 compatible.
    public static class InstallBackups
    {
        private const string ProgramFile = "DeskMonitor.exe";
        private const string Settings = "settings.yaml";
        private const string Receipt = "DeskMonitor.rollback-v1";
        private const string Stamp = "yyyyMMdd-HHmmss-fffffff";
        private const int Keep = 2;

        private static string Vault(string installation)
        {
            var dir = new DirectoryInfo(installation);
            if (dir.Parent == null || !dir.Exists || !Regular(dir.FullName))
                throw new IOException("无法确定安装目录。");
            string vault = Path.Combine(dir.Parent.FullName, dir.Name + ".Backups");
            if (!Directory.Exists(vault))
            {
                var acl = new DirectorySecurity();
                acl.SetAccessRuleProtection(true, false);
                using (var identity = WindowsIdentity.GetCurrent())
                {
                    foreach (var sid in new[] { identity.User,
                        new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                        new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
                        acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                            PropagationFlags.None, AccessControlType.Allow));
                }
                Directory.CreateDirectory(vault, acl);
            }
            if (!Regular(vault)) throw new IOException("备份目录不能是链接。");
            return vault;
        }

        private static bool Regular(string path)
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
        }

        public static string Digest(string path)
        {
            if (!Regular(path)) throw new IOException("无法备份链接文件。");
            using (var file = File.OpenRead(path))
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "");
        }

        private static string CopyVerified(string source, string destination)
        {
            var hash = Digest(source);
            File.Copy(source, destination);
            if (Digest(destination) != hash) throw new IOException("回滚副本校验失败。");
            return hash;
        }

        // Do not expire either previous snapshot until installation has succeeded.
        public static string Capture(string installation, string executable, string settings, DateTime when)
        {
            string vault = Vault(installation);
            string token = Guid.NewGuid().ToString("N");
            string pending = Path.Combine(vault, ".pending-" + token);
            string final = Path.Combine(vault, when.ToUniversalTime().ToString(Stamp, CultureInfo.InvariantCulture)
                + "-" + token);
            Directory.CreateDirectory(pending);
            if (!Regular(pending)) throw new IOException("临时备份目录不能是链接。");
            try
            {
                string program = CopyVerified(executable, Path.Combine(pending, ProgramFile));
                string config = !string.IsNullOrEmpty(settings) && File.Exists(settings)
                    ? CopyVerified(settings, Path.Combine(pending, Settings)) : "-";
                File.WriteAllLines(Path.Combine(pending, Receipt), new[] { program, config }, Encoding.ASCII);
                Directory.Move(pending, final);
                return final;
            }
            catch
            {
                try { DeleteKnown(pending); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        private static string VerifiedHash(string folder)
        {
            string name = Path.GetFileName(folder);
            DateTime time;
            Guid token;
            if (name.Length != Stamp.Length + 33 || name[Stamp.Length] != '-'
                || !DateTime.TryParseExact(name.Substring(0, Stamp.Length), Stamp, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out time)
                || !Guid.TryParseExact(name.Substring(Stamp.Length + 1), "N", out token) || !Regular(folder))
                return null;
            var receipt = new FileInfo(Path.Combine(folder, Receipt));
            if (!receipt.Exists || receipt.Length > 140 || !Regular(receipt.FullName)) return null;
            string[] lines = File.ReadAllLines(receipt.FullName, Encoding.ASCII);
            if (lines.Length != 2 || Directory.GetFileSystemEntries(folder).Length != (lines[1] == "-" ? 2 : 3))
                return null;
            if (lines[1] != "-" && Digest(Path.Combine(folder, Settings)) != lines[1]) return null;
            return Digest(Path.Combine(folder, ProgramFile)) == lines[0] ? lines[0] : null;
        }

        private static void DeleteKnown(string folder)
        {
            if (!Regular(folder)) return;
            foreach (string file in new[] { ProgramFile, Settings, Receipt })
            {
                string path = Path.Combine(folder, file);
                if (File.Exists(path) && Regular(path)) File.Delete(path);
            }
            Directory.Delete(folder, false);
        }

        public static void Discard(string installation, string snapshot)
        {
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(snapshot)), Vault(installation),
                StringComparison.OrdinalIgnoreCase) || VerifiedHash(snapshot) == null)
                throw new IOException("无法确认回滚副本，已保留。");
            DeleteKnown(snapshot);
        }

        public static void Prune(string installation)
        {
            // Treat different builds of the same version as distinct. Never recurse into unknown data.
            var kept = new HashSet<string>(StringComparer.Ordinal);
            foreach (var folder in Directory.GetDirectories(Vault(installation)).OrderByDescending(p => p, StringComparer.Ordinal))
            {
                string hash;
                try { hash = VerifiedHash(folder); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                if (hash == null) continue;
                if (kept.Count < Keep && kept.Add(hash)) continue;
                DeleteKnown(folder);
            }
        }
    }
}
