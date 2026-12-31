using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // The keyboard over a game or app. It never takes focus, by mouse either, so
    // the keys keep going to the window behind it. Not shown over exclusive fullscreen.
    internal sealed class KeyboardStripWindow : Window
    {
        private const int GwlExStyle = -20;
        private const int WsExToolWindow = 0x80;
        private const int WsExNoActivate = 0x08000000;
        private const int WmMouseActivate = 0x21, MaNoActivate = 3;
        private const uint SwpNoActivate = 0x0010;
        private const uint MonitorDefaultToNearest = 2;
        private static readonly IntPtr TopmostWindow = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public Rect Monitor, Work;
            public uint Flags;
        }

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after,
            int x, int y, int width, int height, uint flags);

        private readonly KeyboardView view;
        private IntPtr target;
        private bool top;

        internal KeyboardStripWindow(KeyboardView view)
        {
            this.view = view;
            Title = "ApexSenseBridge keyboard";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            Topmost = true;
            Background = Brushes.Black;
            Left = Top = -32000;
            Width = Height = 1;
            Content = new Viewbox { Child = view };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, GwlExStyle, GetWindowLong(handle, GwlExStyle) | WsExNoActivate | WsExToolWindow);
            HwndSource.FromHwnd(handle).AddHook(Hook);
        }

        private IntPtr Hook(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message != WmMouseActivate) return IntPtr.Zero;
            handled = true;
            return new IntPtr(MaNoActivate);
        }

        // At the bottom or top of the monitor the target window is on.
        internal void Place(IntPtr over, bool atTop)
        {
            target = over;
            top = atTop;
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetMonitorInfo(MonitorFromWindow(target, MonitorDefaultToNearest), ref info)) return;
            var handle = new WindowInteropHelper(this).EnsureHandle();
            view.Measure(new Size(KeyboardView.DesignWidth, double.PositiveInfinity));
            var monitorWidth = info.Monitor.Right - info.Monitor.Left;
            var monitorHeight = info.Monitor.Bottom - info.Monitor.Top;
            var zoom = Math.Min(monitorWidth * 0.8 / KeyboardView.DesignWidth,
                monitorHeight * 0.5 / Math.Max(1, view.DesiredSize.Height));
            var width = (int)(KeyboardView.DesignWidth * zoom);
            var height = (int)Math.Ceiling(view.DesiredSize.Height * zoom);
            var left = info.Monitor.Left + (monitorWidth - width) / 2;
            var y = top ? info.Monitor.Top : info.Monitor.Bottom - height;
            var source = HwndSource.FromHwnd(handle);
            var scale = source != null && source.CompositionTarget != null
                ? source.CompositionTarget.TransformToDevice.M11 : 1;
            Width = width / scale;
            Height = height / scale;
            SetWindowPos(handle, TopmostWindow, left, y, width, height, SwpNoActivate);
        }

        // Rows or notes changed, and with them the height.
        internal void Refit(bool atTop)
        {
            Place(target, atTop);
        }
    }
}
