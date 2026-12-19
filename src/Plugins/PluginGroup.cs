using System;
using System.Collections.Generic;
using System.Linq;

namespace deskmonitor
{
    // A preference can select only an enumerated file, never an arbitrary path.
    internal sealed class PluginGroup
    {
        public PluginGroup(IEnumerable<InstalledPlugin> files, PluginPreference saved)
        {
            Files = files.OrderByDescending(p => p.Version).ThenByDescending(p => p.SingleFile)
                .ThenBy(p => p.Location, StringComparer.OrdinalIgnoreCase).ToArray();
            Automatic = Files.FirstOrDefault(p => p.Incompatible == null);
            var pinned = Files.FirstOrDefault(p => p.Incompatible == null
                && string.Equals(p.FileName, saved?.PreferredFile, StringComparison.OrdinalIgnoreCase)
                && p.Manifest.Version == saved?.PreferredVersion);
            IsPinned = pinned != null;
            Selected = pinned ?? Automatic;
        }

        internal InstalledPlugin[] Files { get; }
        internal InstalledPlugin Automatic { get; }
        internal InstalledPlugin Selected { get; private set; }
        internal InstalledPlugin Pending { get; private set; }
        internal InstalledPlugin Display => Selected ?? Files[0];
        internal string Id => Display.Manifest.Id;
        internal bool IsPinned { get; }
        internal void DeferSwitch(InstalledPlugin running)
        {
            Pending = Selected;
            Selected = running;
        }
        internal static void Select(PluginPreference saved, InstalledPlugin file)
        {
            saved.PreferredFile = file?.FileName;
            saved.PreferredVersion = file?.Manifest.Version;
        }
    }
}
