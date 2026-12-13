using System;
using DirectN;

namespace deskmonitor
{
    public sealed partial class TaskbarWindow
    {
        private const int BatterySegmentCount = 8;
        private const int BatteryRingSteps = BatterySegmentCount * 5;
        private const float BatteryRingStroke = 1.6f;
        private static readonly D2D_POINT_2F[] BatteryRingPoints = CreateBatteryRingPoints();

        private static float BatteryRingPitch(bool compact) => compact ? 25f : 28f;

        private static IComObject<IDWriteTextFormat> CreateBatteryIconFormat(IComObject<IDWriteFactory> factory, float size)
        {
            var format = factory.CreateTextFormat(PluginRow.FontFamily, size);
            format.Object.SetTextAlignment(DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER);
            format.Object.SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
            format.Object.SetWordWrapping(DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_NO_WRAP);
            return format;
        }

        // Bound the entire square by the inner circle, including glyph corners.
        internal static float BatteryIconExtent(float diameter, int requested) =>
            Math.Max(0, Math.Min(requested, (diameter - 2 * BatteryRingStroke - 1f) / (float)Math.Sqrt(2)));

        private static void DrawBatteryRing(IComObject<ID2D1DeviceContext> context, RenderState state,
            D2D_RECT_F cell, PluginRow row, PeripheralBatteryOptions options, ModuleStyle module)
        {
            bool segmented = module.PluginStyle == null ? options.TaskbarStyle == BatteryTaskbarStyle.SegmentedRing
                : module.PluginStyle == "SegmentedRing";
            int percent = row.BatteryPercent.Value; // UsesBatteryRing requires a numeric reading.
            // Fit the stroke inside the smaller edge, including compact rows and floating cards.
            float diameter = FitPluginIcon(module.IconSize, Math.Min(cell.right - cell.left, cell.bottom - cell.top));
            var iconBrush = row.IsStale ? state.LabelBrush : state.TextBrush;
            if (diameter < 10f)
            {
                if (module.Mark != null) DrawModuleMark(context, state, module.Mark, cell, diameter, true);
                else DrawFittedGlyph(context, state, row.Glyph, state.Type.Symbol, cell, diameter, iconBrush);
                return;
            }
            float stroke = Math.Min(BatteryRingStroke, diameter / 16f + 0.15f);
            float radius = (diameter - stroke) / 2f;
            var center = new D2D_POINT_2F { x = (cell.left + cell.right) / 2f, y = (cell.top + cell.bottom) / 2f };
            var target = context.Object;
            var track = state.BatteryTrackBrush.Object;
            var fill = row.IsStale ? state.LabelBrush.Object : state.TextBrush.Object;

            if (segmented)
            {
                const float stepsPerSegment = BatteryRingSteps / BatterySegmentCount;
                const float gap = 1.3f;
                float filledSegments = percent * BatterySegmentCount / 100f;
                for (int i = 0; i < BatterySegmentCount; i++)
                {
                    float start = i * stepsPerSegment + gap / 2f;
                    float span = stepsPerSegment - gap;
                    DrawBatteryArc(target, track, center, radius, start, start + span, stroke);
                    float progress = Math.Min(1f, filledSegments - i);
                    if (progress > 0f)
                        DrawBatteryArc(target, fill, center, radius, start, start + span * progress, stroke);
                }
            }
            else
            {
                var ring = new D2D1_ELLIPSE { point = center, radiusX = radius, radiusY = radius };
                target.DrawEllipse(ref ring, track, stroke, null);
                if (!row.IsStale)
                {
                    SetBrushColor(state.BatteryColorBrush, BatteryRingColor(state.LightTaskbar, row.IsCharging, percent, options.LowThreshold));
                    fill = state.BatteryColorBrush.Object;
                }
                if (percent == 100) target.DrawEllipse(ref ring, fill, stroke, null);
                else if (percent > 0) DrawBatteryArc(target, fill, center, radius, 0f, percent * BatteryRingSteps / 100f, stroke);
            }

            // The two narrow silhouettes can use more of the inner circle than
            // a square font em box. Custom symbols retain the square safety bound.
            if (module.Mark == null && DrawDeviceOutline(context, row.Glyph, center, diameter - 2 * stroke - 1, iconBrush))
                return;
            float extent = BatteryIconExtent(diameter, state.Type.IconSize);
            if (module.Mark != null) DrawModuleMark(context, state, module.Mark, cell, extent, true);
            else DrawFittedGlyph(context, state, row.Glyph, state.Type.Symbol, cell, extent, iconBrush);
        }

        private static bool DrawDeviceOutline(IComObject<ID2D1DeviceContext> context, string glyph,
            D2D_POINT_2F center, float inner, IComObject<ID2D1Brush> brush)
        {
            bool keyboard = glyph == "\uE765";
            if (!keyboard && glyph != "\uE962") return false;
            float pen = Math.Max(0.8f, inner * 0.069f);
            float w = inner * (keyboard ? 0.42f : 0.265f) - pen / 2;
            float h = inner * (keyboard ? 0.255f : 0.42f) - pen / 2;
            float corner = keyboard ? pen : w;
            float x = center.x, y = center.y;
            context.DrawRoundedRectangle(new D2D1_ROUNDED_RECT
            {
                rect = new D2D_RECT_F { left = x - w, right = x + w, top = y - h, bottom = y + h },
                radiusX = corner, radiusY = corner
            }, brush, pen);
            void Line(float x0, float y0, float x1, float y1) =>
                context.Object.DrawLine(new D2D_POINT_2F { x = x + x0, y = y + y0 },
                    new D2D_POINT_2F { x = x + x1, y = y + y1 }, brush.Object, pen, null);
            if (keyboard)
            {
                if (inner >= 11f)
                    for (int i = -2; i <= 2; i++)
                        Line(i * w * .31f, -h * .46f, i * w * .31f, -h * .15f);
                Line(-w * .47f, h * .35f, w * .47f, h * .35f);
            }
            else Line(0, -h * .64f, 0, -h * .08f);
            return true;
        }

        // COLORREFs use BGR byte order. The darker palette keeps the ring visible on light taskbars.
        private static uint BatteryRingColor(bool light, bool charging, int percent, int lowThreshold)
        {
            if (charging) return light ? 0xB06000u : 0xFFC071u;
            if (percent <= Math.Max(5, Math.Min(50, lowThreshold))) return light ? 0x2D37B9u : 0x7777FFu;
            if (percent <= 50) return light ? 0x006C8Cu : 0x66CAFFu;
            return light ? 0x3F7320u : 0x81DD54u;
        }

        private static D2D_POINT_2F[] CreateBatteryRingPoints()
        {
            var ring = new D2D_POINT_2F[BatteryRingSteps + 1];
            for (int i = 0; i < BatteryRingSteps; i++)
            {
                double angle = i * (2 * Math.PI / BatteryRingSteps);
                ring[i] = new D2D_POINT_2F { x = (float)Math.Sin(angle), y = -(float)Math.Cos(angle) };
            }
            ring[BatteryRingSteps] = ring[0];
            return ring;
        }

        private static void DrawBatteryArc(ID2D1DeviceContext target, ID2D1Brush brush,
            D2D_POINT_2F center, float radius, float start, float end, float stroke = BatteryRingStroke)
        {
            var previous = BatteryRingPoint(center, radius, start);
            for (int step = (int)start + 1; step < end; step++)
            {
                var point = BatteryRingPoint(center, radius, step);
                target.DrawLine(previous, point, brush, stroke, null);
                previous = point;
            }
            target.DrawLine(previous, BatteryRingPoint(center, radius, end), brush, stroke, null);
        }

        private static D2D_POINT_2F BatteryRingPoint(D2D_POINT_2F center, float radius, float step)
        {
            int index = (int)step;
            var a = BatteryRingPoints[index];
            var b = BatteryRingPoints[Math.Min(index + 1, BatteryRingSteps)];
            float fraction = step - index;
            return new D2D_POINT_2F
            {
                x = center.x + radius * (a.x + (b.x - a.x) * fraction),
                y = center.y + radius * (a.y + (b.y - a.y) * fraction),
            };
        }
    }
}
