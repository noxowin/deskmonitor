using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using MonitorPlugin;

namespace deskmonitor
{
    internal sealed partial class PluginCatalog
    {
        // Keep untrusted downloads and extracted ZIP entries out of discovery until
        // validation and user confirmation have both completed.
        internal sealed class Package : IDisposable
        {
            internal string Path;
            internal bool SingleFile;
            internal Manifest Manifest;
            internal string Hash;
            internal Version Version => Version.Parse(Manifest.Version);

            public void Dispose()
            {
                if (Path == null) return;
                try
                {
                    if (SingleFile) File.Delete(Path);
                    else if (Directory.Exists(Path))
                    {
                        RejectReparsePoint(Path);
                        File.Delete(System.IO.Path.Combine(Path, ManifestFile));
                        File.Delete(System.IO.Path.Combine(Path, Executable));
                        Directory.Delete(Path);
                    }
                }
                catch (Exception ex) when (IsCatalogError(ex)) { Logger.Warn("清理插件暂存失败", ex); }
            }
        }

        internal Package Prepare(string source, OfficialReleases.Plugin official)
        {
            EnsureRoot();
            bool single = official != null || IsSingleFile(source);
            if (!single && !string.Equals(Path.GetExtension(source), ".zip", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择 .plugin 或旧版 ZIP 插件");
            var package = new Package { Path = Temporary(".install-"), SingleFile = single };
            try
            {
                if (official != null)
                {
                    package.Hash = official.Package.Download(package.Path);
                    package.Manifest = ReadSingleFile(package.Path);
                    if (package.Manifest.Id != official.Id || package.Version != official.Package.Version)
                        throw new InvalidDataException("插件清单与官方发布的 ID 或版本不符。");
                }
                else if (single)
                {
                    ReadSingleFile(source);
                    File.Copy(source, package.Path);
                    package.Manifest = ReadSingleFile(package.Path);
                }
                else
                {
                    using var zip = ZipFile.OpenRead(source);
                    var metadata = FindEntry(zip, ManifestFile);
                    var binary = FindEntry(zip, Executable);
                    package.Manifest = ReadManifest(ManifestFile, metadata.Open, metadata.Length);
                    if (binary.Length < 2 || binary.Length > MaxProgramBytes)
                        throw new InvalidDataException("plugin.exe 大小超出支持范围");
                    using (var header = binary.Open())
                        if (header.ReadByte() != 'M' || header.ReadByte() != 'Z')
                            throw new InvalidDataException("plugin.exe 必须为 Windows 可执行文件");
                    Directory.CreateDirectory(package.Path);
                    CopyEntry(metadata, package.Path, MaxManifestBytes);
                    CopyEntry(binary, package.Path, MaxProgramBytes);
                }
                return package;
            }
            catch { package.Dispose(); throw; }
        }

        private string Temporary(string prefix) => Path.Combine(_root, prefix + Guid.NewGuid().ToString("N"));

        private static void Move(string from, string to, bool single)
        {
            if (single) File.Move(from, to);
            else Directory.Move(from, to);
        }

        // Never move a different file that happened to appear under a stale card.
        internal void Validate(PluginGroup expected) => CheckInventory(expected.Id, expected);

        private InstalledPlugin[] CheckInventory(string id, PluginGroup expected)
        {
            RejectReparsePoint(_root);
            var current = Scan().Where(p => p.Manifest.Id == id).ToArray();
            if (expected == null ? current.Length != 0 :
                expected.Id != id || current.Length != expected.Files.Length ||
                current.Any(p => !expected.Files.Any(p.SameFile)))
                throw new IOException("插件目录已变化，请确认列表后重试。");
            return current;
        }

        internal InstalledPlugin Commit(Package package, PluginGroup expected)
        {
            string id = package.Manifest.Id;
            var files = CheckInventory(id, expected);
            if (files.Any(p => p.Version == package.Version))
                throw new InvalidOperationException("此版本已安装。");
            if (package.Hash != null && expected?.Automatic != null && package.Version <= expected.Automatic.Version)
                throw new InvalidOperationException("已安装相同或更新的兼容版本。");
            if (!string.Equals(Path.GetDirectoryName(package.Path), _root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("无效的插件暂存路径。");
            RejectReparsePoint(package.Path);
            if (package.Hash != null) OfficialReleases.VerifySha256(package.Path, package.Hash);

            // A legacy directory can coexist with a single file. Never overwrite
            // an unselected duplicate, an incompatible copy or an unrelated ID.
            var previous = expected?.Selected;
            if (previous?.SingleFile != package.SingleFile) previous = null;
            string target = Path.Combine(_root, FolderName(id) + (package.SingleFile ? SingleFileExtension : ""));
            if (File.Exists(target) || Directory.Exists(target))
            {
                if (previous != null) target = previous.Location;
                else if (package.SingleFile) target = Temporary(FolderName(id) + "-") + SingleFileExtension;
                else throw new IOException("同名目录已存在，请先处理该目录中的版本。");
            }

            string backup = Temporary(".backup-");
            bool saved = false, published = false;
            try
            {
                if (previous != null && package.SingleFile && string.Equals(previous.Location, target, StringComparison.OrdinalIgnoreCase))
                {
                    File.Replace(package.Path, target, backup);
                    saved = published = true;
                }
                else
                {
                    if (previous != null)
                    {
                        Move(previous.Location, backup, previous.SingleFile);
                        saved = true;
                    }
                    Move(package.Path, target, package.SingleFile);
                    published = true;
                }
                var installed = Scan().SingleOrDefault(p => string.Equals(p.Location, target, StringComparison.OrdinalIgnoreCase));
                if (installed == null || installed.Manifest.Id != id || installed.Version != package.Version || installed.Incompatible != null)
                    throw new InvalidDataException("安装后插件校验失败。");
                if (package.Hash != null) OfficialReleases.VerifySha256(target, package.Hash);
                package.Path = null;
                return installed;
            }
            catch
            {
                if (published) Move(target, package.Path, package.SingleFile);
                if (saved) Move(backup, previous.Location, previous.SingleFile);
                throw;
            }
        }

        internal void RemoveFiles(PluginGroup expected, InstalledPlugin[] targets)
        {
            var current = CheckInventory(expected.Id, expected);
            if (targets.Length == 0 || targets.Any(t => !current.Any(t.SameFile)))
                throw new IOException("待移除文件已变化。");
            var removed = new Stack<(InstalledPlugin File, string Backup)>();
            try
            {
                foreach (var file in targets)
                {
                    string backup = Temporary(".removed-");
                    Move(file.Location, backup, file.SingleFile);
                    removed.Push((file, backup));
                }
            }
            catch
            {
                foreach (var entry in removed) Move(entry.Backup, entry.File.Location, entry.File.SingleFile);
                throw;
            }
        }
    }
}
