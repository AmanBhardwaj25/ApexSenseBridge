using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace ApexSenseBridgeTray.Services
{
    // Reports which game or custom entry owns the focused window. Event driven:
    // nothing runs until Windows reports a focus change. Create and dispose it on
    // a thread with a message loop (the UI thread).
    internal sealed class ForegroundTrackingService : IDisposable
    {
        private static readonly TimeSpan Delay = ForegroundTargetResolver.SettleDelay;
        private const uint EventSystemForeground = 0x0003;
        private const uint WineventOutOfContext = 0x0000;

        private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr window, int objectId,
            int childId, uint eventThread, uint eventTime);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module,
            WinEventProc callback, uint processId, uint threadId, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWinEvent(IntPtr hook);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder className, int maximum);

        private readonly Func<string, SupportedGame> findOwner;
        private readonly Func<SupportedGame> defaultEntry;
        private readonly object sync = new object();
        private readonly ForegroundDebouncer<IntPtr> debouncer = new ForegroundDebouncer<IntPtr>(Delay);
        private readonly uint ownProcessId;
        private readonly Timer timer;
        // Held in a field: Windows keeps calling it, so it must not be collected.
        private readonly WinEventProc callback;
        private IntPtr hook;
        private IntPtr lastWindow;
        private ForegroundTarget current;
        private bool disposed;

        // Null when the focused window has no game or entry and there is no default entry.
        internal ForegroundTarget Current { get { lock (sync) return current; } }

        // Raised on a thread-pool thread.
        internal event Action<ForegroundTarget> TargetChanged;
        // Every window that says what is in use, at once; never one of ours.
        internal event Action<IntPtr> WindowFocused;

        internal ForegroundTrackingService(Func<string, SupportedGame> findOwner, Func<SupportedGame> defaultEntry)
        {
            this.defaultEntry = defaultEntry;
            this.findOwner = findOwner;
            using (var process = Process.GetCurrentProcess()) ownProcessId = (uint)process.Id;
            timer = new Timer(OnSettled, null, Timeout.Infinite, Timeout.Infinite);
            callback = OnForegroundEvent;
        }

        internal void Start()
        {
            hook = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero,
                callback, 0, 0, WineventOutOfContext);
            if (hook == IntPtr.Zero) Log("Foreground tracking unavailable: the event hook was refused.");
            Observe(NativeMethods.GetForegroundWindow());
            // The Tray may be in front at startup: the default entry still applies.
            Refresh();
        }

        // Re-reads the last window after the entries or the catalogue changed.
        internal void Refresh()
        {
            lock (sync)
            {
                if (disposed) return;
                Schedule(lastWindow);
            }
        }

        private void OnForegroundEvent(IntPtr eventHook, uint eventType, IntPtr window, int objectId,
            int childId, uint eventThread, uint eventTime)
        {
            // An exception must not cross back into Windows.
            try { Observe(window); }
            catch (Exception ex) { Log("Foreground event failed: " + ex.GetType().Name); }
        }

        private void Observe(IntPtr window)
        {
            if (window == IntPtr.Zero) return;
            uint processId;
            NativeMethods.GetWindowThreadProcessId(window, out processId);
            var className = new StringBuilder(256);
            GetClassName(window, className, className.Capacity);
            if (ForegroundTargetResolver.IsIgnored(processId, ownProcessId, className.ToString(),
                    NativeMethods.GetProcessPath(processId))) return;
            lock (sync)
            {
                if (disposed) return;
                lastWindow = window;
                Schedule(window);
            }
            var focused = WindowFocused;
            if (focused != null) focused(window);
        }

        private void Schedule(IntPtr window)
        {
            debouncer.Push(window, DateTime.UtcNow);
            timer.Change(Delay, Timeout.InfiniteTimeSpan);
        }

        private void OnSettled(object state)
        {
            try
            {
                IntPtr window;
                lock (sync)
                {
                    if (disposed) return;
                    var now = DateTime.UtcNow;
                    if (!debouncer.TryTake(now, out window))
                    {
                        var remaining = debouncer.Remaining(now);
                        if (remaining.HasValue) timer.Change(remaining.Value, Timeout.InfiniteTimeSpan);
                        return;
                    }
                }
                uint processId;
                var target = ForegroundTargetResolver.Resolve(
                    NativeMethods.GetActiveProcessPath(window, out processId), findOwner, defaultEntry);
                lock (sync)
                {
                    if (disposed || ForegroundTarget.Same(current, target)) return;
                    current = target;
                }
                // Never window titles or custom names.
                Log("Foreground target: " + (target == null ? "none" :
                    target.IsCustom ? "custom entry " + target.Id : "catalogue game '" + target.Title + "'"));
                var handler = TargetChanged;
                if (handler != null) handler(target);
            }
            catch (Exception ex) { Log("Foreground resolution failed: " + ex.GetType().Name); }
        }

        private static void Log(string message)
        {
            AppLog.WriteLine("tray_detection.log", message);
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
            }
            if (hook != IntPtr.Zero)
            {
                UnhookWinEvent(hook);
                hook = IntPtr.Zero;
            }
            timer.Dispose();
        }
    }
}
