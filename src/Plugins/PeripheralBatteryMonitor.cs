using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using MonitorPlugin;

namespace deskmonitor
{
    public enum BatteryTaskbarStyle
    {
        IconAndPercent,
        SegmentedRing,
        ColorRing,
    }

    public sealed class PeripheralBatteryOptions
    {
        public bool RecordHistory { get; set; } = true;
        public bool ShowLevelBar { get; set; } = true;
        public BatteryTaskbarStyle TaskbarStyle { get; set; }
        public bool LowBattery { get; set; }
        public int LowThreshold { get; set; } = 15;
        public bool RepeatLowBattery { get; set; } = true;
        public int ChargeTarget { get; set; }
        public bool FullBattery { get; set; }
        public bool WarnBeforeEndOfDay { get; set; }
        public int IntervalSeconds { get; set; } = 30;
        public Dictionary<string, BatteryDevicePreference> Devices { get; set; }

        internal int Interval => Math.Max(5, Math.Min(3600, IntervalSeconds));
        internal PeripheralBatteryOptions Copy()
        {
            var copy = (PeripheralBatteryOptions)MemberwiseClone();
            copy.Devices = new Dictionary<string, BatteryDevicePreference>(StringComparer.OrdinalIgnoreCase);
            if (Devices != null)
                foreach (var pair in Devices)
                    if (!string.IsNullOrEmpty(pair.Key) && pair.Value != null)
                        copy.Devices[pair.Key] = new BatteryDevicePreference { Alias = pair.Value.Alias, LowThreshold = pair.Value.LowThreshold };
            return copy;
        }

        internal BatteryDevicePreference Device(string id) =>
            Devices != null && Devices.TryGetValue(id, out var preference) ? preference : null;
    }

    public sealed class BatteryDevicePreference
    {
        public string Alias { get; set; }
        // 0 follows the global threshold, -1 disables low-battery alerts for this device.
        public int LowThreshold { get; set; }
    }

    [DataContract]
    internal sealed class BatteryPoint
    {
        [DataMember] public long UtcTicks { get; set; }
        [DataMember] public int Percent { get; set; }
        [DataMember] public bool Charging { get; set; }
        // Only the newest point carries the reported name. Older history may omit it.
        [DataMember(EmitDefaultValue = false)] public string DeviceLabel { get; set; }
        public DateTime Utc => new DateTime(UtcTicks, DateTimeKind.Utc);

        public BatteryPoint WithLabel(string label) => new BatteryPoint
        {
            UtcTicks = UtcTicks, Percent = Percent, Charging = Charging, DeviceLabel = label,
        };
    }

    internal sealed class BatteryReport
    {
        public BatteryReport(DateTime sampledUtc, Dictionary<string, BatteryPoint[]> history,
            Dictionary<string, TimeSpan> estimates, string[] notices, IReadOnlyList<PluginRow> offlineRows)
        {
            SampledUtc = sampledUtc;
            History = history;
            Estimates = estimates;
            Notices = notices;
            OfflineRows = offlineRows;
        }

        public DateTime SampledUtc { get; }
        public IReadOnlyDictionary<string, BatteryPoint[]> History { get; }
        public IReadOnlyDictionary<string, TimeSpan> Estimates { get; }
        public IReadOnlyList<string> Notices { get; }
        public IReadOnlyList<PluginRow> OfflineRows { get; }
    }

    // Called only by the background plugin worker. The sampler and UI see immutable snapshots.
    internal sealed class PeripheralBatteryMonitor
    {
        private const int MaxDevices = 64;
        private const int MaxPoints = 1536;
        private static readonly TimeSpan Retention = TimeSpan.FromDays(30);
        private static readonly TimeSpan Cadence = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan MaxGap = TimeSpan.FromHours(1);
        private readonly object _gate = new object();
        private readonly string _path;

        private static string HistoryPath(string pluginId) =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, $"battery-history.{pluginId}.json");

        internal PeripheralBatteryMonitor(string pluginId) => _path = HistoryPath(pluginId);

        // Only the one-time preview.7 migration can claim the old unscoped history.
        // Never overwrite an existing provider file or remove the rollback copy.
        internal static void ImportLegacyHistory(string pluginId)
        {
            try
            {
                var old = new FileInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "peripheral-battery-history.json"));
                string target = HistoryPath(pluginId);
                if (old.Exists && old.Length <= 10 * 1024 * 1024 && !File.Exists(target))
                    File.Copy(old.FullName, target);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            { Logger.WarnOnce("battery-history-migrate", "迁移电量历史失败，原文件已保留", ex); }
        }

        private readonly Dictionary<string, AlertState> _alerts = new Dictionary<string, AlertState>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, byte> _clearRequests = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, List<BatteryPoint>> _history;
        private bool _historyDirty;
        private DateTime _nextSaveUtc;

        public void RequestClear(string id) => _clearRequests.TryAdd(id, 0);

        public BatteryReport Observe(IReadOnlyList<PluginRow> rows, PluginActivation activation, CancellationToken cancellation)
        {
            lock (_gate)
            {
                cancellation.ThrowIfCancellationRequested();
                var options = activation.Battery;
                var now = DateTime.UtcNow;
                var visibleHistory = new Dictionary<string, BatteryPoint[]>(StringComparer.OrdinalIgnoreCase);
                var estimates = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase);
                var notices = new List<string>();
                if ((options.RecordHistory || !_clearRequests.IsEmpty) && _history == null) _history = Load(now);
                var cleared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (_history != null)
                    foreach (string id in _clearRequests.Keys)
                        if (_clearRequests.TryRemove(id, out _))
                        {
                            _historyDirty |= _history.Remove(id);
                            cleared.Add(id);
                        }
                var observedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var row in rows)
                {
                    if (row.Id.Length == 0 || !observedIds.Add(row.Id)) continue;
                    List<BatteryPoint> points = null;
                    if (options.RecordHistory) _history.TryGetValue(row.Id, out points);
                    if (!row.IsStale && row.BatteryPercent is int percent)
                    {
                        if (options.RecordHistory && !cleared.Contains(row.Id))
                        {
                            if (points == null) _history[row.Id] = points = new List<BatteryPoint>();
                            _historyDirty |= Append(points, now, percent, row.IsCharging, row.Label);
                        }
                        TimeSpan? estimate = row.IsCharging || points == null ? null : Estimate(points, now, percent);
                        if (estimate.HasValue) estimates[row.Id] = estimate.Value;
                        if (!activation.IsHidden(row.Id)) Evaluate(row, options, percent, estimate, now, notices);
                    }
                    if (points?.Count > 0) visibleHistory[row.Id] = points.ToArray();
                }
                foreach (string id in _alerts.OrderByDescending(pair => pair.Value.LastSeen).Skip(MaxDevices * 2)
                    .Select(pair => pair.Key).ToArray()) _alerts.Remove(id);
                if (_historyDirty && now >= _nextSaveUtc)
                {
                    _historyDirty = !Save(now);
                    _nextSaveUtc = _historyDirty ? now.AddMinutes(1) : DateTime.MinValue;
                }
                var offlineRows = options.RecordHistory ? OfflineRows(observedIds, visibleHistory, now) : Array.Empty<PluginRow>();
                return new BatteryReport(now, visibleHistory, estimates, notices.ToArray(), offlineRows);
            }
        }

        private PluginRow[] OfflineRows(HashSet<string> observedIds, Dictionary<string, BatteryPoint[]> visibleHistory, DateTime now)
        {
            var rows = new List<PluginRow>();
            foreach (var entry in _history.Where(pair => !observedIds.Contains(pair.Key) && pair.Value.Count > 0)
                .OrderByDescending(pair => pair.Value[pair.Value.Count - 1].UtcTicks))
            {
                var last = entry.Value[entry.Value.Count - 1];
                if (now - last.Utc > Retention) continue;
                visibleHistory[entry.Key] = entry.Value.ToArray();
                rows.Add(new PluginRow(new Reading
                {
                    Id = entry.Key,
                    Label = string.IsNullOrWhiteSpace(last.DeviceLabel) ? entry.Key : last.DeviceLabel,
                    Value = $"{last.Percent}%",
                    Detail = "当前未检测到设备",
                    Icon = "battery",
                    ShowOnTaskbar = false,
                    Battery = new BatteryReading { Percent = last.Percent, Stale = true },
                }, historyOnly: true));
            }
            return rows.ToArray();
        }

        private static bool Append(List<BatteryPoint> points, DateTime now, int percent, bool charging, string label)
        {
            int expired = points.FindIndex(point => now - point.Utc <= Retention);
            if (expired < 0) points.Clear();
            else if (expired > 0) points.RemoveRange(0, expired);
            var last = points.LastOrDefault();
            if (last != null && (now - last.Utc < TimeSpan.FromMinutes(1) || (now - last.Utc < Cadence && charging == last.Charging)))
            {
                if (last.DeviceLabel == label) return expired > 0;
                points[points.Count - 1] = last.WithLabel(label);
                return true;
            }
            if (last?.DeviceLabel != null) points[points.Count - 1] = last.WithLabel(null);
            if (points.Count == MaxPoints) points.RemoveAt(0);
            points.Add(new BatteryPoint { UtcTicks = now.Ticks, Percent = percent, Charging = charging, DeviceLabel = label });
            return true;
        }

        private static TimeSpan? Estimate(List<BatteryPoint> points, DateTime now, int percent)
        {
            int samples = 0;
            DateTime previousTime = now;
            int previousPercent = percent;
            for (int i = points.Count - 1; i >= 0; i--)
            {
                var point = points[i];
                if (point.Charging || now - point.Utc > TimeSpan.FromHours(24) || previousTime - point.Utc > MaxGap
                    || previousPercent > point.Percent) break;
                previousTime = point.Utc;
                previousPercent = point.Percent;
                samples++;
            }
            if (samples < 4) return null;
            int drop = previousPercent - percent;
            double hours = (now - previousTime).TotalHours;
            if (hours < 2 || drop < 3) return null;
            return TimeSpan.FromHours(percent * hours / drop);
        }

        private void Evaluate(PluginRow row, PeripheralBatteryOptions options, int percent, TimeSpan? estimate,
            DateTime now, List<string> notices)
        {
            if (!_alerts.TryGetValue(row.Id, out var state)) _alerts[row.Id] = state = new AlertState();
            var device = options.Device(row.Id);
            string label = PluginRow.SingleLine(device?.Alias, 60);
            if (label.Length == 0) label = row.Label;
            int deviceThreshold = device?.LowThreshold ?? 0;
            int low = Math.Max(5, Math.Min(50, deviceThreshold > 0 ? deviceThreshold : options.LowThreshold));
            bool continuous = now - state.LastSeen <= MaxGap;
            state.LastSeen = now;
            if (row.IsCharging || percent > low + 10) state.LastLow = 101;
            if (!row.IsCharging && options.LowBattery && deviceThreshold >= 0)
            {
                int threshold = options.RepeatLowBattery && percent <= 5 ? 5
                    : options.RepeatLowBattery && percent <= 10 ? Math.Min(10, low) : low;
                if (percent <= threshold && threshold < state.LastLow)
                {
                    notices.Add($"{label} 电量剩余 {percent}%");
                    state.LastLow = threshold;
                }
            }

            // A 100% report can clear the charging flag as the charger finishes.
            if (continuous && options.FullBattery && percent == 100 && state.WasCharging && state.LastPercent < 100)
                notices.Add($"{label} 已充满");
            int target = options.ChargeTarget;
            if (continuous && target >= 50 && target < 100 && row.IsCharging && percent >= target && state.LastPercent < target
                && !(percent == 100 && options.FullBattery && state.WasCharging))
                notices.Add($"{label} 已充到 {percent}%");
            state.WasCharging = row.IsCharging;
            state.LastPercent = percent;

            var local = now.ToLocalTime();
            if (options.WarnBeforeEndOfDay && estimate.HasValue && estimate.Value < local.Date.AddDays(1) - local
                && state.LastForecastDate != local.Date)
            {
                state.LastForecastDate = local.Date;
                notices.Add($"{label} 的电量预计撑不到今天结束");
            }
        }

        private Dictionary<string, List<BatteryPoint>> Load(DateTime now)
        {
            var history = new Dictionary<string, List<BatteryPoint>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(_path)) return history;
                using (var file = File.OpenRead(_path))
                {
                    if (file.Length > 10 * 1024 * 1024) return history;
                    var stored = Protocol.Read<Dictionary<string, List<BatteryPoint>>>(file) ?? history;
                    foreach (var pair in stored.Take(MaxDevices))
                        if (!string.IsNullOrEmpty(pair.Key) && pair.Value != null)
                            history[pair.Key] = pair.Value.Where(point => point != null && point.Percent >= 0 && point.Percent <= 100
                                && point.UtcTicks >= (now - Retention).Ticks && point.UtcTicks <= now.Ticks)
                                .OrderBy(point => point.UtcTicks).Take(MaxPoints).ToList();
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SerializationException)
            { Logger.WarnOnce("battery-history-read", "读取外设电量历史失败", ex); }
            return history;
        }

        private bool Save(DateTime now)
        {
            foreach (var points in _history.Values) points.RemoveAll(point => now - point.Utc > Retention);
            foreach (string id in _history.OrderByDescending(pair => pair.Value.LastOrDefault()?.UtcTicks ?? 0)
                .Skip(MaxDevices).Select(pair => pair.Key).ToArray()) _history.Remove(id);
            string temporary = _path + ".tmp";
            try
            {
                using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None)) Protocol.Write(file, _history);
                if (File.Exists(_path)) File.Replace(temporary, _path, null);
                else File.Move(temporary, _path);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SerializationException)
            {
                Logger.WarnOnce("battery-history-write", "保存外设电量历史失败", ex);
                return false;
            }
        }

        private sealed class AlertState
        {
            public int LastLow = 101;
            public int LastPercent = 101;
            public bool WasCharging;
            public DateTime LastForecastDate;
            public DateTime LastSeen;
        }
    }
}
