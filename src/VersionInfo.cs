using System;
using System.Reflection;

namespace deskmonitor
{
    /// <summary>
    /// The single source of truth for the user-facing version:
    /// <c>&lt;Version&gt;</c> in DeskMonitor.csproj, which the SDK bakes into the
    /// generated <c>AssemblyInformationalVersion</c> attribute this class reads.
    /// Shown in 设置 → 关于 and compared against stable releases by <see cref="UpdateChecker"/>.
    /// Bump it together with the release tag.
    /// </summary>
    public static class VersionInfo
    {
        /// <summary>The informational version string, e.g. "1.0.0" (no v prefix).</summary>
        public static readonly string Current =
            typeof(VersionInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion
            ?? typeof(VersionInfo).Assembly.GetName().Version?.ToString()   // fallback: AssemblyVersion
            ?? "0.0.0";

        private static readonly int PrereleaseSuffix = Current.IndexOf('-');

        /// <summary>The numeric part of the version, e.g. 0.4.2 for 0.4.2-preview.1.</summary>
        public static readonly Version CurrentVersion =
            Version.TryParse(PrereleaseSuffix < 0 ? Current : Current.Substring(0, PrereleaseSuffix),
                out Version version) ? version : new Version(0, 0, 0);

        internal static bool IsNewerStable(Version version) => version > CurrentVersion
            || (version == CurrentVersion && PrereleaseSuffix >= 0);
    }
}
