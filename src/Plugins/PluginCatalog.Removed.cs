using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualBasic.FileIO;

namespace deskmonitor
{
    internal sealed partial class PluginCatalog
    {
        internal IEnumerable<InstalledPlugin> Removed()
        {
            if (!Directory.Exists(_root)) yield break;
            RejectReparsePoint(_root);
            foreach (string path in Directory.EnumerateFileSystemEntries(_root, ".removed-*"))
            {
                InstalledPlugin file;
                try { file = InspectRemoved(path); }
                catch (Exception ex) when (IsCatalogError(ex))
                {
                    Logger.WarnOnce(path, "跳过无法验证的移除备份", ex);
                    continue;
                }
                yield return file;
            }
        }

        private InstalledPlugin InspectRemoved(string path)
        {
            string name = Path.GetFileName(path);
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), _root, StringComparison.OrdinalIgnoreCase)
                || !name.StartsWith(".removed-", StringComparison.Ordinal) || !Guid.TryParseExact(name.Substring(9), "N", out _))
                throw new InvalidDataException("无效的移除备份路径。");
            RejectReparsePoint(_root);
            RejectReparsePoint(path);
            if (File.Exists(path)) return new InstalledPlugin(ReadSingleFile(path, true), path, true);
            string manifest = Path.Combine(path, ManifestFile);
            RejectReparsePoint(manifest);
            RejectReparsePoint(Path.Combine(path, Executable));
            return new InstalledPlugin(ReadManifest(ManifestFile, () => File.OpenRead(manifest),
                new FileInfo(manifest).Length, true), path, false);
        }

        internal void ChangeRemoved(InstalledPlugin file, PluginGroup group, bool restore)
        {
            var current = InspectRemoved(file.Location);
            if (!file.SameFile(current)) throw new IOException("备份已变化，请刷新后重试。");
            if (!restore)
            {
                if (!file.SingleFile && Directory.EnumerateFileSystemEntries(file.Location).Count() != 2)
                    throw new IOException("备份目录还含其他文件，请在插件目录中手动检查。");
                if (file.SingleFile) FileSystem.DeleteFile(file.Location, UIOption.OnlyErrorDialogs,
                    RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
                else FileSystem.DeleteDirectory(file.Location, UIOption.OnlyErrorDialogs,
                    RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
                return;
            }
            string id = file.Manifest.Id;
            if (CheckInventory(id, group).Any(f => f.Version == current.Version))
                throw new IOException("此版本已存在，备份保留。");
            string target = Path.Combine(_root, FolderName(id) + (file.SingleFile ? SingleFileExtension : ""));
            if (file.SingleFile && (File.Exists(target) || Directory.Exists(target)))
                target = Temporary(FolderName(id) + "-") + SingleFileExtension;
            Move(file.Location, target, file.SingleFile);
            try
            {
                if (!Scan().Any(f => f.Location == target && f.Manifest.Id == id && f.Version == file.Version))
                    throw new IOException("恢复校验失败。");
            }
            catch { Move(target, file.Location, file.SingleFile); throw; }
        }
    }
}
