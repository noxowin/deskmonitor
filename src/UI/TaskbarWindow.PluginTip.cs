using System;
using System.Runtime.InteropServices;

namespace deskmonitor
{
    public sealed partial class TaskbarWindow
    {
        private const uint TIMER_ID_PLUGIN_TIP = 5;

        private static PluginRow HoveredPluginReading(RenderState state)
        {
            if (state.Selected?.Target.Equals(state.Hovered) == true || state.FloatPressed || state.FloatFullscreenHidden
                || (state.FloatDockEdge != 0 && !state.FloatPeekOpen)) return null;
            var section = state.Snapshot.Plugins.SectionFor(state.Hovered.Slot);
            if (section == null || !section.Plugin.Manifest.LiveStatus) return null;
            for (int i = 0; i < section.OverlayRows; i++)
                if (section.UsesIconOnly(i) && !state.Hovered.IsOverflow &&
                    (!section.HasItems || StringComparer.OrdinalIgnoreCase.Equals(state.Hovered.ItemId, section.OverlayItemId(i))))
                    return section.TaskbarRows[i];
            return null;
        }

        private static void ArmPluginTip(IntPtr hwnd, RenderState state)
        {
            HidePluginTip(hwnd, state);
            if (HoveredPluginReading(state) != null)
                WindowInterop.SetTimer(hwnd, (IntPtr)TIMER_ID_PLUGIN_TIP, 400, IntPtr.Zero);
        }

        private static void HidePluginTip(IntPtr hwnd, RenderState state)
        {
            WindowInterop.KillTimer(hwnd, (IntPtr)TIMER_ID_PLUGIN_TIP);
            state.PluginTip?.Hide();
        }

        private static void ShowPluginTip(IntPtr hwnd, RenderState state)
        {
            var row = HoveredPluginReading(state);
            if (row == null)
            {
                HidePluginTip(hwnd, state);
                return;
            }
            string status = row.Indicator == "sending" ? "发送中" : row.Indicator == "receiving" ? "接收中" : "";
            string value = status.Length == 0 ? row.Value : status + "  " + row.Value;
            string message = row.Label + (value.Length == 0 ? "" : "\n" + value)
                + (row.Detail.Length == 0 ? "" : "\n" + row.Detail);
            if (state.PluginTip == null) state.PluginTip = new NativePluginTip(hwnd);
            state.PluginTip.Show(message);
        }

        // This common-controls popup belongs to the same native STA. Tracking keeps it
        // non-activating and lets fresh samples update the text while the cursor is still.
        private sealed class NativePluginTip : IDisposable
        {
            private const uint AddTool = 0x432, UpdateText = 0x439, TrackActivate = 0x411,
                TrackPosition = 0x412, SetMaxTipWidth = 0x418;
            private static readonly uint ToolSize = (uint)Marshal.SizeOf<ToolInfo>();
            private readonly IntPtr _window;
            private ToolInfo _tool;
            private string _shownText;
            public bool Visible { get; private set; }

            public NativePluginTip(IntPtr owner)
            {
                var classes = new CommonClasses { Size = 8, Flags = 0xff };
                if (!InitCommonControlsEx(ref classes)) return;
                const uint extended = 0x08000000 | 0x00000080 | 0x00000020;
                const uint style = 0x80000000 | 0x01 | 0x02;
                _window = WindowInterop.CreateWindowExW(extended, "tooltips_class32", null, style, 0, 0, 0, 0,
                    owner, IntPtr.Zero, WindowInterop.GetModuleHandleW(null), IntPtr.Zero);
                if (_window == IntPtr.Zero) return;
                _tool = new ToolInfo { Size = ToolSize, Flags = 0x0020 | 0x0100, Owner = owner, Id = (IntPtr)1 };
                if (ToolMessage(_window, AddTool, IntPtr.Zero, ref _tool) == IntPtr.Zero)
                {
                    WindowInterop.DestroyWindow(_window);
                    _window = IntPtr.Zero;
                    return;
                }
                WindowInterop.SetWindowPos(_window, (IntPtr)(-1), 0, 0, 0, 0,
                    WindowInterop.SWP_NOMOVE | WindowInterop.SWP_NOSIZE | WindowInterop.SWP_NOACTIVATE);
                WindowMessage(_window, SetMaxTipWidth, IntPtr.Zero, (IntPtr)320);
            }

            public void Show(string text)
            {
                if (_window == IntPtr.Zero) return;
                if (_shownText != text)
                {
                    var previous = _tool.Text;
                    _tool.Text = Marshal.StringToHGlobalUni(text);
                    ToolMessage(_window, UpdateText, IntPtr.Zero, ref _tool);
                    if (previous != IntPtr.Zero) Marshal.FreeHGlobal(previous);
                    _shownText = text;
                }
                if (Visible || !WindowInterop.GetCursorPos(out var point)) return;
                int packed = ((point.y + 12) & 0xffff) << 16 | ((point.x + 8) & 0xffff);
                WindowMessage(_window, TrackPosition, IntPtr.Zero, (IntPtr)packed);
                ToolMessage(_window, TrackActivate, (IntPtr)1, ref _tool);
                Visible = true;
            }

            public void Hide()
            {
                if (!Visible) return;
                ToolMessage(_window, TrackActivate, IntPtr.Zero, ref _tool);
                Visible = false;
            }

            public void Dispose()
            {
                if (_window != IntPtr.Zero) WindowInterop.DestroyWindow(_window);
                if (_tool.Text != IntPtr.Zero) Marshal.FreeHGlobal(_tool.Text);
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct CommonClasses { public uint Size, Flags; }

            [StructLayout(LayoutKind.Sequential)]
            private struct ToolInfo
            {
                public uint Size, Flags;
                public IntPtr Owner, Id;
                public WindowInterop.RECT Rect;
                public IntPtr Instance, Text, Data, Reserved;
            }

            [DllImport("comctl32.dll", ExactSpelling = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool InitCommonControlsEx(ref CommonClasses classes);

            [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
            private static extern IntPtr ToolMessage(IntPtr hwnd, uint message, IntPtr wParam, ref ToolInfo tool);

            [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
            private static extern IntPtr WindowMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
        }
    }
}
