using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // The menu over the game. It covers one monitor, never takes focus or clicks
    // and is not in Alt+Tab. It does not show over exclusive fullscreen.
    internal sealed class RadialOverlayWindow : Window
    {
        private const int GwlExStyle = -20;
        private const int WsExTransparent = 0x20;
        private const int WsExToolWindow = 0x80;
        private const int WsExLayered = 0x80000;
        private const int WsExNoActivate = 0x08000000;
        private const uint SwpNoActivate = 0x0010;
        private const uint MonitorDefaultToNearest = 2;
        private const int PerMonitorAwareV2 = -4;
        private static readonly IntPtr TopmostWindow = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MonitorInfo
        {
            public int Size;
            public Rect Monitor;
            public Rect Work;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        }

        private delegate bool MonitorEnum(IntPtr monitor, IntPtr dc, ref Rect rect, IntPtr data);

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnum proc, IntPtr data);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after,
            int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        private readonly DispatcherTimer watchdog = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        private readonly DispatcherTimer previewTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        // False once the engine's menu is gone, whether or not anyone said so.
        private readonly Func<bool> alive;
        private Func<double, double, double, Canvas> scene;
        private string monitor;
        private bool preview;
        private bool closed;

        internal RadialOverlayWindow(Func<bool> alive)
        {
            this.alive = alive;
            Title = "ApexSenseBridge radial menu";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            IsHitTestVisible = false;
            Topmost = true;
            Left = Top = -32000;
            Width = Height = 1;
            UseLayoutRounding = true;

            watchdog.Tick += (s, e) => { if (!preview && !alive()) Dismiss(); };
            previewTimer.Tick += (s, e) => { if (preview) Dismiss(); };
            SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;

            // Made now, so that opening a menu only has to show it.
            var main = Application.Current != null ? Application.Current.MainWindow : null;
            using (PerMonitor()) new WindowInteropHelper(this).EnsureHandle();
            if (Application.Current != null && Application.Current.MainWindow == this)
                Application.Current.MainWindow = main == this ? null : main;
        }

        internal bool IsPreview { get { return preview; } }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, GwlExStyle, GetWindowLong(handle, GwlExStyle) |
                WsExTransparent | WsExNoActivate | WsExToolWindow | WsExLayered);
        }

        // Window and monitor values in this scope are real pixels on every monitor.
        private static IDisposable PerMonitor()
        {
            try { return new Scope(SetThreadDpiAwarenessContext(new IntPtr(PerMonitorAwareV2))); }
            // Before Windows 10 1607.
            catch (EntryPointNotFoundException) { return new Scope(IntPtr.Zero); }
        }

        private sealed class Scope : IDisposable
        {
            private readonly IntPtr previous;
            internal Scope(IntPtr previous) { this.previous = previous; }
            public void Dispose() { if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
        }

        // Shows the engine's menu. opened: it was not on screen before.
        // scene draws it for a monitor of a width and height at a device scale.
        internal void Present(Func<double, double, double, Canvas> draw, string wantedMonitor, bool opened)
        {
            preview = false;
            previewTimer.Stop();
            Display(draw, wantedMonitor, opened);
        }

        // "Show on screen": a few seconds of the look, unless a game has a menu open.
        internal bool Preview(Func<double, double, double, Canvas> draw, string wantedMonitor)
        {
            if (IsVisible && !preview) return false;
            preview = true;
            Display(draw, wantedMonitor, true);
            previewTimer.Stop();
            previewTimer.Start();
            return true;
        }

        internal void Dismiss()
        {
            preview = false;
            previewTimer.Stop();
            watchdog.Stop();
            scene = null;
            if (closed) return;
            Hide();
            // Nothing old may flash up when it next opens.
            Content = null;
        }

        private void Display(Func<double, double, double, Canvas> draw, string wantedMonitor, bool opened)
        {
            if (closed) return;
            bool appearing = !IsVisible;
            // It stays on its monitor while it is open.
            if (appearing || opened || monitor == null) monitor = Choose(wantedMonitor);
            scene = draw;
            if (!Arrange()) { Dismiss(); return; }
            if (appearing) Show();
            watchdog.Start();
            if (appearing || opened) Animate();
        }

        private Dictionary<string, Rect> Monitors()
        {
            var found = new Dictionary<string, Rect>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr handle, IntPtr dc, ref Rect rect, IntPtr data) =>
            {
                var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
                if (GetMonitorInfo(handle, ref info)) found[info.Device] = info.Monitor;
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private string Choose(string wanted)
        {
            using (PerMonitor())
            {
                var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
                var front = GetMonitorInfo(MonitorFromWindow(Common.NativeMethods.GetForegroundWindow(),
                    MonitorDefaultToNearest), ref info) ? info.Device : null;
                return RadialModel.ChooseMonitor(new List<string>(Monitors().Keys), wanted, front);
            }
        }

        // Covers the chosen monitor and draws for its size; false without one.
        private bool Arrange()
        {
            using (PerMonitor())
            {
                var monitors = Monitors();
                Rect bounds;
                if (monitor == null || !monitors.TryGetValue(monitor, out bounds))
                {
                    var first = monitors.GetEnumerator();
                    if (!first.MoveNext()) return false;
                    monitor = first.Current.Key;
                    bounds = first.Current.Value;
                }
                int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
                var handle = new WindowInteropHelper(this).Handle;
                SetWindowPos(handle, TopmostWindow, bounds.Left, bounds.Top, width, height, SwpNoActivate);
                var source = HwndSource.FromHwnd(handle);
                var scale = source != null && source.CompositionTarget != null
                    ? source.CompositionTarget.TransformToDevice.M11 : 1;
                Width = width / scale;
                Height = height / scale;
                Content = scene(width, height, scale);
                // Setting the size may have moved it; the pixels are what count.
                SetWindowPos(handle, TopmostWindow, bounds.Left, bounds.Top, width, height, SwpNoActivate);
            }
            return true;
        }

        private void OnDisplaysChanged(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() => { if (IsVisible && scene != null && !Arrange()) Dismiss(); }));
        }

        private void Animate()
        {
            var root = Content as UIElement;
            if (root == null) return;
            BeginAnimation(OpacityProperty, null);
            // Windows' "Show animations" setting.
            if (!SystemParameters.ClientAreaAnimation) { root.Opacity = 1; return; }
            var time = TimeSpan.FromMilliseconds(130);
            root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.2, 1, time));
        }

        // The tint over the whole monitor, the menu in its middle and the hints below.
        internal static Canvas Compose(RadialFrame frame, int size, int tint, double width, double height, double scale)
        {
            var canvas = new Canvas { Width = width / scale, Height = height / scale };
            canvas.Children.Add(new Rectangle
            {
                Width = canvas.Width,
                Height = canvas.Height,
                Fill = new SolidColorBrush(Color.FromRgb(0x05, 0x0A, 0x1E)) { Opacity = tint / 100.0 }
            });
            var unit = RadialModel.Unit(width, height, size) / scale;
            var side = RadialDrawing.Size * unit;
            var top = (canvas.Height - side) / 2;
            frame.Menu.RenderTransform = new ScaleTransform(unit, unit);
            Canvas.SetLeft(frame.Menu, (canvas.Width - side) / 2);
            Canvas.SetTop(frame.Menu, top);
            canvas.Children.Add(frame.Menu);

            var hints = frame.Hints;
            // The hints follow the menu but stay readable when it is small.
            var hintScale = Math.Max(unit, Math.Min(width, height) / 900 / scale);
            hints.LayoutTransform = new ScaleTransform(hintScale, hintScale);
            hints.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(hints, (canvas.Width - hints.DesiredSize.Width) / 2);
            Canvas.SetTop(hints, Math.Min(top + side + 4 * unit, canvas.Height - hints.DesiredSize.Height - 4));
            canvas.Children.Add(hints);
            return canvas;
        }

        protected override void OnClosed(EventArgs e)
        {
            closed = true;
            watchdog.Stop();
            previewTimer.Stop();
            SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
            base.OnClosed(e);
        }
    }
}
