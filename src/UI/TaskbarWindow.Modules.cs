using System;
using System.Collections.Generic;
using System.Linq;

namespace deskmonitor
{
    public sealed partial class TaskbarWindow
    {
        private volatile ModuleLayout _modules = ModuleLayout.Default;
        private bool IsModuleVisible(int slot) => IsSlotEnabled(VisibleMetricMask, slot)
            && (slot < FirstPluginSlot || _modules.For(slot).PluginStyle != "Hidden");

        internal void SetModules(ModuleLayout modules)
        {
            _modules = modules;
            if (OverlayHwnd != IntPtr.Zero)
                WindowInterop.PostMessageW(OverlayHwnd, WindowInterop.WM_APP_SET_METRICS, IntPtr.Zero, IntPtr.Zero);
        }

        internal static Dictionary<int, ColumnPreference> ImportColumnSizes(int[] order, Func<int, string> keyFor,
            Dictionary<string, ModulePreference> saved, int mask, GpuTaskbarContent gpu, PluginSnapshot plugins)
        {
            // Use the actual packing rules, including hidden rows and multi-item providers.
            // The dimensions themselves are independent of DPI, band height and compact mode.
            var modules = new ModuleLayout(order, keyFor, saved, null);
            var layout = ComputeModuleLayout(mask, gpu, false, 0, false, order, plugins, true, modules, 48f);
            var result = new Dictionary<int, ColumnPreference>();
            for (int g = 0; g < layout.Groups; g++)
            {
                var old = layout.ColumnAt(g);
                if (old.Width != 0 || old.Gap != 0)
                    result[g + 1] = new ColumnPreference { Width = old.Width, Gap = old.Gap };
            }
            return result;
        }

        private sealed partial class OverlayLayout
        {
            public ModuleLayout Modules;
            public HashSet<int> Forced;

            // Keep the editor identity separate from the owning plugin hit slot.
            // The sampler may reorder its rows, so resolve stable IDs on each new snapshot.
            private int[] _editorSlots;
            public int EditorSlotAt(int pos) => pos >= 0 && pos < Count ? _editorSlots?[pos] ?? Slots[pos] : -1;
            public ModuleStyle StyleAt(int pos) => Modules.For(EditorSlotAt(pos));

            public void BindItems()
            {
                for (int pos = 0; pos < Count; pos++)
                {
                    int slot = Slots[pos];
                    if (slot < FirstPluginSlot) continue;
                    string owner = Modules.OwnerId(slot);
                    if (owner != null)
                    {
                        var section = PluginGeometry.FindPlugin(owner);
                        _editorSlots ??= (int[])Slots.Clone();
                        PluginRows[pos] = Modules.ItemRow(slot, section);
                        Slots[pos] = section.Slot;
                    }
                    else
                    {
                        var section = PluginGeometry.SectionFor(slot);
                        if (Modules.IsExpanded(section)) PluginRows[pos] = section.OverflowRow;
                    }
                }
            }

            public int Readings(int slot)
            {
                if (slot < 0) return 0;
                if (slot < FirstPluginSlot) return 1;
                string owner = Modules.OwnerId(slot);
                if (owner != null) return Modules.ItemRow(slot, PluginGeometry.FindPlugin(owner)) >= 0 ? 1 : 0;
                var section = PluginGeometry.SectionFor(slot);
                if (Modules.IsExpanded(section)) return section.OverflowRow >= 0 ? 1 : 0;
                return section?.OverlayRows ?? 0;
            }
            private int _inlineMask;
            private (float Width, float Inset)[] _groupMetrics;
            public float GroupW(int group) => _groupMetrics[group].Width;
            public bool Inline(int slot) => slot >= 0 && slot < FirstPluginSlot && (_inlineMask & (1 << slot)) != 0;
            public bool RingEnabled(int slot) => slot >= 0 && slot < 4 && Modules.For(slot).Meter != null
                && (slot != 3 || GpuContent != GpuTaskbarContent.Temperature);

            public bool UsesIconOnly(int pos)
            {
                int slot = SlotAt(pos);
                if (slot < FirstPluginSlot) return false;
                var section = PluginGeometry.SectionFor(slot);
                if (section == null || PluginRows[pos] == section.OverflowRow) return false;
                var style = StyleAt(pos);
                if (style.PluginStyle != null) return style.PluginStyle == "Icon";
                return section.UsesIconOnly(PluginRows[pos]);
            }

            private bool TwoValues(int slot) => slot == 4 || (slot == 3 && GpuContent == GpuTaskbarContent.Both);
            // Prefer half-height pairs from one provider over borrowing a row
            // for the preceding plugin. Explicitly interleaved modules stay in order.
            public void PackModules()
            {
                Forced = new HashSet<int>();
                int[] visible = ItemOrder.Where(slot => SlotVisible(slot) && Readings(slot) > 0).ToArray();
                var legacy = ModuleLayout.LegacyPairs(visible, slot => Modules.For(slot).Placement);
                bool Half(int slot) => slot >= 0 && ModuleLayout.IsHalf(slot,
                    legacy.TryGetValue(slot, out var mode) ? mode : Modules.For(slot).Placement, GpuContent);
                void Put(int slot, int row)
                {
                    Slots[Count] = slot;
                    PluginRows[Count++] = row;
                }
                void Full(int slot, int row, bool force)
                {
                    if (force) Forced.Add(Count);
                    Put(slot, row);
                    Put(TwoValues(slot) ? slot : -1, 0);
                }
                for (int i = 0; i < visible.Length; i++)
                {
                    int a = visible[i];
                    int b = i + 1 < visible.Length ? visible[i + 1] : -1;
                    // Do not take the leader of a legacy pair as the previous module's partner.
                    string owner = Modules.OwnerId(b);
                    bool reservePair = owner != null && Modules.OwnerId(a) != owner &&
                        i + 2 < visible.Length && Modules.OwnerId(visible[i + 2]) == owner && Half(visible[i + 2]);
                    if (!reservePair && Half(a) && Half(b) && Readings(a) == 1 && Readings(b) == 1
                        && (legacy.ContainsKey(a) || !legacy.ContainsKey(b)))
                    {
                        i++;
                        if (TwoValues(a)) _inlineMask |= 1 << a;
                        if (TwoValues(b)) _inlineMask |= 1 << b;
                        Put(a, 0);
                        Put(b, 0);
                    }
                    else if (!Half(a) || TwoValues(a))
                    {
                        for (int row = 0; row < Readings(a); row++) Full(a, row, true);
                    }
                    else
                    {
                        for (int row = 0; row < Readings(a); row++) Put(a, row);
                        if ((Count & 1) != 0) Put(-1, 0);
                    }
                }
                if (Count > 0 && Slots[Count - 1] < 0) Count--;
            }

            public float BandHeight;
            public float IconLimit(int pos)
            {
                float height = IsCenteredSingleRow(pos) ? BandHeight : BandHeight / 2f;
                return FitPluginIcon(ModuleStyle.PluginIconMaximum, height);
            }

            public float IconExtent(int pos) => Math.Min(StyleAt(pos).IconSize, IconLimit(pos));

            // Content determines the safe floor. Only the column owns the requested width.
            private float RowWidth(int pos, bool automatic)
            {
                int slot = SlotAt(pos);
                if (slot < 0) return 0;
                var style = StyleAt(pos);
                if (slot < FirstPluginSlot && style.IconOnly) return style.IconSize + (Compact ? 4 : 8);
                bool ringOnly = RingEnabled(slot) && style.Meter == "Ring" && !TwoValues(slot);
                if (UsesCompactIcon(pos))
                    return (float)Math.Ceiling(IconExtent(pos)) + (Compact ? 2f : 4f);
                if (ringOnly)
                {
                    float diameter = Math.Min(style.IconSize + 7f, IconLimit(pos));
                    return (float)Math.Ceiling(diameter) + (Compact ? 2f : 4f);
                }
                if (slot < 4)
                {
                    var sizing = Modules.Sizing(slot);
                    bool dual = slot == 3 && GpuContent == GpuTaskbarContent.Both;
                    float value = sizing.ValueWidth(slot, GpuContent, Inline(slot));
                    float content;
                    if (RingEnabled(slot))
                    {
                        // The ring itself can be the usage indicator. Inline RingValue
                        // also needs space for the percentage and the separator.
                        if (dual && style.Meter == "Ring") value = sizing.Temperature;
                        float diameter = Math.Min(style.IconSize + 7f, dual && !Inline(slot) ? BandHeight : IconLimit(pos));
                        content = diameter + value + 7f;
                    }
                    else
                    {
                        if (!automatic) return sizing.Minimum(value, dual);
                        content = sizing.Label + value + 2 * RowInset(Compact) + 1f;
                    }
                    return (float)Math.Ceiling(automatic ? Math.Max(TaskbarWindow.GroupW(0, Compact), content) : content);
                }
                float natural = TaskbarWindow.GroupW(slot == 4 ? 3 : 0, Compact);
                float icon = slot < FirstPluginSlot ? style.IconSize : style.PluginStyle == "Value" ? 0 : IconExtent(pos);
                float extra = Math.Max(0, style.ReadingSize - 13) * (slot == 4 ? 5 : 3)
                    + Math.Max(Math.Max(0, style.CaptionSize - 13) * 2, (float)Math.Ceiling(icon) - 16);
                natural += extra;
                if (Inline(slot)) natural *= 2;
                if (automatic) return natural;
                float min = slot == 4 ? 78 : 65;
                return (Inline(slot) ? 2 : 1) * (min + extra);
            }

            public float ContentWidth(int group, bool automatic) =>
                Math.Max(RowWidth(group * 2, automatic), RowWidth(group * 2 + 1, automatic));

            public (int Width, int Gap) ColumnAt(int group) =>
                Modules.Column(group + 1, EditorSlotAt(group * 2), EditorSlotAt(group * 2 + 1));

            private float MetricInset(int pos, float width)
            {
                int slot = SlotAt(pos);
                float normal = RowInset(Compact);
                if (slot < 0 || slot >= 4 || RingEnabled(slot)) return normal;
                var sizing = Modules.Sizing(slot);
                return Math.Min(normal, sizing.MaxInset(width, sizing.ValueWidth(slot, GpuContent, Inline(slot))));
            }

            public void FitMetric(int slot, out float inset, out float caption)
            {
                var group = _groupMetrics[PositionOf(slot) / 2];
                var sizing = Modules.Sizing(slot);
                inset = group.Inset;
                caption = sizing.CaptionWidth(group.Width, sizing.ValueWidth(slot, GpuContent, Inline(slot)), inset);
            }

            public void MeasureGroups()
            {
                Groups = (Count + 1) / 2;
                _groupMetrics = new (float, float)[Groups];
                int gap = 0;
                for (int g = 0; g < Groups; g++)
                {
                    var column = ColumnAt(g);
                    Width += gap;
                    GroupLefts[g] = Width;
                    float width = Math.Max(column.Width, ContentWidth(g, column.Width == 0));
                    _groupMetrics[g] = (width, Math.Min(MetricInset(g * 2, width), MetricInset(g * 2 + 1, width)));
                    Width += width;
                    gap = column.Gap;
                }
            }
        }
    }
}
