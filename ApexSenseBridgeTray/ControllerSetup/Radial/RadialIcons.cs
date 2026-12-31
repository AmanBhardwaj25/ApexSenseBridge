using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // The built-in line icons, on a 24 by 24 grid, and the rules for an entry's
    // icon: "" is automatic, a name below, "app" the launched program's own, or
    // "file:<name>" an image copied into the data folder.
    internal static class RadialIcons
    {
        internal const string App = "app";
        internal const string FilePrefix = "file:";
        internal const long MaximumImageBytes = 2 * 1024 * 1024;

        internal static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".ico", ".gif" };

        internal static readonly string[][] All =
        {
            new[] { "task", "M3 4H21V17H3Z M6 11H9L11 7L14 14L16 11H18 M9 21H15 M12 17V21" },
            new[] { "screenshot", "M3 8H7L9 5H15L17 8H21V19H3Z M8.5 13A3.5 3.5 0 1 0 15.5 13A3.5 3.5 0 1 0 8.5 13" },
            new[] { "volume", "M4 9H8L13 5V19L8 15H4Z M16 9A4 4 0 0 1 16 15 M18.5 6.5A8 8 0 0 1 18.5 17.5" },
            new[] { "volumeUp", "M3 9H7L12 5V19L7 15H3Z M15 12H22 M18.5 8.5V15.5" },
            new[] { "volumeDown", "M3 9H7L12 5V19L7 15H3Z M15 12H22" },
            new[] { "mute", "M3 9H7L12 5V19L7 15H3Z M16 9L22 15 M22 9L16 15" },
            new[] { "playPause", "M4 5L13 12L4 19Z M16 5V19 M20 5V19" },
            new[] { "next", "M5 5L15 12L5 19Z M19 5V19" },
            new[] { "previous", "M19 5L9 12L19 19Z M5 5V19" },
            new[] { "microphone", "M9 6A3 3 0 0 1 15 6V11A3 3 0 0 1 9 11Z M5 11A7 7 0 0 0 19 11 M12 18V21 M9 21H15" },
            new[] { "record", "M3 12A9 9 0 1 0 21 12A9 9 0 1 0 3 12 M8.5 12A3.5 3.5 0 1 0 15.5 12A3.5 3.5 0 1 0 8.5 12" },
            new[] { "keyboard", "M2 6H22V18H2Z M5.5 10H6.5 M9.5 10H10.5 M13.5 10H14.5 M17.5 10H18.5 M7 14H17" },
            new[] { "mouse", "M7 9A5 5 0 0 1 17 9V15A5 5 0 0 1 7 15Z M12 7V11" },
            new[] { "chat", "M4 5H20V16H10L5 20V16H4Z M8 9H16 M8 12H13" },
            new[] { "launch", "M11 5H5V19H19V13 M14 4H20V10 M20 4L11 13" },
            new[] { "script", "M6 3H15L19 7V21H6Z M15 3V7H19 M9 11L12 13.5L9 16 M13 17H16" },
            new[] { "globe", "M3 12A9 9 0 1 0 21 12A9 9 0 1 0 3 12 M3 12H21 M12 3C7 8 7 16 12 21C17 16 17 8 12 3" },
            new[] { "folder", "M3 6H9L11 8H21V19H3Z" },
            new[] { "search", "M4 10.5A6.5 6.5 0 1 0 17 10.5A6.5 6.5 0 1 0 4 10.5 M15.5 15.5L21 21" },
            new[] { "home", "M3 11L12 4L21 11 M5.5 9.5V20H18.5V9.5 M10 20V14H14V20" },
            new[] { "settings", "M9 12A3 3 0 1 0 15 12A3 3 0 1 0 9 12 M12 2V5 M12 19V22 M2 12H5 M19 12H22 M5 5L7 7 M17 17L19 19 M19 5L17 7 M7 17L5 19" },
            new[] { "minimise", "M3 4H21V20H3Z M8 16H16 M12 7V12 M9.5 10L12 12.5L14.5 10" },
            new[] { "close", "M3 4H21V20H3Z M9 9L15 15 M15 9L9 15" },
            new[] { "lock", "M5 11H19V21H5Z M8 11V7A4 4 0 0 1 16 7V11 M12 15V17" },
            new[] { "sleep", "M20 14.5A8.5 8.5 0 1 1 9.5 4A7 7 0 0 0 20 14.5Z" },
            new[] { "power", "M12 3V11 M7 6A8 8 0 1 0 17 6" },
            new[] { "logOut", "M10 4H4V20H10 M9 12H21 M17 8L21 12L17 16" },
            new[] { "map", "M3 6L9 4L15 6L21 4V18L15 20L9 18L3 20Z M9 4V18 M15 6V20" },
            new[] { "bag", "M5 8H19L20 21H4Z M9 8V6A3 3 0 0 1 15 6V8" },
            new[] { "heart", "M12 20C5 15 3 11.5 3 8.5A4.5 4.5 0 0 1 12 7A4.5 4.5 0 0 1 21 8.5C21 11.5 19 15 12 20Z" },
            new[] { "shield", "M12 3L20 6V12C20 17 16.5 20 12 21.5C7.5 20 4 17 4 12V6Z" },
            new[] { "sword", "M20 4L19 9L9 19L5 15L15 5Z M6 13L11 18 M7 17L4 20" },
            new[] { "star", "M12 3L14.7 9L21 9.6L16.2 13.9L17.6 20.3L12 17L6.4 20.3L7.8 13.9L3 9.6L9.3 9Z" },
            new[] { "bolt", "M13 2L4 14H11L10 22L20 9H13Z" },
            new[] { "up", "M12 20V4 M5 11L12 4L19 11" },
            new[] { "down", "M12 4V20 M5 13L12 20L19 13" },
            new[] { "pad", "M7 7H17C20 7 21.5 12 21.5 16C21.5 19 18.5 19 17 17L15 14.5H9L7 17C5.5 19 2.5 19 2.5 16C2.5 12 4 7 7 7Z M7.5 9.5V12.5 M6 11H9 M16 10H16.1 M17.5 12H17.6" },
            new[] { "xbox", "M3 12A9 9 0 1 0 21 12A9 9 0 1 0 3 12 M7 5.5C11 8 15.5 13.5 17.5 18 M17 5.5C13 8 8.5 13.5 6.5 18" },
            new[] { "dualsense", "M8 5H16L20 7.5L22 17C22.5 20 19.5 20.5 18.5 18L16.5 14H7.5L5.5 18C4.5 20.5 1.5 20 2 17L4 7.5Z M9 5L10 10H14L15 5 M12 12V12.1" },
            new[] { "dualshock4", "M3 7H21L22.5 17C22.8 20 20 20 19 18L17 15H7L5 18C4 20 1.2 20 1.5 17Z M8.5 7H15.5V11.5H8.5Z M10 4H14" },
            new[] { "save", "M4 4H17L20 7V20H4Z M8 4V9H15V4 M7 20V13H17V20" },
            new[] { "nothing", "M3 12A9 9 0 1 0 21 12A9 9 0 1 0 3 12 M5.6 5.6L18.4 18.4" }
        };

        internal static string PathData(string name)
        {
            var found = All.FirstOrDefault(i => i[0] == name);
            return found != null ? found[1] : null;
        }

        // The built-in icon that fits an action.
        internal static string Automatic(string action, RemapProfile profile)
        {
            if (action == null || action == "none") return "nothing";
            int colon = action.IndexOf(':');
            var value = action.Substring(colon + 1);
            switch (colon < 0 ? action : action.Substring(0, colon))
            {
                case "key":
                    return value == "11+10+1B" ? "task" : value == "AF" ? "volumeUp" : value == "AE" ? "volumeDown"
                        : value == "AD" ? "mute" : value == "B3" ? "playPause" : value == "B0" ? "next"
                        : value == "B1" ? "previous" : "keyboard";
                case "mouse":
                case "mousemode":
                case "wheel": return "mouse";
                case "pad": return "pad";
                case "type": return value;
                case "run":
                    TrayAction tray;
                    if (profile == null || !profile.Actions.TryGetValue(value, out tray) || tray == null) return "nothing";
                    if (tray.Type == "launch") return "launch";
                    if (tray.Type == "script") return "script";
                    if (tray.Type == "url") return "globe";
                    if (tray.Type == "media") return tray.Command;
                    return tray.Command == "taskManager" ? "task" : tray.Command == "minimiseAll" ? "minimise"
                        : tray.Command == "closeApp" ? "close" : tray.Command == "shutDown" ? "power"
                        : tray.Command == "hibernate" ? "sleep" : tray.Command == "controllerSettings" ? "settings" : tray.Command;
                default: return "nothing";
            }
        }

        // The program whose own icon an entry shows, or null.
        internal static string ProgramPath(RadialItem item, RemapProfile profile)
        {
            TrayAction tray;
            var action = item.Action;
            return (string.IsNullOrEmpty(item.Icon) || item.Icon == App) && action != null &&
                   action.StartsWith("run:", StringComparison.Ordinal) &&
                   profile.Actions.TryGetValue(action.Substring(4), out tray) && tray != null && tray.Type == "launch"
                ? tray.Path : null;
        }

        // ── Image files ──

        internal static string Folder(string dataRoot) { return Path.Combine(dataRoot, "icons"); }

        // Where an entry's image is, or null for anything that is not a plain
        // file name: a profile must not point the Tray at other files.
        internal static string ImagePath(string dataRoot, string icon)
        {
            if (icon == null || !icon.StartsWith(FilePrefix, StringComparison.Ordinal)) return null;
            var name = icon.Substring(FilePrefix.Length);
            if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !ImageExtensions.Contains(Path.GetExtension(name).ToLowerInvariant())) return null;
            return Path.Combine(Folder(dataRoot), name);
        }

        // Copies an image into the data folder and returns the icon value; null
        // when it is not an image of a usable size.
        internal static string Import(string dataRoot, string source)
        {
            try
            {
                var extension = Path.GetExtension(source).ToLowerInvariant();
                var info = new FileInfo(source);
                if (!ImageExtensions.Contains(extension) || !info.Exists || info.Length > MaximumImageBytes) return null;
                var name = Guid.NewGuid().ToString("N") + extension;
                Directory.CreateDirectory(Folder(dataRoot));
                File.Copy(source, Path.Combine(Folder(dataRoot), name));
                return FilePrefix + name;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
        }
    }
}
