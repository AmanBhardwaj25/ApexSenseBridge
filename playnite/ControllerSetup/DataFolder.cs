using System;
using System.IO;
using Playnite.SDK;

namespace ApexSense.ControllerSetup
{
    // The same rule as the Tray's data folder.
    internal static class DataFolder
    {
        public const string Override = "APEXSENSEBRIDGE_DATA_DIR";

        // Null when the override is unusable: writing somewhere else would be worse than not writing.
        public static string Resolve()
        {
            var value = Environment.GetEnvironmentVariable(Override);
            if (string.IsNullOrWhiteSpace(value))
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ApexSenseBridge");
            }

            try
            {
                if (Path.IsPathRooted(value))
                {
                    return Path.GetFullPath(value).TrimEnd('\\', '/');
                }
            }
            catch (Exception)
            {
            }

            LogManager.GetLogger().Error(Override + " is not a usable folder; the game list is not written.");
            return null;
        }
    }
}
