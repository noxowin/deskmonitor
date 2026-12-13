using System;
using System.Collections.Generic;
using System.Linq;

namespace deskmonitor
{
    // Runtime slots stay stable while DeskMonitor is open. Settings persist stable
    // plugin IDs so reinstalling or discovering a plugin in a different order is harmless.
    internal sealed class PluginDisplayOrder
    {
        private static readonly IReadOnlyList<string> BuiltinKeys = MetricDisplay.Keys;
        private readonly Dictionary<string, int> _slotById = new Dictionary<string, int>(StringComparer.Ordinal);
        private IReadOnlyDictionary<int, InstalledPlugin> _installed = new Dictionary<int, InstalledPlugin>();
        private const string ItemPrefix = "item:";
        private static readonly StringComparer KeyComparer = StringComparer.OrdinalIgnoreCase;
        private readonly Dictionary<string, int> _itemSlots = new(KeyComparer);
        private readonly Dictionary<int, string> _itemKeys = new();
        private readonly Dictionary<string, List<(int Slot, string Name)>> _groups = new();
        private readonly HashSet<string> _overflow = new();

        internal static bool TryItem(string key, out string owner, out string id)
        {
            owner = id = null;
            if (key?.StartsWith(ItemPrefix, StringComparison.Ordinal) != true) return false;
            int split = key.IndexOf(':', ItemPrefix.Length);
            if (split <= ItemPrefix.Length || split == key.Length - 1) return false;
            owner = key.Substring(ItemPrefix.Length, split - ItemPrefix.Length);
            id = key.Substring(split + 1);
            return true;
        }
        internal static bool IsItem(string key) => TryItem(key, out _, out _);
        private static string ItemKey(string owner, string id) => ItemPrefix + owner + ":" + id;

        // Preview.7 had unscoped device keys. Only migrate when ownership is unambiguous.
        internal string MigrateLegacy(AppSettings settings)
        {
            const string prefix = "battery:";
            bool Legacy(string key) => key?.StartsWith(prefix, StringComparison.Ordinal) == true;
            if (settings.DisplayOrder?.Any(Legacy) != true && settings.Modules?.Keys.Any(Legacy) != true) return null;
            var owners = _installed.Values.Where(p => p.Manifest.BatteryPanel && p.Manifest.MultiDisplayItems)
                .Select(p => p.Manifest.Id).ToArray();
            var previous = settings.Plugins?.Where(p => p?.Battery != null).Select(p => p.Id).ToArray();
            if (previous?.Length > 0) owners = owners.Intersect(previous).ToArray();
            if (owners.Length != 1) return null;
            string ConvertKey(string key) => ItemKey(owners[0], key.Substring(prefix.Length));
            if (settings.DisplayOrder != null)
                settings.DisplayOrder = settings.DisplayOrder.Select(k => Legacy(k) ? ConvertKey(k) : k).ToList();
            foreach (string key in settings.Modules?.Keys.Where(Legacy).ToArray() ?? Array.Empty<string>())
            {
                string next = ConvertKey(key);
                if (!settings.Modules.ContainsKey(next)) settings.Modules[next] = settings.Modules[key];
                settings.Modules.Remove(key);
            }
            return previous?.Length == 1 ? owners[0] : null;
        }

        private PluginSnapshot _observed;
        private int _nextSlot = TaskbarWindow.FirstPluginSlot;
        private int[] _defaults = Enumerable.Range(0, BuiltinKeys.Count).ToArray();

        public IReadOnlyList<int> Defaults => _defaults;
        public IReadOnlyDictionary<int, string> Names { get; private set; } = new Dictionary<int, string>();

        public int SlotFor(InstalledPlugin plugin) => _slotById[plugin.Manifest.Id];

        public void Update(IReadOnlyList<InstalledPlugin> plugins)
        {
            var installed = new Dictionary<int, InstalledPlugin>();
            foreach (var plugin in plugins)
            {
                if (!_slotById.TryGetValue(plugin.Manifest.Id, out int slot))
                {
                    slot = _nextSlot++;
                    _slotById.Add(plugin.Manifest.Id, slot);
                }
                installed.Add(slot, plugin);
            }
            _installed = installed;
            _observed = null;
            var active = new HashSet<string>(plugins.Where(p => p.Manifest.MultiDisplayItems).Select(p => p.Manifest.Id));
            foreach (string id in _groups.Keys.Where(id => !active.Contains(id)).ToArray())
            {
                _groups.Remove(id);
                _overflow.Remove(id);
            }
            Rebuild();
        }

        private void Rebuild()
        {
            var defaults = Enumerable.Range(0, BuiltinKeys.Count).ToList();
            var names = new Dictionary<int, string>();
            foreach (var entry in _installed)
            {
                string id = entry.Value.Manifest.Id;
                if (_groups.TryGetValue(id, out var items))
                {
                    foreach (var item in items)
                    {
                        defaults.Add(item.Slot);
                        names.Add(item.Slot, item.Name);
                    }
                    if (!_overflow.Contains(id)) continue;
                }
                defaults.Add(entry.Key);
                names[entry.Key] = entry.Value.Name + (_overflow.Contains(id) ? " · 更多" : "");
            }
            _defaults = defaults.ToArray();
            Names = names;
        }

        // UI thread only. Slots used by the editor never become sampler/process IDs.
        public bool Observe(PluginSnapshot snapshot)
        {
            if (ReferenceEquals(snapshot, _observed)) return false;
            _observed = snapshot;
            bool changed = false;
            foreach (var entry in _installed)
            {
                if (!entry.Value.Manifest.MultiDisplayItems) continue;
                string owner = entry.Value.Manifest.Id;
                var section = snapshot.SectionFor(entry.Key);
                if (section?.HasItems != true || section.Id != owner)
                {
                    changed |= _groups.Remove(owner);
                    _overflow.Remove(owner);
                    continue;
                }
                var next = new List<(int Slot, string Name)>();
                for (int i = 0; i < section.OverlayRows; i++)
                {
                    string id = section.OverlayItemId(i);
                    if (id == null) continue;
                    string key = ItemKey(owner, id);
                    if (!_itemSlots.TryGetValue(key, out int slot))
                    {
                        slot = _nextSlot++;
                        _itemSlots.Add(key, slot);
                        _itemKeys.Add(slot, key);
                    }
                    string name = section.TaskbarRows[i].Label;
                    next.Add((slot, section.Name + " · " + (string.IsNullOrWhiteSpace(name) ? id : name)));
                }
                changed |= section.OverflowRow >= 0 ? _overflow.Add(owner) : _overflow.Remove(owner);
                if (_groups.TryGetValue(owner, out var previous) && next.SequenceEqual(previous)) continue;
                _groups[owner] = next;
                changed = true;
            }
            if (changed) Rebuild();
            return changed;
        }

        public string KeyFor(int slot)
        {
            if (slot >= 0 && slot < BuiltinKeys.Count) return BuiltinKeys[slot];
            if (_itemKeys.TryGetValue(slot, out string key)) return key;
            return _installed.TryGetValue(slot, out var plugin) ? "plugin:" + plugin.Manifest.Id : null;
        }

        // A plugin-local reorder must leave other plugins and disconnected items in place.
        internal static void ReorderItems(List<string> displayOrder, string owner, string[] ids)
        {
            if (displayOrder == null) return;
            var keys = new HashSet<string>(displayOrder.Where(IsItem), StringComparer.OrdinalIgnoreCase);
            var matches = ids.Select(id => ItemKey(owner, id)).Where(keys.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var active = new HashSet<string>(matches, StringComparer.OrdinalIgnoreCase);
            int index = 0;
            for (int i = 0; i < displayOrder.Count && index < matches.Length; i++)
                if (active.Contains(displayOrder[i])) displayOrder[i] = matches[index++];
        }

        public List<string> SaveOrder(int[] order, List<string> previous)
        {
            var keys = order.Select(KeyFor).Where(key => key != null).ToList();
            var offline = previous?.Where(key => IsItem(key) && !keys.Contains(key, KeyComparer)).Distinct(KeyComparer).ToList();
            if (offline == null || offline.Count == 0) return order.SequenceEqual(_defaults) ? null : keys;
            // Editing other modules while a device is disconnected must not forget its place.
            foreach (string key in offline)
                keys.Insert(Math.Min(previous.IndexOf(key), keys.Count), key);
            return keys;
        }

        public int[] Resolve(IReadOnlyList<string> saved, IReadOnlyList<int> legacy)
        {
            var order = new List<int>();
            if (saved != null)
            {
                var slots = _defaults.ToDictionary(KeyFor, slot => slot, KeyComparer);
                var anchors = new Dictionary<string, (int Index, int Sequence)>();
                int sequence = 0;
                foreach (string key in saved)
                {
                    if (key == null) continue;
                    if (TryItem(key, out string owner, out _) && slots.ContainsKey(key))
                        anchors[owner] = (order.Count + 1, sequence++);
                    else if (key.StartsWith("plugin:", StringComparison.Ordinal))
                    {
                        string parent = key.Substring("plugin:".Length);
                        if (!anchors.ContainsKey(parent)) anchors[parent] = (order.Count, sequence++);
                    }
                    if (slots.TryGetValue(key, out int slot)) order.Add(slot);
                }
                // Insert from the right so both adjacent parent anchors and explicit
                // cross-plugin interleaving survive a provider gaining new rows.
                foreach (var anchor in anchors.OrderByDescending(pair => pair.Value.Sequence))
                    if (_groups.TryGetValue(anchor.Key, out var items))
                        order.InsertRange(anchor.Value.Index, items.Select(item => item.Slot).Where(slot => !order.Contains(slot)).ToArray());
            }
            else if (legacy != null)
            {
                foreach (int slot in legacy)
                {
                    if (slot >= 0 && slot < BuiltinKeys.Count) order.Add(slot);
                    else if (slot == BuiltinKeys.Count) order.AddRange(_defaults.Skip(BuiltinKeys.Count));
                }
            }
            return order.Concat(_defaults).Distinct().ToArray();
        }
    }
}
