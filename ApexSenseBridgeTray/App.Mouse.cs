using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.ControllerSetup;
using ApexSenseBridgeTray.Services;
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace ApexSenseBridgeTray
{
    // Mouse and keyboard mode: the app in front and the note on screen.
    public partial class App
    {
        private FrontAppWatcher frontApps;
        private Timer frontTimer;

        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);

        private void InitializeMouse()
        {
            MouseLayouts.Supported = () => remapping.MouseSupported;
            remapping.MouseChanged += on => Dispatcher.BeginInvoke(new Action(() => MouseNote.Display(on)));
            frontApps = new FrontAppWatcher(IsControllerWindow);
            frontTimer = new Timer(_ =>
            {
                try
                {
                    var controller = frontApps.Poll(DateTime.UtcNow);
                    if (controller.HasValue) remapping.SetFrontApp(controller.Value);
                }
                catch (Exception error) { AppLog.WriteLine("tray_remap.log", "front app: " + error.GetType().Name); }
            }, null, Timeout.Infinite, Timeout.Infinite);
            foregroundTracker.WindowFocused += window =>
            {
                frontApps.Observe(window, DateTime.UtcNow);
                frontTimer.Change(FrontAppWatcher.Settle + TimeSpan.FromMilliseconds(30), Timeout.InfiniteTimeSpan);
            };
        }

        private bool IsControllerWindow(IntPtr window)
        {
            uint processId;
            var path = NativeMethods.GetActiveProcessPath(window, out processId);
            string name = null;
            try { name = string.IsNullOrEmpty(path) ? null : System.IO.Path.GetFileName(path); }
            catch (ArgumentException) { }
            // A maximized window with a title bar is not a full-screen one.
            const int Style = -16, Caption = 0x00C00000;
            bool covers = !(IsZoomed(window) && (GetWindowLong(window, Style) & Caption) == Caption) &&
                          KeyboardHost.CoversMonitor(window);
            return FrontAppWatcher.IsController(name, IsGameProcess(processId), covers);
        }

        private void DisposeMouse()
        {
            if (frontTimer != null) frontTimer.Dispose();
            frontTimer = null;
        }
    }
}
