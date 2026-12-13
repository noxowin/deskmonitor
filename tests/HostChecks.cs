// Run against the packaged .NET Framework executable, without starting WPF or invoking a plugin.
using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

static class HostChecks
{
    static Assembly host;
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static Type TypeOf(string name) { return host.GetType(name, true); }
    static object Create(string name, params object[] args)
    {
        return Activator.CreateInstance(TypeOf(name), All & ~BindingFlags.Static, null, args, null);
    }
    static void Check(bool result, string reason)
    {
        if (!result) throw new InvalidOperationException(reason);
    }

    static void CheckMetricDisplay()
    {
        const string name = "deskmonitor.MetricDisplay";
        var type = TypeOf(name);
        var defaults = Create(name, null, 31);
        var save = type.GetMethod("ToSettings");
        var mask = type.GetProperty("DisplayMask");
        Func<object, int, bool, string> label = (model, slot, down) =>
            (string)type.GetMethod("Label").Invoke(model, new object[] { slot, down });
        Check(save.Invoke(defaults, null) == null && (int)mask.GetValue(defaults) == 31
            && label(defaults, 1, false) == "\u5185\u5b58" && label(defaults, 4, true) == "\u2193", "Legacy labels");

        var option = TypeOf("deskmonitor.MetricDisplayOption");
        var options = (IDictionary)Activator.CreateInstance(save.ReturnType);
        Action<string, string, bool, string, string> add = (key, style, hide, text, down) =>
        {
            var item = Activator.CreateInstance(option);
            option.GetProperty("Style").SetValue(item, style);
            option.GetProperty("Hidden").SetValue(item, hide);
            option.GetProperty("Label").SetValue(item, text);
            option.GetProperty("DownloadLabel").SetValue(item, down);
            options[key] = item;
        };
        add("cpu", "Chinese", true, null, null);
        add("ram", "English", false, null, null);
        add("disk", "unknown", false, null, null);
        add("gpu", "Icon", false, null, null);
        add("network", "custom", false, " U\nPLINK ", " RX ");
        var display = Create(name, options, 31);
        Check((int)mask.GetValue(display) == 30 && label(display, 0, false) == "\u5904\u7406\u5668"
            && label(display, 1, false) == "RAM" && label(display, 2, false) == label(defaults, 2, false)
            && type.GetMethod("Style").Invoke(display, new object[] { 3 }).ToString() == "Icon", "Display mask and presets");
        var icons = TypeOf("deskmonitor.MetricIcons");
        var marks = new System.Collections.Generic.HashSet<string>();
        for (int i = 0; i < 5; i++)
        {
            var mark = i == 4 ? icons.GetField("Network").GetValue(null)
                : icons.GetMethod("For").Invoke(null, new object[] { i, false });
            Check(mark != null && marks.Add((string)mark.GetType().GetProperty("Key").GetValue(mark)),
                "Invalid or duplicate metric path " + i);
            var layers = (IList)mark.GetType().GetProperty("Layers").GetValue(mark);
            var shape = layers[0].GetType().GetProperty("Shape").GetValue(layers[0]);
            Check(layers.Count == 1 && (bool)shape.GetType().GetProperty("IsFrozen").GetValue(shape),
                "Each metric path must be frozen before sharing across threads");
        }
        add("network", "Icon", false, null, null);
        var legacy = Create(name, options, 31);
        Check(label(legacy, 4, false) == "\u2191" && label(legacy, 4, true) == "\u2193"
            && type.GetMethod("Style").Invoke(legacy, new object[] { 4 }).ToString() == "Default", "Legacy network arrows");
        Console.WriteLine("PASS metric paths and previous network icon migration");
        Check(label(display, 4, false) == "UPLI" && label(display, 4, true) == "RX", "Network label pair");
        var restored = Create(name, save.Invoke(display, null), 31);
        Check((bool)type.GetMethod("SameAs").Invoke(display, new[] { restored }), "Display round trip");
        add("network", "Custom", true, " ", null);
        var fallback = Create(name, options, 16);
        Check(((int)mask.GetValue(fallback) & 16) != 0 && label(fallback, 4, false) == "\u2191"
            && label(display, 4, false) == "UPLI", "Last visible metric, blank fallback and snapshot isolation");

        var window = TypeOf("deskmonitor.TaskbarWindow");
        var compute = window.GetMethod("ComputeLayout", All);
        var empty = TypeOf("deskmonitor.PluginSnapshot").GetField("Empty").GetValue(null);
        var gpu = Enum.Parse(TypeOf("deskmonitor.GpuTaskbarContent"), "Both");
        var visible = type.GetMethod("VisibleMask").Invoke(display, new object[] { 27 });
        Check((int)visible == 26 && (int)mask.GetValue(display) == 30, "Visibility must preserve sampling-independent preferences");
        foreach (var width in new[] { 0f, 46f, 100f, 220f })
        foreach (bool compact in new[] { false, true })
        {
            var layout = compute.Invoke(null, new object[] { visible,
                gpu, width > 0, width, compact, new[] { 0, 4, 2, 3, 1 }, empty, true });
            var layoutType = layout.GetType();
            var slots = (int[])layoutType.GetField("Slots").GetValue(layout);
            Check((int)layoutType.GetField("Count").GetValue(layout) == 5 &&
                slots[0] == 4 && slots[1] == 4 && slots[2] == 3 && slots[3] == 3 && slots[4] == 1,
                "Hidden and unsampled slots must leave no hit area or gap");
        }
        Console.WriteLine("PASS metric label presets, custom labels, visibility, layout and preference round trip");
    }

    static void CheckModules()
    {
        var parse = TypeOf("deskmonitor.ModuleMark").GetMethod("TryParse");
        Func<string, object> mark = s => parse.Invoke(null, new object[] { s });
        Check(mark("symbol:E7F4") != null && mark("U+2605") != null && mark("\u2193") != null
            && mark("U+110000") == null && mark("U+D800") == null, "Symbol and Unicode");
        Check(mark("<svg viewBox='0 0 24 24'><path d='M2 2L22 2L22 20Z'/></svg>") != null
            && mark("<svg fill='none' stroke='currentColor'><circle cx='12' cy='12' r='8'/></svg>") != null
            && mark("<svg><script/></svg>") == null && mark("<svg><path d='???'/></svg>") == null
            && mark("<!DOCTYPE svg><svg/>") == null && mark("<svg/>") == null, "SVG geometry and invalid input");
        var option = TypeOf("deskmonitor.ModulePreference");
        var saved = (IDictionary)Activator.CreateInstance(TypeOf("deskmonitor.AppSettings").GetProperty("Modules").PropertyType);
        var slots = new[] { 0, 1, 2, 3, 4 };
        Func<int, string> key = i => new[] { "cpu", "ram", "disk", "gpu", "network" }[i];
        var compute = TypeOf("deskmonitor.TaskbarWindow").GetMethod("ComputeModuleLayout", All);
        var empty = TypeOf("deskmonitor.PluginSnapshot").GetField("Empty").GetValue(null);
        var gpu = Enum.Parse(TypeOf("deskmonitor.GpuTaskbarContent"), "Both");
        Action<int, string, int, int> set = (slot, mode, width, gap) =>
        {
            var p = Activator.CreateInstance(option);
            option.GetProperty("Placement").SetValue(p, mode);
            option.GetProperty("Width").SetValue(p, width);
            option.GetProperty("Gap").SetValue(p, gap);
            saved[key(slot)] = p;
        };
        Func<int, object> build = mask => compute.Invoke(null, new object[] { mask, gpu, false, 0f, false, slots, empty, false,
            Create("deskmonitor.ModuleLayout", slots, key, saved, null), 48f });
        var defaults = build(25);
        var retained = (int[])defaults.GetType().GetField("Slots").GetValue(defaults);
        Check(retained[0] == 0 && retained[1] == -1 && retained[2] == 3 && retained[4] == 4,
            "Default packing moved an unmatched half row behind the full-height modules");
        set(0, "Solo", 100, 8);
        var layout = build(3);
        var t = layout.GetType();
        Func<object, string, object> field = (obj, prop) => t.GetField(prop).GetValue(obj);
        Check((float)field(layout, "Width") == 178 && (int)field(layout, "Groups") == 2
            && (bool)t.GetMethod("IsCenteredSingleRow").Invoke(layout, new object[] { 0 }), "Solo and trailing gap");
        set(0, "Stack", 100, 8);
        layout = build(5);
        Check((float)field(layout, "Width") == 100 && ((int[])field(layout, "Slots"))[1] == 2, "Pair skips hidden RAM");
        set(0, "Side", 100, 8);
        layout = build(7);
        Check((int)field(layout, "Groups") == 3 && ((int[])field(layout, "Slots"))[2] == 1, "Side pair");
        set(3, "Stack", 0, 0);
        layout = build(24);
        Check((int)field(layout, "Count") == 2 && (float)field(layout, "Width") >= 156 &&
            (bool)t.GetMethod("Inline").Invoke(layout, new object[] { 3 }) &&
            (bool)t.GetMethod("Inline").Invoke(layout, new object[] { 4 }), "GPU plus network keep both readings");
        saved.Clear();
        set(0, "Half", 0, 0);
        set(1, "Solo", 0, 0);
        set(2, "Half", 0, 0);
        set(4, "Half", 0, 0);
        layout = build(23);
        var positions = (int[])field(layout, "Slots");
        Check((int)field(layout, "Groups") == 3 && positions[0] == 0 && positions[1] == -1 &&
            positions[2] == 1 && positions[3] == -1 && positions[4] == 2 && positions[5] == 4 &&
            (bool)t.GetMethod("Inline").Invoke(layout, new object[] { 4 }), "Half rows must respect solo boundaries");
        foreach (string placement in new[] { "Solo", "Half", "Stack", "Side", null })
        for (int slot = 0; slot < 5; slot++)
        {
            saved.Clear();
            set(slot, placement, 90, 5);
            for (int mask = 1; mask < 32; mask++)
            {
                layout = build(mask);
                var packed = (int[])field(layout, "Slots");
                int seen = 0;
                for (int pos = 0; pos < (int)field(layout, "Count"); pos++)
                    if (packed[pos] >= 0) seen |= 1 << packed[pos];
                Check(seen == mask && (float)field(layout, "Width") > 0, "Layout lost a visible module");
            }
        }
        Console.WriteLine("PASS Unicode, Symbol, SVG and 775 module layout combinations");
    }

    static void CheckTightMetrics()
    {
        var compute = TypeOf("deskmonitor.TaskbarWindow").GetMethod("ComputeModuleLayout", All);
        var empty = TypeOf("deskmonitor.PluginSnapshot").GetField("Empty").GetValue(null);
        var config = TypeOf("deskmonitor.AppSettings");
        var saved = (IDictionary)Activator.CreateInstance(config.GetProperty("Modules").PropertyType);
        var columns = (IDictionary)Activator.CreateInstance(config.GetProperty("Columns").PropertyType);
        dynamic column = Create("deskmonitor.ColumnPreference");
        column.Width = 40;
        columns[1] = column;
        int[] order = { 0, 3, 1, 2, 4 };
        Func<int, string> key = i => new[] { "cpu", "ram", "disk", "gpu", "network" }[i];
        bool compact = false;
        Func<int, string, object> pack = (mask, mode) => compute.Invoke(null, new object[] {
            mask, Enum.Parse(TypeOf("deskmonitor.GpuTaskbarContent"), mode), false, 0f, compact,
            order, empty, true, Create("deskmonitor.ModuleLayout", order, key, saved, columns), 48f });
        Func<object, float> width = l => (float)l.GetType().GetMethod("GroupW").Invoke(l, new object[] { 0 });
        Func<object, bool> inline = l => (bool)l.GetType().GetMethod("Inline").Invoke(l, new object[] { 3 });
        float usage = width(pack(9, "Usage"));
        var both = pack(8, "Both");
        float stacked = width(both);
        Check(usage >= 40 && usage < 58 && !inline(both) && stacked > usage, "Tight usage vs two GPU rows");
        dynamic gpu = Create("deskmonitor.ModulePreference");
        gpu.Placement = "Half";
        saved["gpu"] = gpu;
        var paired = pack(9, "Both");
        float combined = width(paired);
        Check(inline(paired) && combined > stacked && width(pack(9, "Usage")) == usage && column.Width == 40,
            "Pair needs both readings without replacing the requested width");
        var modules = paired.GetType().GetField("Modules").GetValue(paired);
        var sizing = modules.GetType().GetMethod("Sizing").Invoke(modules, new object[] { 3 });
        var type = sizing.GetType();
        float value = (float)type.GetField("Combined").GetValue(sizing);
        float label = (float)type.GetField("Label").GetValue(sizing);
        Func<object, int, object[]> fit = (layout, slot) =>
        {
            object[] row = { slot, 0f, 0f };
            layout.GetType().GetMethod("FitMetric").Invoke(layout, row);
            return row;
        };
        var bottom = fit(paired, 3);
        Check((float)bottom[1] == 1 && (float)bottom[2] >= label * .9f &&
            combined - 2 * (float)bottom[1] - (float)bottom[2] - 1 >= value * .9f, "Keep both GPU units readable");
        Check((float)fit(paired, 0)[1] == (float)bottom[1], "CPU and dual GPU must share both edges");
        foreach (bool useCompact in new[] { false, true })
        {
            compact = useCompact;
            float normal = compact ? 3f : 5f;
            for (int w = (int)combined; w <= 150; w++)
            {
                column.Width = w;
                var layout = pack(9, "Both");
                var pad = (float)fit(layout, 0)[1];
                Check(pad == (float)fit(layout, 3)[1] && pad >= 1 && pad <= normal, "Align through the full slider range");
                if (w == combined) Check(pad == 1, "No extra padding at the shared minimum");
                if (w == 150) Check(pad == normal, "Restore normal padding in wide columns");
            }
            column.Width = 0;
            var automatic = pack(9, "Both");
            Check((float)fit(automatic, 0)[1] == normal && (float)fit(automatic, 3)[1] == normal,
                "Restore both edges at auto width");
        }
        compact = false;
        column.Width = 40;
        order = new[] { 3, 0, 1, 2, 4 };
        var reversed = pack(9, "Both");
        Check((float)fit(reversed, 0)[1] == 1 && (float)fit(reversed, 3)[1] == 1, "Insets after reversing CPU and GPU");
        Console.WriteLine("PASS shared CPU/GPU insets, compact, auto, wide and reversed rows");
        gpu.ReadingSize = 20;
        Check(width(pack(9, "Both")) > combined, "Minimum must follow the selected reading size");
        gpu.ReadingSize = 13;
        gpu.Meter = "Ring";
        float ring = width(pack(9, "Both"));
        gpu.Meter = "RingValue";
        Check(width(pack(9, "Both")) > ring, "Ring with percentage needs space for both readings");
        saved.Clear();
        columns.Clear();
        Check(width(pack(9, "Usage")) > usage, "Auto retains padding");
        Console.WriteLine("PASS tight CPU/GPU usage {0}, stacked GPU {1}, inline GPU {2} DIP", usage, stacked, combined);
    }

    static void CheckBarDraft()
    {
        var type = TypeOf("deskmonitor.BarDraft");
        var saved = Create("deskmonitor.AppSettings");
        var property = saved.GetType().GetProperty("Modules");
        var options = (IDictionary)Activator.CreateInstance(property.PropertyType);
        dynamic cpu = Create("deskmonitor.ModulePreference");
        cpu.Font = "Consolas";
        cpu.ReadingSize = 18;
        cpu.CaptionSize = 12;
        cpu.IconSize = 22;
        cpu.Meter = "Ring";
        options["cpu"] = cpu;
        var display = Create("deskmonitor.MetricDisplay", null, 31);
        var order = new[] { 1, 0, 2, 3, 4 };
        Func<int, string> key = slot => new[] { "cpu", "ram", "disk", "gpu", "network" }[slot];
        var gpuOptions = Create("deskmonitor.GpuBarOptions", Enum.Parse(TypeOf("deskmonitor.GpuTaskbarContent"), "Both"), 2, true);
        var columnProperty = saved.GetType().GetProperty("Columns");
        var columns = (IDictionary)Activator.CreateInstance(columnProperty.PropertyType);
        dynamic first = Create("deskmonitor.ColumnPreference");
        first.Width = 104;
        first.Gap = 7;
        columns[1] = first;
        var draft = Create("deskmonitor.BarDraft", display, options, order, key, true, false, gpuOptions, columns);
        var same = type.GetMethod("SameAs");
        Func<bool> unchanged = () => (bool)same.Invoke(draft, new[] {
            Create("deskmonitor.BarDraft", display, options, order, key, true, false, gpuOptions, columns) });
        Check(unchanged(), "Equivalent draft was marked dirty");
        var hover = type.GetMethod("PreviewFont").Invoke(draft, new object[] { 0, "Arial", key });
        var hoverOptions = (IDictionary)type.GetField("Options").GetValue(hover);
        Check(((dynamic)hoverOptions["cpu"]).Font == "Arial" && ((dynamic)hoverOptions["cpu"]).IconSize == 22 &&
            ((dynamic)((IDictionary)type.GetField("Columns").GetValue(hover))[1]).Gap == 7 && unchanged(),
            "Font preview leaked into draft or dropped column and icon preferences");
        first.Width = 91;
        Check(!unchanged(), "Column width edit missed");
        first.Width = 104;
        first.Gap = 2;
        Check(!unchanged(), "Column gap edit missed");
        first.Gap = 7;
        Check(unchanged(), "Restoring column settings left a dirty draft");
        cpu.IconSize = 24;
        Check(!unchanged(), "Icon size edit missed");
        cpu.IconSize = 22;
        Check(unchanged(), "Restored draft still dirty");
        order[0] = 2;
        Check(!unchanged(), "Order edit missed");
        cpu.Meter = null;
        cpu.ReadingSize = 9;
        first.Width = 121;
        var pending = saved.GetType().GetMethod("CopyForSave", All).Invoke(saved, null);
        type.GetMethod("WriteTo").Invoke(draft, new[] { pending, Create("deskmonitor.PluginDisplayOrder") });
        Check(property.GetValue(saved) == null && saved.GetType().GetProperty("DisplayOrder").GetValue(saved) == null,
            "Draft mutated live settings before apply");
        Check(pending.GetType().GetProperty("GpuTaskbarContent").GetValue(pending).ToString() == "Both" &&
            (int)pending.GetType().GetProperty("GpuTempIndex").GetValue(pending) == 2 &&
            pending.GetType().GetProperty("GpuTempUnit").GetValue(pending).ToString() == "Fahrenheit", "GPU draft options");
        dynamic appliedColumn = ((IDictionary)columnProperty.GetValue(pending))[1];
        Check(columnProperty.GetValue(saved) == null && appliedColumn.Width == 104 && appliedColumn.Gap == 7,
            "Columns were not isolated until Apply");
        dynamic applied = ((IDictionary)property.GetValue(pending))["cpu"];
        var keys = (IList)pending.GetType().GetProperty("DisplayOrder").GetValue(pending);
        Check((string)keys[0] == "ram" && applied.Meter == "Ring" && applied.ReadingSize == 18 &&
            applied.Font == "Consolas" && applied.IconSize == 22 && applied.CaptionSize == 12, "Draft lost style or order");
        var originalOrder = new[] { 0, 1, 2, 7, 4 };
        Func<int, int, int[]> move = (from, to) => (int[])type.GetMethod("MoveTo").Invoke(null, new object[] { originalOrder, from, to, from < to });
        Check(string.Join(",", move(0, 7)) == "1,2,7,0,4" && string.Join(",", move(7, 1)) == "0,7,1,2,4" &&
            move(2, 2) == null && move(2, -1) == null && move(7, 99) == null && originalOrder[0] == 0,
            "Drag forward, backward, cancel and stale target");
        var merged = (int[])type.GetMethod("Reconcile").Invoke(null, new object[] { new[] { 2, 0, 8, 1 }, new[] { 0, 1, 2, 9 } });
        Check(string.Join(",", merged) == "2,0,1,9", "Catalog refresh lost pending order");
        var modules = type.GetField("Layout").GetValue(draft);
        var empty = TypeOf("deskmonitor.PluginSnapshot").GetField("Empty").GetValue(null);
        var compute = TypeOf("deskmonitor.TaskbarWindow").GetMethod("ComputeModuleLayout", All);
        var gpu = Enum.Parse(TypeOf("deskmonitor.GpuTaskbarContent"), "Usage");
        var layout = compute.Invoke(null, new object[] { 31, gpu, false, 0f, false, new[] { 0,1,2,3,4 }, empty, true, modules, 48f });
        var ring = layout.GetType().GetMethod("RingEnabled");
        Check((bool)ring.Invoke(layout, new object[] { 0 }) && !(bool)ring.Invoke(layout, new object[] { 4 }), "CPU vs network ring");
        var reordered = compute.Invoke(null, new object[] { 31, gpu, false, 0f, false, new[] { 0,4,1,2,3 }, empty, true, modules, 48f });
        var slots = (int[])reordered.GetType().GetField("Slots").GetValue(reordered);
        Check(slots[0] == 0 && slots[1] == -1 && slots[2] == 4 && slots[3] == 4 && slots[4] == 1,
            "Explicit drop before network must survive gap packing");
        Console.WriteLine("PASS draft isolation, font and ring settings, plugin catalog reorder");
    }

    static void CheckPluginLayout(object section)
    {
        var sections = Array.CreateInstance(section.GetType(), 1);
        sections.SetValue(section, 0);
        var snapshot = Create("deskmonitor.PluginSnapshot", (object)sections);
        var gpu = Enum.Parse(TypeOf("deskmonitor.GpuTaskbarContent"), "Usage");
        var settings = (IDictionary)Activator.CreateInstance(TypeOf("deskmonitor.AppSettings").GetProperty("Modules").PropertyType);
        var option = Create("deskmonitor.ModulePreference");
        settings["plugin:test"] = option;
        int[] order = { 5, 0 };
        Func<int, string> key = slot => slot == 5 ? "plugin:test" : "cpu";
        var compute = TypeOf("deskmonitor.TaskbarWindow").GetMethod("ComputeModuleLayout", All);
        foreach (var style in new[] { "Hidden", "Icon", "Value", "Both" })
        {
            option.GetType().GetProperty("PluginStyle").SetValue(option, style);
            option.GetType().GetProperty("Placement").SetValue(option, "Side");
            var model = Create("deskmonitor.ModuleLayout", order, key, settings, null);
            var result = compute.Invoke(null, new object[] { 1, gpu, false, 0f, false, order, snapshot, true, model, 48f });
            var type = result.GetType();
            var slots = (int[])type.GetField("Slots").GetValue(result);
            Check(slots[0] == (style == "Hidden" ? 0 : 5), "Plugin visibility");
            Check((bool)type.GetMethod("UsesIconOnly").Invoke(result, new object[] { 0 }) == (style == "Icon"), "Plugin display override");
        }
        Console.WriteLine("PASS plugin visibility, icon, reading and combined modes");
    }

    static void CheckDeviceOrder(string exe)
    {
        dynamic battery = Create("MonitorPlugin.Manifest");
        battery.Id = "monitor.peripheral-battery";
        battery.Name = "Battery";
        battery.MultiDisplayItems = battery.BatteryPanel = true;
        dynamic share = Create("MonitorPlugin.Manifest");
        share.Id = "monitor.huawei-share";
        share.Name = "Share";
        object installed = Create("deskmonitor.InstalledPlugin", (object)battery, exe, true);
        object sharing = Create("deskmonitor.InstalledPlugin", (object)share, exe, true);
        var catalog = Create("deskmonitor.PluginDisplayOrder");
        var cat = catalog.GetType();
        var plugins = Array.CreateInstance(installed.GetType(), 2);
        plugins.SetValue(sharing, 0);
        plugins.SetValue(installed, 1);
        cat.GetMethod("Update").Invoke(catalog, new object[] { plugins });
        Func<object, int> slotFor = p => (int)cat.GetMethod("SlotFor").Invoke(catalog, new[] { p });
        int owner = slotFor(installed), transfer = slotFor(sharing);
        Func<object, string[], object> section = (plugin, ids) =>
        {
            object activation = Create("deskmonitor.PluginActivation", plugin, null, slotFor(plugin), null, 0);
            var readings = Array.CreateInstance(TypeOf("deskmonitor.PluginRow"), ids.Length);
            for (int i = 0; i < ids.Length; i++)
            {
                dynamic r = Create("MonitorPlugin.Reading");
                r.Id = r.Label = r.Icon = ids[i];
                r.Value = "65%";
                r.IconOnly = plugin == sharing;
                readings.SetValue(Create("deskmonitor.PluginRow", (object)r, false), i);
            }
            return Create("deskmonitor.PluginSection", activation, "", readings, null, null);
        };
        var devices = section(installed, new[] { "mouse", "keyboard" });
        var sections = Array.CreateInstance(devices.GetType(), 2);
        sections.SetValue(devices, 0);
        sections.SetValue(section(sharing, new[] { "share" }), 1);
        var snapshot = Create("deskmonitor.PluginSnapshot", (object)sections);
        Func<object, bool> observe = snap => (bool)cat.GetMethod("Observe").Invoke(catalog, new[] { snap });
        Check(observe(snapshot) && !observe(snapshot), "Discover independent items without resetting unchanged layouts");
        Func<int, string> key = i => (string)cat.GetMethod("KeyFor").Invoke(catalog, new object[] { i });
        Func<string[], int[]> resolve = keys => (int[])cat.GetMethod("Resolve").Invoke(catalog, new object[] { keys, null });
        var order = resolve(new[] { "plugin:monitor.huawei-share", "plugin:monitor.peripheral-battery" });
        int mouse = order[1], keyboard = order[2];
        Check(order[0] == transfer && key(mouse) == "item:monitor.peripheral-battery:mouse" && key(keyboard) == "item:monitor.peripheral-battery:keyboard",
            "Expand legacy battery key into independent device slots");
        var window = TypeOf("deskmonitor.TaskbarWindow");
        var compute = window.GetMethod("ComputeModuleLayout", All);
        var gpu = Enum.Parse(TypeOf("deskmonitor.GpuTaskbarContent"), "Usage");
        var settings = (IDictionary)Activator.CreateInstance(TypeOf("deskmonitor.AppSettings").GetProperty("Modules").PropertyType);
        dynamic shared = Create("deskmonitor.ModulePreference");
        shared.PluginStyle = "ColorRing";
        shared.IconSize = 28;
        settings["plugin:monitor.peripheral-battery"] = shared;
        IDictionary columns = null;
        float band = 48f;
        bool compact = false;
        Func<int[], bool, object> pack = (slots, vertical) => compute.Invoke(null, new object[] {
            0, gpu, vertical, vertical ? 72f : 0f, compact, slots, snapshot, true,
            Create("deskmonitor.ModuleLayout", slots, key, settings, columns), band });
        object layout = pack(order, false);
        var type = layout.GetType();
        Func<int, int> entry = i => (int)type.GetMethod("EditorSlotAt").Invoke(layout, new object[] { i });
        Func<int, string> device = i => {
            var hit = type.GetMethod("DetailAt").Invoke(layout, new object[] { i });
            return (string)hit.GetType().GetProperty("ItemId").GetValue(hit);
        };
        Check(entry(0) == transfer && entry(1) == -1 && entry(2) == mouse && entry(3) == keyboard &&
            device(2) == "mouse" && device(3) == "keyboard" && ((int[])type.GetField("Slots").GetValue(layout))[2] == owner &&
            (bool)type.GetMethod("UsesBatteryRing").Invoke(layout, new object[] { 3 }), "Battery pair lost to preceding share");
        Func<int, float> width = i => (float)type.GetMethod("GroupW").Invoke(layout, new object[] { i });
        Func<int, float> icon = i => (float)type.GetMethod("IconExtent").Invoke(layout, new object[] { i });
        Check(icon(0) == 22 && icon(2) == 23 && width(0) == 26 && width(1) == 27, "Default and capped plugin sizes");
        dynamic shareStyle = Create("deskmonitor.ModulePreference");
        settings[key(transfer)] = shareStyle;
        foreach (float height in new[] { 32f, 40f, 47.5f, 48f, 60f })
        foreach (bool tight in new[] { false, true })
        {
            band = height;
            compact = tight;
            int pad = tight ? 2 : 4;
            for (int size = 10; size <= 40; size++)
            {
                shared.IconSize = size;
                shareStyle.IconSize = size;
                layout = pack(order, false);
                float full = Math.Min(size, height - 1), half = Math.Min(size, height / 2 - 1);
                Check(icon(0) == full && icon(2) == half && icon(3) == half &&
                    width(0) == Math.Ceiling(full) + pad && width(1) == Math.Ceiling(half) + pad,
                    "Capped icons must stop growing the column");
                layout = pack(new[] { mouse, transfer, keyboard }, false);
                Check(icon(0) == half && icon(1) == half && icon(2) == full, "Sharing and battery follow actual row height");
            }
        }
        band = 48f;
        compact = false;
        shared.IconSize = 28;
        shared.Width = 46;
        shared.Gap = 6;
        shareStyle.Gap = 10;
        layout = pack(new[] { mouse, transfer, keyboard }, false);
        Check(width(0) == 46 && width(1) == 46 && (float)type.GetField("Width").GetValue(layout) == 102 &&
            icon(0) == 23 && icon(2) == 28, "Shared column width, maximum gap, no trailing gap");
        columns = (IDictionary)window.GetMethod("ImportColumnSizes", All).Invoke(null,
            new object[] { new[] { mouse, transfer, keyboard }, key, settings, 0, gpu, snapshot });
        dynamic first = columns[1];
        Check(first.Width == 46 && first.Gap == 10, "Migration of existing per-row dimensions");
        first.Width = 35;
        first.Gap = 3;
        columns.Remove(2);
        shareStyle.IconSize = 14;
        layout = pack(new[] { mouse, transfer, keyboard }, false);
        Check(width(0) == 35 && width(1) == 32 && (float)type.GetField("Width").GetValue(layout) == 70
            && icon(0) == 23 && icon(1) == 14, "Both rows use the column override and keep independent icon sizes");
        layout = pack(new[] { transfer, mouse, keyboard }, false);
        Check(width(0) == 35 && width(1) == 27 && (float)type.GetField("Width").GetValue(layout) == 65
            && icon(0) == 14 && icon(2) == 23, "Column settings stay in position after drag");
        columns.Clear();
        layout = pack(new[] { transfer, mouse, keyboard }, false);
        Check(width(0) == 18 && width(1) == 27 && (float)type.GetField("Width").GetValue(layout) == 45,
            "Column reset should ignore stale module dimensions");
        Console.WriteLine("PASS column migration, position, shared size, independent icons, reset and gaps");
        shared.Width = shared.Gap = null;
        settings.Remove(key(transfer));
        Console.WriteLine("PASS automatic icon widths, shared columns, gaps and 620 height/size layouts");
        var move = TypeOf("deskmonitor.BarDraft").GetMethod("MoveTo");
        var moved = (int[])move.Invoke(null, new object[] { order, transfer, mouse, true });
        layout = pack(moved, false);
        Check(device(0) == "mouse" && entry(1) == transfer && device(2) == "keyboard", "Insert share between devices");
        dynamic option = Create("deskmonitor.ModulePreference");
        option.Placement = "Solo";
        settings[key(transfer)] = option;
        moved = (int[])move.Invoke(null, new object[] { moved, transfer, keyboard, true });
        layout = pack(moved, false);
        Check(entry(0) == mouse && entry(1) == keyboard && entry(2) == transfer &&
            (bool)type.GetMethod("IsCenteredSingleRow").Invoke(layout, new object[] { 2 }), "Share alone at end");
        var saved = (System.Collections.Generic.List<string>)cat.GetMethod("SaveOrder").Invoke(catalog, new object[] { moved, null });
        sections = (Array)sections.Clone();
        sections.SetValue(section(installed, new[] { "keyboard", "mouse" }), 0);
        var changed = Create("deskmonitor.PluginSnapshot", (object)sections);
        Check(!(bool)snapshot.GetType().GetMethod("HasSameGeometry").Invoke(snapshot, new[] { changed }), "Device swap invalidation");
        snapshot = changed;
        observe(snapshot);
        layout = pack(resolve(saved.ToArray()), true);
        Check(device(0) == "mouse" && device(1) == "keyboard" && entry(2) == transfer, "Stable IDs and vertical order");
        dynamic overrideStyle = Create("deskmonitor.ModulePreference");
        overrideStyle.PluginStyle = "Hidden";
        settings[key(mouse)] = overrideStyle;
        layout = pack(moved, false);
        Check(entry(0) == keyboard && device(0) == "keyboard", "Device visibility must be independent");
        var offline = section(installed, new[] { "keyboard" });
        var reduced = (Array)sections.Clone();
        reduced.SetValue(offline, 0);
        observe(Create("deskmonitor.PluginSnapshot", (object)reduced));
        var partial = resolve(saved.ToArray());
        Check(Array.IndexOf(partial, mouse) == -1 && Array.IndexOf(partial, keyboard) >= 0, "Disconnected device gap");
        var retained = (System.Collections.Generic.List<string>)cat.GetMethod("SaveOrder").Invoke(catalog, new object[] { partial, saved });
        observe(snapshot);
        var restored = resolve(retained.ToArray());
        Check(restored[0] == mouse && restored[1] == keyboard && restored[2] == transfer, "Reconnect order");
        var interleaved = new System.Collections.Generic.List<string> { key(mouse), key(transfer), key(keyboard) };
        cat.GetMethod("ReorderItems", All).Invoke(null, new object[] { interleaved, "monitor.peripheral-battery", new[] { "keyboard", "mouse" } });
        Check(interleaved[0] == key(keyboard) && interleaved[1] == key(transfer) && interleaved[2] == key(mouse),
            "Detail reorder displaced inserted plugin");
        dynamic legacy = Create("deskmonitor.AppSettings");
        legacy.DisplayOrder = new System.Collections.Generic.List<string> { "battery:mouse", key(transfer), "battery:keyboard" };
        settings["battery:mouse"] = overrideStyle;
        settings.Remove(key(mouse));
        legacy.Modules = (dynamic)settings;
        cat.GetMethod("MigrateLegacy", All).Invoke(catalog, new object[] { (object)legacy });
        Check(legacy.DisplayOrder[0] == key(mouse) && legacy.DisplayOrder[2] == key(keyboard) &&
            settings.Contains(key(mouse)) && !settings.Contains("battery:mouse"), "Legacy device layout migration");

        Func<object, bool> split = sec => (bool)sec.GetType().GetProperty("HasItems").GetValue(sec);
        Check(!split(section(sharing, new[] { "one", "two" })), "Grouped v1 default");
        share.MultiDisplayItems = true;
        Check(!split(section(sharing, new[] { "a", "A" })) && !split(section(sharing, new[] { "a", "" }))
            && !split(section(sharing, new[] { new string('a', 241) })), "Invalid item identity must fall back to grouped");
        sections = (Array)sections.Clone();
        sections.SetValue(section(sharing, new[] { "mouse", "b:c" }), 1);
        snapshot = Create("deskmonitor.PluginSnapshot", (object)sections);
        observe(snapshot);
        var expanded = resolve(new[] { "plugin:monitor.huawei-share", "plugin:monitor.peripheral-battery" });
        Check(key(expanded[0]) == "item:monitor.huawei-share:mouse" && key(expanded[1]) == "item:monitor.huawei-share:b:c"
            && expanded[2] == keyboard && expanded[3] == mouse, "Independent provider scopes and adjacent parent expansion");
        settings.Remove(key(transfer));
        settings.Remove(key(mouse));
        layout = pack(expanded, false);
        Check(device(0) == "mouse" && device(1) == "b:c" && device(2) == "keyboard" && device(3) == "mouse" &&
            !(bool)type.GetMethod("UsesBatteryRing").Invoke(layout, new object[] { 0 }) &&
            ((int[])type.GetField("Slots").GetValue(layout))[0] == transfer, "Generic item hit, pairing and style isolation");
        var more = (Array)sections.Clone();
        more.SetValue(section(sharing, new[] { "1", "2", "3", "4", "5" }), 1);
        snapshot = Create("deskmonitor.PluginSnapshot", (object)more);
        observe(snapshot);
        var overflow = resolve(new[] { "plugin:monitor.huawei-share" });
        layout = pack(overflow, false);
        var summary = type.GetMethod("DetailAt").Invoke(layout, new object[] { 3 });
        Check(overflow[3] == transfer && entry(3) == transfer && device(3) == null &&
            (bool)summary.GetType().GetProperty("IsOverflow").GetValue(summary), "Overflow opens the provider");
        var extent = window.GetMethod("BatteryIconExtent", All);
        foreach (float d in new[] { 13f, 17f, 23f, 28f, 36f })
        foreach (int requested in new[] { 10, 16, 28 })
        {
            float side = (float)extent.Invoke(null, new object[] { d, requested });
            Check(side > 0 && side <= requested && side * Math.Sqrt(2) + 3.2 < d, "Glyph escapes ring");
        }
        Console.WriteLine("PASS multi-provider item isolation, migration, grouped fallback, overflow, pairing, independent order, hit targets, device swap, share insertion and ring bounds");
    }

    static void CheckManifest(string version, string[] required, bool accepted)
    {
        dynamic manifest = Create("MonitorPlugin.Manifest");
        manifest.MinHostVersion = version;
        manifest.RequiredCapabilities = required;
        try
        {
            TypeOf("deskmonitor.PluginCatalog").GetMethod("CheckCompatibility", All)
                .Invoke(null, new object[] { manifest });
            Check(accepted, "Incompatible manifest accepted");
        }
        catch (TargetInvocationException ex)
        {
            if (accepted || !(ex.InnerException is InvalidDataException)) throw;
        }
    }

    static void CheckLoad()
    {
        bool retry = false;
        var load = Create("deskmonitor.PluginPanelLoad", new Action<string, bool>((text, visible) => retry = visible));
        var start = load.GetType().GetMethod("StartAsync", All);
        var observe = load.GetType().GetMethod("Observe", All);
        var delayed = new TaskCompletionSource<bool>();
        object[] args = { new Func<Task>(() => delayed.Task), "loading", "failed" };
        var first = (Task)start.Invoke(load, args);
        Check(((Task)start.Invoke(load, args)).IsCompleted, "Duplicate launch");
        load.GetType().GetMethod("Reset", All).Invoke(load, null);
        delayed.SetException(new IOException());
        first.GetAwaiter().GetResult();
        Check(!retry, "Old failure leaked into new selection");
        ((Task)start.Invoke(load, args)).GetAwaiter().GetResult();
        Check(retry, "Launch failure cannot be retried");
        args[0] = new Func<Task>(() => Task.FromResult(true));
        ((Task)start.Invoke(load, args)).GetAwaiter().GetResult();
        Check(retry, "No retry after timeout");
        observe.Invoke(load, new object[] { true });
        Check(!retry, "Late response did not recover");
        observe.Invoke(load, new object[] { false });
        Check(retry, "Missing disconnect indication");
    }

    static void CheckTransfers(string exe)
    {
        string id = "test.poll-" + Guid.NewGuid().ToString("N");
        dynamic manifest = Create("MonitorPlugin.Manifest");
        manifest.Id = id;
        manifest.Name = "Transfer";
        manifest.LiveStatus = true;
        object installed = Create("deskmonitor.InstalledPlugin", (object)manifest, exe, true);
        var activation = Create("deskmonitor.PluginActivation", installed, null, 5, null, 0);
        var poll = Create("deskmonitor.PluginSampler+Poll", activation);
        dynamic reading = Create("MonitorPlugin.Reading");
        reading.Id = "icon";
        reading.Label = "Transfer";
        reading.IconOnly = true;
        Array rows = Array.CreateInstance(TypeOf("deskmonitor.PluginRow"), 1);
        rows.SetValue(Create("deskmonitor.PluginRow", (object)reading, false), 0);
        var section = Create("deskmonitor.PluginSection", activation, "", rows, null, null);
        CheckPluginLayout(section);
        poll.GetType().GetField("Section").SetValue(poll, section);
        poll.GetType().GetField("Next").SetValue(poll, long.MaxValue);
        var sampler = Create("deskmonitor.PluginSampler");
        ((IList)sampler.GetType().GetField("_polls", All).GetValue(sampler)).Add(poll);
        var refresh = sampler.GetType().GetMethod("RefreshTransfers", All);
        var config = Array.CreateInstance(activation.GetType(), 1);
        config.SetValue(activation, 0);
        var active = TypeOf("deskmonitor.PluginSnapshot").GetProperty("HasTransfer", All);
        using (dynamic writer = Create("MonitorPlugin.LiveReadingPublisher", id))
        {
            dynamic live = Create("MonitorPlugin.LiveReading");
            live.Id = "icon";
            live.State = "receiving";
            writer.Publish(live);
            var first = sampler.GetType().GetMethod("Sample").Invoke(sampler, new object[] { config });
            Check((bool)active.GetValue(first), "Missing active transfer");
            Check(ReferenceEquals(first, refresh.Invoke(sampler, null)), "Unneeded snapshot");
            live.Value = "50%";
            writer.Publish(live);
            var next = refresh.Invoke(sampler, null);
            Check(!ReferenceEquals(first, next), "Progress update missed");
            var original = Create("deskmonitor.SystemSnapshot");
            var copy = original.GetType().GetMethod("WithTransfers", All).Invoke(original, new[] { next });
            var history = original.GetType().GetField("CpuHistory");
            Check(!ReferenceEquals(original, copy) && ReferenceEquals(history.GetValue(original), history.GetValue(copy))
                && (bool)copy.GetType().GetProperty("TransfersOnly", All).GetValue(copy), "System history changed");
        }
        var stopped = refresh.Invoke(sampler, null);
        Check(!(bool)active.GetValue(stopped), "Still active after exit");
        Check(poll.GetType().GetField("Pending").GetValue(poll) == null, "Unexpected poll");
        sampler.GetType().GetMethod("Shutdown").Invoke(sampler, null);
    }

    static void CheckLive()
    {
        string id = "test.live-" + Guid.NewGuid().ToString("N");
        const string publisher = "MonitorPlugin.LiveReadingPublisher";
        var cached = TypeOf(publisher).GetMethod("TryReadCached", All);
        var normal = TypeOf(publisher).GetMethod("TryRead", All);
        object[] args = { id, Create(publisher + "+ReadCache"), null };
        dynamic reading = Create("MonitorPlugin.LiveReading");
        reading.Id = "transfer";
        reading.State = "sending";
        reading.Value = "A";
        dynamic panel = Create("MonitorPlugin.DevicePanelState");
        Array devices = Array.CreateInstance(TypeOf("MonitorPlugin.PanelDevice"), 64);
        for (int i = 0; i < devices.Length; i++)
        {
            dynamic device = Create("MonitorPlugin.PanelDevice");
            device.Id = i.ToString();
            device.Name = new string('x', 75);
            devices.SetValue((object)device, i);
        }
        panel.Devices = (dynamic)devices;
        reading.Panel = panel;
        using (dynamic writer = Create(publisher, id))
        {
            writer.Publish(reading);
            Check((bool)cached.Invoke(null, args) && args[2] != null, "Missing first read");
            object first = args[2];
            object[] uncached = { id, null };
            normal.Invoke(null, uncached);
            var timer = Stopwatch.StartNew();
            for (int i = 0; i < 300; i++) normal.Invoke(null, uncached);
            double baseline = timer.Elapsed.TotalMilliseconds;
            timer.Restart();
            for (int i = 0; i < 300; i++) cached.Invoke(null, args);
            timer.Stop();
            Check(ReferenceEquals(first, args[2]), "Unchanged data was parsed again");
            Console.WriteLine("300 unchanged reads, 64 devices. Uncached {0:F1} ms, cached {1:F1} ms.",
                baseline, timer.Elapsed.TotalMilliseconds);
        }
        // Restart without an intervening read. Both sequence and payload length repeat.
        using (dynamic writer = Create(publisher, id))
        {
            reading.Value = "B";
            writer.Publish(reading);
            Check((bool)cached.Invoke(null, args) && ((dynamic)args[2]).Value == "B", "Stale after restart");
            reading.State = "ready";
            writer.Publish(reading);
            Check((bool)cached.Invoke(null, args) && ((dynamic)args[2]).State == "ready", "Missed transfer end");
        }
        Check((bool)cached.Invoke(null, args) && args[2] == null, "Mapping retained after exit");
        Check(args[1].GetType().GetField("Reading", All).GetValue(args[1]) == null,
            "Publisher data retained after exit");
        int misses = 0;
        EventHandler<System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs> count = (s, e) =>
        {
            if (e.Exception is FileNotFoundException) Interlocked.Increment(ref misses);
        };
        AppDomain.CurrentDomain.FirstChanceException += count;
        try
        {
            var timer = Stopwatch.StartNew();
            for (int i = 0; i < 1000; i++)
                Check((bool)cached.Invoke(null, args) && args[2] == null, "Stale idle state");
            Console.WriteLine("1000 idle reads: {0:F1} ms, {1} missing-file exceptions",
                timer.Elapsed.TotalMilliseconds, misses);
            Check(misses == 0, "Idle reads must not throw on a missing publisher");
        }
        finally { AppDomain.CurrentDomain.FirstChanceException -= count; }
        using (dynamic writer = Create(publisher, id))
        {
            writer.Publish(reading);
            Check((bool)cached.Invoke(null, args) && args[2] != null, "Missed restart after idle");
        }
    }

    static void CheckBrokerCancellation()
    {
        var receive = TypeOf("deskmonitor.PluginProbe").GetMethod("ReceiveAsync", All);
        for (int i = 0; i < 120; i++)
        {
            string name = "deskmonitor-test-" + Guid.NewGuid().ToString("N");
            using (var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous))
            using (var client = new NamedPipeClientStream(".", name, PipeDirection.InOut))
            using (var cancellation = new CancellationTokenSource())
            {
                var task = (Task<byte[]>)receive.Invoke(null, new object[] { server, cancellation.Token });
                if (i % 3 != 0) client.Connect(1000);
                if (i % 3 == 2)
                {
                    client.Write(new byte[] { 0, 0, 0, 0, 0, 42 }, 0, 6);
                    client.Dispose();
                    Check(Task.WhenAny(task, Task.Delay(2000)).Result == task && task.Result[0] == 42, "Broker reply");
                    continue;
                }
                if (i % 2 == 0) cancellation.CancelAfter(2);
                else cancellation.Cancel();
                Check(Task.WhenAny(task, Task.Delay(2000)).Result == task, "Broker did not stop");
                Check(task.IsCanceled, "Unexpected cancellation status " + task.Exception);
            }
        }
        Console.WriteLine("PASS broker connect/read cancellation, timer deadlines and valid replies");
    }

    static void CheckLegacyRules(string target, Type installer, string original)
    {
        // The access section observed on a broken 0.4.2 installation. Exercise
        // the same decision and write on a disposable file as a standard user.
        const string inherited = "D:AI(A;ID;FA;;;SY)(A;ID;FA;;;BA)";
        var access = AccessControlSections.Access;
        var restore = installer.GetMethod("RestoreStagingAccess", All);
        var stale = new FileSecurity();
        stale.SetSecurityDescriptorSddlForm(inherited, access);
        var placeholder = File.GetAccessControl(target, access);
        placeholder.SetAccessRuleProtection(true, true);
        File.SetAccessControl(target, placeholder);
        Check(File.GetAccessControl(target, access).AreAccessRulesProtected, "Missing test baseline");
        restore.Invoke(null, new object[] { target, stale });
        Check(File.GetAccessControl(target, access).GetSecurityDescriptorSddlForm(access) == original,
            "Legacy ACL did not inherit from the destination");
        foreach (string other in new[] { "D:PAI(A;ID;FA;;;SY)(A;ID;FA;;;BA)",
            "D:AI(A;;FA;;;SY)(A;;FA;;;BA)", inherited + "(A;ID;FR;;;BU)" })
        {
            var acl = new FileSecurity();
            acl.SetSecurityDescriptorSddlForm(other, access);
            // A nonmatching rule set must never attempt a write, even if the path is absent.
            restore.Invoke(null, new object[] { target + ".absent", acl });
        }
        Console.WriteLine("PASS legacy inherited ACL, explicit/protected/custom ACL exclusions");
    }

    static void CheckUpdateAccess(string executable, bool checkDesktop)
    {
        string root = Path.Combine(Path.GetTempPath(), "deskmonitor-check-" + Guid.NewGuid().ToString("N"));
        string stage = Path.Combine(root, "stage");
        string target = Path.Combine(root, "target");
        string backup = Path.Combine(root, "backup");
        string replacement = Path.Combine(stage, "new");
        Directory.CreateDirectory(root);
        try
        {
            var installer = TypeOf("deskmonitor.AppUpdateInstaller");
            if (checkDesktop)
            {
                var security = (DirectorySecurity)installer.GetMethod("StagingSecurity", All).Invoke(null, null);
                Directory.CreateDirectory(stage, security);
            }
            else using (var identity = WindowsIdentity.GetCurrent())
            {
                var acl = new DirectorySecurity();
                acl.SetAccessRuleProtection(true, false);
                acl.AddAccessRule(new FileSystemAccessRule(identity.User, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
                Directory.CreateDirectory(stage, acl);
            }
            File.WriteAllText(target, "before");
            File.Copy(executable, replacement);
            var access = AccessControlSections.Access;
            string original = File.GetAccessControl(target, access).GetSecurityDescriptorSddlForm(access);
            var copy = installer.GetMethod("CaptureAccess", All).Invoke(null, new object[] { target });
            var restore = installer.GetMethod("RestoreAccess", All);
            var desktop = TypeOf("deskmonitor.DesktopUserProcess").GetMethod("GetDesktopUser", All);
            if (!checkDesktop) CheckLegacyRules(target, installer, original);
            if (checkDesktop)
            {
                // Older helpers do a bare Replace. Exercise the new host's recovery path
                // with the real staging ACL before applying any explicit repair.
                desktop.Invoke(null, new object[] { target });
                File.Replace(replacement, target, backup);
                try { desktop.Invoke(null, new object[] { target }); }
                catch (TargetInvocationException ex)
                {
                    if (!(ex.InnerException is UnauthorizedAccessException)) throw;
                    Console.WriteLine("Reproduced legacy broker denial before repair");
                }
                installer.GetMethod("RefreshStagingInheritance", All).Invoke(null, new object[] { target });
                desktop.Invoke(null, new object[] { target });
                Check(File.GetAccessControl(target, access).GetSecurityDescriptorSddlForm(access) == original,
                    "Legacy staging inheritance did not recover");
                File.Replace(backup, target, null);
                File.Copy(executable, replacement);
                Console.WriteLine("PASS legacy upgrade and desktop broker access");
            }
            File.Replace(replacement, target, backup);
            restore.Invoke(null, new object[] { target, copy });
            Check(File.GetAccessControl(target, access).GetSecurityDescriptorSddlForm(access) == original,
                "Update changed destination permissions");
            if (checkDesktop) desktop.Invoke(null, new object[] { target });
            Check(File.ReadAllText(backup) == "before" && new FileInfo(target).Length == new FileInfo(executable).Length,
                "Update contents");
            File.Replace(backup, target, null);
            restore.Invoke(null, new object[] { target, copy });
            Check(File.ReadAllText(target) == "before"
                && File.GetAccessControl(target, access).GetSecurityDescriptorSddlForm(access) == original,
                "Rollback lost file contents or access rules");
            Console.WriteLine("PASS cross-directory replacement, rollback and DACL restoration");
        }
        finally
        {
            File.Delete(replacement);
            File.Delete(target);
            File.Delete(backup);
            Directory.Delete(stage);
            Directory.Delete(root);
        }
    }

    static int Main(string[] args)
    {
        try
        {
            host = Assembly.Load(File.ReadAllBytes(args[0]));
            if (args.Length == 2 && args[1] == "--desktop-upgrade")
            {
                CheckUpdateAccess(args[0], true);
                return 0;
            }
            var current = (Version)TypeOf("deskmonitor.VersionInfo").GetField("CurrentVersion").GetValue(null);
            CheckManifest(null, null, true);
            CheckManifest(current.ToString(), new[] { "panelSettings", "deviceSymbols" }, true);
            CheckManifest(null, new[] { "multiDisplayItems", "batteryPanel" }, true);
            CheckManifest("invalid", null, false);
            CheckManifest((current.Major + 1) + ".0.0", null, false);
            CheckManifest(null, new[] { "unknown" }, false);
            CheckMetricDisplay();
            CheckModules();
            CheckTightMetrics();
            CheckBarDraft();
            CheckBrokerCancellation();
            CheckUpdateAccess(args[0], false);
            CheckLive();
            CheckDeviceOrder(args[0]);
            CheckTransfers(args[0]);
            CheckLoad();
            Console.WriteLine("PASS " + host.GetName().Version);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
