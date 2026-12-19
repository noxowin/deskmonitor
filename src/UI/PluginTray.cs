using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace deskmonitor
{
    internal sealed class PluginTray : IDisposable
    {
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);
        private readonly NotifyIcon _tray = new();
        private Icon _icon;
        private string _state;
        private readonly string _name;

        public PluginTray(string name, Action open, Action menu)
        {
            _name = name;
            _tray.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Right) menu();
                else if (e.Button == MouseButtons.Left) open();
            };
            Update(null);
            _tray.Visible = true;
        }

        public void Update(PluginSection section)
        {
            var row = section?.Rows.FirstOrDefault();
            string text = _name + "  " + (row == null ? section?.Status : row.Value + " " + row.Detail);
            if (text.Length > 63) text = text.Substring(0, 62) + "…";
            if (_tray.Text != text) _tray.Text = text;
            string state = row?.Badge > 0 ? "pending" : row?.Indicator ?? "";
            if (_state == state) return;
            _state = state;
            using var image = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(image))
            using (var font = new Font("Microsoft YaHei UI", 18, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.FillEllipse(state == "error" ? Brushes.Firebrick : state is "receiving" or "sending"
                    ? Brushes.SeaGreen : Brushes.RoyalBlue, 0, 0, 31, 31);
                string mark = state switch { "sending" => "↑", "receiving" => "↓", "error" => "!", "pending" => "•", _ => _name.Substring(0, 1) };
                g.DrawString(mark, font, Brushes.White, new RectangleF(0, 0, 32, 31), format);
            }
            IntPtr handle = image.GetHicon();
            try
            {
                using var borrowed = Icon.FromHandle(handle);
                var icon = (Icon)borrowed.Clone();
                _tray.Icon = icon;
                _icon?.Dispose();
                _icon = icon;
            }
            finally { DestroyIcon(handle); }
        }

        public void Dispose() { _tray.Dispose(); _icon?.Dispose(); }
    }
}
