using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;
using MonitorPlugin;

namespace deskmonitor
{
    internal sealed class InstalledPlugin
    {
        internal static InstalledPlugin Example(string id, bool battery) =>
            new InstalledPlugin(new Manifest { Id = id, Name = id, Version = "1.0.0", MultiDisplayItems = battery, BatteryPanel = battery });
        private InstalledPlugin(Manifest example) { Manifest = example; }
        public InstalledPlugin(Manifest manifest, string location, bool singleFile)
        {
            Manifest = manifest;
            Location = location;
            SingleFile = singleFile;
            LastWriteTimeUtc = File.GetLastWriteTimeUtc(Exe);
            FileLength = new FileInfo(Exe).Length;
            try { PluginCatalog.CheckCompatibility(manifest); }
            catch (InvalidDataException ex) { Incompatible = ex.Message; }
        }

        public Manifest Manifest { get; }
        public string Location { get; }
        public bool SingleFile { get; }
        public string Exe => SingleFile ? Location : Path.Combine(Location, PluginCatalog.Executable);
        public string Name => Manifest.Name;
        public DateTime LastWriteTimeUtc { get; }
        public long FileLength { get; }
        public string Incompatible { get; }
        public string FileName => Path.GetFileName(Location);
        public Version Version => Version.Parse(Manifest.Version);
        public bool SupportsFileShare => Incompatible == null && Manifest.FileShare && Manifest.DevicePanel && Manifest.LiveStatus;

        internal bool AllowsExplorerShare(PluginPreference preference) =>
            SupportsFileShare && preference != null && preference.Id == Manifest.Id && preference.Enabled && preference.Explorer == true;

        public bool SameFile(InstalledPlugin other) => other != null && Exe == other.Exe
            && Manifest.Id == other.Manifest.Id && Incompatible == other.Incompatible
            && Manifest.Version == other.Manifest.Version && LastWriteTimeUtc == other.LastWriteTimeUtc
            && FileLength == other.FileLength && Name == other.Name
            && Manifest.IntervalSeconds == other.Manifest.IntervalSeconds && Manifest.LiveStatus == other.Manifest.LiveStatus
            && Manifest.MultiDisplayItems == other.Manifest.MultiDisplayItems && Manifest.BatteryPanel == other.Manifest.BatteryPanel
            && Manifest.DevicePanel == other.Manifest.DevicePanel && Manifest.PanelSettings == other.Manifest.PanelSettings
            && Manifest.FileShare == other.Manifest.FileShare;
    }

    internal sealed partial class PluginCatalog
    {
        internal const string Executable = "plugin.exe";
        internal const string SingleFileExtension = ".plugin";
        private static readonly byte[] TrailerMagic = Encoding.ASCII.GetBytes("DeskMonitorPlugin1");
        private const string ManifestFile = "manifest.json";
        private const int MaxManifestBytes = 16 * 1024;
        private const int MaxProgramBytes = 100 * 1024 * 1024;
        private static readonly Regex PluginId = new Regex(@"^[a-z][a-z0-9-]*(?:\.[a-z0-9-]+)+$");
        private static readonly Regex InputFile = new Regex(@"^[\p{L}\p{N}_ -][\p{L}\p{N} ._()-]{0,79}\.[\p{L}\p{N}]{1,10}$");
        private readonly string _root;

        public PluginCatalog(string root) => _root = Path.GetFullPath(root);
        public string Root => _root;

        internal static bool IsSingleFile(string path) =>
            string.Equals(Path.GetExtension(path), SingleFileExtension, StringComparison.OrdinalIgnoreCase);

        public void EnsureRoot()
        {
            Directory.CreateDirectory(_root);
            RejectReparsePoint(_root);
        }

        internal IReadOnlyList<InstalledPlugin> Scan()
        {
            var found = new List<InstalledPlugin>();
            if (!Directory.Exists(_root)) return found;
            RejectReparsePoint(_root);
            foreach (string file in Directory.EnumerateFiles(_root).Where(IsSingleFile))
            {
                try { found.Add(new InstalledPlugin(ReadSingleFile(file, true), file, singleFile: true)); }
                catch (Exception ex) when (IsCatalogError(ex))
                {
                    Logger.WarnOnce(file, "读取单文件插件失败", ex);
                }
            }
            foreach (string directory in Directory.EnumerateDirectories(_root, "plugin-*"))
            {
                try
                {
                    string manifest = Path.Combine(directory, ManifestFile);
                    string executable = Path.Combine(directory, Executable);
                    RejectReparsePoint(directory);
                    RejectReparsePoint(manifest);
                    RejectReparsePoint(executable);
                    var definition = ReadManifest(ManifestFile, () => File.OpenRead(manifest),
                        new FileInfo(manifest).Length, true);
                    if (!string.Equals(Path.GetFileName(directory), FolderName(definition.Id), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("插件目录与 ID 不匹配");
                    found.Add(new InstalledPlugin(definition, directory, singleFile: false));
                }
                catch (Exception ex) when (IsCatalogError(ex))
                {
                    Logger.WarnOnce(directory, "读取插件清单失败", ex);
                }
            }
            return found;
        }

        internal PluginGroup[] Inventory(IEnumerable<PluginPreference> preferences) =>
            Scan().GroupBy(plugin => plugin.Manifest.Id, StringComparer.Ordinal)
                .Select(group => new PluginGroup(group, preferences.FirstOrDefault(p => p?.Id == group.Key)))
                .OrderBy(group => group.Display.Name, StringComparer.CurrentCulture)
                .ThenBy(group => group.Id, StringComparer.Ordinal).ToArray();

        private static Manifest ReadSingleFile(string path, bool inventory = false)
        {
            RejectReparsePoint(path);
            using (var stream = File.OpenRead(path))
            using (var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true))
            {
                int trailerLength = sizeof(int) + TrailerMagic.Length;
                if (stream.Length <= 2 + trailerLength || stream.Length > MaxProgramBytes + MaxManifestBytes + trailerLength)
                    throw new InvalidDataException("单文件插件大小无效");
                if (reader.ReadByte() != 'M' || reader.ReadByte() != 'Z')
                    throw new InvalidDataException("单文件插件必须包含 Windows 可执行程序");
                stream.Seek(-trailerLength, SeekOrigin.End);
                int length = reader.ReadInt32();
                if (!reader.ReadBytes(TrailerMagic.Length).SequenceEqual(TrailerMagic)
                    || length <= 0 || length > MaxManifestBytes || stream.Length - trailerLength - length < 2)
                    throw new InvalidDataException("缺少有效的 DeskMonitor 插件清单");
                stream.Seek(-trailerLength - length, SeekOrigin.End);
                byte[] manifest = reader.ReadBytes(length);
                if (manifest.Length != length) throw new EndOfStreamException();
                return ReadManifest(ManifestFile, () => new MemoryStream(manifest, writable: false), length, inventory);
            }
        }

        private static bool IsCatalogError(Exception ex) => ex is IOException || ex is UnauthorizedAccessException
            || ex is SerializationException || ex is InvalidDataException || ex is System.Xml.XmlException;

        private static string FolderName(string id) => "plugin-" + id;

        private static Manifest ReadManifest(string name, Func<Stream> open, long length, bool inventory = false)
        {
            if (length <= 0 || length > MaxManifestBytes)
                throw new InvalidDataException(name + " 大小无效");
            Manifest manifest;
            using (var stream = open()) manifest = Protocol.Read<Manifest>(stream);
            if (manifest == null || manifest.ApiVersion != Protocol.Version)
                throw new InvalidDataException("插件 API 版本不受支持");
            if (manifest.Id == null || manifest.Id.Length > 64 || !PluginId.IsMatch(manifest.Id)
                || string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 60
                || !Version.TryParse(manifest.Version, out _) || manifest.IntervalSeconds < 5 || manifest.IntervalSeconds > 3600
                || manifest.Description?.Length > 500 || manifest.InputFileLabel?.Length > 60
                || (manifest.OpenLabel != null && (string.IsNullOrWhiteSpace(manifest.OpenLabel) || manifest.OpenLabel.Length > 60))
                || manifest.InputFileName != null && !InputFile.IsMatch(manifest.InputFileName))
                throw new InvalidDataException(name + " 字段无效");
            if (!inventory) CheckCompatibility(manifest);
            return manifest;
        }

        internal static void CheckCompatibility(Manifest manifest)
        {
            if (manifest.DevicePanel && manifest.BatteryPanel)
                throw new InvalidDataException("插件清单只能选择一种详情面板。");
            if (manifest.FileShare && !manifest.DevicePanel)
                throw new InvalidDataException("fileShare 需要 devicePanel 以选择接收设备并确认发送。");
            if (manifest.MinHostVersion != null)
            {
                if (!Version.TryParse(manifest.MinHostVersion, out var minimum))
                    throw new InvalidDataException("插件清单的 minHostVersion 必须是数字版本号。");
                if (minimum.Revision == 0) minimum = new Version(minimum.Major, minimum.Minor, minimum.Build);
                if (minimum > VersionInfo.CurrentVersion)
                    throw new InvalidDataException($"此插件需要 DeskMonitor {minimum} 或更高版本，当前为 {VersionInfo.Current}。");
            }
            foreach (var capability in manifest.RequiredCapabilities ?? Array.Empty<string>())
            {
                switch (capability)
                {
                    case "openLabel":
                    case "iconOnly":
                    case "liveStatus":
                    case "devicePanel":
                    case "fileShare":
                    case "panelSettings":
                    case "deviceSymbols":
                    case "multiDisplayItems":
                    case "batteryPanel":
                        break;
                    default:
                        if (string.IsNullOrWhiteSpace(capability) || capability.Length > 64)
                            throw new InvalidDataException("插件清单的 requiredCapabilities 包含无效名称。");
                        throw new InvalidDataException($"当前 DeskMonitor 不支持插件所需的功能「{capability}」，请检查主程序更新。");
                }
            }
            if ((manifest.DevicePanel || manifest.PanelSettings) && !manifest.LiveStatus)
                throw new InvalidDataException("设备面板和内嵌设置需要启用 liveStatus。");
        }

        private static ZipArchiveEntry FindEntry(ZipArchive zip, string name)
        {
            ZipArchiveEntry found = null;
            foreach (var entry in zip.Entries)
            {
                if (!string.Equals(entry.FullName, name, StringComparison.OrdinalIgnoreCase)) continue;
                if (found != null) throw new InvalidDataException("ZIP 有重复的 " + name);
                found = entry;
            }
            return found ?? throw new InvalidDataException("ZIP 根目录缺少 " + name);
        }

        private static void CopyEntry(ZipArchiveEntry entry, string directory, int maxBytes)
        {
            string name = entry.FullName.Equals(Executable, StringComparison.OrdinalIgnoreCase) ? Executable : ManifestFile;
            using (var input = entry.Open())
            using (var output = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write))
            {
                var buffer = new byte[8192];
                for (int count; (count = input.Read(buffer, 0, buffer.Length)) != 0;)
                {
                    if (output.Length + count > maxBytes) throw new InvalidDataException("插件包条目超过大小限制");
                    output.Write(buffer, 0, count);
                }
            }
        }

        private static void RejectReparsePoint(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("插件不支持使用链接作为目录或程序文件");
        }
    }
}
