using System;
using System.Collections.Generic;
using System.Linq;

namespace deskmonitor
{
    internal readonly struct GpuBarOptions
    {
        public readonly GpuTaskbarContent Content;
        public readonly int Index;
        public readonly bool Fahrenheit;

        public GpuBarOptions(GpuTaskbarContent content, int index, bool fahrenheit)
        {
            Content = content;
            Index = index;
            Fahrenheit = fahrenheit;
        }

        public double Temperature(IEnumerable<GpuInfo> devices)
        {
            double maximum = double.NaN;
            foreach (var device in devices)
            {
                float value = device.TemperatureCelsius;
                if (float.IsNaN(value)) continue;
                if (device.Index == Index) return value;
                if (double.IsNaN(maximum) || maximum < value) maximum = value;
            }
            return maximum;
        }
    }

    // UI-owned preferences are replaced on edit, never mutated after publication.
    internal sealed class BarDraft
    {
        public List<BarProfile> Profiles { get; set; }
        public readonly MetricDisplay Display;
        public readonly Dictionary<string, ModulePreference> Options;
        public readonly Dictionary<int, ColumnPreference> Columns;
        public readonly ModuleLayout Layout;
        public readonly int[] Order;
        internal readonly Dictionary<int,string> Keys;
        public readonly bool Compact, Separators;
        public readonly GpuBarOptions Gpu;

        public BarDraft(MetricDisplay display, Dictionary<string, ModulePreference> options,
            int[] order, Func<int, string> keyFor, bool compact, bool separators, GpuBarOptions gpu,
            Dictionary<int, ColumnPreference> columns)
        {
            Display = display;
            Options = options.ToDictionary(p => p.Key, p => p.Value?.Copy(), StringComparer.OrdinalIgnoreCase);
            Order = (int[])order.Clone();
            Keys = Order.Distinct().ToDictionary(i => i, keyFor);
            Columns = ColumnPreference.Copy(columns);
            Layout = new ModuleLayout(Order, keyFor, Options, Columns, Display);
            Compact = compact;
            Separators = separators;
            Gpu = gpu;
        }

        // A hover never replaces the editable draft or its Apply baseline.
        public BarDraft PreviewFont(int slot, string family, Func<int, string> keyFor)
        {
            string key = keyFor(slot);
            if (key == null || string.IsNullOrWhiteSpace(family)) return this;
            var option = ModuleLayout.Preference(Options, key)?.Copy() ?? new ModulePreference();
            option.Font = family == "Segoe UI" ? null : family;
            var preview = ModuleLayout.CopyPreferences(Options);
            preview[key] = option;
            return new BarDraft(Display, preview, Order, keyFor, Compact, Separators, Gpu, Columns);
        }

        public bool SameAs(BarDraft other) =>
            ReferenceEquals(Profiles, other.Profiles) && Compact == other.Compact && Gpu.Equals(other.Gpu) && Separators == other.Separators &&
            Display.SameAs(other.Display) && Order.SequenceEqual(other.Order) &&
            Columns.Count == other.Columns.Count && Columns.All(entry =>
                other.Columns.TryGetValue(entry.Key, out var column) &&
                entry.Value.Width == column.Width && entry.Value.Gap == column.Gap) &&
            Options.Count == other.Options.Count && Options.All(entry =>
                other.Options.TryGetValue(entry.Key, out var saved) &&
                (entry.Value == null ? saved == null : entry.Value.SameAs(saved)));

        public static int[] MoveTo(int[] order, int source, int target, bool after)
        {
            if (source == target || target < 0) return null;
            var result = order.ToList();
            if (!result.Remove(source)) return null;
            int index = result.IndexOf(target);
            if (index < 0) return null;
            result.Insert(after ? index + 1 : index, source);
            return result.SequenceEqual(order) ? null : result.ToArray();
        }

        // A catalog refresh may add or remove modules while a draft is open.
        public static int[] Reconcile(IEnumerable<int> pending, IReadOnlyList<int> installed) =>
            pending.Where(installed.Contains).Concat(installed).Distinct().ToArray();

        public void WriteTo(AppSettings settings, PluginDisplayOrder catalog)
        {
            settings.BarProfiles = Profiles;
            settings.Modules = Options.Count == 0 ? null : Options;
            settings.Columns = Columns.Count == 0 ? null : Columns;
            settings.MetricDisplay = Display.ToSettings();
            settings.DisplayOrder = catalog.SaveOrder(Order, settings.DisplayOrder);
            if (settings.DisplayOrder == null && Options.Values.Any(option => option?.KeepOffline == true))
                settings.DisplayOrder = Order.Select(catalog.KeyFor).Where(k => k != null).ToList();
            settings.ItemOrder = null;
            settings.CompactLayout = Compact ? true : (bool?)null;
            settings.ShowSeparators = Separators ? (bool?)null : false;
            settings.CenterSingleRows = null;
            settings.GpuTaskbarContent = Gpu.Content == GpuTaskbarContent.Usage ? (GpuTaskbarContent?)null : Gpu.Content;
            settings.GpuTempIndex = Gpu.Index < 0 ? null : (int?)Gpu.Index;
            settings.GpuTempUnit = Gpu.Fahrenheit ? GpuTempUnit.Fahrenheit : (GpuTempUnit?)null;
        }
    }

    internal sealed class PreviewRequest
    {
        public bool Stress;
        public readonly BarDraft Draft;
        public readonly Action<OverlayFrame> Publish;
        public PreviewRequest(BarDraft draft, Action<OverlayFrame> publish)
        {
            Draft = draft;
            Publish = publish;
        }
    }
}
