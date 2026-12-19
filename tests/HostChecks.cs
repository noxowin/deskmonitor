// Run against the packaged .NET Framework executable without WPF or installed plugins.
using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net.NetworkInformation;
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

    sealed class Counters : IPInterfaceStatistics
    {
        public long Total;
        public override long BytesReceived { get { return Total; } }
        public override long BytesSent { get { return Total; } }
        public override long IncomingPacketsDiscarded { get { return 0; } }
        public override long IncomingPacketsWithErrors { get { return 0; } }
        public override long IncomingUnknownProtocolPackets { get { return 0; } }
        public override long NonUnicastPacketsReceived { get { return 0; } }
        public override long NonUnicastPacketsSent { get { return 0; } }
        public override long OutgoingPacketsDiscarded { get { return 0; } }
        public override long OutgoingPacketsWithErrors { get { return 0; } }
        public override long OutputQueueLength { get { return 0; } }
        public override long UnicastPacketsReceived { get { return 0; } }
        public override long UnicastPacketsSent { get { return 0; } }
    }

    sealed class Adapter : NetworkInterface
    {
        public string Key;
        public bool Online = true;
        public Counters Stats = new Counters();
        public override string Name { get { return Key; } }
        public override string Id { get { return Key; } }
        public override string Description { get { return Key; } }
        public override NetworkInterfaceType NetworkInterfaceType { get { return NetworkInterfaceType.Ethernet; } }
        public override OperationalStatus OperationalStatus { get { return Online ? OperationalStatus.Up : OperationalStatus.Down; } }
        public override IPInterfaceStatistics GetIPStatistics() { return Stats; }
    }

    static void CheckNetWorker()
    {
        var a = new Adapter { Key = "A" };
        var b = new Adapter { Key = "B" };
        var adapters = new NetworkInterface[] { a, b };
        int count = 0;
        var started = new ManualResetEvent(false);
        Func<NetworkInterface[]> enumerate = () =>
        {
            if (Interlocked.Increment(ref count) == 1) { started.Set(); Thread.Sleep(350); }
            return adapters;
        };
        var worker = Create("deskmonitor.NetRateWorker", enumerate);
        var type = worker.GetType();
        Action<string, bool> request = (id, on) => type.GetMethod("Request", All).Invoke(worker, new object[] { id, on });
        Func<string, object> read = id => type.GetMethod("Read", All).Invoke(worker, new object[] { id });
        var clock = Stopwatch.StartNew();
        request("A", true);
        Check(started.WaitOne(2000), "worker did not start");
        var thread = type.GetField("_thread", All).GetValue(worker);
        Check(read("A") == null, "blocked query published prematurely");
        double wait = clock.Elapsed.TotalMilliseconds;
        Check(wait < 150, "network query blocked caller");
        int ticks = 0;
        while (clock.ElapsedMilliseconds < 240)
        {
            request("B", true);
            Check(read("B") == null, "stale result after adapter switch");
            ticks++;
            Thread.Sleep(10);
        }
        object next = null;
        while (clock.ElapsedMilliseconds < 3000 && (next = read("B")) == null) Thread.Sleep(2);
        Check(next != null && next.GetType().GetField("Adapter", All).GetValue(next) == b && count == 2,
            "worker failed to coalesce requests or isolate generation");
        request(null, false);
        Check(read(null) == null && thread == type.GetField("_thread", All).GetValue(worker), "worker duplication");
        Check((bool)type.GetMethod("Shutdown", All).Invoke(worker, null) && !((Thread)thread).IsAlive, "worker exit");

        var sampler = Create("deskmonitor.NetSampler", enumerate);
        Func<object> sample = () => sampler.GetType().GetMethod("Sample").Invoke(sampler, new object[] { "B" });
        Func<object, string> name = result => (string)result.GetType().GetField("Item3").GetValue(result);
        sample();
        clock.Restart();
        b.Stats.Total = 100000;
        Thread.Sleep(130);
        var rates = sample();
        double measured = (long)rates.GetType().GetField("Item1").GetValue(rates);
        Check(Math.Abs(measured * clock.Elapsed.TotalSeconds - 100000) < 15000, "elapsed time normalization");
        a.Online = b.Online = false;
        Check(name(sample()) == "未连接", "did not disconnect");
        b.Online = true;
        int before = count;
        for (int i=0; i<4; ++i) sample();
        Check(before == count && name(sample()) == "B", "disconnect retry interval");
        Console.WriteLine("PASS 350ms delayed query, caller {0:F2} ms, {1} unblocked ticks, single worker, stale rejection, elapsed rate and reconnect", wait, ticks);
    }

    static void CheckPersonalization()
    {
        var settings = TypeOf("deskmonitor.AppSettings");
        var path = settings.GetField("<FilePath>k__BackingField", All);
        string original = (string)path.GetValue(null);
        string file = Path.Combine(Path.GetTempPath(), "desk-layout-" + Guid.NewGuid().ToString("N") + ".yaml");
        try
        {
            path.SetValue(null, file);
            File.WriteAllText(file, "compactLayout: true\nmodules:\n  cpu:\n    readingSize: 16\n");
            dynamic saved = settings.GetMethod("Load").Invoke(null, null);
            Check(saved.Modules["cpu"].ReadingSize == 16 && saved.BarProfiles == null, "old YAML fallback");
            dynamic source = saved.Modules["cpu"];
            source.Font = "Consolas";
            source.Color = "#001122";
            source.AlertColor = "#FF0000";
            source.HeatThreshold = 60.0;
            source.HeatBelow = true;
            source.Threshold = 90.0;
            var style = Create("deskmonitor.ModuleStyle", (object)source, false);
            Func<double, bool, int> rgb = (n, heat) => (int)style.GetType().GetMethod("ResolveColor").Invoke(style, new object[] { n, heat });
            Check(rgb(90, false) == 0x1122 && rgb(91, false) == 0xff0000 && rgb(60,true) == 0x1122
                && rgb(59,true) == 0xff0000 && rgb(double.NaN,true) == 0x1122 && rgb(75, false) == 0x1122, "threshold units and boundaries");
            dynamic target = Create("deskmonitor.ModulePreference");
            target.Mark = "X"; target.ReadingSize = 10; target.IconSize = 20; target.Placement = "Half";
            saved.Modules.Add("ram",target);
            var display = Create("deskmonitor.MetricDisplay", null, 31);
            var gpu = Create("deskmonitor.GpuBarOptions", Enum.Parse(TypeOf("deskmonitor.GpuTaskbarContent"),"Both"), -1, false);
            Func<int,string> key = i => new[] { "cpu", "ram", "disk", "gpu", "network" }[i];
            var order = new[] { 1, 0, 3, 4, 2 };
            IDictionary widths = (IDictionary)Activator.CreateInstance(settings.GetProperty("Columns").PropertyType);
            dynamic col = Create("deskmonitor.ColumnPreference");
            col.Width = 96; col.Gap = 6; widths.Add(1,col);
            Func<object> make = () => Create("deskmonitor.BarDraft", display, (object)saved.Modules, order, key, true, false, gpu, widths);
            var initial = make();
            TypeOf("deskmonitor.ModulePreference").GetMethod("Sync", All).Invoke((object)target,
                new object[] { source, true, false, false, true });
            Check(target.Font == source.Font && target.Mark == "X" && target.IconSize == 20 && target.Color == "#001122"
                && target.Threshold == null && target.ReadingSize == 10, "batch copied unrelated properties");
            var batch = make();
            var history = Create("deskmonitor.BarHistory");
            var record = history.GetType().GetMethod("Record");
            record.Invoke(history, new object[] { initial, batch, null });
            object gesture = new object();
            target.IconSize = 22;
            var mid = make();
            record.Invoke(history, new object[] { batch, mid, gesture });
            target.IconSize = 24;
            var final = make();
            record.Invoke(history, new object[] { mid, final, gesture });
            Func<object,bool,object> step = (draft, redo) => history.GetType().GetMethod("Step").Invoke(history, new object[] { draft, redo });
            Check(step(final,false)==batch && step(batch,false)==initial && step(initial,true)==batch && step(batch,true)==final, "step grouping");
            var stress = TypeOf("deskmonitor.StressExample");
            var sample = stress.GetMethod("Layout").Invoke(null, new[] { final });
            Check(((int[])sample.GetType().GetField("Order").GetValue(sample)).Length == 8 &&
                ((int[])final.GetType().GetField("Order").GetValue(final)).Length == 5 && File.ReadAllText(file).IndexOf("barProfiles")<0, "stress leaked");
            var profile = TypeOf("deskmonitor.BarProfile").GetMethod("Capture", All).Invoke(null, new object[] { "Example", final, key });
            var profiles = (IList)Activator.CreateInstance(settings.GetProperty("BarProfiles").PropertyType);
            profiles.Add(profile);
            final.GetType().GetProperty("Profiles").SetValue(final,profiles);
            final.GetType().GetMethod("WriteTo").Invoke(final,new object[] { saved, Create("deskmonitor.PluginDisplayOrder") });
            saved.Save();
            dynamic loaded = settings.GetMethod("Load").Invoke(null,null);
            object restored = loaded.BarProfiles[0];
            object again = restored.GetType().GetMethod("Restore", All).Invoke(restored, new object[] { new[] {0,1,2,3,4},key,31 });
            final.GetType().GetProperty("Profiles").SetValue(final,null);
            Check((bool)final.GetType().GetMethod("SameAs").Invoke(final,new[] {again}), "profile YAML round trip");
            Console.WriteLine("PASS old YAML, profile round trip, batch undo/redo, gesture grouping, stress isolation, threshold boundaries");
        }
        finally
        {
            path.SetValue(null,original);
            File.Delete(file); File.Delete(file + ".tmp"); File.Delete(file + ".bad");
        }
    }

    static void CheckShareInput()
    {
        var method = TypeOf("deskmonitor.ShareListener").GetMethod("Decode", All);
        Func<string,string[]> decode = input => (string[])method.Invoke(null,new object[] { System.Text.Encoding.Unicode.GetBytes(input) });
        Check(decode("C:\\A B.txt\0D:\\照片.jpg\0").Length == 2 && decode("..\\file\0")==null
            && decode("C:\\missing")==null && decode("C:\\a:stream\0")==null && decode("\\\\.\\pipe\\test\0")==null, "Explorer paths");
        foreach (string resource in new[] {"DeskMonitor.Share.dll", "Share.appxmanifest", "Share.png"})
            using (var s = host.GetManifestResourceStream(resource)) Check(s!=null && s.Length>100, "missing embedded "+resource);
        string name = "DeskMonitor.CheckFiles." + Guid.NewGuid().ToString("N");
        var delivered = new TaskCompletionSource<string[]>();
        using (var server = (IDisposable)Create("deskmonitor.ShareListener",
            new Action<string[]>(items => delivered.TrySetResult(items)), name))
        {
            using (var client = new NamedPipeClientStream(".", name, PipeDirection.Out))
            {
                client.Connect(2000);
                byte[] bytes = System.Text.Encoding.Unicode.GetBytes("C:\\A B.txt\0D:\\照片.jpg\0");
                var header = BitConverter.GetBytes(bytes.Length);
                client.Write(header, 0, 4);
                client.Write(bytes, 0, 3);
                client.Write(bytes, 3, bytes.Length-3);
            }
            Check(delivered.Task.Wait(3000) && delivered.Task.Result[1]=="D:\\照片.jpg","share pipe payload");
        }
        var asset = Create("deskmonitor.OfficialReleases+Asset");
        asset.GetType().GetProperty("Label").SetValue(asset, "Sample | Sample description");
        var package = Create("deskmonitor.OfficialReleases+Package","test",null,asset,new Version(1,0));
        var plugin = Create("deskmonitor.OfficialReleases+Plugin","generic",package);
        Check((string)Member(plugin,"Id")=="monitor.generic" && (string)Member(plugin,"Description")=="Sample description", "asset metadata");
        asset.GetType().GetProperty("Label").SetValue(asset,"broken");
        Check((string)Member(Create("deskmonitor.OfficialReleases+Plugin","generic",package),"Name")=="generic","old metadata fallback");
        Console.WriteLine("PASS embedded shell command, pipe delivery, Unicode selection, invalid path rejection, generic repository metadata");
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
        var prefs = (IDictionary)Activator.CreateInstance(TypeOf("deskmonitor.AppSettings").GetProperty("Modules").PropertyType);
        dynamic reserve = Create("deskmonitor.ModulePreference");
        reserve.KeepOffline = true;
        prefs[key(mouse)] = reserve;
        var activationType = TypeOf("deskmonitor.PluginActivation");
        var sectionType = TypeOf("deskmonitor.PluginSection");
        Func<string, object> buildOffline = mode =>
        {
            dynamic visibility = Create("deskmonitor.PluginPreference");
            visibility.StatusMode = mode;
            var active = Create("deskmonitor.PluginActivation", installed, null, owner, (object)visibility, 0);
            activationType.GetMethod("WithDisplay", All).Invoke(active, new object[] { prefs });
            var remaining = section(installed,new[] { "keyboard" });
            return sectionType.GetMethod("WithActivation").Invoke(remaining, new object[] { active });
        };
        var disconnected = buildOffline(null);
        var taskRows = (IList)Member(disconnected,"TaskbarRows");
        Check(taskRows.Count==2 && (string)Member(taskRows[1],"Value")=="—" && Member(taskRows[1],"BatteryPercent")==null,
            "offline slot leaked last value");
        var packed = new[] { key(mouse), key(transfer), key(keyboard) };
        sections.SetValue(disconnected,0);
        observe(Create("deskmonitor.PluginSnapshot",(object)sections));
        var offlineOrder = resolve(packed);
        Check(offlineOrder[0]==mouse && offlineOrder[1]==transfer && offlineOrder[2]==keyboard, "placeholder reorder");
        Check(((IList)Member(buildOffline("Hidden"),"TaskbarRows")).Count==0, "hidden plugin retained slots");
        reserve.PluginStyle="Hidden";
        Check(((IList)Member(buildOffline(null),"TaskbarRows")).Count==1, "hidden item retained placeholder");
        reserve.PluginStyle=null;
        sections.SetValue(devices,0);
        observe(snapshot);
        Check(resolve(packed)[0]==mouse && (string)Member(((IList)Member(devices,"TaskbarRows"))[0],"Value")=="65%", "reconnect failed");
        dynamic activity = Create("deskmonitor.PluginPreference");
        activity.StatusMode="Activity";
        var sharingActivation = Create("deskmonitor.PluginActivation",sharing,null,transfer,(object)activity,0);
        var idle = sectionType.GetMethod("WithActivation").Invoke(sections.GetValue(1),new[] {sharingActivation});
        dynamic live = Create("MonitorPlugin.LiveReading");
        live.Id="share"; live.State="receiving";
        var receiving = sectionType.GetMethod("WithLiveStatus").Invoke(idle,new object[] {live});
        Check((int)Member(idle,"OverlayRows")==0 && (int)Member(receiving,"OverlayRows")==1,
            "activity did not surface hidden transfer");
        var finished = sectionType.GetMethod("WithLiveStatus").Invoke(receiving,new object[]{null});
        Check((int)Member(finished,"OverlayRows")==1,"missing completion hold");
        activationType.GetField("_visibleUntil",All).SetValue(sharingActivation,0L);
        var collapsed = sectionType.GetMethod("WithLiveStatus").Invoke(finished,new object[]{null});
        Check((int)Member(collapsed,"OverlayRows")==0,"completion did not collapse");
        Console.WriteLine("PASS offline placeholders, interleaved sharing, explicit hide, reconnect, activity hold");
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

    // A copy of this executable stands in for a panel that watches its owner PID.
    static int SimulatePanel(string command, int owner)
    {
        string file = Assembly.GetExecutingAssembly().Location;
        if (Path.GetFileName(file) != "test.plugin") return 2;
        using (var broker = Process.GetProcessById(owner))
        {
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(file), command), owner.ToString());
            if (!broker.WaitForExit(10000)) return 1;
            Thread.Sleep(650); // simulate plugin cleanup after the owner is already gone
            return 0;
        }
    }

    static void CheckPanelLifetime(string executable)
    {
        using (var user = WindowsIdentity.GetCurrent())
            if (new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
            {
                Console.WriteLine("SKIP panel lifetime (requires unelevated worker)");
                return;
            }
        var probe = TypeOf("deskmonitor.PluginProbe");
        var sessions = (IDictionary)probe.GetField("Panels", All).GetValue(null);
        var enabled = Array.CreateInstance(TypeOf("deskmonitor.InstalledPlugin"), 1);
        var disabled = Array.CreateInstance(enabled.GetType().GetElementType(), 0);
        var update = probe.GetMethod("SetEnabledPanels", All);
        var drained = new ManualResetEventSlim();
        var lifecycle = Create("deskmonitor.PluginLifecycle", new Action(() => drained.Set()));
        var reconcile = lifecycle.GetType().GetMethod("Reconcile", All);
        var desired = Array.CreateInstance(TypeOf("deskmonitor.PluginActivation"), 1);
        var none = Array.CreateInstance(desired.GetType().GetElementType(), 0);
        dynamic manifest = Create("MonitorPlugin.Manifest");
        manifest.Id = "test.panel";
        manifest.Version = "1.0.0";
        manifest.LiveStatus = true;
        manifest.DevicePanel = manifest.PanelSettings = true;
        string id = Guid.NewGuid().ToString("N");
        string root = Path.Combine(Path.GetTempPath(), "deskmonitor-panel-" + id);
        string file = Path.Combine(root, "test.plugin");
        Directory.CreateDirectory(root);
        try
        {
            File.Copy(Assembly.GetExecutingAssembly().Location, file);
            Func<object> scan = () => Create("deskmonitor.InstalledPlugin", (object)manifest, file, true);
            enabled.SetValue(scan(), 0);
            desired.SetValue(Create("deskmonitor.PluginActivation", enabled.GetValue(0), null, 5, null, 0), 0);
            reconcile.Invoke(lifecycle, new object[] { desired });
            object session = sessions["test.panel"];
            string path = "x" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(file));
            using (var pipe = new NamedPipeServerStream("DeskMonitor.Plugin." + id, PipeDirection.InOut,
                1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
            using (var broker = Process.Start(new ProcessStartInfo(Path.GetFullPath(executable),
                "--monitor-plugin-probe " + id + " " + path + " x panels") { UseShellExecute = false, CreateNoWindow = true }))
            {
                Check(pipe.WaitForConnectionAsync().Wait(5000), "Panel broker connect");
                // Substitute the connected pipe to avoid requiring Explorer in CI.
                session.GetType().GetField("_pipe", All).SetValue(session, pipe);
                foreach (string command in new[] { "--configure", "--panel" })
                {
                    enabled.SetValue(scan(), 0);
                    reconcile.Invoke(lifecycle, new object[] { desired });
                    Check(sessions["test.panel"] == session, "Rescan lost owner");
                    string method = command == "--configure" ? "OpenSettingsPanelAsync" : "OpenPanelAsync";
                    var launch = (Task)probe.GetMethod(method).Invoke(null, new[] { enabled.GetValue(0) });
                    Check(launch.Wait(5000), "Panel launch reply");
                    string marker = Path.Combine(root, command);
                    Check(SpinWait.SpinUntil(() =>
                    {
                        try { return File.ReadAllText(marker) == broker.Id.ToString(); }
                        catch (IOException) { return false; }
                    }, 5000), "Wrong panel owner " + command);
                }
                var lifetime = (CancellationToken)desired.GetValue(0).GetType().GetProperty("Lifetime", All).GetValue(desired.GetValue(0));
                reconcile.Invoke(lifecycle, new object[] { none });
                Check(lifetime.IsCancellationRequested, "Disable did not cancel outstanding polls");
                Check(((Array)reconcile.Invoke(lifecycle, new object[] { desired })).Length == 0,
                    "Rapid reenable bypassed pending panel shutdown");
                Check(sessions.Count == 0 && broker.WaitForExit(5000), "Disable leaked panel owner");
                try
                {
                    probe.GetMethod("OpenSettingsPanelAsync").Invoke(null, new[] { enabled.GetValue(0) });
                    throw new InvalidOperationException("Stale view restarted a disabled panel");
                }
                catch (TargetInvocationException ex)
                {
                    Check(ex.InnerException.GetType().Name == "Failure", "Unexpected stale panel failure");
                }
                Check(drained.Wait(5000), "Did not observe file release");
                Check(lifecycle.GetType().GetMethod("Status", All).Invoke(lifecycle, new object[] { "test.panel" }) == null,
                    "Unexpected shutdown failure");
                File.Delete(file);
            }
            Console.WriteLine("PASS panel owner reuse, disable, broker exit and plugin file deletion");
        }
        finally
        {
            ((IDisposable)lifecycle).Dispose();
            drained.Dispose();
            update.Invoke(null, new object[] { disabled });
            File.Delete(Path.Combine(root, "--panel"));
            File.Delete(Path.Combine(root, "--configure"));
            File.Delete(file);
            Directory.Delete(root);
        }
    }

    static void WritePackage(string file, string version, bool incompatible, string extra = "", bool live = true)
    {
        string manifest = "{\"apiVersion\":1,\"id\":\"test.inventory\",\"name\":\"Fixture\",\"intervalSeconds\":30,"
            + (live ? "\"liveStatus\":true," : "") + "\"version\":\"" + version + "\""
            + (incompatible ? ",\"minHostVersion\":\"999.0.0\"" : "") + extra + "}";
        var bytes = System.Text.Encoding.UTF8.GetBytes(manifest);
        using (var writer = new BinaryWriter(File.Create(file)))
        {
            writer.Write(new byte[] { 77, 90, 0, 0 });
            writer.Write(bytes);
            writer.Write(bytes.Length);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("DeskMonitorPlugin1"));
        }
    }

    static object Member(object value, string name)
    {
        return value.GetType().GetProperty(name, All).GetValue(value);
    }

    static void CheckFileShareCapability()
    {
        string file = Path.GetTempFileName();
        try
        {
            const string panel = ",\"devicePanel\":true,\"panelSettings\":true";
            const string share = ",\"fileShare\":true";
            var read = TypeOf("deskmonitor.PluginCatalog").GetMethod("ReadSingleFile", All);
            Func<object> load = () => Create("deskmonitor.InstalledPlugin",
                read.Invoke(null, new object[] { file, true }), file, true);
            dynamic pref = Create("deskmonitor.PluginPreference");
            pref.Id = "test.inventory";
            pref.Enabled = true;
            pref.Explorer = true;
            var allows = TypeOf("deskmonitor.InstalledPlugin").GetMethod("AllowsExplorerShare", All);
            Func<object, bool> allowed = p => (bool)allows.Invoke(p, new object[] { pref });
            foreach (string extra in new[] { panel, panel + ",\"fileShare\":false",
                panel + ",\"requiredCapabilities\":[\"fileShare\"]" })
            {
                WritePackage(file, "1.0.0", false, extra);
                object legacy = load();
                Check(Member(legacy, "Incompatible") == null && !allowed(legacy), "Panel implied file sharing");
            }
            WritePackage(file, "1.0.0", false, share);
            Check(Member(load(), "Incompatible") != null, "File sharing without recipient panel");
            WritePackage(file, "1.0.0", false, panel + share, false);
            Check(Member(load(), "Incompatible") != null, "File sharing without live status");
            WritePackage(file, "1.0.0", true, panel + share);
            Check(!allowed(load()), "Incompatible file sharing");
            WritePackage(file, "1.0.0", false, panel + share);
            var plugin = load();
            Check(allowed(plugin) && !(bool)allows.Invoke(plugin, new object[] { null }), "Explicit user opt-in");
            pref.Explorer = null;
            Check(!allowed(plugin), "Enabled by default");
            pref.Explorer = true;
            pref.Enabled = false;
            Check(!allowed(plugin), "Disabled plugin offered");
            pref.Enabled = true;
            pref.Id = "test.other";
            Check(!allowed(plugin), "Preference leaked across plugins");
            var changed = load();
            dynamic manifest = Member(changed, "Manifest");
            manifest.FileShare = false;
            Check(!(bool)plugin.GetType().GetMethod("SameFile").Invoke(plugin, new[] { changed }),
                "Manifest capability change did not invalidate old session");
            CheckPanelShortcuts(plugin, changed);
            Console.WriteLine("PASS file share manifest, preference and dynamic shortcut gates");
        }
        finally { File.Delete(file); }
    }

    static void CheckPanelShortcuts(object plugin, object other)
    {
        dynamic action = Create("MonitorPlugin.PanelAction");
        action.Id = "test.custom";
        action.Label = "Example";
        dynamic setting = Create("MonitorPlugin.PanelSetting");
        var actions = Array.CreateInstance(TypeOf("MonitorPlugin.PanelAction"), 1);
        actions.SetValue((object)action, 0);
        setting.Actions = (dynamic)actions;
        var settings = Array.CreateInstance(TypeOf("MonitorPlugin.PanelSetting"), 1);
        settings.SetValue((object)setting, 0);
        dynamic panel = Create("MonitorPlugin.DevicePanelState");
        panel.Settings = (dynamic)settings;
        dynamic live = Create("MonitorPlugin.LiveReading");
        live.Panel = panel;
        var activation = Create("deskmonitor.PluginActivation", plugin, null, 5, null, 0);
        var section = Create("deskmonitor.PluginSection", activation, "", null, null, (object)live);
        var list = section.GetType().GetMethod("ShortcutActions", All);
        Func<object, bool> visible = file =>
            ((IEnumerable)list.Invoke(section, new[] { file })).GetEnumerator().MoveNext();
        Check(!visible(plugin), "Implicit shortcut");
        var protocol = TypeOf("MonitorPlugin.Protocol");
        var type = TypeOf("MonitorPlugin.DevicePanelState");
        Func<object> roundTrip = () =>
        {
            using (var data = new MemoryStream())
            {
                protocol.GetMethod("Write", All).MakeGenericMethod(type).Invoke(null, new object[] { data, panel });
                data.Position = 0;
                return Member(protocol.GetMethod("Read", All).MakeGenericMethod(type).Invoke(null, new object[] { data }), "Settings");
            }
        };
        var before = roundTrip();
        action.Shortcut = true;
        var after = roundTrip();
        var match = section.GetType().GetMethod("SettingsMatch", All);
        Check((bool)match.Invoke(null, new object[] { settings, after }) &&
            !(bool)match.Invoke(null, new[] { before, after }), "Shortcut change lost during live update");
        Check(visible(plugin) && !visible(other), "Explicit shortcut bound to wrong file");
        setting.Locked = true;
        Check(!visible(plugin), "Locked shortcut");
        setting.Locked = false;
        action.Shortcut = false;
        Check(!visible(plugin), "Revoked shortcut");
    }

    static void CheckTransferHandoff(Func<Array> inventory, object old)
    {
        var control = Create("deskmonitor.PluginLifecycle", new Action(() => { }));
        using ((IDisposable)control)
        {
            var desired = Array.CreateInstance(TypeOf("deskmonitor.PluginActivation"), 1);
            desired.SetValue(Create("deskmonitor.PluginActivation", old, null, 5, null, 0), 0);
            control.GetType().GetMethod("Reconcile", All).Invoke(control, new object[] { desired });
            var defer = control.GetType().GetMethod("DeferTransfers", All);
            using (dynamic writer = Create("MonitorPlugin.LiveReadingPublisher", "test.inventory"))
            {
                dynamic live = Create("MonitorPlugin.LiveReading");
                live.Id = "share";
                live.Value = "1";
                foreach (string state in new[] { "sending", "receiving", "ready" })
                {
                    live.State = state;
                    writer.Publish(live);
                    var groups = inventory();
                    defer.Invoke(control, new object[] { groups });
                    var group = groups.GetValue(0);
                    Check((Member(group, "Pending") == null) == (state == "ready"), "Wrong transfer deferral");
                    Check((string)Member(Member(group, "Selected"), "FileName") ==
                        (state == "ready" ? "a.plugin" : "old.plugin"), "Transfer lost the active file");
                }
            }
            Console.WriteLine("PASS external update waits for sending and receiving to finish");
        }
    }

    static void CheckReleaseContention(object file)
    {
        var control = Create("deskmonitor.PluginLifecycle", new Action(() => { }));
        using ((IDisposable)control)
        {
            var files = Array.CreateInstance(file.GetType(), 1);
            files.SetValue(file, 0);
            bool changed = false, saved = false;
            Func<Task> change = () => (Task)control.GetType().GetMethod("ChangeAsync", All).Invoke(control,
                new object[] { "test.inventory", files, true, new Action(() => changed = true),
                    new Action(() => { }), new Action(() => saved = true) });
            using (File.Open((string)Member(file, "Exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var pending = change();
                Check(Task.WhenAny(pending, Task.Delay(14000)).Result == pending && pending.IsFaulted
                    && pending.Exception.GetBaseException() is IOException, "External lock did not time out");
                Check(!changed && !saved && !(bool)Member(control, "Busy"), "Failed lock changed disk or preferences");
            }
            Check(change().Wait(3000) && changed && saved, "Retry after release failed");
            Console.WriteLine("PASS external lock timeout preserves files and settings, retry succeeds");
        }
    }

    static void CheckPluginInventory()
    {
        string root = Path.Combine(Path.GetTempPath(), "deskmonitor-files-" + Guid.NewGuid().ToString("N"));
        string plugins = Path.Combine(root, "plugins");
        Directory.CreateDirectory(plugins);
        try
        {
            var catalog = Create("deskmonitor.PluginCatalog", plugins);
            var pref = Create("deskmonitor.PluginPreference");
            pref.GetType().GetProperty("Id").SetValue(pref, "test.inventory");
            var prefs = Array.CreateInstance(pref.GetType(), 1);
            prefs.SetValue(pref, 0);
            Func<Array> list = () => (Array)catalog.GetType().GetMethod("Inventory", All).Invoke(catalog, new object[] { prefs });
            Func<object> scan = () => list().GetValue(0);
            Func<string> selected = () => (string)Member(Member(scan(), "Selected"), "FileName");
            Func<object, object> prepare = source => catalog.GetType().GetMethod("Prepare", All)
                .Invoke(catalog, new[] { source, null });
            Action<object, object> commit = (package, expected) => catalog.GetType().GetMethod("Commit", All)
                .Invoke(catalog, new[] { package, expected });
            Action<object, Array> remove = (expected, targets) => catalog.GetType().GetMethod("RemoveFiles", All)
                .Invoke(catalog, new object[] { expected, targets });
            Action<Action> rejects = action =>
            {
                try { action(); }
                catch (TargetInvocationException e)
                {
                    if (e.InnerException is InvalidOperationException || e.InnerException is IOException
                        || e.InnerException is InvalidDataException || e.InnerException is UnauthorizedAccessException) return;
                    throw;
                }
                throw new InvalidOperationException("Expected plugin change to fail");
            };
            string old = Path.Combine(plugins, "old.plugin");
            string first = Path.Combine(plugins, "a.plugin");
            string second = Path.Combine(plugins, "b.plugin");
            string future = Path.Combine(plugins, "future.plugin");
            WritePackage(old, "0.9.0", false);
            WritePackage(first, "0.10.0", false, ",\"devicePanel\":true,\"fileShare\":true");
            File.Copy(first, second);
            WritePackage(future, "3.0.0", true);
            var files = (Array)Member(scan(), "Files");
            Check(list().Length == 1 && files.Length == 4 && selected() == "a.plugin",
                "Wrong duplicate tie break or incompatible selection");
            Check((bool)Member(Member(scan(), "Selected"), "SupportsFileShare"), "Sharing missing on selected version");
            CheckTransferHandoff(list, files.GetValue(3));
            CheckReleaseContention(files.GetValue(3));
            var select = TypeOf("deskmonitor.PluginGroup").GetMethod("Select", All);
            select.Invoke(null, new[] { pref, files.GetValue(3) });
            Check(selected() == "old.plugin", "Explicit downgrade lost");
            Check(!(bool)Member(Member(scan(), "Selected"), "SupportsFileShare"), "Share leaked into old version");
            WritePackage(old, "0.8.0", false);
            Check(selected() == "a.plugin", "Pin followed different file version");
            select.Invoke(null, new[] { pref, null });
            using (var duplicate = (IDisposable)prepare(second))
                rejects(() => commit(duplicate, scan()));

            var stale = scan();
            File.Delete(second);
            rejects(() => remove(stale, files));
            Check(File.Exists(first), "Stale inventory removed a file");
            var group = scan();
            using (File.Open(old, FileMode.Open, FileAccess.Read, FileShare.Read))
                rejects(() => remove(group, (Array)Member(group, "Files")));
            Check(File.Exists(first) && File.Exists(old) && File.Exists(future), "Partial removal not rolled back");

            string update = Path.Combine(root, "update.plugin");
            WritePackage(update, "1.0.0", false);
            using (var package = (IDisposable)prepare(update))
            {
                string stage = (string)package.GetType().GetField("Path", All).GetValue(package);
                WritePackage(stage, "1.0.1", false);
                rejects(() => commit(package, scan()));
                Check(selected() == "a.plugin" && File.Exists(first), "Failed install lost original file");
            }
            using (var package = (IDisposable)prepare(update)) commit(package, scan());
            Check(selected() == "plugin-test.inventory.plugin" && !File.Exists(first)
                && Directory.GetFiles(plugins, ".backup-*").Length == 1, "Missing update backup or replacement");
            WritePackage(update, "1.1.0", false);
            using (var package = (IDisposable)prepare(update)) commit(package, scan());
            Check((string)Member(Member(Member(scan(), "Selected"), "Manifest"), "Version") == "1.1.0",
                "In-place replacement failed");

            group = scan();
            var current = Array.CreateInstance(TypeOf("deskmonitor.InstalledPlugin"), 1);
            current.SetValue(Member(group, "Selected"), 0);
            remove(group, current);
            Check(selected() == "old.plugin", "Current removal did not select next compatible version");
            group = scan();
            remove(group, (Array)Member(group, "Files"));
            Check(list().Length == 0 && Directory.GetFiles(plugins, ".removed-*").Length == 3,
                "Remove-all left a selectable copy");
            var removed = (IEnumerable)catalog.GetType().GetMethod("Removed", All).Invoke(catalog, null);
            var copies = new ArrayList();
            foreach (object item in removed) copies.Add(item);
            Check(copies.Count == 3, "missing removed files");
            var restore = catalog.GetType().GetMethod("ChangeRemoved", All);
            restore.Invoke(catalog, new object[] { copies[0], null, true });
            Check(list().Length == 1 && Directory.GetFiles(plugins, ".removed-*").Length == 2, "restore backup");
            rejects(() => restore.Invoke(catalog, new object[] { copies[1], null, true }));
            Check(Directory.GetFiles(plugins, ".removed-*").Length == 2, "stale restore lost backup");
            Console.WriteLine("PASS removed inventory, recovery and stale recovery protection");
            Console.WriteLine("PASS version ordering, duplicates, pinning, compatibility, stale inventory, rollback, upgrades and removals");
        }
        finally
        {
            foreach (string file in Directory.GetFiles(plugins)) File.Delete(file);
            Directory.Delete(plugins);
            File.Delete(Path.Combine(root, "update.plugin"));
            Directory.Delete(root);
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

    static void CheckBackupRetention(string executable)
    {
        string root = Path.Combine(Path.GetTempPath(), "deskmonitor-retention-" + Guid.NewGuid().ToString("N"));
        string app = Path.Combine(root, "app");
        string exe = Path.Combine(app, "DeskMonitor.exe");
        string cfg = Path.Combine(app, "settings.yaml");
        string vault = app + ".Backups";
        Directory.CreateDirectory(app);
        try
        {
            var type = TypeOf("deskmonitor.InstallBackups");
            var capture = type.GetMethod("Capture", All);
            var discard = type.GetMethod("Discard", All);
            Action prune = () => type.GetMethod("Prune", All).Invoke(null, new object[] { app });
            DateTime now = DateTime.UtcNow.AddDays(-1);
            Func<int, string, string> save = (n, build) =>
            {
                File.WriteAllText(exe, build);
                return (string)capture.Invoke(null, new object[] { app, exe, cfg, now.AddMinutes(n) });
            };
            string bad = save(0, "broken");
            File.AppendAllText(Path.Combine(bad, "DeskMonitor.exe"), "changed");
            string mixed = save(1, "extra");
            File.WriteAllText(Path.Combine(mixed, "user.txt"), "keep");
            string foreign = Directory.CreateDirectory(Path.Combine(vault, "personal")).FullName;
            string old = save(2, "first");
            File.WriteAllText(cfg, "before");
            string second = save(3, "second");
            string failed = save(4, "failed");
            discard.Invoke(null, new object[] { app, failed });
            Check(!Directory.Exists(failed) && Directory.Exists(old) && Directory.Exists(second),
                "Failed installation changed rollback history");
            File.WriteAllText(cfg, "after");
            string third = save(5, "third");
            string latest = save(6, "third");
            prune();
            prune();
            Check(!Directory.Exists(old) && !Directory.Exists(third) && Directory.Exists(second)
                && File.ReadAllText(Path.Combine(latest, "settings.yaml")) == "after"
                && File.ReadAllText(Path.Combine(second, "settings.yaml")) == "before",
                "Did not keep two different builds with their settings");
            Check(File.Exists(Path.Combine(mixed, "user.txt")) && Directory.Exists(foreign)
                && File.Exists(Path.Combine(bad, "DeskMonitor.exe")), "Unowned or invalid snapshot removed");
            string token = Guid.NewGuid().ToString("N");
            var version = TypeOf("deskmonitor.VersionInfo").GetField("CurrentVersion").GetValue(null);
            string legacy = Path.Combine(app, "DeskMonitor-before-" + version + "-" + token + ".backup");
            File.Copy(executable, legacy);
            var import = TypeOf("deskmonitor.AppUpdateInstaller").GetMethod("ImportLegacyBackup", All);
            import.Invoke(null, new object[] { app, Guid.NewGuid().ToString("N") });
            Check(File.Exists(legacy), "Wrong update token consumed backup");
            import.Invoke(null, new object[] { app, token });
            Check(!File.Exists(legacy) && !Directory.Exists(second) && Directory.Exists(latest)
                && Directory.GetDirectories(vault).Length == 5, "Legacy backup did not rotate");
            Console.WriteLine("PASS two distinct rollback builds, paired settings, failed swap, legacy handoff and unknown data");
        }
        finally { Directory.Delete(root, true); }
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
            if (args.Length == 2 && (args[0] == "--configure" || args[0] == "--panel"))
                return SimulatePanel(args[0], int.Parse(args[1]));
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
            CheckPersonalization();
            CheckShareInput();
            CheckFileShareCapability();
            CheckNetWorker();
            CheckBrokerCancellation();
            CheckPanelLifetime(args[0]);
            CheckPluginInventory();
            CheckUpdateAccess(args[0], false);
            CheckBackupRetention(args[0]);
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
