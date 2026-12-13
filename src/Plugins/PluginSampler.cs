using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MonitorPlugin;

namespace deskmonitor
{
    public sealed class PluginPreference
    {
        public string Id { get; set; }
        public bool Enabled { get; set; }
        public string InputFile { get; set; }
        public List<string> HiddenRows { get; set; }
        public PeripheralBatteryOptions Battery { get; set; }
        public List<string> RowOrder { get; set; }
    }

    internal sealed class PluginActivation
    {
        private readonly HashSet<string> _hiddenRows;

        public PluginActivation(InstalledPlugin plugin, string inputFile, int slot, PluginPreference preference,
            int refreshVersion)
        {
            Plugin = plugin;
            InputFile = inputFile;
            Slot = slot;
            _hiddenRows = new HashSet<string>(preference?.HiddenRows ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            RowOrder = preference?.RowOrder?.ToArray() ?? Array.Empty<string>();
            if (plugin.Manifest.BatteryPanel)
                Battery = preference?.Battery?.Copy() ?? new PeripheralBatteryOptions();
            RefreshVersion = refreshVersion;
        }
        public InstalledPlugin Plugin { get; }
        public string InputFile { get; }
        public int Slot { get; }
        public string[] RowOrder { get; }
        public PeripheralBatteryOptions Battery { get; }
        public int RefreshVersion { get; }
        public int Interval => Battery?.Interval ?? Plugin.Manifest.IntervalSeconds;
        public bool IsHidden(string id) => id.Length > 0 && _hiddenRows.Contains(id);
    }

    internal sealed class PluginRow
    {
        public const string FontFamily = "Segoe MDL2 Assets";
        public const string DefaultIcon = "\uE772";

        public PluginRow(Reading reading, bool historyOnly = false)
        {
            Label = SingleLine(reading.Label, 120);
            Id = SingleLine(reading.Id, 240);
            ValidItemId = Id.Length > 0 && Id == reading.Id;
            Value = SingleLine(reading.Value, 120);
            TaskbarValue = SingleLine(reading.Value, 5);
            Detail = SingleLine(reading.Detail, 240);
            Percent = reading.Battery?.Percent is int percent && percent >= 0 && percent <= 100 ? percent : (int?)null;
            IsCharging = reading.Battery?.Charging ?? Detail.Contains("充电中");
            IsStale = reading.Battery?.Stale == true || Detail.Contains("上次读数");
            IconOnly = reading.IconOnly;
            Symbol = PluginSymbol.Parse(reading.Symbol);
            OnTaskbar = reading.ShowOnTaskbar != false && (IconOnly || TaskbarValue.Length > 0);
            IsHistoryOnly = historyOnly;
            Glyph = reading.Icon switch
            {
                "battery" => "\uE855", "keyboard" => "\uE765", "mouse" => "\uE962",
                "headphones" => "\uE7F6", "gamepad" => "\uE7FC", "time" => "\uE823",
                "power" => "\uE83E", _ => DefaultIcon,
            };
        }
        public string Label { get; private set; }
        public string Id { get; }
        internal bool ValidItemId { get; }
        public string Value { get; private set; }
        public string TaskbarValue { get; }
        public string Detail { get; private set; }
        public string Glyph { get; }
        public bool OnTaskbar { get; }
        public int? Percent { get; }
        public bool IsCharging { get; }
        public bool IsStale { get; }
        public bool IsHistoryOnly { get; }
        public bool IconOnly { get; }
        public PluginSymbol Symbol { get; }
        public string Indicator { get; private set; }
        public int? Badge { get; private set; }
        public long BytesPerSecond { get; private set; }
        public bool IsAnimated => Indicator == "sending" || Indicator == "receiving";
        public string BatteryListValue => IsHistoryOnly ? "历史" : Value;

        // Older official packages emitted their percentage as display text only.
        public int? BatteryPercent => Percent ?? (Value.Length >= 2 && Value.EndsWith("%", StringComparison.Ordinal)
            && int.TryParse(Value.Substring(0, Value.Length - 1), out int percent) && percent >= 0 && percent <= 100
            ? percent : (int?)null);

        public PluginRow WithAlias(string alias)
        {
            string label = SingleLine(alias, 60);
            if (label.Length == 0 || label == Label) return this;
            var copy = (PluginRow)MemberwiseClone();
            copy.Label = label;
            return copy;
        }

        public PluginRow WithLiveStatus(LiveReading status)
        {
            var copy = (PluginRow)MemberwiseClone();
            if (status.Value != null) copy.Value = SingleLine(status.Value, 120);
            if (status.Detail != null) copy.Detail = SingleLine(status.Detail, 240);
            copy.Badge = status.Badge is int badge && badge >= 0 ? Math.Min(badge, 10) : (int?)null;
            copy.BytesPerSecond = Math.Max(0, status.BytesPerSecond ?? 0);
            copy.Indicator = status.State;
            return copy;
        }

        internal static string SingleLine(string value, int max)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            value = value.Trim();
            return new string(value.Select(ch => char.IsControl(ch) ? ' ' : ch).Take(max).ToArray());
        }
    }

    internal sealed class PluginSection
    {
        private readonly PluginActivation _activation;
        private readonly LiveReading _live;

        public PluginSection(PluginActivation activation, string status, IReadOnlyList<PluginRow> rows = null,
            BatteryReport batteryReport = null, LiveReading live = null)
        {
            _activation = activation;
            Id = activation.Plugin.Manifest.Id;
            Name = activation.Plugin.Name;
            Slot = activation.Slot;
            Status = status ?? "";
            _rawRows = rows ?? Array.Empty<PluginRow>();
            _live = live;
            var currentRows = live == null ? _rawRows : Array.AsReadOnly(_rawRows.Select(row =>
                row.IconOnly && string.Equals(row.Id, live.Id, StringComparison.OrdinalIgnoreCase)
                    ? row.WithLiveStatus(live) : row).ToArray());
            Rows = activation.Battery == null ? currentRows : Array.AsReadOnly(currentRows.OrderBy(row =>
            {
                int index = Array.FindIndex(activation.RowOrder, id => StringComparer.OrdinalIgnoreCase.Equals(id, row.Id));
                return index < 0 ? int.MaxValue : index;
            }).Select(row => row.WithAlias(activation.Battery.Device(row.Id)?.Alias)).ToArray());
            BatteryReport = batteryReport;
            TaskbarRows = Array.AsReadOnly(Rows.Where(IsShown).ToArray());
            if (activation.Plugin.Manifest.MultiDisplayItems && TaskbarRows.Count > 0)
            {
                var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                HasItems = Rows.All(row => !row.OnTaskbar || (row.ValidItemId && ids.Add(row.Id)));
            }
            for (int i = 0; i < OverlayRows; i++)
                if (TaskbarRows[i].IconOnly && i != OverflowRow) IconOnlyRows |= 1 << i;
            if (activation.Battery?.TaskbarStyle == BatteryTaskbarStyle.SegmentedRing
                || activation.Battery?.TaskbarStyle == BatteryTaskbarStyle.ColorRing)
            {
                // An overflow row still needs the regular text cell for its count.
                int count = TaskbarRows.Count > OverlayRows ? OverlayRows - 1 : OverlayRows;
                for (int i = 0; i < count; i++)
                    if (TaskbarRows[i].BatteryPercent.HasValue) BatteryRingRows |= 1 << i;
            }
            DetailRows = activation.Battery?.RecordHistory == true && batteryReport?.OfflineRows.Count > 0
                ? Array.AsReadOnly(Rows.Concat(batteryReport.OfflineRows.Select(
                    row => row.WithAlias(activation.Battery.Device(row.Id)?.Alias))).ToArray())
                : Rows;
        }
        public string Id { get; }
        public int Slot { get; }
        public string Name { get; }
        public string Status { get; }
        public InstalledPlugin Plugin => _activation.Plugin;
        public DevicePanelState DevicePanel => _live?.Panel;
        internal bool IsTransferring => _live?.State == "sending" || _live?.State == "receiving";
        public IReadOnlyList<PluginRow> Rows { get; }
        public IReadOnlyList<PluginRow> DetailRows { get; }
        private readonly IReadOnlyList<PluginRow> _rawRows;
        public PeripheralBatteryOptions BatteryOptions => _activation.Battery;
        public BatteryReport BatteryReport { get; }
        public IReadOnlyList<PluginRow> TaskbarRows { get; }
        public int OverlayRows => Math.Min(TaskbarRows.Count, PluginSnapshot.MaxRowsPerPlugin);
        public int OverflowRow => TaskbarRows.Count > OverlayRows ? OverlayRows - 1 : -1;
        public bool HasItems { get; }
        public string OverlayItemId(int row) => HasItems && row >= 0 && row < OverlayRows
            && row != OverflowRow ? TaskbarRows[row].Id : null;
        public int BatteryRingRows { get; }
        public int IconOnlyRows { get; }
        public bool UsesBatteryRing(int row) => (BatteryRingRows & (1 << row)) != 0;
        public bool UsesIconOnly(int row) => (IconOnlyRows & (1 << row)) != 0;
        public bool HasAnimatedIcon => TaskbarRows.Take(OverlayRows).Where((_, row) => UsesIconOnly(row)).Any(row => row.IsAnimated);
        public bool IsShown(PluginRow row) => row.OnTaskbar && !_activation.IsHidden(row.Id);

        public PluginSection WithActivation(PluginActivation activation) =>
            ReferenceEquals(_activation, activation) ? this : new PluginSection(activation, Status, _rawRows, BatteryReport, _live);

        public PluginSection WithLiveStatus(LiveReading live)
        {
            if (live != null && (string.IsNullOrWhiteSpace(live.Id) || !_rawRows.Any(row =>
                row.IconOnly && string.Equals(row.Id, live.Id, StringComparison.OrdinalIgnoreCase)))) live = null;
            if (ReferenceEquals(_live, live) || (_live != null && live != null && _live.Id == live.Id
                && _live.State == live.State && _live.Value == live.Value && _live.Detail == live.Detail
                && _live.Badge == live.Badge && _live.BytesPerSecond == live.BytesPerSecond && PanelsMatch(_live.Panel, live.Panel)
                && SettingsMatch(_live.Panel?.Settings, live.Panel?.Settings)))
                return this;
            return new PluginSection(_activation, Status, _rawRows, BatteryReport, live);
        }

        internal static bool PanelsMatch(DevicePanelState first, DevicePanelState second)
        {
            if (ReferenceEquals(first, second)) return true;
            if (first == null || second == null || first.Discovering != second.Discovering
                || first.Symbols?.Phone != second.Symbols?.Phone || first.Symbols?.Tablet != second.Symbols?.Tablet
                || first.Symbols?.Computer != second.Symbols?.Computer) return false;
            return (first.Devices ?? Array.Empty<PanelDevice>()).Where(device => device != null)
                .Select(device => (device.Id, device.Name, device.Kind, device.Detail, device.CanSend))
                .SequenceEqual((second.Devices ?? Array.Empty<PanelDevice>()).Where(device => device != null)
                    .Select(device => (device.Id, device.Name, device.Kind, device.Detail, device.CanSend)))
                && ActionsMatch(first.Actions, second.Actions);
        }

        internal static bool SettingsMatch(PanelSetting[] first, PanelSetting[] second)
        {
            if (ReferenceEquals(first, second)) return true;
            if (first == null || second == null || first.Length != second.Length) return false;
            for (int i = 0; i < first.Length; i++)
            {
                var a = first[i];
                var b = second[i];
                if (ReferenceEquals(a, b)) continue;
                if (a == null || b == null || a.Id != b.Id || a.Title != b.Title || a.Description != b.Description
                    || a.Locked != b.Locked || a.Selected != b.Selected || !ActionsMatch(a.Actions, b.Actions)
                    || !(a.Choices ?? Array.Empty<PanelSettingChoice>()).Select(choice => (choice?.Id, choice?.Label))
                        .SequenceEqual((b.Choices ?? Array.Empty<PanelSettingChoice>()).Select(choice => (choice?.Id, choice?.Label)))) return false;
            }
            return true;
        }

        private static bool ActionsMatch(PanelAction[] first, PanelAction[] second) =>
            (first ?? Array.Empty<PanelAction>()).Where(action => action != null)
                .Select(action => (action.Id, action.Label, action.Primary, action.Target))
                .SequenceEqual((second ?? Array.Empty<PanelAction>()).Where(action => action != null)
                    .Select(action => (action.Id, action.Label, action.Primary, action.Target)));
    }

    internal sealed class PluginSnapshot
    {
        public const int MaxRowsPerPlugin = 4;
        public static readonly PluginSnapshot Empty = new PluginSnapshot(Array.Empty<PluginSection>());
        private readonly Dictionary<int, PluginSection> _sectionsBySlot;

        public PluginSnapshot(PluginSection[] sections)
        {
            Sections = Array.AsReadOnly(sections);
            _sectionsBySlot = sections.ToDictionary(section => section.Slot);
            OverlayRows = sections.Sum(section => section.OverlayRows);
            HasAnimatedIcon = sections.Any(section => section.HasAnimatedIcon);
            HasTransfer = sections.Any(section => section.IsTransferring);
        }
        public PluginSection FindPlugin(string id) => Sections.FirstOrDefault(section => section.Id == id);
        public IReadOnlyList<PluginSection> Sections { get; }
        public int OverlayRows { get; }
        public bool HasAnimatedIcon { get; }
        internal bool HasTransfer { get; }

        public PluginSection SectionFor(int slot) => _sectionsBySlot.TryGetValue(slot, out var section) ? section : null;
        public int RowCount(int slot) => SectionFor(slot)?.OverlayRows ?? 0;

        public bool HasSameGeometry(PluginSnapshot other) => OverlayRows == other.OverlayRows
            && Sections.All(section =>
            {
                var previous = other.SectionFor(section.Slot);
                return section.OverlayRows == (previous?.OverlayRows ?? 0)
                    && section.HasItems == (previous?.HasItems ?? false)
                    && (!section.HasItems || Enumerable.Range(0, section.OverlayRows).All(i =>
                        string.Equals(section.OverlayItemId(i), previous?.OverlayItemId(i), StringComparison.OrdinalIgnoreCase)))
                    && section.BatteryRingRows == (previous?.BatteryRingRows ?? 0)
                    && section.IconOnlyRows == (previous?.IconOnlyRows ?? 0);
            });
    }

    internal sealed class PluginSampler
    {
        private static readonly SemaphoreSlim Workers = new SemaphoreSlim(3);
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, PeripheralBatteryMonitor> Monitors = new();
        private static PeripheralBatteryMonitor BatteryMonitor(string pluginId) =>
            Monitors.GetOrAdd(pluginId, id => new PeripheralBatteryMonitor(id));
        internal static void RequestBatteryHistoryClear(string pluginId, string id) => BatteryMonitor(pluginId).RequestClear(id);
        private PluginActivation[] _configuration;
        private readonly List<Poll> _polls = new List<Poll>();
        private PluginSnapshot _snapshot = PluginSnapshot.Empty;

        public PluginSnapshot Sample(PluginActivation[] configuration)
        {
            bool changed = _configuration != configuration;
            if (changed) Reconcile(configuration);
            long now = Stopwatch.GetTimestamp();
            foreach (var poll in _polls)
            {
                if (poll.Pending != null && poll.Pending.IsCompleted)
                {
                    poll.Section = poll.Pending.GetAwaiter().GetResult().WithActivation(poll.Activation);
                    poll.Pending = null;
                    changed = true;
                }
                if (poll.Pending == null && now >= poll.Next)
                {
                    poll.Next = now + Stopwatch.Frequency * poll.Activation.Interval;
                    var activation = poll.Activation;
                    var cancellation = poll.Cancellation.Token;
                    poll.Pending = Task.Run(() => ReadAsync(poll, activation, cancellation));
                }
                changed |= poll.RefreshLive();
            }
            return Snapshot(changed);
        }

        internal PluginSnapshot RefreshTransfers()
        {
            bool changed = false;
            foreach (var poll in _polls)
                if (poll.Section.IsTransferring) changed |= poll.RefreshLive();
            return Snapshot(changed);
        }

        private PluginSnapshot Snapshot(bool changed)
        {
            if (changed)
                _snapshot = _polls.Count == 0 ? PluginSnapshot.Empty
                    : new PluginSnapshot(_polls.Select(poll => poll.Section).ToArray());
            return _snapshot;
        }

        private void Reconcile(PluginActivation[] configuration)
        {
            var retained = new List<Poll>();
            foreach (var activation in configuration)
            {
                int found = _polls.FindIndex(poll =>
                    poll.Activation.Slot == activation.Slot && poll.Activation.Plugin.SameFile(activation.Plugin)
                    && poll.Activation.InputFile == activation.InputFile);
                if (found < 0) retained.Add(new Poll(activation));
                else
                {
                    var poll = _polls[found];
                    if (poll.Activation.Interval != activation.Interval || poll.Activation.RefreshVersion != activation.RefreshVersion
                        || poll.Activation.Battery?.RecordHistory != activation.Battery?.RecordHistory)
                        poll.Next = 0;
                    poll.Activation = activation;
                    poll.Section = poll.Section.WithActivation(activation);
                    retained.Add(poll);
                    _polls.RemoveAt(found);
                }
            }
            foreach (var poll in _polls) poll.Stop();
            _polls.Clear();
            _polls.AddRange(retained);
            _configuration = configuration;
        }

        public void Shutdown()
        {
            if (_configuration == null) return;
            foreach (var poll in _polls) poll.Stop();
            _polls.Clear();
            _configuration = null;
            _snapshot = PluginSnapshot.Empty;
        }

        private async Task<PluginSection> ReadAsync(Poll poll, PluginActivation activation, CancellationToken cancellation)
        {
            var plugin = activation.Plugin;
            try
            {
                await Workers.WaitAsync(cancellation).ConfigureAwait(false);
                byte[] result;
                try
                {
                    result = await PluginProbe.ReadAsync(plugin.Exe, activation.InputFile, cancellation).ConfigureAwait(false);
                }
                finally { Workers.Release(); }

                Report report;
                using (var stream = new MemoryStream(result, writable: false)) report = Protocol.Read<Report>(stream);
                if (report?.Readings == null || report.Readings.Length > 64)
                    throw new InvalidDataException("插件返回的数据不符合协议");

                var rows = report.Readings.Where(row => !string.IsNullOrWhiteSpace(row?.Label))
                    .Select(row => new PluginRow(row)).ToArray();
                cancellation.ThrowIfCancellationRequested();
                // A slow probe may finish after the user changes history or alert preferences.
                var current = poll.Activation;
                var battery = current.Battery == null ? null : BatteryMonitor(current.Plugin.Manifest.Id).Observe(rows, current, cancellation);
                return new PluginSection(current, PluginRow.SingleLine(report.Message, 240), Array.AsReadOnly(rows), battery);
            }
            catch (PluginProbe.Failure ex)
            {
                if (!cancellation.IsCancellationRequested)
                    Logger.WarnOnce("plugin-probe-" + plugin.Manifest.Id + "-" + ex.Message, $"插件 {plugin.Manifest.Id}：{ex.Message}");
                return FailureSection(poll.Activation, ex.Message, cancellation);
            }
            catch (Exception ex)
            {
                if (!cancellation.IsCancellationRequested)
                    Logger.WarnOnce("plugin-" + plugin.Manifest.Id + "-" + ex.GetType().Name,
                        $"插件 {plugin.Manifest.Id} 采集失败", ex);
                return FailureSection(poll.Activation, "采集失败，请查看日志", cancellation);
            }
        }

        private static PluginSection FailureSection(PluginActivation activation, string status, CancellationToken cancellation)
        {
            if (cancellation.IsCancellationRequested) return new PluginSection(activation, "");
            var battery = activation.Battery == null ? null : BatteryMonitor(activation.Plugin.Manifest.Id).Observe(Array.Empty<PluginRow>(), activation, cancellation);
            return new PluginSection(activation, status, batteryReport: battery);
        }

        private sealed class Poll
        {
            public Poll(PluginActivation activation)
            {
                Activation = activation;
                Section = new PluginSection(activation, "等待读取…");
            }
            public volatile PluginActivation Activation;
            public readonly CancellationTokenSource Cancellation = new CancellationTokenSource();
            public long Next;
            public PluginSection Section;
            public Task<PluginSection> Pending;
            private LiveReadingPublisher.ReadCache _liveCache;

            public bool RefreshLive()
            {
                if (!Activation.Plugin.Manifest.LiveStatus || Section.Rows.Count == 0) return false;
                _liveCache ??= new LiveReadingPublisher.ReadCache();
                if (!LiveReadingPublisher.TryReadCached(Section.Id, _liveCache, out var live)) return false;
                var next = Section.WithLiveStatus(live);
                if (ReferenceEquals(next, Section)) return false;
                Section = next;
                return true;
            }

            public void Stop()
            {
                Cancellation.Cancel();
                if (Pending == null || Pending.IsCompleted) Cancellation.Dispose();
                else Pending.ContinueWith(_ => Cancellation.Dispose(), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }
}
