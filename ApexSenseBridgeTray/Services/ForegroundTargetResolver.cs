using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.IO;

namespace ApexSenseBridgeTray.Services
{
    // The catalogue game or custom entry that owns a window.
    internal sealed class ForegroundTarget
    {
        internal string Id { get; private set; }
        internal string Title { get; private set; }
        internal bool IsCustom { get; private set; }
        // Not the window's own: the default entry standing in.
        internal bool Fallback { get; private set; }

        internal static ForegroundTarget Default(SupportedGame game)
        {
            var target = From(game);
            if (target != null) target.Fallback = true;
            return target;
        }

        internal static ForegroundTarget From(SupportedGame game)
        {
            if (game == null) return null;
            return new ForegroundTarget { Id = game.Normalized, Title = game.Title, IsCustom = game is CustomGame };
        }

        internal static bool Same(ForegroundTarget left, ForegroundTarget right)
        {
            if (left == null || right == null) return left == null && right == null;
            return left.IsCustom == right.IsCustom && left.Fallback == right.Fallback && string.Equals(left.Id, right.Id, StringComparison.OrdinalIgnoreCase);
        }
    }

    // Pure decisions about the focused window; no Windows calls.
    internal static class ForegroundTargetResolver
    {
        // How long a focus change must last before it counts, so that quick
        // Alt+Tabs do not flap.
        internal static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(250);

        // Windows that pass by on the way to another one (Alt+Tab, Start, taskbar).
        private static readonly HashSet<string> TransientClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "MultitaskingViewFrame", "XamlExplorerHostIslandWindow", "ForegroundStaging", "TaskSwitcherWnd",
            "TaskSwitcherOverlayWnd", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow",
            "TopLevelWindowForOverflowXamlIsland"
        };

        private static readonly HashSet<string> TransientProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "searchhost.exe", "searchapp.exe", "startmenuexperiencehost.exe", "shellexperiencehost.exe",
            "textinputhost.exe", "lockapp.exe"
        };

        // True when the window says nothing about what the user is using: keep the previous target.
        internal static bool IsIgnored(uint processId, uint ownProcessId, string windowClass, string executablePath)
        {
            if (processId == 0 || processId == ownProcessId) return true;
            if (!string.IsNullOrEmpty(windowClass) && TransientClasses.Contains(windowClass)) return true;
            var name = FileName(executablePath);
            return name.Length > 0 && TransientProcesses.Contains(name);
        }

        // The window's own game or entry, otherwise the default entry, otherwise null.
        // A process that cannot be opened has no path and therefore no owner of its own.
        internal static ForegroundTarget Resolve(string executablePath, Func<string, SupportedGame> findOwner,
            Func<SupportedGame> defaultEntry = null)
        {
            SupportedGame owner = null;
            if (!string.IsNullOrWhiteSpace(executablePath) && findOwner != null &&
                !CustomAppRules.IsShellProcess(FileName(executablePath)))
                owner = findOwner(executablePath);
            return owner != null ? ForegroundTarget.From(owner)
                : ForegroundTarget.Default(defaultEntry != null ? defaultEntry() : null);
        }

        private static string FileName(string path)
        {
            try { return string.IsNullOrWhiteSpace(path) ? string.Empty : Path.GetFileName(path); }
            catch (ArgumentException) { return string.Empty; }
        }
    }

    // Keeps only the last of several quick focus changes, once it has settled.
    internal sealed class ForegroundDebouncer<T>
    {
        private readonly TimeSpan delay;
        private T pending;
        private DateTime? due;

        internal ForegroundDebouncer(TimeSpan delay)
        {
            this.delay = delay;
        }

        internal void Push(T value, DateTime nowUtc)
        {
            pending = value;
            due = nowUtc + delay;
        }

        // Time still to wait, or null when nothing is pending.
        internal TimeSpan? Remaining(DateTime nowUtc)
        {
            if (!due.HasValue) return null;
            return due.Value > nowUtc ? due.Value - nowUtc : TimeSpan.Zero;
        }

        internal bool TryTake(DateTime nowUtc, out T value)
        {
            value = default(T);
            if (!due.HasValue || nowUtc < due.Value) return false;
            value = pending;
            due = null;
            return true;
        }
    }
}
