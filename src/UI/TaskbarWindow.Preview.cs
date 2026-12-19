using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using DirectN;

namespace deskmonitor
{
    internal sealed class OverlayFrame
    {
        public BarDraft Draft;
        public byte[] Pixels;
        public int Width, Height, Stride;
        public uint Dpi;
        public bool Light, Vertical;
        public readonly List<(int Slot, D2D_RECT_F Bounds)> Items = new();
        public readonly List<(int Top, int Bottom, int Width, int Minimum)> Columns = new();
        public readonly Dictionary<int, (bool Paired, float IconLimit, bool Ring)> Dimensions = new();
    }

    public sealed partial class TaskbarWindow
    {
        private volatile PreviewRequest _preview;
        private long _previewAt;

        internal void SetPreview(PreviewRequest sink)
        {
            if (_preview == sink) return;
            _preview = sink;
            if (sink != null && OverlayHwnd != IntPtr.Zero)
                WindowInterop.PostMessageW(OverlayHwnd, WindowInterop.WM_APP_SNAPSHOT, IntPtr.Zero, IntPtr.Zero);
        }

        private BarDraft _lastPreview;
        private BarDraft _stressSource, _stressDraft;

        // Draw the pending layout into its own target. Both bitmaps are scoped to
        // this call so no preview resource survives a resize or device rebuild.
        private void PublishPreview(RenderState live)
        {
            var request = _preview;
            if (request == null) { _stressSource = _stressDraft = _lastPreview = null; return; }
            long now = (long)SystemInfo.GetTickCount64();
            if (ReferenceEquals(request.Draft, _lastPreview) && now - _previewAt < 90) return;
            _lastPreview = request.Draft;
            _previewAt = now;
            var draft = request.Draft;
            var liveLayout = _cachedLayout;
            try
            {
                if (request.Stress)
                {
                    if (_stressSource != draft)
                    {
                        _stressDraft = StressExample.Layout(draft);
                        _stressSource = draft;
                    }
                    draft = _stressDraft;
                }
                var s = live.PreviewState(draft);
                if (request.Stress) s.Snapshot = StressExample.Snapshot;
                var layout = ComputeModuleLayout(draft.Display.VisibleMask(request.Stress ? SystemSampler.DefaultMask : _samplingEnabledMask),
                    draft.Gpu.Content, live.Vertical, live.AvailWidthDip, draft.Compact, draft.Order,
                    s.Snapshot.Plugins, true, draft.Layout, live.LogicalHeight);
                if (layout.Vertical) s.LogicalHeight = layout.Height;
                var size = new D2D_SIZE_U
                {
                    width = (uint)Math.Ceiling(layout.Width * s.Dpi / 96d),
                    height = (uint)Math.Ceiling(s.LogicalHeight * s.Dpi / 96d)
                };
                if (size.width == 0 || size.height == 0 || (long)size.width * size.height > 4000000) return;
                var props = BitmapProps(s.Dpi);
                var ctx = s.D2dContext;
                ctx.Object.CreateBitmap(size, IntPtr.Zero, 0, ref props, out ID2D1Bitmap1 target).ThrowOnError();
                using var surface = new ComObject<ID2D1Bitmap1>(target);
                ctx.Object.SetTarget(target);
                try
                {
                    ctx.BeginDraw();
                    try
                    {
                        ctx.Clear();
                        if (layout.Vertical) DrawVertical(s, layout);
                        else DrawHorizontal(s, layout);
                    }
                    finally { ctx.Object.EndDraw(IntPtr.Zero, IntPtr.Zero).ThrowOnError(); }
                }
                finally { ctx.Object.SetTarget(live.BackBufferBitmap.Object); }
                props.bitmapOptions = D2D1_BITMAP_OPTIONS.D2D1_BITMAP_OPTIONS_CPU_READ |
                    D2D1_BITMAP_OPTIONS.D2D1_BITMAP_OPTIONS_CANNOT_DRAW;
                s.D2dContext.Object.CreateBitmap(size, IntPtr.Zero, 0, ref props, out ID2D1Bitmap1 bitmap).ThrowOnError();
                var frame = new OverlayFrame { Draft = request.Draft, Width = (int)size.width, Height = (int)size.height,
                    Dpi = s.Dpi, Light = s.LightTaskbar, Vertical = layout.Vertical };
                using (var copy = new ComObject<ID2D1Bitmap1>(bitmap))
                {
                    bitmap.CopyFromBitmap(IntPtr.Zero, target, IntPtr.Zero).ThrowOnError();
                    bitmap.Map(D2D1_MAP_OPTIONS.D2D1_MAP_OPTIONS_READ, out var map).ThrowOnError();
                    try
                    {
                        frame.Stride = checked((int)map.pitch);
                        frame.Pixels = new byte[checked(frame.Height * frame.Stride)];
                        Marshal.Copy(map.bits, frame.Pixels, 0, frame.Pixels.Length);
                    }
                    finally { bitmap.Unmap(); }
                }
                for (int pos = 0; pos < layout.Count; pos++)
                    if (TryPosRect(layout, 0, s.LogicalHeight / 2, s.LogicalHeight, pos, out var bounds))
                    {
                        int slot = layout.EditorSlotAt(pos);
                        if (slot < StressExample.Start) frame.Items.Add((slot, bounds));
                        if (layout.Vertical || frame.Dimensions.ContainsKey(slot)) continue;
                        int other = layout.EditorSlotAt(pos ^ 1);
                        frame.Dimensions[slot] = (other >= 0 && other != slot,
                            slot >= FirstPluginSlot ? layout.IconLimit(pos) : 0, layout.UsesBatteryRing(pos));
                    }
                if (!layout.Vertical)
                    for (int g = 0; g < layout.Groups; g++)
                        if (layout.EditorSlotAt(2 * g) < StressExample.Start && layout.EditorSlotAt(2 * g + 1) < StressExample.Start)
                            frame.Columns.Add((layout.EditorSlotAt(2 * g), layout.EditorSlotAt(2 * g + 1),
                                (int)layout.GroupW(g), (int)layout.ContentWidth(g, false)));
                if (_preview == request) request.Publish(frame);
            }
            catch (Exception ex)
            {
                Logger.WarnOnce("overlay-preview", "状态栏预览暂不可用", ex);
                if (_preview == request) request.Publish(new OverlayFrame { Draft = request.Draft });
            }
            finally { _cachedLayout = liveLayout; }
        }

        private sealed partial class RenderState
        {
            public bool Compact, Separators, IsDraft;
            public GpuBarOptions PreviewGpu;

            // A synchronous view on the owning STA. It borrows the renderer and
            // caches and never takes ownership of their lifetimes.
            public RenderState PreviewState(BarDraft draft)
            {
                var state = (RenderState)MemberwiseClone();
                state.Display = draft.Display;
                state.Modules = draft.Layout;
                state.Compact = draft.Compact;
                state.Separators = draft.Separators;
                state.IsDraft = true;
                state.PreviewGpu = draft.Gpu;
                state.Hovered = OverlayDetailTarget.None;
                state.Selected = null;
                return state;
            }
        }
    }
}
