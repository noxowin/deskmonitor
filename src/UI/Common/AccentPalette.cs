using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Media;

namespace deskmonitor
{
    internal static class AccentPalette
    {
        public static IReadOnlyList<(string Id, string Name, Color Color)> Presets { get; } =
            new (string Id, string Name, Color Color)[]
            {
                ("purple", "紫色", Color.FromRgb(0x76, 0x42, 0xBA)),
                ("blue", "蓝色", Color.FromRgb(0x00, 0x62, 0xB2)),
                ("green", "绿色", Color.FromRgb(0x10, 0x76, 0x42)),
                ("teal", "青色", Color.FromRgb(0x00, 0x71, 0x78)),
                ("orange", "橙色", Color.FromRgb(0xAE, 0x51, 0x00)),
            };

        public static Color? ResolveColor(string id)
        {
            foreach (var preset in Presets)
                if (preset.Id == id) return preset.Color;
            return TryParseHex(id, out var color) ? color : (Color?)null;
        }

        public static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

        public static bool TryParseHex(string text, out Color color)
        {
            color = default;
            text = text?.Trim();
            if (string.IsNullOrEmpty(text)) return false;
            if (text[0] == '#') text = text.Substring(1);
            if (text.Length != 6 || !uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb))
                return false;
            color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            return true;
        }

        public static IEnumerable<(string Name, Color Color)> GridColors()
        {
            var hues = new[]
            {
                ("中性", Color.FromRgb(0x73, 0x78, 0x82)), (Presets[1].Name, Presets[1].Color),
                ("靛蓝", Color.FromRgb(0x40, 0x51, 0xBA)), (Presets[0].Name, Presets[0].Color),
                ("玫红", Color.FromRgb(0xBB, 0x2F, 0x76)), ("红色", Color.FromRgb(0xC5, 0x39, 0x42)),
                (Presets[4].Name, Presets[4].Color), ("琥珀", Color.FromRgb(0xB7, 0x79, 0x06)),
                (Presets[2].Name, Presets[2].Color), (Presets[3].Name, Presets[3].Color),
            };
            foreach (double shade in new[] { 0.76, 0.45, 0, -0.18, -0.36 })
            {
                foreach (var (name, hue) in hues)
                {
                    double target = shade < 0 ? 0 : 255;
                    double amount = Math.Abs(shade);
                    byte Tint(byte channel) => (byte)Math.Round(channel + (target - channel) * amount);
                    yield return (name, Color.FromRgb(Tint(hue.R), Tint(hue.G), Tint(hue.B)));
                }
            }
        }
    }
}
