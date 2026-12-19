using System.Linq;
using MonitorPlugin;

namespace deskmonitor
{
    internal static class StressExample
    {
        public const int Start = 100000000;
        private static PluginSection Section(string id, int slot, bool battery, params PluginRow[] rows)
        {
            var plugin = InstalledPlugin.Example(id, battery);
            return new PluginSection(new PluginActivation(plugin, null, slot, null, 0), "", rows);
        }

        private static PluginRow Cell(string id, int pct) => new(new Reading
        {
            Id = id, Label = id, Value = pct + "%", Icon = "battery", Battery = new BatteryReading { Percent = pct }
        });

        internal static readonly SystemSnapshot Snapshot = new()
        {
            CpuPercent = 100, RamPercent = 100, DiskPercent = 100, GpuAvailable = true,
            GpuPercent = 100, GpuTempValid = true, GpuTempCelsius = 100,
            Gpus = new() { new GpuInfo("示例", 0) { TemperatureCelsius = 100 } },
            NetUpBytesPerSec = 1047527424, NetDownBytesPerSec = 1072668082176, NetAdapterName = "示例",
            Plugins = new PluginSnapshot(new[] {
                Section("example.power", Start + 3, true, Cell("a", 100), Cell("b", 9)),
                Section("example.share", Start + 1, false, new PluginRow(new Reading { Id = "share", Label = "分享", Value = "分享" }))
            })
        };

        public static BarDraft Layout(BarDraft source)
        {
            string Key(int i) => i switch
            {
                Start => "item:example.power:a", Start + 1 => "plugin:example.share",
                Start + 2 => "item:example.power:b", _ => source.Keys[i]
            };
            var order = source.Order.Where(i => i < 5).Concat(Enumerable.Range(Start, 3)).ToArray();
            return new BarDraft(source.Display, source.Options, order, Key, source.Compact, source.Separators,
                new GpuBarOptions(GpuTaskbarContent.Both, -1, false), source.Columns);
        }
    }
}
