using System;
using System.Collections.Generic;
using System.Linq;

namespace deskmonitor
{
    // No sampler or plugin configuration is captured here. Keys survive rediscovery.
    public sealed class BarProfile
    {
        public string Name { get; set; }
        public List<string> Order { get; set; }
        public Dictionary<string, ModulePreference> Modules { get; set; }
        public Dictionary<int, ColumnPreference> Columns { get; set; }
        public Dictionary<string, MetricDisplayOption> Labels { get; set; }
        public bool Compact { get; set; }
        public bool Separators { get; set; } = true;
        public GpuTaskbarContent Gpu { get; set; }
        public int Adapter { get; set; } = -1;
        public bool Fahrenheit { get; set; }

        internal static BarProfile Capture(string name, BarDraft d, Func<int,string> key) => new()
        {
            Name = name, Order = d.Order.Select(key).Where(k => k != null).ToList(),
            Modules = d.Options, Columns = d.Columns, Labels = d.Display.ToSettings(),
            Compact = d.Compact, Separators = d.Separators, Gpu = d.Gpu.Content,
            Adapter = d.Gpu.Index, Fahrenheit = d.Gpu.Fahrenheit
        };

        internal BarDraft Restore(int[] available, Func<int,string> key, int mask)
        {
            var slots = available.Where(i => key(i) != null).ToDictionary(key, i => i, StringComparer.OrdinalIgnoreCase);
            int[] order = BarDraft.Reconcile((Order ?? new()).Where(k => k != null && slots.ContainsKey(k)).Select(k => slots[k]), available);
            return new BarDraft(new MetricDisplay(Labels, mask), Modules ?? new(), order, key, Compact, Separators,
                new GpuBarOptions(Enum.IsDefined(typeof(GpuTaskbarContent), Gpu) ? Gpu : GpuTaskbarContent.Usage,
                    Adapter, Fahrenheit), Columns);
        }
    }

    internal sealed class BarHistory
    {
        private readonly List<BarDraft> _undo = new(), _redo = new();
        private object _gesture;
        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;
        public void Clear() { _undo.Clear(); _redo.Clear(); _gesture = null; }
        public void EndGesture() => _gesture = null;
        public void Record(BarDraft previous, BarDraft next, object gesture)
        {
            if (previous == null || previous.SameAs(next)) return;
            if (gesture == null || !ReferenceEquals(gesture, _gesture))
            {
                if (_undo.Count >= 80) _undo.RemoveAt(0);
                _undo.Add(previous);
            }
            _gesture = gesture;
            _redo.Clear();
        }
        public BarDraft Step(BarDraft current, bool redo)
        {
            _gesture = null;
            var source = redo ? _redo : _undo;
            if (source.Count == 0) return current;
            (redo ? _undo : _redo).Add(current);
            var result = source[source.Count - 1];
            source.RemoveAt(source.Count - 1);
            return result;
        }
    }
}
