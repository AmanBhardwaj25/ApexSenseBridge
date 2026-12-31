using ApexSenseBridgeTray.Common;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace ApexSenseBridgeTray.Services
{
    public sealed class RunningProgram
    {
        public string Name { get; set; }
        public string Path { get; set; }
    }

    // Programs with a visible window that can be added as a custom entry.
    internal static class RunningProgramsService
    {
        private const int GwlExStyle = -20;
        private const int WsExToolWindow = 0x80;
        private const int DwmwaCloaked = 14;

        private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
        private static extern int GetWindowLong(IntPtr window, int index);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

        internal static IList<RunningProgram> List()
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            EnumWindows((window, parameter) =>
            {
                int cloaked;
                if (!IsWindowVisible(window) || NativeMethods.GetWindowTextLength(window) == 0 ||
                    (GetWindowLong(window, GwlExStyle) & WsExToolWindow) != 0 ||
                    (DwmGetWindowAttribute(window, DwmwaCloaked, out cloaked, sizeof(int)) == 0 && cloaked != 0))
                    return true;
                uint processId;
                // Null for processes that cannot be opened; those are left out.
                var path = NativeMethods.GetActiveProcessPath(window, out processId);
                if (path != null && CustomAppRules.RefusalKey(path) == null) paths.Add(path);
                return true;
            }, IntPtr.Zero);
            return paths.Select(path => new RunningProgram { Name = DescribeExecutable(path), Path = path })
                .OrderBy(program => program.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // The file description, or the file name when there is none.
        internal static string DescribeExecutable(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    var description = FileVersionInfo.GetVersionInfo(path).FileDescription;
                    if (!string.IsNullOrWhiteSpace(description)) return description.Trim();
                }
            }
            catch (Exception) { }
            return System.IO.Path.GetFileNameWithoutExtension(path);
        }
    }
}
