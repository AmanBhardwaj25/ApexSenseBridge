using System;
using System.IO;

namespace ApexSenseBridgeTray.Common
{
    // The one place that names the Tray's data folder. Tests point it somewhere
    // else, in code or with the environment variable, before anything uses it.
    public static class DataFolder
    {
        public const string EnvironmentVariable = "APEXSENSEBRIDGE_DATA_DIR";
        private static readonly object Sync = new object();
        private static string resolved;

        public static string RealRoot
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ApexSenseBridge");
            }
        }

        public static string Root
        {
            get
            {
                lock (Sync)
                {
                    if (resolved != null) return resolved;
                    var requested = Environment.GetEnvironmentVariable(EnvironmentVariable);
                    // An unusable override throws: falling back to the real folder
                    // is exactly what an override is there to prevent.
                    return resolved = string.IsNullOrEmpty(requested) ? RealRoot : Checked(requested);
                }
            }
        }

        public static void Override(string folder)
        {
            lock (Sync)
            {
                var full = Checked(folder);
                if (resolved != null && !string.Equals(resolved, full, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The data folder is already in use.");
                resolved = full;
            }
        }

        private static string Checked(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder))
                throw new ArgumentException("The data folder must be an absolute path.");
            return Path.GetFullPath(folder).TrimEnd('\\', '/');
        }
    }
}
