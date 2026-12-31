using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ApexSenseBridgeTray.Services
{
    // Which executables a user may add as a custom entry.
    internal static class CustomAppRules
    {
        // On top of what process detection already ignores.
        private static readonly HashSet<string> ShellProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "dwm.exe", "sihost.exe", "ctfmon.exe", "winlogon.exe", "wininit.exe", "csrss.exe", "smss.exe",
            "services.exe", "lsass.exe", "svchost.exe", "fontdrvhost.exe", "taskhostw.exe", "runtimebroker.exe",
            "dllhost.exe", "rundll32.exe", "searchapp.exe", "searchui.exe", "textinputhost.exe", "logonui.exe",
            "useroobebroker.exe", "widgets.exe", "crossdeviceresume.exe", "openconsole.exe"
        };

        // Launchers can be added, but detection ignores them, so they never start the bridge.
        internal static bool IsLauncher(IEnumerable<string> executables)
        {
            return executables != null && executables.Any(PlatformClientProcessFilter.IsExcluded);
        }

        // Windows shell and system programs. Launchers are ignored by detection too,
        // but are not shell programs.
        internal static bool IsShellProcess(string fileName)
        {
            return ShellProcesses.Contains(fileName) ||
                   (!PlatformClientProcessFilter.IsExcluded(fileName) &&
                    ProcessMonitorService.IsSystemOrIgnoredProcess(fileName));
        }

        // Null when the executable is acceptable, otherwise a localization key.
        internal static string RefusalKey(string path)
        {
            var normalized = CustomApp.NormalizePath(path);
            if (normalized == null) return "Loc_CustomErrorNotExe";
            var name = Path.GetFileName(normalized);
            if (name.StartsWith("apexsensebridge", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "viiper.exe", StringComparison.OrdinalIgnoreCase)) return "Loc_CustomErrorSelf";
            if (IsShellProcess(name)) return "Loc_CustomErrorSystem";
            return null;
        }
    }
}
