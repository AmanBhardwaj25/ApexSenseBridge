using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ApexSenseBridgeTray.Services
{
    internal sealed class FocusedWindow
    {
        internal uint ProcessId;
        internal string WindowClass;
        internal string Path;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder className, int maximum);

        internal static FocusedWindow Capture()
        {
            var window = NativeMethods.GetForegroundWindow();
            if (window == IntPtr.Zero) return null;
            uint processId;
            NativeMethods.GetWindowThreadProcessId(window, out processId);
            var className = new StringBuilder(256);
            GetClassName(window, className, className.Capacity);
            return new FocusedWindow
            {
                ProcessId = processId,
                WindowClass = className.ToString(),
                Path = NativeMethods.GetProcessPath(processId)
            };
        }
    }

    internal sealed class ControllerTypeSaveOutcome
    {
        internal bool Saved;
        internal bool AddedApp;
        // The game or app the type was saved for. Never written to a log.
        internal string AppName;
        // Where the type went: a custom entry ID or a normalized game name.
        internal string Key;
        internal string RefusalKey;

        internal static ControllerTypeSaveOutcome Refused(string key)
        {
            return new ControllerTypeSaveOutcome { RefusalKey = key };
        }
    }

    // "Mode button + A": saves a controller type for the focused app.
    internal static class ControllerTypeSaver
    {
        internal static ControllerTypeSaveOutcome Save(TraySettings settings, string type, FocusedWindow window,
            uint ownProcessId, Func<string, SupportedGame> findOwner, string sessionKey, string sessionTitle,
            Func<bool> persist)
        {
            if (settings == null || ControllerTypes.Canonical(type) == null || window == null || window.ProcessId == 0)
                return ControllerTypeSaveOutcome.Refused("Loc_ControllerRefuseUnknown");
            if (window.ProcessId == ownProcessId)
                return ControllerTypeSaveOutcome.Refused("Loc_ControllerRefuseSelf");
            if (window.WindowClass == "Progman" || window.WindowClass == "WorkerW")
                return ControllerTypeSaveOutcome.Refused("Loc_ControllerRefuseWindows");
            if (ForegroundTargetResolver.IsIgnored(window.ProcessId, ownProcessId, window.WindowClass, window.Path))
                return ControllerTypeSaveOutcome.Refused("Loc_ControllerRefuseWindows");

            var path = CustomApp.NormalizePath(window.Path);
            if (path == null) return ControllerTypeSaveOutcome.Refused("Loc_ControllerRefuseUnknown");
            var fileName = Path.GetFileName(path);
            if (fileName.StartsWith("apexsensebridge", StringComparison.OrdinalIgnoreCase))
                return ControllerTypeSaveOutcome.Refused("Loc_ControllerRefuseSelf");
            if (CustomAppRules.IsShellProcess(fileName))
                return ControllerTypeSaveOutcome.Refused("Loc_ControllerRefuseWindows");

            // No default entry here: A saves for the app in front, never for a fallback.
            var target = ForegroundTargetResolver.Resolve(path, findOwner);
            string addedId = null;
            var previousTypes = settings.GameControllerTypes;
            if (target == null)
            {
                if (PlatformClientProcessFilter.IsExcluded(path))
                    return ControllerTypeSaveOutcome.Refused("Loc_ControllerRefuseLauncher");
                string detail;
                var name = Path.GetFileNameWithoutExtension(path);
                var error = settings.TrySaveCustomApp(ref addedId, new CustomApp
                {
                    Name = name,
                    StartBridge = true,
                    Executables = new List<string> { path }
                }, out detail);
                if (error != null) return ControllerTypeSaveOutcome.Refused("Loc_ControllerRefuseUnknown");
                target = ForegroundTarget.From(new CustomGame(addedId, settings.GetCustomApp(addedId)));
            }

            string key = target.Id;
            string title = target.IsCustom ? null : target.Title;
            // The running game keeps the key its session reads.
            if (!target.IsCustom && sessionKey != null &&
                (string.Equals(sessionKey, target.Title, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(CloudGameListService.Normalize(sessionKey), target.Id, StringComparison.OrdinalIgnoreCase)))
                title = sessionKey;
            settings.SetControllerType(key, title, type);
            if (persist == null || !persist())
            {
                settings.GameControllerTypes = previousTypes;
                if (addedId != null) settings.RemoveCustomApp(addedId);
                return ControllerTypeSaveOutcome.Refused("Loc_ControllerRefuseWrite");
            }
            return new ControllerTypeSaveOutcome
            {
                Saved = true,
                AddedApp = addedId != null,
                AppName = target.Title,
                Key = key
            };
        }
    }
}
