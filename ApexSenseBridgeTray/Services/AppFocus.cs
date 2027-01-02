using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ApexSenseBridgeTray.Services
{
    internal sealed class AppProcess
    {
        internal int Id, Parent, Session;
        // Null when it cannot be read.
        internal string Path, User;
    }

    internal sealed class AppWindow
    {
        internal IntPtr Handle;
        // A visible dialog that blocks the window, or zero.
        internal IntPtr Popup;
        internal int ProcessId;
        internal bool Visible, Minimised, ToolWindow, AppStyle, NoActivate, Owned, Elevated;
        // Hidden by DWM for another reason than being on another virtual desktop.
        internal bool Cloaked;
        internal string Title;
        // Of the restored window.
        internal long Area;
    }

    // The processes and windows "Open or focus an app" works with. Tests use a fake.
    internal interface IAppDesktop
    {
        // Those of the Tray.
        int Session { get; }
        string User { get; }
        IList<AppProcess> Processes();
        IList<AppWindow> Windows();
        IntPtr Foreground();
        int ProcessOf(IntPtr window);
        bool IsMinimised(IntPtr window);
        void Restore(IntPtr window);
        // Each attempt is a stronger way of asking Windows.
        void Activate(IntPtr window, int attempt);
        // True when there was keyboard or mouse input after this time.
        bool InputSince(long time);
        // The program a .lnk starts, or null.
        string ShortcutTarget(string path);
        // Playnite.FullscreenApp.exe where Playnite is installed, or null.
        string PlayniteFullscreen();
        long Now { get; }
        void Sleep(int milliseconds);
    }

    // Brings a program's window to the front, starting the program when needed.
    // Runs off the UI thread and may take as long as a slow start.
    internal sealed class AppFocus
    {
        internal const string PlayniteFullscreenName = "Playnite.FullscreenApp.exe";
        internal const int StartTimeout = 45000;
        // A program that ended by then has handed over to another one.
        internal const int HandOver = 5000;
        private const int Poll = 250, Settle = 3000, Attempts = 4, VerifyStep = 50, VerifyTries = 6;
        // The press that asked for the program is not the user moving on.
        private const int InputMargin = 500;

        private readonly IAppDesktop desktop;
        private readonly HashSet<string> busy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal AppFocus(IAppDesktop desktop) { this.desktop = desktop; }

        private sealed class Found
        {
            // The program itself.
            internal HashSet<int> Exact = new HashSet<int>();
            // What it started from its own folder, and everything in that folder.
            internal HashSet<int> Children = new HashSet<int>();
            internal HashSet<int> Folder = new HashSet<int>();
            internal HashSet<int> All = new HashSet<int>();
        }

        // False with a reason: "missing", "elevated", "nowindow", "notfront"
        // or "adminfocus". A second request while one is running is true.
        internal bool Run(TrayAction action, IActionPlatform platform, out string error)
        {
            error = null;
            var key = action.Path;
            lock (busy)
                if (!busy.Add(key)) return true;
            try { return OpenOrFocus(action, platform, out error); }
            finally
            {
                lock (busy) busy.Remove(key);
            }
        }

        private bool OpenOrFocus(TrayAction action, IActionPlatform platform, out string error)
        {
            error = null;
            var path = action.Path;
            if (!platform.FileExists(path) && IsNamed(path, PlayniteFullscreenName))
                path = desktop.PlayniteFullscreen() ?? path;
            var exe = path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? desktop.ShortcutTarget(path) : path;
            if (exe != null && !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe = null;
            var folder = FolderOf(exe);

            var running = Look(exe, folder);
            if (running.Exact.Count > 0)
            {
                var ids = running.Exact;
                var window = Best(ids);
                if (window == null)
                {
                    ids = new HashSet<int>(running.Exact.Concat(running.Children));
                    window = Best(ids);
                }
                if (InFront(ids)) return true;
                if (window != null) return Focus(window, ids, out error);
                // Only in the notification area: starting it again shows it.
            }

            if (platform.IsElevated) { error = "elevated"; return false; }
            if (!platform.FileExists(path)) { error = "missing"; return false; }
            var before = Look(exe, folder).All;
            var first = desktop.Foreground();
            var started = desktop.Now;
            var inputFrom = started + InputMargin;
            var shown = false;
            platform.Start(new ProgramStart
            {
                FileName = path,
                Arguments = CommandLine.Join(action.Arguments),
                WorkingDirectory = string.IsNullOrEmpty(action.WorkingDirectory)
                    ? Path.GetDirectoryName(path) : action.WorkingDirectory,
                Hidden = action.Hidden
            });

            while (desktop.Now - started < StartTimeout)
            {
                desktop.Sleep(Poll);
                var now = Look(exe, folder);
                var related = new HashSet<int>(now.Exact.Concat(now.Children));
                var handedOver = now.Exact.Count == 0 && desktop.Now - started >= HandOver;
                related.UnionWith(now.Folder.Where(id => handedOver || !before.Contains(id)));
                // A shortcut to something unknown: whatever is new.
                if (exe == null) related.UnionWith(now.All.Where(id => !before.Contains(id)));

                var front = desktop.Foreground();
                if (front != IntPtr.Zero && front != first && !related.Contains(desktop.ProcessOf(front)) &&
                    desktop.InputSince(inputFrom)) return true;

                var found = Best(now.Exact) ?? Best(related);
                if (found == null) continue;
                if (!InFront(related) && !Focus(found, related, out error)) return false;
                shown = true;
                inputFrom = desktop.Now;
                first = desktop.Foreground();
                // A splash window goes away and the real one follows.
                if (Stays(found.Handle)) return true;
            }
            if (shown) return true;
            error = "nowindow";
            return false;
        }

        private bool Stays(IntPtr window)
        {
            var until = desktop.Now + Settle;
            while (desktop.Now < until)
            {
                desktop.Sleep(Poll);
                if (!desktop.Windows().Any(w => w.Handle == window && w.Visible)) return false;
            }
            return true;
        }

        private Found Look(string exe, string folder)
        {
            var found = new Found();
            var processes = desktop.Processes();
            var byId = new Dictionary<int, AppProcess>();
            foreach (var process in processes)
            {
                found.All.Add(process.Id);
                // Another user's or session's program is not ours to show. An
                // unreadable owner is an elevated program of this session.
                if (process.Session != desktop.Session || process.Path == null ||
                    (process.User != null && process.User != desktop.User)) continue;
                byId[process.Id] = process;
                if (exe != null && string.Equals(process.Path, exe, StringComparison.OrdinalIgnoreCase))
                    found.Exact.Add(process.Id);
                else if (folder != null && process.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
                    found.Folder.Add(process.Id);
            }
            var added = true;
            while (added)
            {
                added = false;
                foreach (var id in found.Folder)
                {
                    var parent = byId[id].Parent;
                    if ((found.Exact.Contains(parent) || found.Children.Contains(parent)) && found.Children.Add(id))
                        added = true;
                }
            }
            return found;
        }

        private AppWindow Best(HashSet<int> ids)
        {
            if (ids.Count == 0) return null;
            return desktop.Windows().Where(w => ids.Contains(w.ProcessId) && IsMain(w))
                .OrderByDescending(w => !string.IsNullOrEmpty(w.Title)).ThenByDescending(w => w.Area).FirstOrDefault();
        }

        internal static bool IsMain(AppWindow window)
        {
            return window.Visible && !window.Cloaked && window.Area > 0 &&
                   (window.AppStyle || (!window.ToolWindow && !window.NoActivate && !window.Owned));
        }

        private bool InFront(HashSet<int> ids)
        {
            var front = desktop.Foreground();
            return front != IntPtr.Zero && ids.Contains(desktop.ProcessOf(front)) && !desktop.IsMinimised(front);
        }

        private bool Focus(AppWindow window, HashSet<int> ids, out string error)
        {
            error = null;
            // Restoring only a minimised window keeps maximised and full screen.
            if (window.Minimised) desktop.Restore(window.Handle);
            var target = window.Popup != IntPtr.Zero ? window.Popup : window.Handle;
            for (var attempt = 0; attempt < Attempts; attempt++)
            {
                desktop.Activate(target, attempt);
                for (var i = 0; i < VerifyTries; i++)
                {
                    if (InFront(ids)) return true;
                    desktop.Sleep(VerifyStep);
                }
            }
            error = window.Elevated ? "adminfocus" : "notfront";
            return false;
        }

        private static bool IsNamed(string path, string name)
        {
            return path.EndsWith("\\" + name, StringComparison.OrdinalIgnoreCase);
        }

        // The install folder, with its backslash, or null when other programs
        // share it. Playnite's two programs share one and are told apart.
        internal static string FolderOf(string exe)
        {
            if (exe == null || IsNamed(exe, PlayniteFullscreenName) || IsNamed(exe, "Playnite.DesktopApp.exe"))
                return null;
            var cut = exe.LastIndexOf('\\');
            if (cut < 0) return null;
            var folder = exe.Substring(0, cut);
            if (folder.Length <= 2) return null;
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (windows.Length > 0 && (folder + "\\").StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase))
                return null;
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var shared = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                local, Path.Combine(local, "Programs"), Path.Combine(local, "Temp"),
                profile, Path.Combine(profile, "Downloads")
            };
            return shared.Contains(folder, StringComparer.OrdinalIgnoreCase) ? null : folder + "\\";
        }
    }
}
