using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace deskmonitor
{
    // Calculate on the settings thread. Only scalar font measurements cross to overlays.
    // Reserve stable readings rather than measuring the current sample for layout.
    internal readonly struct MetricSizing
    {
        internal const string Divider = " · ";
        public readonly float Label, Percent, Temperature, Combined;
        public readonly bool Icon;

        [ThreadStatic] private static Dictionary<(string Face, int Size, string Text), float> _cache;

        private static float Measure(string face, int size, string text)
        {
            var cache = _cache ??= new Dictionary<(string, int, string), float>();
            var key = (face, size, text);
            if (cache.TryGetValue(key, out float width)) return width;
            try
            {
                if (face.IndexOfAny(new[] { ':', '/', '\\', '#' }) >= 0) face = "Segoe UI";
                var typeface = new Typeface(face);
                width = (float)new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    typeface, size, Brushes.Black, 1d).WidthIncludingTrailingWhitespace;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is FormatException || ex is InvalidOperationException)
            {
                width = text.Length * size * .7f;
            }
            if (cache.Count >= 256) cache.Clear();
            return cache[key] = width;
        }

        public MetricSizing(int slot, ModuleStyle style, MetricDisplay display)
        {
            Icon = style.Mark != null || display.Style(slot) == MetricLabelStyle.Icon;
            Label = Icon ? style.IconSize : Measure(style.Font, style.CaptionSize, display.Label(slot));
            Percent = Measure(style.Font, style.ReadingSize, "100%");
            Temperature = Combined = 0;
            if (slot != 3) return;
            Temperature = Math.Max(Measure(style.Font, style.ReadingSize, "100°C"),
                Measure(style.Font, style.ReadingSize, "212°F"));
            Combined = Percent + Measure(style.Font, style.ReadingSize, Divider) + Temperature;
        }

        public float ValueWidth(int slot, GpuTaskbarContent mode, bool inline)
        {
            if (slot != 3 || mode == GpuTaskbarContent.Usage) return Percent;
            if (mode == GpuTaskbarContent.Temperature) return Temperature;
            return inline ? Combined : Math.Max(Percent, Temperature);
        }

        // Keep one DIP between label and reading. The column picks the inset once
        // from the wider row, then each row fits its own typography inside it.
        public float MaxInset(float width, float value) => Math.Max(1f, (width - Label - value - 1f) / 2f);

        public float CaptionWidth(float width, float value, float inset)
        {
            float room = Math.Max(0f, width - 2 * inset - 1f);
            return Icon ? Math.Min(Label, room) : Math.Min(Label, room * Label / Math.Max(1f, Label + value));
        }

        // Keep icons round and allow modest horizontal text compression only at
        // manually narrowed widths. Double readings retain more room for units.
        public int Minimum(float value, bool dual)
        {
            float factor = dual ? .9f : .8f;
            return (int)Math.Ceiling((Icon ? Label : Label * factor) + value * factor + 3f);
        }
    }
}
