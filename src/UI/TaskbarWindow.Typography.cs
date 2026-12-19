using System;
using System.Collections.Generic;
using DirectN;

namespace deskmonitor
{
    public sealed partial class TaskbarWindow
    {
        // Keep live and draft formats separate. DirectWrite objects are created
        // on this overlay's STA and disposed before the isolated factory.
        private sealed partial class RenderState
        {
            public readonly Dictionary<(int Slot, bool Preview), ModuleFonts> Formats = new();
            public ModuleFonts Type;
            public void UseFont(int slot)
            {
                var style = Modules.For(slot);
                var key = (slot, IsDraft);
                if (!Formats.TryGetValue(key, out Type) || !Type.Matches(style))
                {
                    var previous = Type;
                    Type = new ModuleFonts(this, style);
                    Formats[key] = Type;
                    previous?.Dispose();
                }
            }
        }

        private sealed class ModuleFonts : IDisposable
        {
            private readonly List<IComObject<IDWriteTextFormat>> _owned = new();
            public readonly Dictionary<(string Text, bool Strip, bool Reading), float> Widths = new();
            public readonly IComObject<IDWriteTextFormat> Label, Value, Center, StripLabel, Symbol, Unicode;
            private readonly string _face;
            private readonly int _labelSize, _valueSize;
            public readonly int IconSize;
            public bool Matches(ModuleStyle style) => style.Font == _face && style.CaptionSize == _labelSize
                && style.ReadingSize == _valueSize && style.IconSize == IconSize;

            public ModuleFonts(RenderState s, ModuleStyle style)
            {
                _face = style.Font;
                _labelSize = style.CaptionSize;
                _valueSize = style.ReadingSize;
                IconSize = style.IconSize;
                const DWRITE_TEXT_ALIGNMENT left = DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_LEADING;
                const DWRITE_TEXT_ALIGNMENT right = DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_TRAILING;
                const DWRITE_TEXT_ALIGNMENT center = DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER;
                IComObject<IDWriteTextFormat> Make(string face, float size, DWRITE_TEXT_ALIGNMENT alignment)
                {
                    var format = s.DWriteFactory.CreateTextFormat(face, size);
                    _owned.Add(format);
                    format.Object.SetTextAlignment(alignment);
                    format.Object.SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
                    format.Object.SetWordWrapping(DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_NO_WRAP);
                    return format;
                }
                try
                {
                    Label = style.CustomText ? Make(_face, _labelSize, left) : s.LabelFormat;
                    Value = style.CustomText ? Make(_face, _valueSize, right) : s.ValueFormat;
                    Center = style.CustomText ? Make(_face, _valueSize, center) : s.StripValueFormat;
                    StripLabel = style.CustomText ? Make(_face, Math.Max(9, _labelSize - 2), center) : s.StripLabelFormat;
                    Symbol = IconSize == 16 ? s.BatteryRingIconFormat : Make(PluginRow.FontFamily, IconSize - 2, center);
                    Unicode = IconSize == 16 ? s.StripValueFormat : Make("Segoe UI", IconSize - 2, center);
                }
                catch { Dispose(); throw; }
            }

            public void Dispose()
            {
                foreach (var format in _owned) format.Dispose();
                _owned.Clear();
            }
        }

        private static void DrawMeter(IComObject<ID2D1DeviceContext> ctx, RenderState s, OverlayLayout layout,
            int slot, D2D_RECT_F cell, double percent, string value, string temperature = null)
        {
            var style = layout.Modules.For(slot);
            bool showValue = style.Meter == "RingValue" || double.IsNaN(percent);
            bool stacked = layout.TwoLine && (showValue || temperature != null);
            var area = cell;
            if (stacked) area.bottom = area.top + (area.bottom - area.top) / (temperature == null ? 2f : 3f);
            bool alone = !showValue && temperature == null;
            if (alone && !layout.Vertical)
                TryPosRect(layout, 0, s.LogicalHeight / 2, s.LogicalHeight, layout.PositionOf(slot), out area);
            float diameter = Math.Min(style.IconSize + 7f, Math.Min(area.right - area.left, area.bottom - area.top) - 1);
            if (diameter <= BatteryRingStroke) return;
            float x = alone || stacked ? (area.left + area.right) / 2f : area.left + diameter / 2 + 2f;
            float y = (area.top + area.bottom) / 2f;
            float radius = (diameter - BatteryRingStroke) / 2f;
            var point = new D2D_POINT_2F { x = x, y = y };
            var track = new D2D1_ELLIPSE { point = point, radiusX = radius, radiusY = radius };
            ctx.Object.DrawEllipse(ref track, s.BatteryTrackBrush.Object, BatteryRingStroke, null);
            if (percent >= 100) ctx.Object.DrawEllipse(ref track, s.TextBrush.Object, BatteryRingStroke, null);
            else if (percent > 0) DrawBatteryArc(ctx.Object, s.TextBrush.Object, point, radius, 0, (float)percent * BatteryRingSteps / 100);
            float half = Math.Max(2f, (diameter - 5f) / 2);
            var icon = new D2D_RECT_F { left = x - half, top = y - half, right = x + half, bottom = y + half };
            if (style.Mark != null) DrawModuleMark(ctx, s, style.Mark, icon, half * 2, true);
            else DrawMetricIcon(ctx, s, MetricIcons.For(slot), icon, 2 * half, true);
            if (alone) return;
            if (stacked) cell.top = area.bottom;
            else { cell.left = x + diameter / 2 + 2; cell.right -= 3; }
            void Reading(string text, D2D_RECT_F rect)
            {
                if (layout.Vertical) ctx.DrawText(text, stacked ? s.Type.Center : s.Type.Value, rect, s.TextBrush);
                else DrawBoundedReading(ctx, s, rect, text);
            }
            if (temperature != null && showValue && !layout.Inline(slot))
            {
                var first = cell;
                first.bottom = cell.top = (cell.top + cell.bottom) / 2;
                Reading(value, first);
                s.ReadingInk(3, true);
                Reading(temperature, cell);
            }
            else
            {
                if (temperature != null && !showValue) s.ReadingInk(3, true);
                string text = temperature == null ? value : showValue ? value + MetricSizing.Divider + temperature : temperature;
                Reading(text, cell);
            }
        }
    }
}
