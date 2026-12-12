// Run against the packaged .NET Framework executable, without starting WPF or invoking a plugin.
using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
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
    }

    static int Main(string[] args)
    {
        try
        {
            host = Assembly.Load(File.ReadAllBytes(args[0]));
            var current = (Version)TypeOf("deskmonitor.VersionInfo").GetField("CurrentVersion").GetValue(null);
            CheckManifest(null, null, true);
            CheckManifest(current.ToString(), new[] { "panelSettings", "deviceSymbols" }, true);
            CheckManifest("invalid", null, false);
            CheckManifest((current.Major + 1) + ".0.0", null, false);
            CheckManifest(null, new[] { "unknown" }, false);
            CheckLive();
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
