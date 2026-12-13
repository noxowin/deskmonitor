using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace deskmonitor
{
    // YAML only. A missing entry preserves the original taskbar appearance.
    public sealed class MetricDisplayOption
    {
        public bool? Hidden { get; set; }
        public string Style { get; set; }
        public string Label { get; set; }
        public string DownloadLabel { get; set; }
    }

    internal enum MetricLabelStyle { Default, Chinese, English, Icon, Custom }

    // Immutable once published. The sixth label is the download row of slot 4,
    // never a new hit slot (slot 5 already belongs to plugins).
    internal sealed class MetricDisplay
    {
        public static readonly IReadOnlyList<string> Keys =
            Array.AsReadOnly(new[] { "cpu", "ram", "disk", "gpu", "network" });
        private static readonly string[] DefaultLabels = { "CPU", "内存", "磁盘", "GPU", "↑", "↓" };
        private static readonly string[] Chinese = { "处理器", "内存", "磁盘", "显卡", "上传", "下载" };
        private static readonly string[] English = { "CPU", "RAM", "Disk", "GPU", "Up", "Down" };
        public static readonly MetricDisplay Default = new MetricDisplay(null, SystemSampler.DefaultMask);
        private readonly MetricLabelStyle[] _styles = new MetricLabelStyle[Keys.Count];
        private readonly string[] _custom = new string[DefaultLabels.Length];
        public int DisplayMask { get; }

        public MetricDisplay(IReadOnlyDictionary<string, MetricDisplayOption> saved, int samplingMask)
        {
            int mask = SystemSampler.DefaultMask;
            for (int i = 0; i < Keys.Count; i++)
            {
                if (saved == null || !saved.TryGetValue(Keys[i], out var option) || option == null) continue;
                if (option.Hidden == true) mask &= ~(1 << i);
                if (Enum.TryParse(option.Style, true, out MetricLabelStyle style) &&
                    Enum.IsDefined(typeof(MetricLabelStyle), style) &&
                    string.Equals(style.ToString(), option.Style, StringComparison.OrdinalIgnoreCase))
                    _styles[i] = i == 4 && style == MetricLabelStyle.Icon ? MetricLabelStyle.Default : style;
                _custom[i] = Clean(option.Label);
                if (i == 4) _custom[5] = Clean(option.DownloadLabel);
            }
            // Keep the context menu reachable even with an inconsistent hand-edited file.
            if ((mask & samplingMask) == 0) mask |= samplingMask & -samplingMask;
            DisplayMask = mask;
        }

        public int VisibleMask(int samplingMask) => samplingMask & DisplayMask;
        public MetricLabelStyle Style(int slot) => _styles[slot];
        public bool SameAs(MetricDisplay other) => DisplayMask == other.DisplayMask
            && _styles.SequenceEqual(other._styles) && _custom.SequenceEqual(other._custom);
        public string Custom(int slot, bool download = false) => _custom[download ? 5 : slot];
        public string Label(int slot, bool download = false) =>
            _styles[slot] == MetricLabelStyle.Custom
                ? Custom(slot, download) ?? Preset(MetricLabelStyle.Default, slot, download)
                : Preset(_styles[slot], slot, download);

        public static string Preset(MetricLabelStyle style, int slot, bool download = false)
        {
            int row = download ? 5 : slot;
            return style switch
            {
                MetricLabelStyle.Chinese => Chinese[row],
                MetricLabelStyle.English => English[row],
                _ => DefaultLabels[row]
            };
        }

        public Dictionary<string, MetricDisplayOption> ToSettings()
        {
            var options = new Dictionary<string, MetricDisplayOption>();
            for (int i = 0; i < Keys.Count; i++)
            {
                bool hidden = (DisplayMask & (1 << i)) == 0;
                string down = i == 4 ? _custom[5] : null;
                if (!hidden && _styles[i] == MetricLabelStyle.Default && _custom[i] == null && down == null) continue;
                options.Add(Keys[i], new MetricDisplayOption
                {
                    Hidden = hidden ? true : (bool?)null,
                    Style = _styles[i] == MetricLabelStyle.Default ? null : _styles[i].ToString(),
                    Label = _custom[i], DownloadLabel = down
                });
            }
            return options.Count == 0 ? null : options;
        }

        private static string Clean(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            var result = new StringBuilder();
            var elements = StringInfo.GetTextElementEnumerator(input.Trim());
            for (int count = 0; count < 4 && elements.MoveNext();)
            {
                string element = elements.GetTextElement();
                var category = char.GetUnicodeCategory(element, 0);
                if (char.IsControl(element, 0) || category == UnicodeCategory.Format ||
                    category == UnicodeCategory.LineSeparator || category == UnicodeCategory.ParagraphSeparator) continue;
                if (element.Length > 8 || (element.Length == 1 && char.IsSurrogate(element[0]))) continue;
                result.Append(element);
                count++;
            }
            string label = result.ToString().Trim();
            return label.Length == 0 ? null : label;
        }
    }
}
