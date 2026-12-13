using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media;
using MonitorPlugin;

namespace deskmonitor
{
    internal sealed class PluginSymbol
    {
        public const int ViewSize = 48;
        private static readonly Regex PathSyntax = new Regex(@"\A[MLCQZmlcqz0-9.,+\-\s]+\z", RegexOptions.CultureInvariant);

        private PluginSymbol(string key, Layer[] layers)
        {
            Key = key;
            Layers = Array.AsReadOnly(layers);
        }

        public string Key { get; }
        internal static PluginSymbol FromOutline(string key, PathGeometry frozen) =>
            new PluginSymbol(key, new[] { new Layer(frozen, frozen, 1d) });
        public System.Collections.Generic.IReadOnlyList<Layer> Layers { get; }

        public static Geometry ParseShape(string path) => string.IsNullOrEmpty(path) ? null
            : Parse(new[] { new SymbolLayer { Path = path, Opacity = 1d } })?.Layers[0].Shape;

        public static PluginSymbol Parse(SymbolLayer[] source)
        {
            if (source == null || source.Length == 0 || source.Length > 4) return null;
            var layers = new Layer[source.Length];
            for (int i = 0; i < layers.Length; i++)
            {
                var item = source[i];
                if (string.IsNullOrWhiteSpace(item?.Path) || item.Path.Length > 2000 || !PathSyntax.IsMatch(item.Path)
                    || !(item.Opacity > 0d && item.Opacity <= 1d)) return null;
                try
                {
                    var shape = Geometry.Parse("F1 " + item.Path);
                    var b = shape.Bounds;
                    if (b.IsEmpty || !(b.Left >= 0 && b.Top >= 0 && b.Right <= ViewSize && b.Bottom <= ViewSize))
                        return null;
                    var outline = shape.GetFlattenedPathGeometry(0.15, ToleranceType.Absolute);
                    if (outline.Figures.Count == 0 || outline.Figures.Count > 32
                        || outline.Figures.Sum(figure => figure.Segments.Sum(segment =>
                            segment is PolyLineSegment polyline ? polyline.Points.Count : 1)) > 2048)
                        return null;
                    shape.Freeze();
                    outline.Freeze();
                    layers[i] = new Layer(shape, outline, item.Opacity);
                }
                catch (Exception ex) when (ex is FormatException || ex is ArgumentException || ex is InvalidOperationException)
                {
                    return null;
                }
            }
            return new PluginSymbol(string.Join("|", source.Select(item =>
                item.Opacity.ToString("R", CultureInfo.InvariantCulture) + ":" + item.Path)), layers);
        }

        internal sealed class Layer
        {
            public Layer(Geometry shape, PathGeometry outline, double opacity)
            {
                Shape = shape;
                Outline = outline;
                Opacity = opacity;
            }

            public Geometry Shape { get; }
            public PathGeometry Outline { get; }
            public double Opacity { get; }
        }
    }
}
