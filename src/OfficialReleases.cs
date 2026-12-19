using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace deskmonitor
{
    internal static class OfficialReleases
    {
        internal const string AppRepository = "noxowin/deskmonitor";
        internal const string PluginRepository = "noxowin/deskmonitor-plugins";
        internal const string AppFileName = "DeskMonitor.exe";
        private const long MaxPackageBytes = 101L * 1024 * 1024;
        private const int MaxMetadataBytes = 4 * 1024 * 1024;
        private static readonly Regex HashPattern = new Regex(@"\A[0-9a-fA-F]{64}\z");
        private static readonly Regex PluginTag = new Regex(@"\A([a-z][a-z0-9-]{0,54})-v(\d+(?:\.\d+){1,3})\z");
        private static readonly Regex PluginAsset = new Regex(@"\A([a-z][a-z0-9-]{0,54})\.plugin\z");

        internal sealed class Package
        {
            internal Package(string repository, Release release, Asset asset, Version version)
            {
                Repository = repository;
                Release = release;
                Asset = asset;
                Version = version;
            }

            private string Repository { get; }
            private Release Release { get; }
            private Asset Asset { get; }
            public string Tag => Release.Tag;
            public string FileName => Asset.Name;
            public string Label => Asset.Label;
            public Version Version { get; }

            internal string Download(string destination)
            {
                string sha = ReadHash();
                using (var response = Open(AssetUri(Repository, Tag, FileName), download: true))
                using (var input = response.GetResponseStream())
                using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    long size = CopyBounded(input, output, Math.Min(Asset.Size, MaxPackageBytes));
                    if (size != Asset.Size) throw new InvalidDataException("下载文件大小与发布记录不符。");
                }
                VerifySha256(destination, sha);
                return sha;
            }

            private string ReadHash()
            {
                const string prefix = "sha256:";
                string digest = Asset.Digest;
                if (digest?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true
                    && HashPattern.IsMatch(digest.Substring(prefix.Length))) return digest.Substring(prefix.Length);

                var sums = Release.FindAsset("SHA256SUMS.txt");
                if (sums == null || sums.Size > 64 * 1024) throw new InvalidDataException("发布页未提供 SHA-256 校验值。");
                using (var data = Read(AssetUri(Repository, Tag, sums.Name), 64 * 1024, download: true))
                using (var reader = new StreamReader(data, Encoding.UTF8))
                {
                    for (string line; (line = reader.ReadLine()) != null;)
                    {
                        if (line.Length <= 65 || !char.IsWhiteSpace(line[64])) continue;
                        string name = line.Substring(64).TrimStart().TrimStart('*');
                        string hash = line.Substring(0, 64);
                        if (name == FileName && HashPattern.IsMatch(hash)) return hash;
                    }
                }
                throw new InvalidDataException("找不到该文件的 SHA-256 校验值。");
            }
        }

        [DataContract]
        internal sealed class Release
        {
            [DataMember(Name = "tag_name")] public string Tag { get; set; }
            [DataMember(Name = "draft")] public bool Draft { get; set; }
            [DataMember(Name = "prerelease")] public bool Prerelease { get; set; }
            [DataMember(Name = "assets")] public Asset[] Assets { get; set; }
            internal bool Stable => !Draft && !Prerelease && !string.IsNullOrEmpty(Tag);
            internal Asset FindAsset(string name) => Assets?.FirstOrDefault(asset => asset?.Name == name
                && asset.Size > 0 && asset.Size <= MaxPackageBytes);
        }

        [DataContract]
        internal sealed class Asset
        {
            [DataMember(Name = "name")] public string Name { get; set; }
            [DataMember(Name = "label")] public string Label { get; set; }
            [DataMember(Name = "size")] public long Size { get; set; }
            [DataMember(Name = "digest")] public string Digest { get; set; }
        }

        internal sealed class Plugin
        {
            internal Plugin(string slug, Package package)
            {
                Id = "monitor." + slug;
                Package = package;
                // Optional label supplied by the official repository. Never used for identity or URLs.
                string[] info = package?.Label?.Split(new[] { " | " }, StringSplitOptions.None);
                if (info?.Length == 2 && info[0].Trim().Length is > 0 and <= 48 &&
                    info[1].Trim().Length is > 0 and <= 200 && !package.Label.Any(char.IsControl))
                {
                    Name = info[0].Trim();
                    Description = info[1].Trim();
                    return;
                }
                switch (slug)
                {
                    case "peripheral-battery":
                        Name = "外设电量";
                        Description = "在任务栏查看无线鼠标、键盘、耳机和手柄的电量。";
                        break;
                    case "device-power":
                        Name = "电脑电源";
                        Description = "显示电脑电池电量、充电状态和预计续航。";
                        break;
                    case "huawei-share":
                        Name = "华为分享";
                        Description = "与附近设备收发文件。";
                        break;
                    case "localsend":
                        Name = "LocalSend";
                        Description = "在局域网内发现设备并收发文件。";
                        break;
                    case "day-progress":
                        Name = "今日进度";
                        Description = "在任务栏查看一天的进度。";
                        break;
                    default:
                        Name = slug;
                        Description = "";
                        break;
                }
            }

            public string Id { get; }
            public string Name { get; }
            public string Description { get; }
            public Package Package { get; }
        }

        internal static Package LatestApp()
        {
            var release = Get<Release>(AppRepository, "latest");
            if (release?.Stable != true || !Version.TryParse(release.Tag.TrimStart('v'), out var version))
                throw new InvalidDataException("官方发布的版本号无效。");
            var asset = release.FindAsset(AppFileName) ?? throw new InvalidDataException("官方发布缺少 DeskMonitor.exe。");
            return new Package(AppRepository, release, asset, version);
        }

        internal static IReadOnlyList<Plugin> LatestPlugins()
        {
            var items = new Dictionary<string, Plugin>(StringComparer.Ordinal);
            var releases = Get<Release[]>(PluginRepository, "?per_page=100") ?? Array.Empty<Release>();
            foreach (var release in releases.Where(release => release?.Stable == true))
            {
                var match = PluginTag.Match(release.Tag);
                if (!match.Success || !Version.TryParse(match.Groups[2].Value, out var version)) continue;
                string slug = match.Groups[1].Value;
                var asset = release.FindAsset(slug + PluginCatalog.SingleFileExtension);
                if (asset != null && (!items.TryGetValue(slug, out var old) || version > old.Package.Version))
                    items[slug] = new Plugin(slug, new Package(PluginRepository, release, asset, version));
            }

            var bundled = new[] { ("device-power", "0.1.0"), ("day-progress", "0.1.0"), ("peripheral-battery", "0.2.1") };
            try
            {
                // v0.4.0 was the last host release with plugin assets. Use that fixed
                // tag to preserve existing downloads when the next host release ships.
                var app = Get<Release>(AppRepository, "tags/v0.4.0");
                if (app?.Stable == true && app.Tag == "v0.4.0")
                {
                    foreach (var asset in app.Assets ?? Array.Empty<Asset>())
                    {
                        var match = PluginAsset.Match(asset?.Name ?? "");
                        if (!match.Success || app.FindAsset(asset.Name) != asset) continue;
                        string prefix = asset.Name + " v";
                        if (asset.Label?.StartsWith(prefix, StringComparison.Ordinal) != true
                            || !Version.TryParse(asset.Label.Substring(prefix.Length), out var version)) continue;
                        string slug = match.Groups[1].Value;
                        if (!items.TryGetValue(slug, out var old) || version > old.Package.Version)
                            items[slug] = new Plugin(slug, new Package(AppRepository, app, asset, version));
                    }
                }

                // The first release predates the version labels on bundled assets.
                if (bundled.Any(plugin => !items.ContainsKey(plugin.Item1)))
                {
                    var first = Get<Release>(AppRepository, "tags/v0.3.0");
                    if (first?.Stable == true && first.Tag == "v0.3.0")
                        foreach (var (slug, version) in bundled)
                        {
                            var asset = first.FindAsset(slug + PluginCatalog.SingleFileExtension);
                            if (asset != null && !items.ContainsKey(slug))
                                items.Add(slug, new Plugin(slug, new Package(AppRepository, first, asset, Version.Parse(version))));
                        }
                }
            }
            catch (WebException ex) when (items.Count > 0) { Logger.Warn("读取随主程序发布的插件失败", ex); }

            return items.Values.OrderBy(plugin => plugin.Name, StringComparer.CurrentCulture).ToArray();
        }

        internal static void VerifySha256(string file, string expected)
        {
            if (!HashPattern.IsMatch(expected ?? "")) throw new InvalidDataException("SHA-256 校验值无效。");
            using (var stream = File.OpenRead(file))
            using (var sha = SHA256.Create())
            {
                string actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("下载文件的 SHA-256 校验失败。");
            }
        }

        private static T Get<T>(string repository, string route)
        {
            string suffix = route.StartsWith("?", StringComparison.Ordinal) ? route : "/" + route;
            var uri = new Uri($"https://api.github.com/repos/{repository}/releases{suffix}");
            using (var data = Read(uri, MaxMetadataBytes, download: false))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(data);
        }

        private static Uri AssetUri(string repository, string tag, string file) =>
            new Uri($"https://github.com/{repository}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(file)}");

        private static MemoryStream Read(Uri uri, int maxBytes, bool download)
        {
            var data = new MemoryStream();
            try
            {
                using (var response = Open(uri, download))
                using (var input = response.GetResponseStream()) CopyBounded(input, data, maxBytes);
                data.Position = 0;
                return data;
            }
            catch { data.Dispose(); throw; }
        }

        private static HttpWebResponse Open(Uri uri, bool download)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            for (int i = 0; i < 4; i++)
            {
                var request = (HttpWebRequest)WebRequest.Create(uri);
                request.UserAgent = "DeskMonitor/" + VersionInfo.Current;
                request.Accept = download ? "application/octet-stream" : "application/vnd.github+json";
                request.AllowAutoRedirect = false;
                request.Timeout = 15000;
                request.ReadWriteTimeout = 15000;
                var response = (HttpWebResponse)request.GetResponse();
                if (response.StatusCode == HttpStatusCode.OK) return response;
                string redirect = response.Headers[HttpResponseHeader.Location];
                response.Dispose();
                if (!download || !Uri.TryCreate(uri, redirect, out uri) || uri.Scheme != Uri.UriSchemeHttps
                    || (uri.Host != "release-assets.githubusercontent.com" && uri.Host != "objects.githubusercontent.com"))
                    throw new InvalidDataException("发布文件的下载地址无效。");
            }
            throw new InvalidDataException("发布文件重定向次数超出限制。");
        }

        private static long CopyBounded(Stream input, Stream output, long limit)
        {
            var time = Stopwatch.StartNew();
            var buffer = new byte[64 * 1024];
            long total = 0;
            for (int read; (read = input.Read(buffer, 0, buffer.Length)) > 0;)
            {
                total += read;
                if (total > limit) throw new InvalidDataException("发布文件超过大小限制。");
                if (time.Elapsed > TimeSpan.FromMinutes(3)) throw new TimeoutException("下载超时。");
                output.Write(buffer, 0, read);
            }
            return total;
        }
    }
}
