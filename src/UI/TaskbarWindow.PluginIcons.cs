using System;
using System.Windows;
using System.Windows.Media;
using DirectN;

namespace deskmonitor
{
    public sealed partial class TaskbarWindow
    {
        private const uint TIMER_ID_PLUGIN_MOTION = 4;

        private static void UpdatePluginMotion(RenderState state)
        {
            bool animate = state.Snapshot.Plugins.HasAnimatedIcon && SystemParameters.ClientAreaAnimation
                && !state.FloatFullscreenHidden && (state.FloatDockEdge == 0 || state.FloatPeekOpen);
            if (state.PluginMotion == animate || state.Owner.OverlayHwnd == IntPtr.Zero) return;
            var hwnd = state.Owner.OverlayHwnd;
            if (animate)
                state.PluginMotion = WindowInterop.SetTimer(hwnd, (IntPtr)TIMER_ID_PLUGIN_MOTION, 85, IntPtr.Zero) != IntPtr.Zero;
            else
            {
                WindowInterop.KillTimer(hwnd, (IntPtr)TIMER_ID_PLUGIN_MOTION);
                state.PluginMotion = false;
            }
        }

        private static float FitPluginIcon(int requested, float available) =>
            Math.Max(0, Math.Min(requested, available - 1f));

        private static void DrawPluginIcon(IComObject<ID2D1DeviceContext> context, RenderState state,
            D2D_RECT_F cell, PluginRow row, ModuleMark custom = null)
        {
            float size = FitPluginIcon(state.Type.IconSize, Math.Min(cell.right - cell.left, cell.bottom - cell.top));
            if (size <= 0) return;
            float centerX = (cell.left + cell.right) / 2f;
            float centerY = (cell.top + cell.bottom) / 2f;
            uint neutral = state.LightTaskbar ? 0x242424u : 0xFFFFFFu;
            uint accent = state.CustomColorRef ?? PluginIconColor(row.Indicator, state.LightTaskbar, neutral);
            var brush = state.PluginStatusBrush;
            if (custom != null)
                DrawModuleMark(context, state, custom, cell, size, true);
            else if (row.Symbol != null)
            {
                var shape = ResolvePluginSymbol(state, row.Symbol);
                var target = context.Object;
                target.GetTransform(out var prior);
                float scale = size / PluginSymbol.ViewSize;
                var transform = new D2D_MATRIX_3X2_F
                {
                    _11 = scale, _22 = scale,
                    _31 = centerX - size / 2f, _32 = centerY - size / 2f,
                };
                target.SetTransform(ref transform);
                try
                {
                    double phase = (SystemInfo.GetTickCount64() % 1200) / 1200d;
                    float intensity = 0.6f + 0.4f * (float)Math.Min(1d,
                        Math.Log10(1d + row.BytesPerSecond / 1024d) / 4d);
                    for (int i = 0; i < shape.Length; i++)
                    {
                        float opacity = (float)row.Symbol.Layers[i].Opacity;
                        if (row.IsAnimated && state.PluginMotion)
                        {
                            double age = (phase + 1d - i * 0.17d) % 1d;
                            float pulse = intensity * (float)Math.Max(0d, 1d - age * 3d);
                            SetBrushColor(brush, BlendColor(neutral, accent, pulse));
                            opacity += (1f - opacity) * pulse;
                        }
                        else SetBrushColor(brush, accent);
                        brush.Object.SetOpacity(opacity);
                        target.FillGeometry(shape[i].Object, brush.Object, null);
                    }
                }
                finally
                {
                    brush.Object.SetOpacity(1f);
                    target.SetTransform(ref prior);
                }
            }
            else
            {
                SetBrushColor(brush, accent);
                DrawFittedGlyph(context, state, row.Glyph, state.Type.Symbol, cell, size, brush);
            }

            if (row.Badge is int badge)
            {
                bool count = badge > 0;
                float radius = count ? 4.6f : 2.6f;
                float x = Math.Min(cell.right - radius - 1f, centerX + size * 0.37f);
                float y = Math.Max(cell.top + radius, centerY - size * 0.32f);
                var dot = new D2D1_ELLIPSE { point = new D2D_POINT_2F { x = x, y = y }, radiusX = radius, radiusY = radius };
                SetBrushColor(brush, 0x3434C9u);
                context.Object.FillEllipse(ref dot, brush.Object);
                if (count)
                {
                    SetBrushColor(brush, 0xFFFFFFu);
                    var box = new D2D_RECT_F { left = x - radius, top = y - radius, right = x + radius, bottom = y + radius };
                    context.DrawText(badge > 9 ? "9+" : badge.ToString(), state.PluginBadgeFormat, box, brush);
                }
            }
        }

        private static uint PluginIconColor(string indicator, bool light, uint neutral)
        {
            return indicator switch
            {
                "ready" => light ? 0xA16100u : 0xF1BE68u,
                "sending" => light ? 0xB54A00u : 0xFFA755u,
                "receiving" => light ? 0x557700u : 0xACEF68u,
                "error" => light ? 0x2626BAu : 0x7777FFu,
                _ => neutral,
            };
        }

        private static uint BlendColor(uint a, uint b, float fraction)
        {
            uint Blend(int shift)
            {
                int start = (int)((a >> shift) & 255u);
                int end = (int)((b >> shift) & 255u);
                return (uint)(start + (end - start) * fraction) << shift;
            }
            return Blend(0) | Blend(8) | Blend(16);
        }

        private static IComObject<ID2D1PathGeometry>[] ResolvePluginSymbol(RenderState state, PluginSymbol symbol)
        {
            var cache = state.PluginPaths;
            if (cache.TryGetValue(symbol.Key, out var result)) return result;
            if (cache.Count >= 32) ReleasePluginPaths(state);
            result = new IComObject<ID2D1PathGeometry>[symbol.Layers.Count];
            try
            {
                for (int i = 0; i < result.Length; i++)
                {
                    state.D2dFactory.Object.CreatePathGeometry(out ID2D1PathGeometry path).ThrowOnError();
                    result[i] = new ComObject<ID2D1PathGeometry>(path);
                    path.Open(out var sink).ThrowOnError();
                    try
                    {
                        sink.SetFillMode(D2D1_FILL_MODE.D2D1_FILL_MODE_WINDING);
                        foreach (var figure in symbol.Layers[i].Outline.Figures)
                        {
                            sink.BeginFigure(ToPoint(figure.StartPoint), D2D1_FIGURE_BEGIN.D2D1_FIGURE_BEGIN_FILLED);
                            foreach (var segment in figure.Segments)
                            {
                                if (segment is PolyLineSegment polyline)
                                    foreach (var point in polyline.Points) sink.AddLine(ToPoint(point));
                                else if (segment is LineSegment line) sink.AddLine(ToPoint(line.Point));
                            }
                            sink.EndFigure(figure.IsClosed ? D2D1_FIGURE_END.D2D1_FIGURE_END_CLOSED
                                : D2D1_FIGURE_END.D2D1_FIGURE_END_OPEN);
                        }
                        sink.Close().ThrowOnError();
                    }
                    finally { ReleaseRcw(sink); }
                }
                cache.Add(symbol.Key, result);
                return result;
            }
            catch
            {
                foreach (var path in result) path?.Dispose();
                throw;
            }
        }

        private static D2D_POINT_2F ToPoint(Point point) => new D2D_POINT_2F { x = (float)point.X, y = (float)point.Y };

        private static void ReleasePluginPaths(RenderState state)
        {
            foreach (var paths in state.PluginPaths.Values)
                foreach (var path in paths) path.Dispose();
            state.PluginPaths.Clear();
        }
    }
}
