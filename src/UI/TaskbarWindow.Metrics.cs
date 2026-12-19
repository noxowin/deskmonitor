using System;
using DirectN;

namespace deskmonitor
{
    public sealed partial class TaskbarWindow
    {
        private static void DrawMetricRows(IComObject<ID2D1DeviceContext> ctx, RenderState s,
            OverlayLayout layout, float top, float mid, float bottom)
        {
            try { DrawColoredRows(ctx, s, layout, top, mid, bottom); }
            finally { s.Ink(null); }
        }

        private sealed partial class RenderState
        {
            private int? _ink;
            public uint? CustomColorRef => _ink is int n ?
                (uint)((n >> 16) | (n & 0xff00) | ((n & 255) << 16)) : (uint?)null;
            public void Ink(int? rgb)
            {
                if (_ink == rgb) return;
                _ink = rgb;
                if (!rgb.HasValue)
                {
                    float baseTone = LightTaskbar ? 0f : 1f;
                    SetBrushColor(TextBrush, baseTone, 1);
                    SetBrushColor(LabelBrush, baseTone, 0.7f);
                    return;
                }
                uint color = CustomColorRef.Value;
                SetBrushColor(TextBrush, color);
                SetBrushColor(LabelBrush, color);
            }

            public void ReadingInk(int slot, bool secondary = false)
            {
                bool heat = slot == 3 && secondary;
                double value = slot switch
                {
                    0 => Snapshot.CpuPercent,
                    1 => Snapshot.RamPercent,
                    2 => Snapshot.DiskPercent,
                    3 when heat => IsDraft ? PreviewGpu.Temperature(Snapshot.Gpus) :
                        Snapshot.GpuTempValid ? Snapshot.GpuTempCelsius : double.NaN,
                    3 => Snapshot.GpuAvailable ? Snapshot.GpuPercent : double.NaN,
                    4 when !string.IsNullOrEmpty(Snapshot.NetAdapterName) && Snapshot.NetAdapterName != "未连接" =>
                        (secondary ? Snapshot.NetDownBytesPerSec : Snapshot.NetUpBytesPerSec) / 1048576d,
                    _ => double.NaN
                };
                var style = Modules.For(slot);
                Ink(style.ResolveColor(style.IconOnly ? double.NaN : value, heat));
            }
        }

        private static void DrawColoredRows(IComObject<ID2D1DeviceContext> ctx, RenderState s,
            OverlayLayout layout, float top, float mid, float bottom)
        {
            float inset = RowInset(layout.Compact);
            bool Icon(int slot, D2D_RECT_F cell)
            {
                var style = s.Modules.For(slot);
                if (!style.IconOnly) return false;
                s.UseFont(slot);
                s.ReadingInk(slot);
                if (style.Mark != null) DrawModuleMark(ctx, s, style.Mark, cell, cell.right - cell.left, true);
                else DrawMetricIcon(ctx, s, MetricIcons.For(slot), cell, cell.right - cell.left, true);
                return true;
            }
            void Single(int slot, string value)
            {
                int pos = slot == 3 && layout.TempPos >= 0 ? layout.TempPos : layout.PositionOf(slot);
                if (!TryPosRect(layout, top, mid, bottom, pos, out var cell)) return;
                if (Icon(slot, cell)) return;
                s.UseFont(slot);
                s.ReadingInk(slot, slot == 3 && layout.GpuContent == GpuTaskbarContent.Temperature);
                if (slot != 3 && layout.RingEnabled(slot))
                {
                    double percent = slot == 0 ? s.Snapshot.CpuPercent : slot == 1 ? s.Snapshot.RamPercent : s.Snapshot.DiskPercent;
                    DrawMeter(ctx, s, layout, slot, cell, percent, value);
                    return;
                }
                if (layout.TwoLine)
                {
                    DrawStripLines(ctx, s, cell.left, cell.top, cell.right, cell.bottom, slot, value);
                    return;
                }
                if (!layout.Vertical)
                {
                    DrawHorizontalMetric(ctx, s, layout, slot, cell, value);
                    return;
                }
                cell.left += inset;
                cell.right -= inset;
                DrawMetricLabel(ctx, s, slot, cell, value);
                ctx.DrawText(value, s.Type.Value, cell, s.TextBrush);
            }

            Single(0, $"{s.Snapshot.CpuPercent:F0}%");
            Single(1, $"{s.Snapshot.RamPercent:F0}%");
            Single(2, $"{s.Snapshot.DiskPercent:F0}%");
            DrawPluginRows(ctx, s, layout, top, mid, bottom);
            GpuRowValues(s, out var usage, out var temp);
            s.UseFont(3);
            s.ReadingInk(3);
            if (s.Modules.For(3).IconOnly && TrySlotRect(layout, top, mid, bottom, 3, out var iconCell))
                Icon(3, iconCell);
            else if (layout.RingEnabled(3) && TrySlotRect(layout, top, mid, bottom, 3, out var gpu))
                DrawMeter(ctx, s, layout, 3, gpu, s.Snapshot.GpuAvailable ? s.Snapshot.GpuPercent : double.NaN,
                    usage, layout.GpuContent == GpuTaskbarContent.Both ? temp : null);
            else if (layout.GpuContent != GpuTaskbarContent.Both)
                Single(3, layout.TempPos >= 0 ? temp : usage);
            else if (layout.Inline(3))
                Single(3, usage + MetricSizing.Divider + temp);
            else if (layout.TwoLine)
                DrawGpuBothStripBlock(ctx, s, layout, usage, temp);
            else
                DrawGpuBothBlock(ctx, s, layout, top, mid, bottom, usage, temp);

            if (!TrySlotRect(layout, top, mid, bottom, 4, out var net)) return;
            if (Icon(4, net)) return;
            s.UseFont(4);
            s.ReadingInk(4);
            long up = s.Snapshot.NetUpBytesPerSec, down = s.Snapshot.NetDownBytesPerSec;
            if (layout.TwoLine)
            {
                DrawNetStripCluster(ctx, s, net.left, net.top, net.right, net.bottom,
                    NetRateFormatter.FormatCompact(up), NetRateFormatter.FormatCompact(down));
                return;
            }
            net.left += inset;
            net.right -= inset;
            float split = layout.Vertical ? net.top + layout.RowH : mid;
            void Rate(bool download, long bytes)
            {
                s.ReadingInk(4, download);
                var row = net;
                if (layout.Inline(4))
                {
                    float center = (net.left + net.right) / 2f;
                    if (download) row.left = center + inset;
                    else row.right = center - inset;
                }
                else if (download) row.top = split;
                else row.bottom = split;
                string value = NetRateFormatter.Format(bytes);
                var mark = download ? s.Modules.For(4).Download : s.Modules.For(4).Mark;
                if ((mark != null || s.Display.Style(4) != MetricLabelStyle.Default || row.right - row.left < GroupW(3, layout.Compact) - 2f * inset || s.Modules.For(4).CustomText) &&
                    (mark != null ? s.Type.IconSize : MetricWidth(s, s.Display.Label(4, download)))
                        + MetricWidth(s, value, reading: true) + 2f > row.right - row.left)
                    value = NetRateFormatter.FormatCompact(bytes);
                DrawMetricLabel(ctx, s, 4, row, value, download: download);
                ctx.DrawText(value, s.Type.Value, row, s.TextBrush);
            }
            Rate(false, up);
            Rate(true, down);
        }

        private static void DrawHorizontalMetric(IComObject<ID2D1DeviceContext> ctx, RenderState s,
            OverlayLayout layout, int slot, D2D_RECT_F cell, string value, string second = null)
        {
            layout.FitMetric(slot, out float inset, out float label);
            cell.left += inset;
            cell.right -= inset;
            DrawMetricLabel(ctx, s, slot, cell, labelRoom: label);
            cell.left += label + 1f;
            if (second != null)
            {
                var first = cell;
                first.bottom = cell.top = (cell.top + cell.bottom) / 2f;
                DrawBoundedReading(ctx, s, first, value);
                s.ReadingInk(3, true);
                value = second;
            }
            DrawBoundedReading(ctx, s, cell, value);
        }

        private static void DrawBoundedReading(IComObject<ID2D1DeviceContext> ctx, RenderState s,
            D2D_RECT_F cell, string value)
        {
            int split = value.IndexOf(MetricSizing.Divider, StringComparison.Ordinal);
            if (split > 0 && split + MetricSizing.Divider.Length < value.Length)
            {
                string right = value.Substring(split + MetricSizing.Divider.Length);
                var left = cell;
                left.right -= Math.Min((cell.right - cell.left) * 0.55f, MetricWidth(s, right, reading: true));
                DrawBoundedReading(ctx, s, left, value.Substring(0, split + MetricSizing.Divider.Length));
                s.ReadingInk(3, true);
                cell.left = left.right;
                DrawBoundedReading(ctx, s, cell, right);
                return;
            }
            float room = cell.right - cell.left;
            if (room <= 0) return;
            float width = MetricWidth(s, value, reading: true);
            if (width <= room)
            {
                ctx.DrawText(value, s.Type.Value, cell, s.TextBrush);
                return;
            }
            float scale = room / width;
            cell.left = cell.right - width;
            var matrix = new D2D_MATRIX_3X2_F { _11 = scale, _22 = 1, _31 = cell.right * (1f - scale) };
            ctx.Object.GetTransform(out var prior);
            ctx.Object.SetTransform(ref matrix);
            try { ctx.DrawText(value, s.Type.Value, cell, s.TextBrush); }
            finally { ctx.Object.SetTransform(ref prior); }
        }

        private static void DrawMetricLabel(IComObject<ID2D1DeviceContext> ctx, RenderState s,
            int slot, D2D_RECT_F cell, string value = null, string second = null,
            bool strip = false, bool download = false, float labelRoom = -1f)
        {
            var style = s.Display.Style(slot);
            string text = s.Display.Label(slot, download);
            var format = strip ? s.Type.StripLabel : s.Type.Label;
            float room = cell.right - cell.left;
            var module = s.Modules.For(slot);
            var custom = download ? module.Download : module.Mark;
            bool narrow = !strip && room < GroupW(slot == 4 ? 3 : 0, s.Compact) - 2f * RowInset(s.Compact);
            if (labelRoom >= 0 || style != MetricLabelStyle.Default || custom != null || narrow || module.CustomText)
            {
                if (labelRoom >= 0) room = labelRoom;
                else if (!strip) room -= Math.Max(MetricWidth(s, value, reading: true), MetricWidth(s, second, reading: true)) + 2f;
                if (room <= 0f) return;
                if (custom != null)
                {
                    DrawModuleMark(ctx, s, custom, cell, room, strip);
                    return;
                }
                if (style == MetricLabelStyle.Icon && MetricIcons.For(slot, download) is PluginSymbol mark)
                {
                    DrawMetricIcon(ctx, s, mark, cell, room, strip);
                    return;
                }
                float width = MetricWidth(s, text, strip);
                if (width > room)
                {
                    float scale = room / width;
                    float anchor = strip ? (cell.left + cell.right) / 2f : cell.left;
                    var transform = new D2D_MATRIX_3X2_F { _11 = scale, _22 = 1f, _31 = anchor * (1f - scale) };
                    ctx.Object.GetTransform(out var prior);
                    ctx.Object.SetTransform(ref transform);
                    try { ctx.DrawText(text, format, cell, s.LabelBrush); }
                    finally { ctx.Object.SetTransform(ref prior); }
                    return;
                }
            }
            ctx.DrawText(text, format, cell, s.LabelBrush);
        }

        private static void DrawModuleMark(IComObject<ID2D1DeviceContext> ctx, RenderState s, ModuleMark mark,
            D2D_RECT_F cell, float room, bool center)
        {
            if (mark.Vector != null)
            {
                DrawMetricIcon(ctx, s, mark.Vector, cell, room, center);
                return;
            }
            if (!center) cell.right = cell.left + Math.Min(room, s.Type.IconSize);
            DrawFittedGlyph(ctx, s, mark.Text, mark.Symbol ? s.Type.Symbol : s.Type.Unicode, cell, room, s.LabelBrush);
        }

        // Scale the cached typeface around the cell center. DirectWrite's layout
        // rectangle alone does not shrink a large font to fit a half-height row.
        private static void DrawFittedGlyph(IComObject<ID2D1DeviceContext> ctx, RenderState s, string text,
            IComObject<IDWriteTextFormat> format, D2D_RECT_F cell, float limit, IComObject<ID2D1Brush> brush)
        {
            float extent = Math.Min(limit, Math.Min(cell.right - cell.left, cell.bottom - cell.top) - 1f);
            if (extent <= 0) return;
            float x = (cell.left + cell.right) / 2f, y = (cell.top + cell.bottom) / 2f;
            float size = s.Type.IconSize;
            var square = new D2D_RECT_F { left = x - size / 2, right = x + size / 2,
                top = y - size / 2, bottom = y + size / 2 };
            float scale = Math.Min(1f, extent / size);
            var transform = new D2D_MATRIX_3X2_F { _11 = scale, _22 = scale,
                _31 = x * (1f - scale), _32 = y * (1f - scale) };
            ctx.Object.GetTransform(out var prior);
            ctx.Object.SetTransform(ref transform);
            try { ctx.DrawText(text, format, square, brush, D2D1_DRAW_TEXT_OPTIONS.D2D1_DRAW_TEXT_OPTIONS_CLIP); }
            finally { ctx.Object.SetTransform(ref prior); }
        }

        private static void DrawFittedPluginValue(IComObject<ID2D1DeviceContext> ctx, RenderState s, D2D_RECT_F rect, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (text.Length > 32) text = text.Substring(0, 32);
            if (MetricWidth(s, text, reading: true) > rect.right - rect.left - 4)
            {
                var elements = System.Globalization.StringInfo.ParseCombiningCharacters(text);
                int count = elements.Length;
                do { text = text.Substring(0, elements[--count]) + "…"; }
                while (count > 0 && MetricWidth(s, text, reading: true) > rect.right - rect.left - 4);
            }
            ctx.DrawText(text, s.Type.Center, rect, s.TextBrush);
        }

        private static void DrawMetricIcon(IComObject<ID2D1DeviceContext> ctx, RenderState s,
            PluginSymbol mark, D2D_RECT_F cell, float room, bool strip)
        {
            float size = Math.Min(Math.Min(room, cell.bottom - cell.top), s.Type.IconSize);
            if (size <= 0f) return;
            var shape = ResolvePluginSymbol(s, mark)[0];
            float scale = size / PluginSymbol.ViewSize;
            var transform = new D2D_MATRIX_3X2_F
            {
                _11 = scale, _22 = scale,
                _31 = strip ? (cell.left + cell.right - size) / 2f : cell.left,
                _32 = (cell.top + cell.bottom - size) / 2f
            };
            ctx.Object.GetTransform(out var prior);
            ctx.Object.SetTransform(ref transform);
            try { ctx.Object.FillGeometry(shape.Object, s.LabelBrush.Object, null); }
            finally { ctx.Object.SetTransform(ref prior); }
        }

        // Overlay-local cache. Values and regular labels both use 13 DIP Segoe UI.
        private static float MetricWidth(RenderState s, string text, bool strip = false, bool reading = false)
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            var key = (text, strip, reading);
            if (s.Type.Widths.TryGetValue(key, out float width)) return width;
            var format = reading ? s.Type.Value : strip ? s.Type.StripLabel : s.Type.Label;
            using var layout = s.DWriteFactory.CreateTextLayout(format, text, text.Length, 512f, 48f);
            layout.Object.GetMetrics(out var metrics).ThrowOnError();
            if (s.Type.Widths.Count >= 128) s.Type.Widths.Clear();
            return s.Type.Widths[key] = metrics.width;
        }
    }
}
