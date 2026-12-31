using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ApexSenseBridgeTray.Services
{
    // A game's install folder as an owner rule: which folders may be one, and which
    // executables below it are not the game.
    internal static class InstallFolders
    {
        // Folders that hold many games or programs, never one game.
        private static readonly string[] SharedFolders =
        {
            "steam", "steamlibrary", "steamapps", "epic games", "gog galaxy", "gog games", "xboxgames", "windowsapps",
            "ea games", "origin games", "ubisoft game launcher", "amazon games", "program files",
            "program files (x86)", "programdata", "common files", "users", "downloads"
        };

        private static readonly string[] SharedPairs =
        {
            "steamapps\\common", "gog galaxy\\games", "ubisoft game launcher\\games", "amazon games\\library", "itch\\apps"
        };

        private static readonly string[] ForeignFolders =
        {
            "_commonredist", "commonredist", "redist", "_redist", "redistributables", "__installer", "directx",
            "easyanticheat", "easyanticheat_eos", "battleye"
        };

        private static readonly string[] ForeignPrefixes =
        {
            "unins", "uninst", "vcredist", "vc_redist", "dxsetup", "dxwebsetup", "dotnetfx", "ndp4", "physx",
            "oalinst", "ue4prereq", "ueprereq", "crashreport", "crashhandler", "crashpad", "unitycrashhandler",
            "bugsplat", "easyanticheat", "eaanticheat", "beservice", "faceitservice"
        };

        // The full folder ending in a separator, or null when it must not own anything.
        internal static string Normalize(string folder)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(folder) || folder.Length > 1024 || !Path.IsPathRooted(folder)) return null;
                var full = Path.GetFullPath(folder.Trim()).TrimEnd('\\', '/');
                var root = (Path.GetPathRoot(full) ?? string.Empty).TrimEnd('\\', '/');
                // A drive root, a share root, or a path with no drive.
                if (root.Length < 2 || full.Length <= root.Length + 1) return null;
                if (IsAtOrBelow(full, Environment.GetFolderPath(Environment.SpecialFolder.Windows))) return null;
                foreach (var special in new[]
                {
                    Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                    Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.UserProfile,
                    Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData,
                    Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.DesktopDirectory
                })
                    if (string.Equals(full, Environment.GetFolderPath(special).TrimEnd('\\'),
                            StringComparison.OrdinalIgnoreCase)) return null;
                var names = full.Substring(root.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
                var last = names[names.Length - 1].ToLowerInvariant();
                var parent = names.Length > 1 ? names[names.Length - 2].ToLowerInvariant() : null;
                if (SharedFolders.Contains(last) || (parent == null && last == "games") ||
                    (parent != null && SharedPairs.Contains(parent + "\\" + last))) return null;
                return full + "\\";
            }
            catch (Exception) { return null; }
        }

        // folder is a Normalize result, path a full executable path.
        internal static bool Owns(string folder, string path)
        {
            if (folder == null || path == null ||
                !path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) return false;
            var parts = path.Substring(folder.Length).ToLowerInvariant().Split('\\');
            var file = parts[parts.Length - 1];
            if (parts.Take(parts.Length - 1).Any(ForeignFolders.Contains)) return false;
            return !ForeignPrefixes.Any(prefix => file.StartsWith(prefix, StringComparison.Ordinal)) &&
                   file.IndexOf("crashreport", StringComparison.Ordinal) < 0;
        }

        private static bool IsAtOrBelow(string full, string parent)
        {
            if (string.IsNullOrEmpty(parent)) return false;
            parent = parent.TrimEnd('\\');
            return string.Equals(full, parent, StringComparison.OrdinalIgnoreCase) ||
                   full.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase);
        }
    }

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
