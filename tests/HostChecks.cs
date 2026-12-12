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
            CheckManifest("invalid", null, false);
            CheckManifest((current.Major + 1) + ".0.0", null, false);
            CheckManifest(null, new[] { "unknown" }, false);
            CheckBrokerCancellation();
            CheckUpdateAccess(args[0], false);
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
