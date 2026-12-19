using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;

namespace deskmonitor
{
    // One-based positions in the packed horizontal bar. Zero width means automatic.
    public sealed class ColumnPreference
    {
        public int Width { get; set; }
        public int Gap { get; set; }

        internal static Dictionary<int, ColumnPreference> Copy(Dictionary<int, ColumnPreference> source)
        {
            var result = new Dictionary<int, ColumnPreference>();
            if (source == null) return result;
            foreach (var entry in source)
            {
                if (entry.Key < 1 || entry.Value == null) continue;
                int width = Math.Max(0, Math.Min(200, entry.Value.Width));
                int gap = Math.Max(0, Math.Min(24, entry.Value.Gap));
                if (width != 0 || gap != 0) result[entry.Key] = new ColumnPreference { Width = width, Gap = gap };
            }
            return result;
        }
    }

    public sealed class ModulePreference
    {
        public string Placement { get; set; }
        public bool? KeepOffline { get; set; }
        public bool? IconOnly { get; set; }
        public string Color { get; set; }
        public string AlertColor { get; set; }
        public double? Threshold { get; set; }
        public double? HeatThreshold { get; set; }
        public bool? Below { get; set; }
        public bool? HeatBelow { get; set; }

        internal void Sync(ModulePreference source, bool font, bool sizes, bool icon, bool color)
        {
            if (font) Font = source.Font;
            if (sizes) { ReadingSize = source.ReadingSize; CaptionSize = source.CaptionSize; }
            if (icon) IconSize = source.IconSize;
            if (color) { Color = source.Color; AlertColor = source.AlertColor; }
        }
        // Read preview.9 and older profiles. The next bar Apply writes Columns instead.
        public int? Width { get; set; }
        public int? Gap { get; set; }
        public string PluginStyle { get; set; }
        public string Mark { get; set; }
        public string DownloadMark { get; set; }
        public string Meter { get; set; }
        public string Font { get; set; }
        public int? ReadingSize { get; set; }
        public int? CaptionSize { get; set; }
        public int? IconSize { get; set; }

        // Owned by the settings thread. Slider changes reuse frozen paths.
        private string _upSource, _downSource;
        private ModuleMark _up, _down;
        internal ModuleMark Resolve(bool down)
        {
            if (down && _downSource != DownloadMark)
                _down = ModuleMark.TryParse(_downSource = DownloadMark);
            if (!down && _upSource != Mark)
                _up = ModuleMark.TryParse(_upSource = Mark);
            return down ? _down : _up;
        }

        internal ModulePreference Copy() => (ModulePreference)MemberwiseClone();
        internal bool SameAs(ModulePreference other) => other != null &&
            KeepOffline == other.KeepOffline && IconOnly == other.IconOnly && Color == other.Color &&
            AlertColor == other.AlertColor && Threshold == other.Threshold && HeatThreshold == other.HeatThreshold &&
            Below == other.Below && HeatBelow == other.HeatBelow && Placement == other.Placement && Width == other.Width && Gap == other.Gap &&
            PluginStyle == other.PluginStyle && Mark == other.Mark && DownloadMark == other.DownloadMark &&
            Meter == other.Meter && Font == other.Font && ReadingSize == other.ReadingSize &&
            CaptionSize == other.CaptionSize && IconSize == other.IconSize;

        internal bool Empty => KeepOffline == null && IconOnly == null && Color == null && AlertColor == null &&
            Threshold == null && HeatThreshold == null && Below == null && HeatBelow == null && Placement == null && Width == null && Gap == null &&
            PluginStyle == null && Mark == null && DownloadMark == null && Meter == null &&
            Font == null && ReadingSize == null && CaptionSize == null && IconSize == null;
    }

    internal sealed class ModuleStyle
    {
        public const int PluginIconDefault = 22;
        public const int PluginIconMaximum = 40;
        public static readonly ModuleStyle Default = new ModuleStyle(new ModulePreference());
        private static readonly ModuleStyle PluginDefault = new ModuleStyle(new ModulePreference(), true);
        public static ModuleStyle DefaultFor(int slot) => slot >= TaskbarWindow.FirstPluginSlot ? PluginDefault : Default;
        public readonly string Placement, PluginStyle;
        public readonly bool IconOnly;
        private readonly int? _color, _alert;
        private readonly double? _threshold, _heat;
        private readonly bool _below, _heatBelow;
        public static int? ParseColor(string value) =>
            value?.Length == 7 && value[0] == '#' && int.TryParse(value.Substring(1),
                System.Globalization.NumberStyles.AllowHexSpecifier, null, out int rgb) ? rgb : (int?)null;

        public int? ResolveColor(double value, bool heat)
        {
            var limit = heat ? _heat : _threshold;
            bool below = heat ? _heatBelow : _below;
            return limit.HasValue && !double.IsNaN(value) && !double.IsInfinity(value) &&
                (below ? value < limit.Value : value > limit.Value) ? _alert ?? 0xFF6157 : _color;
        }
        public readonly string Font, Meter;
        public readonly int ReadingSize, CaptionSize, IconSize;
        public bool CustomText => Font != "Segoe UI" || CaptionSize != 13 || ReadingSize != 13;
        public readonly ModuleMark Mark, Download;
        public ModuleStyle(ModulePreference p, bool plugin = false)
        {
            IconOnly = p.IconOnly == true;
            _color = ParseColor(p.Color);
            _alert = ParseColor(p.AlertColor);
            _threshold = p.Threshold;
            _heat = p.HeatThreshold;
            _below = p.Below == true;
            _heatBelow = p.HeatBelow == true;
            Placement = p.Placement is "Solo" or "Half" or "Stack" or "Side" ? p.Placement : null;
            PluginStyle = p.PluginStyle is "Icon" or "Value" or "Both" or "Hidden" or "ColorRing" or "SegmentedRing" ? p.PluginStyle : null;
            Font = string.IsNullOrWhiteSpace(p.Font) || p.Font.Length > 100 || p.Font.Any(char.IsControl)
                ? "Segoe UI" : p.Font;
            Meter = p.Meter is "Ring" or "RingValue" ? p.Meter : null;
            ReadingSize = Math.Min(20, Math.Max(9, p.ReadingSize ?? 13));
            CaptionSize = Math.Min(20, Math.Max(9, p.CaptionSize ?? 13));
            IconSize = Math.Min(plugin ? PluginIconMaximum : 28,
                Math.Max(10, p.IconSize ?? (plugin ? PluginIconDefault : 16)));
            Mark = p.Resolve(false);
            Download = p.Resolve(true);
        }
    }

    internal sealed class ModuleLayout
    {
        public static readonly ModuleLayout Default = new ModuleLayout();
        private readonly Dictionary<int, ModuleStyle> _styles = new();
        private readonly Dictionary<int, ColumnPreference> _columns;
        private readonly Dictionary<int, (int Width, int Gap)> _legacy;

        internal (int Width, int Gap) Column(int number, int top, int bottom)
        {
            if (_columns != null && _columns.TryGetValue(number, out var p)) return (p.Width, p.Gap);
            if (_legacy == null) return default;
            // Fold old per-row overrides once using the preview.9 rule.
            _legacy.TryGetValue(top, out var a);
            _legacy.TryGetValue(bottom, out var b);
            return (Math.Max(a.Width, b.Width), Math.Max(a.Gap, b.Gap));
        }
        private readonly Dictionary<int, (string Owner, string Id)> _items = new();
        private readonly HashSet<string> _expanded = new();
        internal string OwnerId(int slot) => _items.TryGetValue(slot, out var item) ? item.Owner : null;
        internal bool IsExpanded(PluginSection section) => section?.HasItems == true && _expanded.Contains(section.Id);

        internal int ItemRow(int slot, PluginSection section)
        {
            if (section == null || !_items.TryGetValue(slot, out var item) || item.Owner != section.Id) return -1;
            for (int row = 0; row < section.OverlayRows; row++)
                if (string.Equals(item.Id, section.OverlayItemId(row), StringComparison.OrdinalIgnoreCase)) return row;
            return -1;
        }

        internal static Dictionary<string, ModulePreference> CopyPreferences(Dictionary<string, ModulePreference> saved)
        {
            var result = new Dictionary<string, ModulePreference>(StringComparer.OrdinalIgnoreCase);
            if (saved != null)
                foreach (var pair in saved) result[pair.Key] = pair.Value;
            return result;
        }

        internal static ModulePreference Preference(Dictionary<string, ModulePreference> saved, string key)
        {
            if (saved == null || key == null) return null;
            if (saved.TryGetValue(key, out var preference)) return preference;
            return PluginDisplayOrder.TryItem(key, out string owner, out _) && saved.TryGetValue("plugin:" + owner, out var shared)
                ? shared : null;
        }
        public ModuleStyle For(int slot) => _styles.TryGetValue(slot, out var value) ? value : ModuleStyle.DefaultFor(slot);
        private readonly MetricSizing[] _metrics = new MetricSizing[4];
        public MetricSizing Sizing(int slot) => _metrics[slot];

        private void MeasureMetrics(MetricDisplay display)
        {
            for (int slot = 0; slot < _metrics.Length; slot++)
                _metrics[slot] = new MetricSizing(slot, For(slot), display);
        }

        private ModuleLayout() => MeasureMetrics(MetricDisplay.Default);
        internal static bool IsHalf(int slot, string mode, GpuTaskbarContent gpu) =>
            mode is "Half" or "Stack" || (mode == null && slot != 4 && (slot != 3 || gpu != GpuTaskbarContent.Both));

        // Preview.3/4 stored the pair on the first visible module. Resolve both
        // halves before a move so a legacy instruction cannot grab a new neighbour.
        internal static Dictionary<int, string> LegacyPairs(IEnumerable<int> slots, Func<int, string> placement)
        {
            var result = new Dictionary<int, string>();
            string pending = null;
            foreach (int slot in slots)
            {
                if (pending != null)
                {
                    result[slot] = pending;
                    pending = null;
                    continue;
                }
                string mode = placement(slot);
                if (mode is "Stack" or "Side")
                    result[slot] = pending = mode == "Stack" ? "Half" : "Solo";
            }
            return result;
        }

        public ModuleLayout(IEnumerable<int> slots, Func<int, string> keyFor, Dictionary<string, ModulePreference> saved,
            Dictionary<int, ColumnPreference> columns)
            : this(slots, keyFor, saved, columns, MetricDisplay.Default) { }

        public ModuleLayout(IEnumerable<int> slots, Func<int, string> keyFor, Dictionary<string, ModulePreference> saved,
            Dictionary<int, ColumnPreference> columns, MetricDisplay display)
        {
            _columns = ColumnPreference.Copy(columns);
            if (saved != null && saved.Comparer != StringComparer.OrdinalIgnoreCase) saved = CopyPreferences(saved);
            foreach (int slot in slots)
            {
                string key = keyFor(slot);
                if (PluginDisplayOrder.TryItem(key, out string owner, out string id))
                {
                    _items.Add(slot, (owner, id));
                    _expanded.Add(owner);
                }
                var p = Preference(saved, key);
                if (p == null) continue;
                if (columns == null && (p.Width.HasValue || p.Gap.HasValue))
                {
                    _legacy ??= new Dictionary<int, (int, int)>();
                    _legacy[slot] = (Math.Max(0, Math.Min(200, p.Width ?? 0)), Math.Max(0, Math.Min(24, p.Gap ?? 0)));
                }
                var style = new ModuleStyle(p, slot >= TaskbarWindow.FirstPluginSlot);
                _styles.Add(slot, style);
            }
            MeasureMetrics(display);
        }
    }

    // Only local, monochrome vector geometry crosses into the renderer. No scripts,
    // links, external resources or XAML object construction from icon input.
    internal sealed class ModuleMark
    {
        public string Text { get; private set; }
        public bool Symbol { get; private set; }
        public PluginSymbol Vector { get; private set; }

        public static ModuleMark TryParse(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 32768) return null;
            try
            {
                value = value.Trim();
                if (value.StartsWith("<", StringComparison.Ordinal))
                    return new ModuleMark { Vector = ReadSvg(value) };
                bool symbol = value.StartsWith("symbol:", StringComparison.OrdinalIgnoreCase);
                if (symbol || value.StartsWith("U+", StringComparison.OrdinalIgnoreCase))
                {
                    if (!int.TryParse(value.Substring(symbol ? 7 : 2), NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture, out int code)) return null;
                    value = char.ConvertFromUtf32(code);
                }
                if (value.Length > 12 || value.Any(char.IsControl) || string.IsNullOrWhiteSpace(value)
                    || StringInfo.ParseCombiningCharacters(value).Length > 4) return null;
                return new ModuleMark { Text = value, Symbol = symbol };
            }
            catch (Exception ex) when (ex is ArgumentException || ex is FormatException ||
                ex is XmlException || ex is InvalidOperationException || ex is OverflowException || ex is NotSupportedException)
            { return null; }
        }

        private static PluginSymbol ReadSvg(string source)
        {
            using var reader = XmlReader.Create(new StringReader(source), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32768
            });
            var root = XElement.Load(reader);
            if (root.Name.LocalName != "svg" || root.Descendants().Take(65).Count() > 64) throw new FormatException();
            var shapes = new GeometryGroup { FillRule = FillRule.Nonzero };
            foreach (var node in root.DescendantsAndSelf())
            {
                if (node.Attribute("transform") != null || node.Attribute("style") != null) throw new FormatException();
                double Number(string key, double fallback = 0)
                {
                    var raw = (string)node.Attribute(key);
                    double n = raw == null ? fallback : double.Parse(raw, CultureInfo.InvariantCulture);
                    if (!(Math.Abs(n) <= 100000)) throw new FormatException();
                    return n;
                }
                string Attr(string key) => node.AncestorsAndSelf().Select(x => (string)x.Attribute(key)).FirstOrDefault(x => x != null);
                Geometry geo;
                switch (node.Name.LocalName)
                {
                    case "svg": case "g": case "title": case "desc": continue;
                    case "path":
                        geo = Geometry.Parse((Attr("fill-rule") == "evenodd" ? "F0 " : "F1 ") + (string)node.Attribute("d"));
                        break;
                    case "circle": geo = new EllipseGeometry(new Point(Number("cx"), Number("cy")), Number("r"), Number("r")); break;
                    case "ellipse": geo = new EllipseGeometry(new Point(Number("cx"), Number("cy")), Number("rx"), Number("ry")); break;
                    case "rect": geo = new RectangleGeometry(new Rect(Number("x"), Number("y"), Number("width"), Number("height")),
                        Number("rx"), Number("ry", Number("rx"))); break;
                    case "line": geo = new LineGeometry(new Point(Number("x1"), Number("y1")), new Point(Number("x2"), Number("y2"))); break;
                    case "polygon": case "polyline":
                        geo = Geometry.Parse("M" + (string)node.Attribute("points") + (node.Name.LocalName == "polygon" ? "Z" : "")); break;
                    default: throw new FormatException();
                }
                if (!(geo.Bounds.Width <= 100000 && geo.Bounds.Height <= 100000)) throw new FormatException();
                if (Attr("fill") != "none") shapes.Children.Add(geo.GetOutlinedPathGeometry());
                if (Attr("stroke") is string stroke && stroke != "none")
                {
                    double width = double.Parse(Attr("stroke-width") ?? "1", CultureInfo.InvariantCulture);
                    if (!(width > 0 && width <= 1000)) throw new FormatException();
                    var pen = new Pen(Brushes.Black, width) { StartLineCap = PenLineCap.Round,
                        EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                    shapes.Children.Add(geo.GetWidenedPathGeometry(pen));
                }
            }
            var b = shapes.Bounds;
            double span = Math.Max(b.Width, b.Height);
            if (b.IsEmpty || !(span > 0 && span <= 100000)) throw new FormatException();
            double scale = 44d / span;
            shapes.Transform = new MatrixTransform(scale, 0, 0, scale,
                24 - (b.X + b.Width / 2) * scale, 24 - (b.Y + b.Height / 2) * scale);
            var flat = shapes.GetFlattenedPathGeometry(0.15, ToleranceType.Absolute);
            if (flat.Figures.Count == 0 || flat.Figures.Count > 128 ||
                flat.Figures.Sum(f => f.Segments.Sum(s => s is PolyLineSegment p ? p.Points.Count : 1)) > 4096)
                throw new FormatException();
            flat.Freeze();
            return PluginSymbol.FromOutline("svg:" + source, flat);
        }
    }
}
