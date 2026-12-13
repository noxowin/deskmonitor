using MonitorPlugin;

namespace deskmonitor
{
    // One 48-unit outline per mark. Four units stay legible at 12–16 DIP.
    // The settings cards and Direct2D overlays share these frozen geometries.
    internal static class MetricIcons
    {
        private static PluginSymbol Mark(string path) =>
            PluginSymbol.Parse(new[] { new SymbolLayer { Path = path, Opacity = 1d } });

        private static readonly PluginSymbol[] Marks =
        {
            // Processor with a solid die and paired pins.
            Mark("M14 8 L16 8 16 2 20 2 20 8 28 8 28 2 32 2 32 8 34 8 Q40 8 40 14 " +
                 "L40 16 46 16 46 20 40 20 40 28 46 28 46 32 40 32 40 34 Q40 40 34 40 " +
                 "L32 40 32 46 28 46 28 40 20 40 20 46 16 46 16 40 14 40 Q8 40 8 34 " +
                 "L8 32 2 32 2 28 8 28 8 20 2 20 2 16 8 16 8 14 Q8 8 14 8Z " +
                 "M15 12 Q12 12 12 15 L12 33 Q12 36 15 36 L33 36 Q36 36 36 33 L36 15 Q36 12 33 12Z " +
                 "M18 18 L30 18 30 30 18 30Z"),
            // Memory module with a keyed edge.
            Mark("M7 10 L41 10 Q46 10 46 15 L46 33 41 33 41 38 26 38 26 33 21 33 21 38 7 38 7 33 2 33 2 15 Q2 10 7 10Z " +
                 "M6 14 L6 29 42 29 42 14Z M10 18 L16 18 16 26 10 26Z M21 18 L27 18 27 26 21 26Z M32 18 L38 18 38 26 32 26Z"),
            // Drive with a sloped top and a front status light.
            Mark("M14 6 L34 6 Q39 6 40 11 L46 27 46 36 Q46 42 40 42 L8 42 Q2 42 2 36 L2 27 8 11 Q9 6 14 6Z " +
                 "M14 10 Q12 10 12 12 L8 23 40 23 36 12 Q36 10 34 10Z M6 27 L6 36 Q6 38 8 38 L40 38 Q42 38 42 36 L42 27Z " +
                 "M31 30 L38 30 38 35 31 35Z"),
            // Graphics card with a cooling fan and vents.
            Mark("M1 6 L8 6 8 10 41 10 Q47 10 47 16 L47 31 Q47 37 41 37 L30 37 30 41 14 41 14 37 8 37 8 42 4 42 4 10 1 10Z " +
                 "M8 14 L8 33 41 33 Q43 33 43 31 L43 16 Q43 14 41 14Z " +
                 "M19 16 C29 16 29 31 19 31 C9 31 9 16 19 16Z M19 20 C14 20 14 27 19 27 C24 27 24 20 19 20Z " +
                 "M30 18 L39 18 39 22 30 22Z M30 25 L39 25 39 29 30 29Z"),
        };

        public static PluginSymbol For(int slot, bool download = false) => slot == 4 ? Network : Marks[slot];
        public static readonly PluginSymbol Network = Mark(
            "M1 17 L13 5 Q15 3 17 5 L29 17 25 21 18 14 18 40 12 40 12 14 5 21Z " +
            "M30 8 L36 8 36 34 43 27 47 31 35 43 Q33 45 31 43 L19 31 23 27 30 34Z");
    }
}
